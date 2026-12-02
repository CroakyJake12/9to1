"""Durable CPU corpus conversion through the existing approved-recipe scheduler.

This owns metadata and links only. Scheduler owns processes, logs, cancellation
and uncertain effects; TrainingJobs owns immutable workflow registration. An
explicit template grant may delegate one fixed service command; the operator
recipe registry is never changed by this module.
"""
from __future__ import annotations

import datetime as dt
import json
import math
import os
import re
from pathlib import Path

import alora_backend as backend
import alora_objective
from state import Fault
from swarm_recipe_grants import recipe_digest
from training_admission import check, fields, setup, evaluation_settings

SCHEMA = "train-conversion-v1"
TEMPLATE = "train-conversion-template-v1"
STATES = {"preparing", "awaiting-registration", "ready", "queued", "running", "review",
          "blocked", "registering", "registered", "cancelling", "cancelled"}


class TrainingConversion:
    def __init__(self, api, preparation, scheduler):
        self.api, self.preparation, self.scheduler = api, preparation, scheduler
        self.state = scheduler.state
        self.root = api.root / "conversions"
        self.templates = api.root / "conversion-templates"
        self.stops = {}

    def _template_path(self, wid):
        from training_api import _identifier
        return self.templates / (_identifier(wid) + ".json")

    def _path(self, identity):
        self.preparation._path(identity)
        return self.root / (identity + ".json")

    def _record(self, identity):
        path = self._path(identity)
        if not path.exists():
            return None
        record = self.api._document(path, 4*1024*1024)
        check(record.get("schema") == SCHEMA and record.get("objective_id") == identity and
              record.get("state") in STATES, "Conversion owner metadata differs")
        from training_api import _identifier, _sha
        _identifier(record["workflow_id"])
        _sha(record["objective_sha256"])
        _sha(record["template_sha256"])
        check(record["root"] == str(self.root / identity) and
              record["workflow_id"] == "objective-"+identity,
              "Conversion output root or workflow identity differs")
        generation = record.get("generation")
        check(type(generation) is int and 0 <= generation <= 2,
              "Conversion preparation generation differs")
        check(record["request"]["path"] == str(self.root/identity/"request.json"),
              "Conversion request location differs")
        request = backend.document(backend.pin(record["request"],4*1024*1024))
        check(request["id"] == record["workflow_id"] and request["objective"] ==
              {"path":str(self.preparation._path(identity)),"sha256":record["objective_sha256"]},
              "Conversion request binds a different objective")
        if record.get("command"):
            command_root = self.root/identity/("command-"+str(generation))
            check(record["command"]["path"] == str(command_root/"command.json"),
                  "Conversion command location differs")
            registration = record["registration"]
            recipe = registration["recipe"]
            check(registration["command"] == record["command"] and
                  registration["name"] == self._recipe_name(record, record["command"]) and
                  recipe.get("argv") == [str(command_root/"convert")] and recipe.get("cwd") == str(command_root) and
                  set(recipe) == {"argv","cwd","timeout_s","retry_safe","input_pins"} and
                  recipe["input_pins"] == registration["input_pins"] and
                  type(recipe["input_pins"]) is list and record["command"] in recipe["input_pins"] and
                  type(recipe["timeout_s"]) is int and 1 <= recipe["timeout_s"] <= 240 and
                  recipe["retry_safe"] is False and registration["recipe_sha256"] == recipe_digest(recipe),
                  "Conversion recipe identity differs")
            if record.get("intent") is not None:
                check(record["intent"] == self._intent(record),
                      "Conversion intent differs from the fixed admitted recipe")
        if record.get("run") is not None:
            _identifier(record["run"], attempt=True)
        return record

    def _save(self, record):
        record["updated_epoch"] = self.api.clock()
        self.api._save(self._path(record["objective_id"]), record)

    def _template(self, selection):
        path = self._template_path(selection["workflow_id"])
        if not path.exists():
            return None
        saved = self.api._document(path, 4*1024*1024)
        definition = saved["definition"]
        check(saved.get("schema") == TEMPLATE and definition["selection"] == selection and
              saved["sha256"] == backend.digest(backend.canonical(definition)),
              "Conversion template differs from the selected immutable workflow")
        return saved

    def _importer(self):
        here = Path(__file__).resolve().parent
        path = here / "train_candidate_import.py"
        if not path.exists():
            # Development checkout only; deploy.py explicitly includes the
            # standalone pinned importer in each immutable installed release.
            candidate = here.parents[2] / "9to1 Models/Dulche Alpha/Training/alora/candidate_import.py"
            check((here.parents[2] / "eng/dulche/service").resolve() == here and candidate.is_file(),
                  "Installed release is missing its pinned corpus importer")
            path = candidate
        raw = backend.read_regular(path, 4*1024*1024)
        return {"path": str(path), "sha256": backend.digest(raw)}

    def register_template(self, body):
        """Local operator setup; no converter or training process is started."""
        fields(body, ("workflow_id", "workflow_sha256", "evaluation"), ("automatic_conversion", "local_data_policy"))
        check(type(body.get("automatic_conversion", False)) is bool, "Explicit converter delegation must be boolean")
        from training_api import _identifier, _sha
        selection = {"workflow_id": _identifier(body["workflow_id"]),
                     "workflow_sha256": _sha(body["workflow_sha256"])}
        stored = self.api._workflow_record(selection["workflow_id"])
        check(stored["digest"] == selection["workflow_sha256"], "Template workflow revision changed")
        workflow, actual = self.api.trainer.workflow(selection["workflow_id"])
        check(actual == selection["workflow_sha256"] and workflow == stored["manifest"],
              "Template workflow changed during registration")
        args = workflow.get("arguments")
        check(type(args) is list and len(args) == 4 and args[0] == "--spec" and
              args[2] == "--spec-sha256", "Select an imported recovered ALORA template")
        deployment = {"path": args[1], "sha256": args[3]}
        check(deployment in workflow["inputs"], "Template deployment is not a registered input")
        spec = backend.verify_deployment(deployment["path"], deployment["sha256"])
        alora_objective.require_template(spec)
        evaluation = json.loads(json.dumps(body["evaluation"], allow_nan=False))
        evaluation_settings(evaluation)
        from training_cycle import validate_plan
        plan = {"schema": "dulche-training-cycle-v1", "id": "template-check",
                "objective": "Validate the declared independent evaluator contract",
                "mentor": "template-review", "models": ["template-review"],
                "workflow": selection["workflow_id"],
                "deadline": dt.datetime.fromtimestamp(self.api.clock()+86400, dt.UTC).isoformat(),
                **evaluation}
        validate_plan(plan, self.api.trainer)
        importer = self._importer()
        definition = {"selection": selection, "deployment": deployment,
                      "evaluation": evaluation, "importer": importer}
        if body.get("automatic_conversion") is True:
            definition["converter_grant"] = {"schema":"train-template-converter-grant-v1",
                "scope":"fixed-service-converter-only", "sources":alora_objective.converter_sources()}
        if "local_data_policy" in body:
            from training_data_review import validate_policy
            check(body.get("automatic_conversion") is True and evaluation.get("heldout_pending") is True,
                  "Automatic local quality requires delegated conversion and separately reserved held-out custody")
            definition["local_data_policy"] = validate_policy(body["local_data_policy"], spec)
        saved = {"schema": TEMPLATE, "definition": definition,
                 "sha256": backend.digest(backend.canonical(definition)),
                 "training_started": False, "gpu_qualified": False}
        path = self._template_path(selection["workflow_id"])
        if path.exists():
            prior = self._template(selection)
            check(prior == saved, "Use a new workflow ID for a changed conversion template")
            return prior
        self.api._save(path, saved)
        return saved

    def list_templates(self):
        items, unavailable = [], []
        for path in sorted(self.templates.glob("*.json")):
            try:
                saved = self.api._document(path, 4*1024*1024)
                definition = saved["definition"]
                verified = self._template(definition["selection"])
                items.append({**definition["selection"], "template_sha256": verified["sha256"],
                              "backend_id": backend.BACKEND, "profile_provenance": "transferred",
                              "recipe_registration_required": "converter_grant" not in definition,
                              "automatic_local_quality_review": "local_data_policy" in definition})
            except (Fault, ValueError, KeyError, TypeError, OSError):
                unavailable.append(path.stem)
        return {"items": items, "unavailable": unavailable}

    def observe(self, identity):
        record = self._record(identity)
        if record is None:
            return None
        result = {k: v for k, v in record.items() if k != "intent"}
        result.update(training_started=False, gpu_qualified=False,
                      execution_owner="existing approved-recipe Scheduler",
                      mentor_admission_required=True)
        if record.get("run"):
            with self.state.lock:
                run = self.state.status(record["run"], full=True)
                result["scheduler"] = {k: run[k] for k in ("id", "state", "reason") if k in run}
                result["scheduler_active"] = record["run"] in self.scheduler.active
                result["process_settlement"] = "review-required" if run["state"] == "review" else "scheduler-observation-only"
        return result

    def _new(self, identity, selection, template):
        record, sha = self.api.admission._objective(identity)
        check(record["state"] == "prepared", "Mentor preparation is not complete")
        self.preparation.verify_candidate(identity)
        choice = setup(record.get("training_setup"), mentor=record["mentor_model"])
        check(record.get("reviewed_import", {}).get("candidate_bytes_verified") is True,
              "Independent reviewed import handoff is required before corpus conversion")
        spec = backend.verify_deployment(template["definition"]["deployment"]["path"],
                                         template["definition"]["deployment"]["sha256"])
        check(choice["backend_id"] == backend.BACKEND and
              record["target_model"] == spec["model"] and record["device_ids"] == [spec["device"]] and
              choice["starting_artifact"] == {"kind":"checkpoint","sha256":spec["recovered_backend"]["checkpoint"]["sha256"]},
              "Objective model, selected device or checkpoint differs from its conversion template")
        check(choice.get("promotion_policy", "manual") == "manual",
              "Automatic serving promotion is unavailable")
        check(choice["resources"]["power_watts"] is None and choice["resources"]["inactivity_seconds"] is None,
              "Selected backend does not enforce power or inactivity constraints")
        limits = choice["resources"]
        for requested, actual in (("ram_mib","ram_mib"),("vram_mib","vram_mib"),("max_wall_seconds","wall_seconds"),
                                  ("max_gpu_temperature_c","max_gpu_temperature_c")):
            check(spec["limits"][actual] <= limits[requested], "Template exceeds selected "+requested)
        cutoff = min(record["cutoff"], record["created_epoch"]+limits["max_wall_seconds"])
        with self.state.lock:
            check(cutoff > self.api.clock() and not self.state.get("stop_all",False) and
                  record.get("stop_generation",0) == self.state.get("stop_generation",0),
                  "Objective deadline or explicit stop prevents conversion preparation")
        root = self.root / identity
        with self.api._private_directory(root.relative_to(self.api.state), create=True):
            pass
        request = {"schema": alora_objective.REQUEST, "id": "objective-"+identity,
                   "template": template["definition"]["deployment"],
                   "objective": {"path":str(self.preparation._path(identity)), "sha256":sha},
                   "importer": template["definition"]["importer"],
                   "evaluation": template["definition"]["evaluation"]}
        request_path = root / "request.json"
        self.api._save(request_path, request)
        request_pin = {"path":str(request_path),"sha256":backend.digest(backend.read_regular(request_path))}
        saved = {"schema":SCHEMA, "objective_id":identity, "objective_sha256":sha,
                 "selection":selection, "template_sha256":template["sha256"], "root":str(root),
                 "workflow_id":request["id"], "request":request_pin, "state":"preparing",
                 "generation":0, "run":None, "model":record["mentor_model"], "cutoff":cutoff,
                 "stop_generation":record.get("stop_generation",0), "created_epoch":self.api.clock(),
                 "blockers":[], "training_started":False}
        if "converter_grant" in template["definition"]:
            saved["template_recipe_grant"] = template["sha256"]
        self._save(saved)
        return saved

    def _prepare(self, record):
        root = Path(record["root"])
        generation = record["generation"]
        check(type(generation) is int and 0 <= generation <= 2, "Conversion preparation retry bound reached")
        command_root = root / ("command-"+str(generation))
        marker = command_root / "command.json"
        if command_root.exists() and not marker.exists():
            check(generation < 2, "Interrupted conversion preparation requires repair; partial artifacts retained")
            record["generation"] = generation+1
            self._save(record)
            return
        if not marker.exists():
            alora_objective.prepare_converter(record["request"], command_root)
        command_pin = {"path":str(marker),"sha256":backend.digest(backend.read_regular(marker))}
        command = backend.document(backend.pin(command_pin))
        check(command.get("schema") == "dulche-alora-conversion-command-v1" and
              command["cwd"] == str(command_root) and command["arguments"] == [] and
              command["executable"]["path"] == str(command_root/"convert") and
              command["request"]["sha256"] == record["request"]["sha256"] and
              command["request"] in command["inputs"],
              "Prepared conversion command layout differs")
        for pin in [command["executable"], *command["inputs"]]:
            backend.pin(pin)
        unique = {}
        for pin in [command["executable"],*command["inputs"],command_pin]:
            check(pin["path"] not in unique or unique[pin["path"]] == pin, "Conflicting conversion input pins")
            unique[pin["path"]] = pin
        pins = [unique[path] for path in sorted(unique)]
        recipe = {"argv":[command["executable"]["path"]], "cwd":str(command_root),
                  "timeout_s":min(240,max(1,math.ceil(record["cutoff"]-self.api.clock()))),
                  "retry_safe":False, "input_pins":pins}
        registration = {"schema":"train-conversion-recipe-v1", "name":self._recipe_name(record, command_pin),
                        "command":command_pin, "recipe":recipe, "recipe_sha256":recipe_digest(recipe),
                        "input_pins":pins, "registered_by_this_service":False}
        if record.get("template_recipe_grant"):
            template = self._template(record["selection"])
            self._verify_grant(record, template)
            alora_objective.verify_converter(record["request"], command_root,
                template["definition"]["converter_grant"]["sources"])
            registration["template_authority_sha256"] = template["sha256"]
        self.api._save(root/"recipe-registration.json",registration)
        automatic = bool(record.get("template_recipe_grant"))
        record.update(command=command_pin, registration=registration,
                      state="ready" if automatic else "awaiting-registration",
                      blockers=[] if automatic else ["The exact fixed CPU conversion recipe is not yet registered"])
        self._save(record)

    @staticmethod
    def _recipe_name(record, command):
        middle = record["objective_id"]+"-" if record.get("template_recipe_grant") else ""
        return "train-convert-"+middle+command["sha256"][:24]

    def _verify_grant(self, record, template):
        check(template is not None and record.get("template_recipe_grant") == template["sha256"] and
              record["template_sha256"] == template["sha256"], "Converter template authority changed")
        grant = template["definition"].get("converter_grant")
        fields(grant, ("schema","scope","sources"))
        check(grant["schema"] == "train-template-converter-grant-v1" and
              grant["scope"] == "fixed-service-converter-only", "Unsupported converter authority scope")
        check(getattr(self.scheduler, "supports_template_recipe_resolver", False) is True and
              getattr(self.scheduler, "supports_pinned_recipe_inputs", False) is True,
              "Scheduler lacks the exact template recipe execution contract")
        return grant

    def resolve_recipe(self, name, *, request=None, key=None, run=None, admitting=False):
        """Read-only under Scheduler's State lock; never acquire the API lock here.

        The exact durable conversion key owns dispatch. Matching recipe bytes alone
        cannot authorize a second caller, another objective or a later replay.
        """
        match = re.fullmatch(r"train-convert-([0-9a-f]{32})-([0-9a-f]{24})", name)
        if match is None:
            return None
        identity = match.group(1)
        record = self._record(identity)
        check(record is not None and record.get("command") and
              name == record["registration"]["name"], "Unknown fixed conversion command")
        template = self._template(record["selection"])
        grant = self._verify_grant(record, template)
        declaration = template["definition"]
        if "local_data_policy" in declaration:
            self.api.data_review.verify_ready(identity, template)
        source = backend.document(backend.pin(record["request"], 4*1024*1024))
        check(source["template"] == declaration["deployment"] and
              source["importer"] == declaration["importer"] and source["evaluation"] == declaration["evaluation"] and
              record["registration"].get("template_authority_sha256") == template["sha256"],
              "Conversion command differs from its exact template declaration")
        check(self.api._workflow_record(record["selection"]["workflow_id"])["digest"] ==
              record["selection"]["workflow_sha256"], "Registered conversion template changed")
        prior = self.api.admission._stored(identity)
        check(prior is not None and prior["state"] not in
              ("cancelled","cycle-started","cycle-settled","admitting","dispatch-uncertain") and
              prior["selection"] == record["selection"], "Conversion parent no longer owns admission")
        check(record["state"] in ("ready","queued","running","blocked"),
              "Conversion command is no longer dispatchable")
        self._ensure_active(record)
        objective = self.preparation._read(identity)
        raw = backend.read_regular(self.preparation._path(identity), 4*1024*1024)
        check(backend.document(raw) == objective and backend.digest(raw) == record["objective_sha256"] and
              objective["state"] == "prepared", "Conversion objective changed after review")
        command = alora_objective.verify_converter(record["request"], Path(record["command"]["path"]).parent,
                                                   grant["sources"])
        check(backend.digest(backend.read_regular(record["command"]["path"])) == record["command"]["sha256"] and
              command["executable"]["path"] == record["registration"]["recipe"]["argv"][0],
              "Exact conversion command receipt differs")
        pins = {p["path"]: p for p in (command["executable"], *command["inputs"], record["command"])}
        check(record["registration"]["recipe"]["input_pins"] == [pins[p] for p in sorted(pins)],
              "Conversion sealed input set differs from its fixed command")
        expected = self._intent(record)
        check(request is not None and request == expected, "Conversion recipe belongs to another request")
        check((not admitting and key is None) or key == self._key(record), "Conversion admission key differs")
        if run is not None:
            row = self.state.db.execute("SELECT id,request FROM runs WHERE key=?", (self._key(record),)).fetchone()
            check(row is not None and row["id"] == run and record.get("run") in (None,run) and
                  record.get("intent") == expected and json.loads(row["request"]) == expected,
                  "Conversion process is not the exact durable owner")
        # Final Stop check shares the actual Scheduler dispatch critical section.
        self._ensure_active(record)
        return record["registration"]["recipe"]

    def _key(self, record):
        return "train-conversion:"+record["objective_id"]+":"+record["command"]["sha256"]

    def _link(self, record):
        with self.state.lock:
            row = self.state.db.execute("SELECT id,request FROM runs WHERE key=?", (self._key(record),)).fetchone()
            if row is None:
                check(record.get("run") is None, "Recorded conversion admission disappeared; settlement is unknown")
                return None
            check(record.get("intent") == json.loads(row["request"]),
                  "Conversion scheduler request differs from its durable intent")
            check(record.get("run") in (None,row["id"]), "Conversion scheduler owner changed")
            if record.get("run") is None:
                record["run"] = row["id"]
                if record["state"] != "cancelling":
                    record.update(state="queued",blockers=[])
                self._save(record)
            return row["id"]

    def _intent(self, record):
        return {"kind":"agent", "model":record["model"],
                "objective":"Convert reviewed training corpus for objective "+record["objective_id"],
                "recovery":{"resume_on_restart":True,"max_retries":2,"backoff_seconds":2.0},
                "steps":[{"type":"recipe","name":record["registration"]["name"],
                          "recipe_hash":record["registration"]["recipe_sha256"]}]}

    def _dispatch(self, record):
        check(getattr(self.scheduler, "supports_pinned_recipe_inputs", False) is True,
              "Conversion requires Scheduler verification and sealed execution of pinned recipe inputs")
        registration = record["registration"]
        from jobs import bound_recipe
        recipe = bound_recipe(self.scheduler, registration["name"], request=self._intent(record), key=self._key(record))
        check(recipe == registration["recipe"] and recipe_digest(recipe) == registration["recipe_sha256"],
              "Registered conversion recipe differs from the reviewed fixed command")
        command = backend.document(backend.pin(record["command"]))
        for pin in [command["executable"], *command["inputs"]]:
            backend.pin(pin)
        if not record.get("intent"):
            record["intent"] = self.scheduler.prepare(self._intent(record))
            check(record["intent"] == self._intent(record), "Prepared conversion recipe changed")
            self._save(record)
        if self._link(record):
            return
        with self.state.lock:
            self._ensure_active(record)
            try:
                self.scheduler.create(record["intent"], self._key(record))
            except Exception:
                if not self._link(record):
                    raise
            else:
                check(self._link(record) is not None, "No durable conversion admission receipt")

    def _ensure_active(self, record):
        check(self.api.clock() < record["cutoff"] and not self.state.get("stop_all",False) and
              record["stop_generation"] == self.state.get("stop_generation",0),
              "Conversion deadline or explicit stop prevents admission")

    def cancel(self, identity):
        record = self._record(identity)
        if record is not None and record["state"] not in ("registered","cancelled"):
            record.update(state="cancelling",blockers=["Conversion cancellation requested"])
            self._save(record)
            self._cancel_step(record)
        return record

    def _cancel_step(self, record):
        run = self._link(record) if record.get("intent") else record.get("run")
        if run:
            with self.state.lock:
                active = run in self.scheduler.active
            if active and run not in self.stops:
                self.stops[run] = self.scheduler.request_stop(run)
            else:
                self.scheduler.stop(run=run)
            if run in self.stops:
                # This receipt acknowledges the captured live execution, not
                # merely a terminal database label after a daemon restart.
                if not self.stops[run].wait(0)["settled"]:
                    return
                self.stops.pop(run)
                record["stop_evidence"] = "captured scheduler execution acknowledged settlement"
            else:
                with self.state.lock:
                    status = self.state.status(run)["state"]
                    if run in self.scheduler.active or status in ("queued","running"):
                        return
                if status == "review":
                    record.update(state="cancelling",blockers=[
                        "Conversion process settlement is uncertain; review the retained Scheduler run"])
                    self._save(record)
                    return
        record.update(state="cancelled",blockers=["Conversion cancelled; partial artifacts retained"])
        self._save(record)

    def _complete(self, record, status):
        check(status["state"] == "completed" and len(status["completed_steps"]) == 1 and
              status["completed_steps"][0].get("recipe") == record["registration"]["name"] and
              status["completed_steps"][0].get("exit_code") == 0,
              "Conversion has no exact successful scheduler receipt")
        command = backend.document(backend.pin(record["command"]))
        result_root = Path(command["cwd"])/"result/bundle"
        result = backend.document(backend.read_regular(result_root/"import.json",4*1024*1024))
        check(result.get("schema") == backend.DEPLOYMENT and
              result["deployment"]["path"] == str(result_root/"deployment.json") and
              result["workflow"]["path"] == str(result_root/"workflow.json") and
              result.get("objective_id") == record["objective_id"],
              "Completed conversion bundle identity differs")
        spec = backend.verify_deployment(result["deployment"]["path"],result["deployment"]["sha256"])
        request = backend.document(backend.pin(record["request"]))
        check(spec["id"] == record["workflow_id"] and
              spec["recovered_backend"]["template_deployment"] == request["template"] and
              spec["recovered_backend"]["derivation_request"]["sha256"] == record["request"]["sha256"],
              "Converted workflow changed its admitted template or identity")
        binding = backend.document(backend.pin(spec["recovered_backend"]["objective_binding"]))
        check(binding["objective_id"] == record["objective_id"] and
              binding["objective_record_sha256"] == record["objective_sha256"],
              "Converted workflow binds a different objective snapshot")
        record.update(state="registering")
        self._save(record)
        self.api.trainer.register(result["workflow"]["path"],result["workflow"]["sha256"])
        derived = {"workflow_id":spec["id"],"workflow_sha256":result["workflow"]["sha256"]}
        # Resolve the full objective/corpus/evaluator contract before replacing
        # the Start selection. This never starts Cycle or a training process.
        self.api.admission.bind_derived(record["objective_id"], record["selection"], derived)
        record.update(state="registered",derived_selection=derived,result=result,blockers=[])
        self._save(record)

    def advance(self, identity):
        """Called under the existing API owner lock by admission's background pass."""
        prior = self.api.admission._stored(identity)
        if prior is None:
            return None
        self.api.data_review.advance(identity)
        record = self._record(identity)
        if record is None:
            if prior["state"] in ("cancelled","cycle-started","cycle-settled"):
                return None
            template = self._template(prior["selection"])
            if template is None:
                return None
            if "local_data_policy" in template["definition"]:
                objective = self.preparation._read(identity)
                if objective["state"] != "prepared":
                    return None
                review = self.api.data_review.ensure(identity, template)
                check(review["state"] not in ("blocked", "cancelled"), review.get("reason", "Local quality review is blocked"))
                if review["state"] != "accepted":
                    return None
                self.api.data_review.verify_ready(identity, template)
            record = self._new(identity, prior["selection"], template)
        if prior["state"] == "cancelled" or record["state"] == "cancelling":
            return self.cancel(identity)
        if record["state"] in ("registered","cancelled"):
            return record
        try:
            self._ensure_active(record)
        except Fault as exc:
            record.update(state="cancelling",blockers=[str(exc)])
            self._save(record)
            self._cancel_step(record)
            return record
        try:
            _, sha = self.api.admission._objective(identity)
            check(sha == record["objective_sha256"], "Objective changed after conversion was prepared")
            if record["state"] == "preparing":
                self._prepare(record)
                return record
            run = self._link(record) if record.get("intent") else record.get("run")
            if not run:
                self._dispatch(record)
                return record
            with self.state.lock:
                status = self.state.status(run,full=True)
                active = run in self.scheduler.active
            if status["state"] in ("queued","running") or active:
                record.update(state=status["state"] if status["state"] in ("queued","running") else "running",
                              blockers=[])
                self._save(record)
            elif status["state"] == "completed":
                self._complete(record,status)
            else:
                record.update(state="review",blockers=["Conversion run ended as "+status["state"]+
                    "; retained log and partial output require explicit review, not automatic replay"])
                self._save(record)
        except (Fault, ValueError, OSError, KeyError, TypeError, RuntimeError) as exc:
            if record["state"] != "cancelling":
                record["state"] = "blocked" if record.get("command") else "preparing"
            record["blockers"] = [str(exc)[:600]]
            self._save(record)
        return record
