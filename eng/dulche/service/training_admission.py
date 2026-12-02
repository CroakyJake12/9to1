"""Bind a prepared Train objective to its exact registered corpus and Cycle.

Readiness uses immutable metadata. Admission revalidates the existing workflow
and backend before invoking Cycle; it does not train, evaluate, grant a device,
or replace the independent supervisor. A persisted Start intent survives UI exit.
"""
from __future__ import annotations

import datetime as dt
import hashlib
import math
from pathlib import Path
import re
import threading
import time

from state import Fault
import alora_backend as artifacts
import training_budget as budget

SETUP_SCHEMA = "train-setup-v1"
BINDING_SCHEMA = "train-objective-workflow-binding-v1"
ADMISSION_SCHEMA = "train-admission-v1"


def check(value, message):
    if not value:
        raise Fault(422, message)


def text(value, label, maximum=4096):
    check(type(value) is str and bool(value.strip()) and "\0" not in value and
          len(value.encode("utf-8")) <= maximum, "Invalid " + label)
    return value.strip()


def fields(value, required, optional=()):
    check(type(value) is dict and set(required) <= value.keys() <=
          set(required) | set(optional), "Unexpected or missing training setup fields")


def evaluation_settings(value):
    fields(value, ("validation_id", "heldout_id", "required_checks", "target_cycles",
                   "max_cycles", "gate_executable"),
           ("validation_benchmark", "final_benchmark", "gate_resource_mode",
            "gate_timeout_seconds", "heldout_pending", "mentor_review"))
    if "mentor_review" in value:
        from training_mentor_review import validate_policy
        validate_policy(value["mentor_review"], mode=value.get("gate_resource_mode"))
    if "gate_resource_mode" in value:
        check(value["gate_resource_mode"] == "exclusive-cpu-v1",
              "Unsupported independent evaluator resource mode")
        check(value.get("heldout_pending") is True,
              "Independent CPU evaluation requires separately reserved unseen final custody")
    if "heldout_pending" in value:
        check(type(value["heldout_pending"]) is bool, "Held-out pending must be explicit")
    if "gate_timeout_seconds" in value:
        check(type(value["gate_timeout_seconds"]) is int and 1 <= value["gate_timeout_seconds"] <= 86400,
              "Independent evaluator timeout is outside its bounded contract")
    return value


def setup_execution_constraints(resources):
    """Return only an explicitly selected, enforceable execution policy.

    The immutable objective already binds its complete resources object. Do
    not supply a newer default to a previously saved objective or template.
    """
    if "min_free_disk_gib" not in resources:
        return None
    try:
        return budget.execution_constraints({
            "schema": budget.EXECUTION_CONSTRAINTS_SCHEMA,
            "min_free_disk_gib": resources["min_free_disk_gib"],
        })
    except ValueError as exc:
        raise Fault(422, str(exc)) from exc


def setup(value, *, mentor=None):
    fields(value, ("schema", "instructions", "backend_id", "reviewer_model",
                   "starting_artifact", "resources"), ("promotion_policy",))
    check(value["schema"] == SETUP_SCHEMA, "Unsupported training setup")
    result = {"schema": SETUP_SCHEMA,
              "instructions": text(value["instructions"], "training instructions", 8192),
              "backend_id": text(value["backend_id"], "backend ID", 128),
              "reviewer_model": text(value["reviewer_model"], "independent review model", 256)}
    check(mentor is None or result["reviewer_model"].casefold() != mentor.casefold(),
          "Choose a review model distinct from the generating mentor")
    artifact = value["starting_artifact"]
    fields(artifact, ("kind", "sha256"))
    check(artifact["kind"] in ("base", "adapter", "checkpoint"), "Unsupported starting artifact kind")
    check(artifact["sha256"] is None if artifact["kind"] == "base" else
          type(artifact["sha256"]) is str and artifacts.SHA.fullmatch(artifact["sha256"]),
          "Select the exact starting artifact digest")
    resources = value["resources"]
    fields(resources, ("ram_mib", "vram_mib", "max_gpu_temperature_c",
                       "max_wall_seconds", "power_watts", "inactivity_seconds"),
           ("min_free_disk_gib",))
    setup_execution_constraints(resources)
    for key in ("ram_mib", "vram_mib", "max_wall_seconds"):
        check(type(resources[key]) is int and
              (0 if key == "vram_mib" else 1) <= resources[key] <= 2**31-1,
              "Invalid resource limit: " + key)
    temperature = resources["max_gpu_temperature_c"]
    check(type(temperature) in (int, float) and math.isfinite(temperature) and 0 < temperature <= 68,
          "Temperature constraint must respect the existing 68 C maximum")
    for key in ("power_watts", "inactivity_seconds"):
        check(resources[key] is None or type(resources[key]) is int and 1 <= resources[key] <= 2**31-1,
              "Invalid resource constraint: " + key)
    if "promotion_policy" in value:
        check(value["promotion_policy"] in ("manual", "after_gates"), "Unknown candidate promotion policy")
        result["promotion_policy"] = value["promotion_policy"]
    return {**result, "starting_artifact": dict(artifact), "resources": dict(resources)}


def pinned_document(ref):
    return artifacts.document(artifacts.pin(ref, 4 * 1024 * 1024))


def require_input(ref, inputs):
    check(type(ref) is dict and set(ref) == {"path", "sha256"} and ref in inputs,
          "Admission artifact is not an exact registered workflow input")
    return pinned_document(ref)


class TrainingAdmission:
    def __init__(self, api, preparation):
        self.api, self.preparation = api, preparation
        self.root = api.root / "admissions"
        self.thread = None
        self.thread_lock = threading.Lock()
        self.cursor = 0

    def _path(self, identity):
        self.preparation._path(identity)  # existing exact identifier validation
        return self.root / (identity + ".json")

    def _stored(self, identity):
        path = self._path(identity)
        if not path.exists():
            return None
        record = self.api._document(path, 4 * 1024 * 1024)
        check(type(record) is dict and record.get("schema") == ADMISSION_SCHEMA and
              record.get("objective_id") == identity, "Persisted admission objective differs")
        from training_api import _identifier, _sha
        selection = record.get("selection")
        fields(selection, ("workflow_id", "workflow_sha256"))
        _identifier(selection["workflow_id"])
        _sha(selection["workflow_sha256"])
        if "template_selection" in record:
            fields(record["template_selection"], ("workflow_id", "workflow_sha256"))
            _identifier(record["template_selection"]["workflow_id"])
            _sha(record["template_selection"]["workflow_sha256"])
        check(record.get("state") in ("waiting-for-preparation", "blocked", "admitting",
              "cycle-started", "dispatch-uncertain", "cancelled", "cycle-settled"),
              "Persisted admission state differs")
        if record.get("cycle_id") is not None:
            check(record["cycle_id"] == "train-" + identity + "-" + selection["workflow_sha256"][:12],
                  "Persisted admission cycle ownership differs")
            _sha(record.get("plan_sha256"))
        return record

    def _objective(self, identity):
        with self.preparation.lock:
            record = self.preparation._read(identity)
            raw = artifacts.read_regular(self.preparation._path(identity), 4 * 1024 * 1024)
            check(artifacts.document(raw) == record, "Objective changed during admission observation")
            return record, artifacts.digest(raw)

    def save_intent(self, identity, body):
        fields(body, ("workflow_id", "workflow_sha256"))
        from training_api import _identifier, _sha
        wid, sha = _identifier(body["workflow_id"]), _sha(body["workflow_sha256"])
        record, _ = self._objective(identity)
        check(record.get("training_setup") is not None, "Save explicit training setup before Start run")
        workflow = self.api._workflow_record(wid)
        check(workflow["digest"] == sha, "Selected workflow revision changed")
        prior = self._stored(identity)
        selection = {"workflow_id": wid, "workflow_sha256": sha}
        if prior:
            check(prior.get("template_selection", prior["selection"]) == selection,
                  "Use a new objective to change the Start workflow")
            check(prior["state"] != "cancelled", "Cancelled Start intent requires an explicit new objective")
            return prior
        prior = {"schema": ADMISSION_SCHEMA, "objective_id": identity, "selection": selection,
                 "state": "waiting-for-preparation", "created_epoch": self.api.clock(),
                 "cycle_id": None, "blockers": [], "training_started": False}
        self.api._save(self._path(identity), prior)
        return prior

    def cancel_intent(self, identity):
        # Publish cancellation under the same State lock as delegated recipe spawn.
        with self.preparation.state.lock:
            prior = self._stored(identity)
            if prior is not None:
                prior.update(state="cancelled", updated_epoch=self.api.clock())
                self.api._save(self._path(identity), prior)
        if prior is not None:
            errors = []
            def cancel_owner(label, action):
                try:
                    action()
                except (Fault, OSError, ValueError, KeyError, TypeError, RuntimeError) as exc:
                    errors.append({"owner": label, "status": getattr(exc, "status", 502),
                                   "error": str(exc)[:400]})
            # Independent owners each retain their own unknown settlement. One
            # observation failure must not prevent other cancellation fences.
            cancel_owner("data-review", lambda: self.api.data_review.cancel(identity))
            cancel_owner("preparation", lambda: self.preparation.cancel(identity))
            cancel_owner("conversion", lambda: self.api.conversion.cancel(identity))
            if prior.get("cycle_id"):
                cid = prior["cycle_id"]
                cancel_owner("cycle-cancellation", lambda: self.api._set_cancel("cycles", cid))
                def pause_cycle():
                    owner, _ = self.api._cycle(cid)
                    owner.control("pause")
                cancel_owner("cycle-pause", pause_cycle)
            with self.preparation.state.lock:
                prior["cancellation_errors"] = errors
                self.api._save(self._path(identity), prior)
            if errors:
                raise Fault(errors[0]["status"], "Cancellation remains unresolved: "+
                            "; ".join(item["owner"]+": "+item["error"] for item in errors))
        return prior

    def bind_derived(self, identity, source_selection, derived_selection):
        """Link one fully validated derived workflow to the retained Start."""
        prior = self._stored(identity)
        check(prior is not None, "Start intent is absent")
        if prior["selection"] == derived_selection:
            check(prior.get("template_selection") == source_selection,
                  "Derived workflow belongs to another template selection")
            return prior
        check(prior["state"] not in ("cancelled","admitting","dispatch-uncertain","cycle-started","cycle-settled") and
              prior.get("cycle_id") is None, "Start intent cannot change after cancellation or cycle admission")
        check(prior["selection"] == source_selection, "Conversion template differs from the saved Start")
        self._resolve(identity, derived_selection["workflow_id"], derived_selection["workflow_sha256"])
        prior.update(template_selection=source_selection, selection=derived_selection,
                     state="waiting-for-preparation", retry_after=0, blockers=[],
                     updated_epoch=self.api.clock())
        self.api._save(self._path(identity), prior)
        return prior

    def _parent_active(self, record):
        """A cleared global stop must not revive an older captured objective."""
        state = self.preparation.state
        with state.lock:
            generation = record.get("stop_generation",0)
            check(type(generation) is int and generation >= 0 and
                  not state.get("stop_all",False) and generation == state.get("stop_generation",0),
                  "This objective was stopped; save a newly authorized revision before training")
            limits = record.get("training_setup",{}).get("resources",{})
            cutoff = min(record["cutoff"],record["created_epoch"]+limits.get("max_wall_seconds",0))
            check(record["state"] == "prepared" and self.api.clock() < cutoff,
                  "Objective preparation or deadline no longer permits training")

    def _resolve(self, identity, wid, expected):
        record, record_sha = self._objective(identity)
        check(record["state"] == "prepared", "Mentor preparation is not complete")
        self._parent_active(record)
        choice = setup(record.get("training_setup"), mentor=record["mentor_model"])
        self.preparation.verify_candidate(identity)
        stored = self.api._workflow_record(wid)
        check(stored["digest"] == expected, "Selected workflow revision changed")
        workflow = stored["manifest"]
        check(workflow["model"] == record["target_model"], "Workflow target differs from the objective")
        check(record["device_ids"] == [workflow["device"]],
              "Workflow does not admit the exact selected GPU combination")
        check(choice.get("promotion_policy", "manual") == "manual",
              "Automatic promotion is unavailable; the existing cycle retains a qualified candidate for manual review")
        resources, limits = choice["resources"], workflow["limits"]
        for requested, actual in (("ram_mib", "ram_mib"), ("vram_mib", "vram_mib"),
                                  ("max_wall_seconds", "wall_seconds")):
            check(limits[actual] <= resources[requested], "Workflow exceeds selected " + requested)
        if workflow["device"] != "cpu":
            check(limits["max_gpu_temperature_c"] <= resources["max_gpu_temperature_c"],
                  "Workflow exceeds selected temperature constraint")
        check(resources["power_watts"] is None,
              "Selected backend does not enforce a power limit; choose a supported constraint")
        check(resources["inactivity_seconds"] is None,
              "Selected backend does not implement inactivity-triggered admission")
        inputs = workflow["inputs"]
        bindings = [p for p in inputs if Path(p["path"]).name == "train-binding.json"]
        check(len(bindings) == 1, "No unique reviewed objective-to-workflow binding is registered")
        binding = require_input(bindings[0], inputs)
        fields(binding, ("schema", "objective_id", "objective_record_sha256", "backend_id",
                         "import_receipt", "reviewer_model", "starting_artifact",
                         "evaluation", "deployment", "profile_provenance"))
        check(binding["schema"] == BINDING_SCHEMA and binding["objective_id"] == identity and
              binding["objective_record_sha256"] == record_sha, "Workflow binds a different prepared objective")
        check(binding["backend_id"] == choice["backend_id"] and
              binding["reviewer_model"] == choice["reviewer_model"] and
              binding["starting_artifact"] == choice["starting_artifact"],
              "Workflow backend, reviewer or starting artifact differs from saved setup")
        handoff = record.get("reviewed_import")
        check(type(handoff) is dict and handoff.get("candidate_bytes_verified") is True,
              "Prepared candidate has no independently reviewed import handoff")
        if handoff.get("automatic_quality") is not None:
            review = self.api.data_review._read(identity)
            check(review is not None, "Automatic local quality owner is missing")
            template = self.api.conversion._template(review["selection"])
            self.api.data_review.verify_ready(identity, template)
        imported = require_input(binding["import_receipt"], inputs)
        check(imported.get("schema") == "alora-reviewed-import-receipt-v1" and
              imported.get("purpose") == "real_training" and
              imported.get("objective_id") == identity and
              imported.get("objective_record_sha256") == record_sha and
              imported.get("request_sha256") == handoff["request_sha256"] and
              imported.get("candidate_train_sha256") == handoff["candidate_train_sha256"] and
              imported.get("manifest_sha256") == workflow["dataset_manifest"]["sha256"] and
              imported.get("reviewer") == choice["reviewer_model"] and
              imported.get("target_model") == record["target_model"] and
              imported.get("custody_bytes_verified") is True,
              "Imported corpus does not bind this exact candidate, reviewer and workflow")
        deployment = None
        if choice["backend_id"] == artifacts.BACKEND:
            check(type(binding["deployment"]) is str, "Backend deployment needs an acyclic path back-reference")
            candidates = [pin for pin in inputs if pin["path"] == binding["deployment"]]
            check(len(candidates) == 1 and workflow["arguments"] ==
                  ["--spec", candidates[0]["path"], "--spec-sha256", candidates[0]["sha256"]],
                  "Backend deployment differs from the registered executable arguments")
            deployment = require_input(candidates[0], inputs)
            check(deployment.get("schema") == artifacts.DEPLOYMENT and deployment["id"] == wid and
                  deployment["dataset"]["manifest"]["sha256"] == workflow["dataset_manifest"]["sha256"] and
                  deployment["recovered_backend"]["checkpoint"]["sha256"] == choice["starting_artifact"]["sha256"] and
                  choice["starting_artifact"]["kind"] == "checkpoint",
                  "Recovered ALORA deployment or native checkpoint differs")
            check(deployment["dataset"]["vocab_size"] == imported.get("vocab_size") and
                  deployment["dataset"]["max_tokens"] == imported.get("max_tokens"),
                  "Imported corpus tokenizer dimensions differ from the backend")
            check(imported.get("corpus_policy") == deployment["recovered_backend"].get("corpus_policy"),
                  "Imported corpus policy differs from the backend")
        else:
            check(choice["backend_id"] == "independent-workflow-v1" and binding["deployment"] is None and
                  choice["starting_artifact"] == {"kind": "base", "sha256": None},
                  "This backend has no reviewed objective admission adapter")
        provenance = binding["profile_provenance"]
        fields(provenance, ("kind", "receipt"))
        check(provenance["kind"] in ("not-applicable", "measured", "transferred"),
              "Explicit profile provenance is required")
        if deployment is not None:
            check(provenance["kind"] != "not-applicable", "ALORA needs explicit activation-profile provenance")
            proof = require_input(provenance["receipt"], inputs)
            check(proof.get("target_manifest_sha256") == workflow["dataset_manifest"]["sha256"] and
                  proof.get("target_profile_sha256") == deployment["profile_record_sha256"] and
                  proof.get("kind") == provenance["kind"] and
                  proof.get("fresh_activation_observations") is (provenance["kind"] == "measured"),
                  "Profile provenance does not match the registered dataset and calibration")
        else:
            check(provenance == {"kind": "not-applicable", "receipt": None},
                  "Independent generic workflow profile provenance differs")
        evaluation = evaluation_settings(binding["evaluation"])
        check(type(evaluation["gate_executable"]) is dict and evaluation["gate_executable"] in inputs,
              "The independent evaluator executable is not pinned in the workflow")
        artifacts.pin(evaluation["gate_executable"])
        cutoff = min(record["cutoff"], record["created_epoch"] + resources["max_wall_seconds"])
        check(cutoff > self.api.clock(), "Training objective deadline has expired")
        plan = {"schema": "dulche-training-cycle-v1",
                "id": "train-" + identity + "-" + expected[:12],
                "objective": record["objective"], "mentor": record["mentor_model"], "workflow": wid,
                "models": sorted(set((record["mentor_model"], record["target_model"], choice["reviewer_model"]))),
                "deadline": dt.datetime.fromtimestamp(cutoff, dt.UTC).isoformat(), **evaluation}
        constraints = setup_execution_constraints(resources)
        if constraints is not None:
            # A policy-bearing plan cannot silently enter an older v1 owner.
            # The existing conversion/import binding pins the entire original
            # objective, so neither a template nor a restart supplies this value.
            from training_cycle import CONSTRAINED_SCHEMA
            plan.update(schema=CONSTRAINED_SCHEMA, execution_constraints=constraints)
        # Use the existing plan checker for split signatures and all quality gates.
        from training_cycle import validate_plan
        class MetadataTrainer:
            def workflow(self, selected):
                check(selected == wid, "Cycle selected a different workflow")
                return workflow, expected
        validate_plan(plan, MetadataTrainer())
        material = {"objective_sha256": record_sha, "workflow_id": wid, "workflow_sha256": expected,
                    "binding": bindings[0], "plan": plan}
        return material, binding, deployment

    def observe(self, identity, wid=None, expected=None):
        prior = self._stored(identity)
        if prior and (wid is None or prior.get("template_selection") ==
                      {"workflow_id":wid,"workflow_sha256":expected}):
            wid, expected = prior["selection"]["workflow_id"], prior["selection"]["workflow_sha256"]
        result = {"schema": ADMISSION_SCHEMA, "objective_id": identity, "ready": False,
                  "blockers": [], "ticket": None, "cycle_id": prior.get("cycle_id") if prior else None,
                  "workflow_id": wid, "workflow_sha256": expected,
                  "automatic_intent": prior, "hardware_qualified": False,
                  "readiness_scope": "bounded candidate, receipt, evaluator and split verification; full workflow/backend inputs are revalidated at admission"}
        quality = self.api.data_review.observe(identity)
        if quality is not None:
            result["data_review"] = quality
        conversion = self.api.conversion.observe(identity)
        if conversion is not None:
            result["conversion"] = conversion
        if prior and prior["state"] == "cancelled":
            result["blockers"] = ["Objective Start intent was cancelled"]
            return result
        if not wid or not expected:
            result["blockers"] = ["Select one exact registered workflow revision"]
            return result
        if quality is not None and quality["state"] != "accepted":
            phase = quality["state"]
            result["blockers"] = [quality.get("reason") or (
                "Mentor quality repair is in progress" if phase == "awaiting-repair" else
                "Training-data quality review is "+phase+"; "+str(quality["offset"])+" rows accepted")]
            return result
        if conversion is not None and conversion["state"] != "registered":
            result["blockers"] = conversion.get("blockers") or ["Corpus conversion is "+conversion["state"]]
            return result
        try:
            material, binding, deployment = self._resolve(identity, wid, expected)
            result.update(ready=True, ticket={"id": wid, "sha256": artifacts.digest(artifacts.canonical(material))},
                          profile_provenance=binding["profile_provenance"]["kind"],
                          execution_constraints=material["plan"].get("execution_constraints"),
                          initialization_policy=deployment["recovered_backend"].get("initialization_policy") if deployment else None)
        except (Fault, ValueError, KeyError, TypeError, OSError) as exc:
            result["blockers"] = [str(exc)[:600]]
        return result

    def admit(self, identity, body, before_process):
        fields(body, ("ticket_id", "ticket_sha256"))
        from training_api import _identifier, _sha
        wid, ticket_sha = _identifier(body["ticket_id"]), _sha(body["ticket_sha256"])
        expected = self.api._workflow_record(wid)["digest"]
        material, binding, deployment = self._resolve(identity, wid, expected)
        check(artifacts.digest(artifacts.canonical(material)) == ticket_sha,
              "Admission ticket changed; review the current binding")
        # Actual owner validation includes dataset bytes and all immutable inputs.
        verified, verified_sha = self.api.trainer.workflow(wid)
        check(verified_sha == expected and verified == self.api._workflow_record(wid)["manifest"],
              "Registered workflow changed during admission revalidation")
        if deployment is not None:
            ref = next(pin for pin in verified["inputs"] if pin["path"] == binding["deployment"])
            artifacts.verify_deployment(ref["path"], ref["sha256"])
        final_record, final_sha = self._objective(identity)
        check(final_sha == material["objective_sha256"], "Objective changed during admission revalidation")
        self._parent_active(final_record)
        prior = self._stored(identity)
        if prior:
            check(prior["selection"] == {"workflow_id": wid, "workflow_sha256": expected},
                  "Objective Start intent selects a different workflow")
            check(prior["state"] != "cancelled", "Objective Start intent was cancelled")
        plan = material["plan"]
        raw = artifacts.canonical(plan) + b"\n"
        plan_sha = artifacts.digest(raw)
        target = self.api.root / "inputs" / (plan_sha + ".json")
        # Existing pinned-input storage preserves exact bytes. Publish through its
        # descriptor-relative writer to avoid mutable picker paths.
        from training_api import _write_private, _read_regular_fd
        import os
        with self.api._private_directory(Path("training/api/inputs"), create=True) as directory:
            try:
                fd = os.open(target.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory)
            except FileNotFoundError:
                _write_private(directory, target.name, raw, replace=False)
            else:
                check(_read_regular_fd(fd) == raw, "Retained admission plan changed")
        owner = self.api.cycle_factory(plan["id"])
        if owner.file.exists():
            _, current = self.api._cycle(plan["id"])
            check(current["plan_sha256"] == plan_sha, "Existing cycle belongs to a different admission plan")
        else:
            owner.create(target, plan_sha)
        saved = {**(prior or {}), "schema": ADMISSION_SCHEMA, "objective_id": identity,
                 "selection": {"workflow_id": wid, "workflow_sha256": expected},
                 "ticket_sha256": ticket_sha, "cycle_id": plan["id"], "plan_sha256": plan_sha,
                 "state": "admitting", "updated_epoch": self.api.clock(), "blockers": [],
                 "training_started": False}
        self.api._save(self._path(identity), saved)
        # Serialize the final check and bounded OS-owner start against the
        # controller's Stop transaction. No expensive corpus/hash validation is
        # performed under this lock; all of that has completed above.
        with self.preparation.state.lock:
            self._parent_active(final_record)
            before_process()
            started = owner.start()
        saved.update(state="cycle-started", updated_epoch=self.api.clock())
        self.api._save(self._path(identity), saved)
        return {"admission": saved, "cycle": started, "hardware_qualified": False}


    def _reconcile_dispatch(self, identity, prior):
        """Recover only an exact owner observation, never infer it from a phase."""
        import os
        from training_cycle import TERMINAL
        with self.api._locked():
            current = self._stored(identity)
            if current["state"] not in ("admitting", "dispatch-uncertain") or not current.get("cycle_id"):
                return current
            owner, cycle = self.api._cycle(current["cycle_id"])
            check(cycle["plan_sha256"] == current["plan_sha256"] and
                  cycle["workflow_sha256"] == current["selection"]["workflow_sha256"] and
                  cycle["plan"]["workflow"] == current["selection"]["workflow_id"] and
                  type(cycle.get("owner")) is str and re.fullmatch(r"[0-9a-f]{32}", cycle["owner"]),
                  "Persisted cycle differs from the exact admission owner")
            if cycle["phase"] in TERMINAL:
                current.update(state="cycle-settled", observed_cycle_phase=cycle["phase"],
                               updated_epoch=self.api.clock())
            else:
                base = "dulche-cycle-" + cycle["owner"]
                observed = owner.unit(base + ".service")
                if observed in ("active", "activating", "reloading"):
                    current.update(state="cycle-started", observed_owner_state=observed,
                                   updated_epoch=self.api.clock())
                else:
                    units = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config")) / "systemd/user"
                    files_absent = not any((units / (base + suffix)).exists() for suffix in
                                           (".service", "-cutoff.service", "-cutoff.timer"))
                    gate = owner.stage_dir(cycle)
                    untouched = (cycle["phase"] == "baseline" and cycle.get("active") is None and
                                 cycle.get("context") is None and cycle.get("rounds") == [] and
                                 len(cycle.get("events", [])) == 1 and not gate.exists())
                    generation = current.get("recovery_generation", 0)
                    check(type(generation) is int and 0 <= generation <= 8,
                          "Invalid admission recovery generation")
                    if observed == "absent" and files_absent and untouched and generation < 8:
                        current.update(state="waiting-for-preparation", blockers=[],
                                       recovery_generation=generation+1, retry_after=0,
                                       recovery_evidence="exact baseline owner absent; no unit files, gate or attempts",
                                       updated_epoch=self.api.clock())
                    else:
                        current.update(state="dispatch-uncertain", observed_owner_state=observed,
                            blockers=["Existing cycle dispatch needs settlement review; no automatic redispatch"],
                            retry_after=self.api.clock()+15, updated_epoch=self.api.clock())
            self.api._save(self._path(identity), current)
            return current

    def tick(self):
        """Do potentially expensive admission on one bounded service thread."""
        if not self.root.exists():
            return
        with self.thread_lock:
            if self.thread is not None and self.thread.is_alive():
                return
            self.thread = threading.Thread(target=self._advance_one, daemon=True,
                                           name="dulche-training-admission")
            self.thread.start()

    def _advance_one(self):
        paths = sorted(self.root.glob("*.json"))
        if not paths:
            return
        start = self.cursor % len(paths)
        self.cursor = start + 1
        for path in paths[start:] + paths[:start]:
            try:
                prior = self._stored(path.stem)
                if prior["state"] not in ("admitting","dispatch-uncertain"):
                    try:
                        with self.api._locked():
                            self.api.conversion.advance(path.stem)
                        prior = self._stored(path.stem)
                    except (Fault, OSError, ValueError, KeyError, TypeError, RuntimeError) as exc:
                        with self.api._locked():
                            current = self._stored(path.stem)
                            if current["state"] != "cancelled":
                                current.update(state="blocked",blockers=[str(exc)[:600]],
                                               retry_after=self.api.clock()+15)
                                self.api._save(self._path(path.stem),current)
                        return
                if prior["state"] in ("cancelled", "cycle-started", "cycle-settled"):
                    continue
                if self.api.clock() < prior.get("retry_after", 0):
                    continue
                if prior["state"] in ("admitting", "dispatch-uncertain"):
                    prior = self._reconcile_dispatch(path.stem, prior)
                    if prior["state"] in ("cycle-started", "cycle-settled", "admitting", "dispatch-uncertain"):
                        continue
                view = self.observe(path.stem)
                if not view["ready"]:
                    with self.api._locked():
                        current = self._stored(path.stem)
                        if current["state"] not in ("cancelled", "cycle-started", "admitting", "dispatch-uncertain"):
                            pending_quality = view.get("data_review", {}).get("state") in ("queued", "running", "awaiting-repair")
                            current.update(state="waiting-for-preparation" if pending_quality else "blocked", blockers=view["blockers"],
                                           retry_after=self.api.clock()+15, updated_epoch=self.api.clock())
                            self.api._save(self._path(path.stem), current)
                    return
                ticket = view["ticket"]
                code, response = self.api.handle("POST", ["training", "objectives", path.stem, "admit"],
                    {"ticket_id": ticket["id"], "ticket_sha256": ticket["sha256"]},
                    idempotency_key="train-auto:" + path.stem + ":" + ticket["sha256"] +
                    ":" + str(prior.get("recovery_generation", 0)))
                if code >= 400:
                    with self.api._locked():
                        current = self._stored(path.stem)
                        if current["state"] != "cancelled":
                            current.update(state="dispatch-uncertain" if response["request"].get("outcome_unknown") else "blocked",
                                blockers=[response["request"].get("error", "Admission failed")],
                                retry_after=self.api.clock()+30, updated_epoch=self.api.clock())
                            self.api._save(self._path(path.stem), current)
                return
            except (Fault, OSError, ValueError, KeyError, TypeError, RuntimeError) as exc:
                import logging
                logging.getLogger("dulche").warning("Train admission observation failed: %s", type(exc).__name__)
