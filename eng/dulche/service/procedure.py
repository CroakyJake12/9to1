"""Durable executable Implementation Procedure (Spec s4.C.a.ii.6.d-f).

The Plan's ordinary work plan stays an acyclic dependency DAG. This module is
the Dulche-side execution supervisor for the authored Implementation
Procedure graph that sits beside it: typed nodes for model/profile execution,
parallel swarm assignment, joins, review checkpoints and explicit
repeat/exit loops. It deliberately does NOT schedule inference itself --
every unit of model or recipe work is admitted as an ordinary
``jobs.Scheduler`` run (``kind="procedure"``) through the canonical
Scheduler/Swarm infrastructure, with the same admission, cancellation,
storage-floor and recovery contracts. This supervisor only owns graph
state: node/iteration/attempt records, evidence, revisions and the
task-scoped fallback bindings of s13.C.19-20. The graph grants no authority:
recipes must be registered operator recipes (pinned by
``Scheduler.prepare`` at dispatch), models must pass the same eligibility
checks the controller applies, and a model's free-form text can never mark a
node complete -- completion comes only from a settled Scheduler run owned
by that exact unit, plus, for review nodes, a parsed verdict.

Durability: the authored graph (per revision), the effective graph, every
node iteration, attempt intent (saved before Scheduler admission and
reconciled by idempotency key) and every evidence receipt live in the
``procedures`` SQLite table beside ``swarms``. Restarting the supervisor
resumes from that state: completed nodes are never replayed, interrupted
runs are resumed through the Scheduler (which continues at its saved step),
and uncertain recipe dispatches become ``blocked_review`` instead of being
retried.
"""

import hashlib
import json
import logging
import re
import threading
import time
from pathlib import Path

from state import Fault, identity
from swarm_contract import identifier, integer, response_json, text, unique_strings

LOG = logging.getLogger("dulche.procedure")

NODE_KINDS = ("execute", "swarm", "review", "checkpoint", "join", "repeat")
TERMINAL_NODE = ("completed", "blocked", "failed", "blocked_review", "review_failed")
RUN_ACTIVE = ("queued", "running")
MAX_NODES = 128
MAX_OUTPUT_CHARS = 262144


def _digest(value):
    return hashlib.sha256(
        json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()
    ).hexdigest()


def _node_hash(node):
    return _digest(node)


# --------------------------------------------------------------------------
# Authored graph validation (s4.C.a.ii.6.f: validate before admission)
# --------------------------------------------------------------------------


def _strings(value, name, maximum=128):
    if value is None:
        return []
    return unique_strings(value, name, maximum)


def _binding_fields(raw, where):
    """Normalise one unit's authored model/profile/fallback binding."""
    if not isinstance(raw, dict):
        raise Fault(400, f"{where} must be an object")
    allowed = {
        "profile_key", "model", "profile", "role", "fallback_group", "failover",
        "required_role", "when_to_load", "expected_context",
    }
    # The unit row also carries node-level fields (id, kind, instruction...);
    # only the binding namespace is interpreted here.
    raw = {k: v for k, v in raw.items() if k in allowed}
    profile_key = raw.get("profile_key")
    model = raw.get("model")
    if profile_key is not None:
        profile_key = text(profile_key, "profile_key", 256)
    if model is not None:
        model = text(model, "model", 256)
        profile = raw.get("profile", "current")
        if not isinstance(profile, str) or not profile:
            raise Fault(400, "profile must be nonempty text")
        derived = f"{model}:{profile}"
        if profile_key is not None and profile_key != derived:
            raise Fault(400, "profile_key conflicts with model/profile")
        profile_key = derived
    role = raw.get("role")
    if role is not None:
        role = identifier(role, "role")
    group = raw.get("fallback_group")
    if group is not None:
        group = text(group, "fallback_group", 128)
    failover = raw.get("failover", True)
    if not isinstance(failover, bool):
        raise Fault(400, "failover must be a boolean")
    required_role = raw.get("required_role")
    if required_role is not None:
        required_role = identifier(required_role, "required_role")
    when_to_load = raw.get("when_to_load", "automatically")
    if when_to_load not in (
        "automatically", "plan_requirement", "manual", "on_demand",
        "on_startup", "when_idle", "on_failover", "custom",
    ):
        raise Fault(400, "Unsupported when_to_load value")
    expected_context = raw.get("expected_context")
    if expected_context is not None:
        expected_context = integer(expected_context, "expected_context", 1, 10_000_000)
    return {
        "profile_key": profile_key,
        "role": role,
        "fallback_group": group,
        "failover": failover,
        "required_role": required_role,
        "when_to_load": when_to_load,
        "expected_context": expected_context,
    }


def _unit(raw, where):
    """One executable unit: an execute/review node or a swarm worker."""
    if not isinstance(raw, dict):
        raise Fault(400, f"{where} must be an object")
    binding = _binding_fields(raw, where)
    if binding["profile_key"] is None and binding["role"] is None and binding["fallback_group"] is None:
        raise Fault(
            400,
            f"{where} needs a required model/profile binding: profile_key, model+profile, role, or fallback_group",
        )
    recipes = _strings(raw.get("recipes", []), "recipe", 16)
    refills = raw.get("refill_profiles", [])
    if not isinstance(refills, list) or len(refills) > 8:
        raise Fault(400, f"{where} refill_profiles must list at most eight profiles")
    refills = [text(r, "refill profile", 256) for r in refills]
    if len(set(refills)) != len(refills):
        raise Fault(400, f"{where} refill_profiles contains duplicates")
    max_attempts = raw.get("max_attempts", 2 if refills else 1)
    max_attempts = integer(max_attempts, "max_attempts", 1, 8)
    return {
        **binding,
        "instruction": text(raw.get("instruction"), "instruction", 8192),
        "acceptance": text(raw.get("acceptance"), "acceptance", 4096),
        "recipes": recipes,
        "refill_profiles": refills,
        "max_attempts": max_attempts,
        "inputs_from": _strings(raw.get("inputs_from", []), "inputs_from"),
    }


def normalize_profiles(raw):
    if raw is None:
        return {}
    if not isinstance(raw, dict):
        raise Fault(400, "profiles must be an object keyed by profile key")
    result = {}
    for key, entry in raw.items():
        key = text(key, "profile key", 256)
        if not isinstance(entry, dict):
            raise Fault(400, f"Profile '{key}' must be an object")
        model = text(entry.get("model"), "profile model", 256)
        profile = entry.get("profile", "current")
        if not isinstance(profile, str) or not profile:
            raise Fault(400, "profile must be nonempty text")
        derived = entry.get("profile_key", f"{model}:{profile}")
        if derived != key:
            # A registry key is the binding identity; model/profile are its facts.
            raise Fault(400, f"Profile key '{key}' does not name its model/profile '{derived}'")
        role = entry.get("role")
        if role is not None:
            role = identifier(role, "profile role")
        group = entry.get("fallback_group")
        if group is not None:
            group = text(group, "profile fallback_group", 128)
        when_to_load = entry.get("when_to_load", "automatically")
        if when_to_load not in (
            "automatically", "plan_requirement", "manual", "on_demand",
            "on_startup", "when_idle", "on_failover", "custom",
        ):
            raise Fault(400, "Unsupported profile when_to_load value")
        take_over = entry.get("take_over", True)
        if not isinstance(take_over, bool):
            raise Fault(400, "Profile take_over must be a boolean")
        result[key] = {
            "model": model,
            "profile": profile,
            "role": role,
            "fallback_group": group,
            "when_to_load": when_to_load,
            "take_over": take_over,
        }
    return result


def normalize_groups(raw, profiles):
    """Fallback groups (s13.C.20); the permanent Default group always exists."""
    if raw is None:
        raw = {}
    if not isinstance(raw, dict):
        raise Fault(400, "fallback_groups must be an object keyed by group id")
    result = {}
    for gid, entry in raw.items():
        gid = text(gid, "fallback group id", 128)
        if not isinstance(entry, dict):
            raise Fault(400, f"Fallback group '{gid}' must be an object")
        primary = entry.get("primary")
        if primary is not None:
            primary = text(primary, "primary", 256)
        fallbacks = entry.get("fallbacks", [])
        if not isinstance(fallbacks, list) or len(fallbacks) > 64:
            raise Fault(400, f"Fallback group '{gid}' fallbacks must list at most 64 profiles")
        fallbacks = [text(f, "fallback profile", 256) for f in fallbacks]
        if len(set(fallbacks)) != len(fallbacks):
            raise Fault(400, f"Fallback group '{gid}' lists a profile more than once")
        if primary is not None and primary in fallbacks:
            raise Fault(400, f"Fallback group '{gid}' duplicates its primary in the fallback list")
        for key in ([primary] if primary else []) + fallbacks:
            if key not in profiles:
                raise Fault(
                    400,
                    f"Fallback group '{gid}' references unregistered profile '{key}'; "
                    "register it in profiles first",
                )
        take_over = entry.get("take_over", {})
        if not isinstance(take_over, dict) or set(take_over) - set(fallbacks):
            raise Fault(400, f"Fallback group '{gid}' take_over may only name its fallback profiles")
        for key, flag in take_over.items():
            if not isinstance(flag, bool):
                raise Fault(400, "Fallback take_over flags must be booleans")
        name = entry.get("name", gid)
        if not isinstance(name, str) or not name.strip():
            raise Fault(400, "Fallback group name must be nonempty text")
        result[gid] = {
            "name": name.strip(),
            "primary": primary,
            "fallbacks": fallbacks,
            "take_over": take_over,
        }
    result.setdefault(
        "default", {"name": "Default", "primary": None, "fallbacks": [], "take_over": {}}
    )
    return result


def normalize_configuration(ctx, raw):
    if not isinstance(raw, dict):
        raise Fault(400, "Procedure configuration must be an object")
    wd = Path(text(raw.get("working_directory"), "working_directory", 2048)).expanduser()
    if not wd.is_absolute() or not wd.is_dir():
        raise Fault(400, "An existing absolute working directory is required")
    wd = wd.resolve()
    profiles = normalize_profiles(raw.get("profiles", {}))
    # model+profile bindings used by nodes may register their profile implicitly;
    # the registry entry is still validated against the controller below.
    groups = normalize_groups(raw.get("fallback_groups", {}), profiles)
    role_bindings = raw.get("role_bindings", {})
    if not isinstance(role_bindings, dict):
        raise Fault(400, "role_bindings must be an object")
    roles = {}
    for role, key in role_bindings.items():
        role = identifier(role, "role binding")
        key = text(key, "role binding profile", 256)
        if key not in profiles:
            raise Fault(400, f"Role '{role}' binds unregistered profile '{key}'")
        roles[role] = key
    limits_raw = raw.get("limits", {})
    if not isinstance(limits_raw, dict) or set(limits_raw) - {"max_parallel", "max_running"}:
        raise Fault(400, "Unsupported procedure limits")
    limits = {
        "max_parallel": integer(
            limits_raw.get("max_parallel", limits_raw.get("max_running", 4)),
            "max_parallel", 1, 32,
        )
    }
    return {
        "objective": text(raw.get("objective"), "objective", 8192),
        "completion_criteria": text(
            raw.get("completion_criteria", raw.get("objective")), "completion criteria", 4096
        ),
        "working_directory": str(wd),
        "profiles": profiles,
        "fallback_groups": groups,
        "role_bindings": roles,
        "limits": limits,
    }, (raw.get("graph"),)


def _register_implicit_profiles(ctx, config, graph_nodes):
    """model+profile node bindings register a profile fact when absent.

    Only the model/profile identity is synthesised; role/group/when_to_load
    facts must come from the explicit registry to take effect.
    """
    for node in graph_nodes:
        units = [node["unit"]] if "unit" in node else node.get("workers", [])
        for unit in units:
            key = unit.get("profile_key")
            if key and key not in config["profiles"]:
                if ":" not in key:
                    raise Fault(400, f"Profile '{key}' is not registered and cannot be derived from a model")
                model, profile = key.split(":", 1)
                config["profiles"][key] = {
                    "model": model, "profile": profile, "role": None,
                    "fallback_group": None, "when_to_load": "automatically", "take_over": True,
                }
    # Re-validate group membership now that implicit profiles exist.
    for gid, group in config["fallback_groups"].items():
        for key in ([group["primary"]] if group["primary"] else []) + group["fallbacks"]:
            if key not in config["profiles"]:
                raise Fault(400, f"Fallback group '{gid}' references unregistered profile '{key}'")


def _validate_profiles_with_controller(ctx, config):
    model_of = getattr(ctx, "model", None)
    profiles_of = getattr(ctx, "profiles", None)
    for key, entry in config["profiles"].items():
        if callable(model_of):
            try:
                model_of(entry["model"])
            except Fault as exc:
                raise Fault(422, f"Profile '{key}' model is unavailable: {exc}") from exc
        if callable(profiles_of):
            try:
                known = {p["id"] for p in profiles_of(entry["model"])}
            except Fault as exc:
                raise Fault(422, f"Profile '{key}' cannot be resolved: {exc}") from exc
            if entry["profile"] not in known:
                raise Fault(422, f"Profile '{key}' is not a known profile of {entry['model']}")


def _validate_recipes(ctx, config, nodes):
    jobs = getattr(ctx, "jobs", None)
    if jobs is None:
        return
    for node in nodes:
        units = [node["unit"]] if "unit" in node else node.get("workers", [])
        for unit in units:
            for name in unit["recipes"]:
                recipe = jobs._recipe(name)
                cwd = Path(recipe.get("cwd", "")).resolve()
                if not cwd.is_relative_to(config["working_directory"]):
                    raise Fault(403, f"Recipe '{name}' working directory is outside the authorized workspace")


def normalize_graph(raw):
    if not isinstance(raw, dict):
        raise Fault(400, "graph must be an object with a nodes list")
    if set(raw) - {"nodes", "completion_condition"}:
        raise Fault(400, "Unsupported graph fields")
    rows = raw.get("nodes")
    if not isinstance(rows, list) or not 1 <= len(rows) <= MAX_NODES:
        raise Fault(400, f"A procedure graph needs 1 to {MAX_NODES} nodes")
    nodes = []
    seen = set()
    for row in rows:
        if not isinstance(row, dict):
            raise Fault(400, "Each procedure node must be an object")
        nid = identifier(row.get("id"), "node id")
        if nid in seen:
            raise Fault(400, f"Duplicate procedure node id '{nid}'")
        seen.add(nid)
        kind = row.get("kind")
        if kind not in NODE_KINDS:
            raise Fault(400, f"Node '{nid}' has unsupported kind '{kind}'")
        deps = _strings(row.get("depends_on", []), "depends_on")
        if nid in deps:
            raise Fault(400, f"Node '{nid}' cannot depend on itself")
        node = {"id": nid, "kind": kind, "depends_on": deps}
        if kind in ("execute", "review"):
            node["unit"] = _unit(row, f"Node '{nid}'")
            if kind == "review":
                require = row.get("require_verdict", True)
                if not isinstance(require, bool):
                    raise Fault(400, "require_verdict must be a boolean")
                node["require_verdict"] = require
                node["pass_verdict"] = text(row.get("pass_verdict", "pass"), "pass_verdict", 64)
        elif kind == "swarm":
            workers = row.get("workers")
            if not isinstance(workers, list) or not 1 <= len(workers) <= 12:
                raise Fault(400, f"Swarm node '{nid}' needs one to twelve workers")
            subs = []
            sub_seen = set()
            for w in workers:
                sub = identifier(w.get("sub_id") if isinstance(w, dict) else None, "worker sub_id")
                if sub in sub_seen:
                    raise Fault(400, f"Swarm node '{nid}' duplicates worker '{sub}'")
                sub_seen.add(sub)
                subs.append({"sub_id": sub, **_unit(w, f"Swarm worker '{nid}:{sub}'")})
            node["workers"] = subs
            policy = row.get("join_policy", "all")
            if policy not in ("all", "any", "quorum"):
                raise Fault(400, "join_policy must be all, any or quorum")
            node["join_policy"] = policy
            if policy == "quorum":
                node["quorum"] = integer(row.get("quorum"), "quorum", 1, len(subs))
        elif kind == "checkpoint":
            condition = row.get("completion_condition")
            if condition is None:
                all_of = deps
            else:
                if not isinstance(condition, dict) or set(condition) - {"all_of"}:
                    raise Fault(400, "Checkpoint completion_condition must name all_of node ids")
                all_of = _strings(condition.get("all_of"), "completion_condition all_of")
            if not all_of:
                raise Fault(400, f"Checkpoint '{nid}' needs a completion condition over evidence nodes")
            node["completion_condition"] = {"all_of": all_of}
            node["instruction"] = text(row.get("instruction", "Confirm checkpoint evidence"), "instruction", 8192)
        elif kind == "join":
            if not deps:
                raise Fault(400, f"Join node '{nid}' needs depends_on inputs")
            policy = row.get("join_policy", "all")
            if policy not in ("all", "any", "quorum"):
                raise Fault(400, "join_policy must be all, any or quorum")
            node["join_policy"] = policy
            if policy == "quorum":
                node["quorum"] = integer(row.get("quorum"), "quorum", 1, len(deps))
        elif kind == "repeat":
            body = _strings(row.get("body"), "repeat body")
            if not body:
                raise Fault(400, f"Repeat node '{nid}' needs a nonempty body")
            exit_condition = row.get("exit_condition")
            if not isinstance(exit_condition, dict):
                raise Fault(400, f"Repeat node '{nid}' needs an inspectable exit_condition")
            if "all_completed" in exit_condition and set(exit_condition) == {"all_completed"}:
                node["exit_condition"] = {
                    "all_completed": _strings(exit_condition["all_completed"], "exit all_completed")
                }
            elif "source_node" in exit_condition and set(exit_condition) <= {"source_node", "field", "equals", "completed"}:
                source = identifier(exit_condition.get("source_node"), "exit source_node")
                if exit_condition.get("completed") is True and set(exit_condition) == {"source_node", "completed"}:
                    node["exit_condition"] = {"source_node": source, "completed": True}
                else:
                    field = exit_condition.get("field", "verdict")
                    if not isinstance(field, str) or not field:
                        raise Fault(400, "Exit condition field must be nonempty text")
                    if "equals" not in exit_condition or not isinstance(exit_condition["equals"], str):
                        raise Fault(400, "Exit condition needs an equals value")
                    node["exit_condition"] = {"source_node": source, "field": field, "equals": exit_condition["equals"]}
            else:
                raise Fault(400, f"Repeat node '{nid}' exit_condition must name all_completed or a source_node outcome")
            node["body"] = body
            node["max_iterations"] = integer(row.get("max_iterations"), "max_iterations", 1, 1000)
            node["max_no_progress_iterations"] = integer(
                row.get("max_no_progress_iterations", 3), "max_no_progress_iterations", 1, 100
            )
        nodes.append(node)

    by_id = {n["id"]: n for n in nodes}
    # Typed connections: every referenced node must exist.
    for node in nodes:
        refs = list(node["depends_on"])
        units = [node["unit"]] if "unit" in node else node.get("workers", [])
        for unit in units:
            refs += unit["inputs_from"]
        if node["kind"] == "checkpoint":
            refs += node["completion_condition"]["all_of"]
        if node["kind"] == "repeat":
            refs += node["body"]
            cond = node["exit_condition"]
            refs += cond.get("all_completed", [])
            if "source_node" in cond:
                refs.append(cond["source_node"])
        for ref in refs:
            if ref not in by_id:
                raise Fault(400, f"Node '{node['id']}' references unknown node '{ref}'")
        if node["id"] in refs and node["kind"] != "repeat":
            raise Fault(400, f"Node '{node['id']}' references itself")

    # Repeat bodies: each node has at most one DIRECT parent repeat; nesting is
    # expressed by a repeat node appearing in another repeat's body. Depth is
    # bounded so admission stays inspectable. No explicit edge back to the
    # owning repeat: entry is implicit.
    body_of = {}
    for node in nodes:
        if node["kind"] != "repeat":
            continue
        for member in node["body"]:
            if member == node["id"]:
                raise Fault(400, f"Repeat node '{node['id']}' cannot contain itself")
            if member in body_of:
                raise Fault(400, f"Node '{member}' belongs to more than one repeat body")
            body_of[member] = node["id"]
            if node["id"] in by_id[member]["depends_on"]:
                raise Fault(400, f"Body node '{member}' must not depend explicitly on its repeat node; entry is implicit")
        cond = node["exit_condition"]
        sourced = cond.get("all_completed", [])
        if "source_node" in cond:
            sourced = [cond["source_node"]]
        for ref in sourced:
            if ref not in node["body"]:
                raise Fault(400, f"Repeat '{node['id']}' exit condition must inspect its own body")

    def _depth(nid, trail):
        if nid not in body_of:
            return 0
        if nid in trail:
            raise Fault(400, f"Repeat containment contains a cycle at '{nid}'")
        return 1 + _depth(body_of[nid], trail | {nid})

    for node in nodes:
        if _depth(node["id"], frozenset()) > 8:
            raise Fault(400, f"Repeat nesting at node '{node['id']}' exceeds the supported depth of 8")

    # Acyclicity of control+data edges once repeat-mediated edges are removed.
    def edges():
        result = {n["id"]: set() for n in nodes}
        for node in nodes:
            refs = list(node["depends_on"])
            units = [node["unit"]] if "unit" in node else node.get("workers", [])
            for unit in units:
                refs += unit["inputs_from"]
            if node["kind"] == "checkpoint":
                refs += node["completion_condition"]["all_of"]
            for ref in refs:
                result[node["id"]].add(ref)
        return result

    graph_edges = edges()
    state_mark = {}

    def visit(nid, trail):
        mark = state_mark.get(nid, 0)
        if mark == 2:
            return
        if mark == 1:
            raise Fault(400, f"Procedure dependencies contain a cycle at '{nid}' (arbitrary cycles are not controlled repeats)")
        state_mark[nid] = 1
        for dep in graph_edges[nid]:
            visit(dep, trail + [nid])
        state_mark[nid] = 2

    for node in nodes:
        visit(node["id"], [])

    # Reachability from starts and to exits, counting repeat->body and body->repeat.
    dependents = {n["id"]: set() for n in nodes}
    for nid, deps in graph_edges.items():
        for dep in deps:
            dependents[dep].add(nid)
    for node in nodes:
        if node["kind"] == "repeat":
            for member in node["body"]:
                dependents[node["id"]].add(member)
                dependents[member].add(node["id"])
    starts = [
        n["id"] for n in nodes
        if not graph_edges[n["id"]] and n["id"] not in body_of
    ] + [n["id"] for n in nodes if n["kind"] == "repeat" and not graph_edges[n["id"]]]
    reachable = set()
    stack = list(dict.fromkeys(starts))
    while stack:
        cur = stack.pop()
        if cur in reachable:
            continue
        reachable.add(cur)
        stack += dependents[cur]
    missing = [n["id"] for n in nodes if n["id"] not in reachable]
    if missing:
        raise Fault(400, f"Procedure nodes are unreachable from any start: {', '.join(missing)}")
    sinks = [n["id"] for n in nodes if not dependents[n["id"]]]
    if not sinks:
        raise Fault(400, "Procedure graph has no exit node")
    can_exit = set(sinks)
    stack = list(sinks)
    while stack:
        cur = stack.pop()
        predecessors = set(graph_edges[cur])
        if by_id[cur]["kind"] == "repeat":
            predecessors.update(by_id[cur]["body"])
        if cur in body_of:
            predecessors.add(body_of[cur])
        for dep in predecessors:
            if dep not in can_exit:
                can_exit.add(dep)
                stack.append(dep)
    missing = [n["id"] for n in nodes if n["id"] not in can_exit]
    if missing:
        raise Fault(400, f"Procedure nodes cannot reach an exit: {', '.join(missing)}")

    completion = raw.get("completion_condition")
    if completion is not None:
        if not isinstance(completion, dict) or set(completion) - {"all_of"}:
            raise Fault(400, "Graph completion_condition must name all_of node ids")
        for ref in _strings(completion.get("all_of"), "completion all_of"):
            if ref not in by_id:
                raise Fault(400, f"Graph completion_condition references unknown node '{ref}'")
        completion = {"all_of": _strings(completion.get("all_of"), "completion all_of")}
    return {"nodes": nodes, "completion_condition": completion, "_body_of": body_of}


def _public_graph(graph):
    return {"nodes": graph["nodes"], "completion_condition": graph.get("completion_condition")}


def validate_binding_references(config, graph):
    profiles = config["profiles"]
    roles = config["role_bindings"]
    groups = config["fallback_groups"]

    def check(unit, where):
        key = unit["profile_key"]
        role = unit["role"]
        if key and key not in profiles and ":" not in key:
            raise Fault(400, f"{where} references unregistered profile '{key}'")
        if role and key is None and role not in roles:
            raise Fault(400, f"{where} role '{role}' has no role binding")
        group = unit["fallback_group"]
        if group is not None and group not in groups:
            raise Fault(
                400,
                f"{where} references unknown fallback group '{group}'; unresolved groups are never silently replaced",
            )

    for node in graph["nodes"]:
        if "unit" in node:
            check(node["unit"], f"Node '{node['id']}'")
        for worker in node.get("workers", []):
            check(worker, f"Swarm worker '{node['id']}:{worker['sub_id']}'")
        for unit in ([node["unit"]] if "unit" in node else node.get("workers", [])):
            for refill in unit["refill_profiles"]:
                if refill not in profiles:
                    raise Fault(400, f"Node '{node['id']}' refill profile '{refill}' is not registered")


def admit_graph(ctx, config, raw_graph):
    """Full admission: shape, bindings, controller profiles and recipes."""
    graph = normalize_graph(raw_graph)
    _register_implicit_profiles(ctx, config, graph["nodes"])
    validate_binding_references(config, graph)
    _validate_profiles_with_controller(ctx, config)
    _validate_recipes(ctx, config, graph["nodes"])
    return graph


# --------------------------------------------------------------------------
# Execution supervisor
# --------------------------------------------------------------------------


class Procedure:
    """Graph supervision over canonical Scheduler runs (see module docstring)."""

    def __init__(self, ctx, *, interval=0.35, background=True):
        self.ctx = ctx
        self.lock = ctx.lock
        self.interval = interval
        self.closing = threading.Event()
        self.wake = threading.Event()
        with self.lock:
            ctx.state.db.execute(
                "CREATE TABLE IF NOT EXISTS procedures("
                "id TEXT PRIMARY KEY, request_key TEXT UNIQUE, request_hash TEXT NOT NULL, doc TEXT NOT NULL)"
            )
            ctx.state.db.commit()
        self.thread = threading.Thread(target=self._loop, name="dulche-procedure", daemon=True)
        if background:
            self.thread.start()

    # -- durable document helpers -------------------------------------------

    def _all(self):
        return [
            json.loads(r[0])
            for r in self.ctx.state.db.execute("SELECT doc FROM procedures ORDER BY rowid DESC")
        ]

    def _get(self, pid):
        row = self.ctx.state.db.execute("SELECT doc FROM procedures WHERE id=?", (pid,)).fetchone()
        if not row:
            raise Fault(404, "Unknown procedure")
        return json.loads(row[0])

    def _save(self, doc):
        doc["updated"] = time.time()
        self.ctx.state.db.execute(
            "UPDATE procedures SET doc=? WHERE id=?",
            (json.dumps(doc, allow_nan=False), doc["id"]),
        )

    def _error(self, doc, message, run=None):
        doc.setdefault("errors", []).append(
            {"at": time.time(), "message": str(message)[:1500], "run": run}
        )
        del doc["errors"][:-64]

    def _loop(self):
        while not self.closing.is_set():
            try:
                self.tick()
            except Exception:
                LOG.exception("Procedure supervisor polling error")
            self.wake.wait(self.interval)
            self.wake.clear()

    def close(self):
        self.closing.set()
        self.wake.set()
        if self.thread.is_alive() and threading.current_thread() != self.thread:
            self.thread.join(5)

    # -- admission -----------------------------------------------------------

    def create(self, body, key):
        if not isinstance(key, str) or not 1 <= len(key) <= 256:
            raise Fault(400, "Procedure creation requires an Idempotency-Key")
        config, (raw_graph,) = normalize_configuration(self.ctx, body)
        digest = _digest({"config": config, "graph": raw_graph})
        with self.lock:
            old = self.ctx.state.db.execute(
                "SELECT id,request_hash FROM procedures WHERE request_key=?", (key,)
            ).fetchone()
            if old:
                if old[1] != digest:
                    raise Fault(409, "Idempotency key belongs to a different procedure")
                return self._public(self._get(old[0]), True)
            if getattr(self.ctx, "phase", "ready") != "ready" or self.ctx.state.get("stop_all", False):
                raise Fault(409, "Agent admission is stopped")
            graph = admit_graph(self.ctx, config, raw_graph)
            pid = identity()
            doc = {
                "id": pid,
                "objective": config["objective"],
                "state": "running",
                "reason": None,
                "created": time.time(),
                "updated": time.time(),
                "config": config,
                "revisions": [
                    {"revision": 1, "graph": _public_graph(graph), "note": "Initial admission", "at": time.time()}
                ],
                "graph": _public_graph(graph),
                "execution": {},
                "bindings": {},
                "evidence": [],
                "errors": [],
                "stop_latched": False,
            }
            for node in graph["nodes"]:
                doc["execution"][node["id"]] = self._fresh_node_state(node)
            self.ctx.state.db.execute(
                "INSERT INTO procedures VALUES(?,?,?,?)",
                (pid, key, digest, json.dumps(doc, allow_nan=False)),
            )
            self.ctx.state.db.commit()
            self.wake.set()
            return self._public(doc, True)

    def _fresh_node_state(self, node):
        return {
            "state": "pending",
            "iteration": 1,
            "iterations": {"1": self._fresh_iteration(node)},
            "definition_sha256": _node_hash(node),
            "pending_definition": None,
        }

    def _fresh_iteration(self, node):
        workers = {}
        if node["kind"] == "swarm":
            workers = {
                w["sub_id"]: {"state": "pending", "attempts": [], "evidence": None}
                for w in node["workers"]
            }
        return {"state": "pending", "attempts": [], "evidence": None, "workers": workers, "loop": None}

    def revise(self, pid, body):
        if not isinstance(body, dict):
            raise Fault(400, "Revision must be an object")
        note = body.get("note", "Authored revision")
        if not isinstance(note, str) or not note.strip():
            raise Fault(400, "Revision note must be nonempty text")
        with self.lock:
            doc = self._get(pid)
            if doc["state"] == "completed":
                raise Fault(409, "A completed procedure cannot be revised; admit a new procedure")
            config = json.loads(json.dumps(doc["config"]))
            for field in ("profiles", "fallback_groups", "role_bindings", "limits"):
                if field in body:
                    merged = normalize_configuration(
                        self.ctx,
                        {
                            "objective": doc["objective"],
                            "working_directory": config["working_directory"],
                            "profiles": body.get("profiles", config["profiles"]),
                            "fallback_groups": body.get("fallback_groups", config["fallback_groups"]),
                            "role_bindings": body.get("role_bindings", config["role_bindings"]),
                            "limits": body.get("limits", config["limits"]),
                            "graph": [],
                        },
                    )[0]
                    config = merged
                    break
            graph = admit_graph(self.ctx, config, body.get("graph"))
            revision = doc["revisions"][-1]["revision"] + 1
            doc["config"] = config
            doc["revisions"].append(
                {"revision": revision, "graph": _public_graph(graph), "note": note.strip(), "at": time.time()}
            )
            old_nodes = {n["id"]: n for n in doc["graph"]["nodes"]}
            new_nodes = {n["id"]: n for n in graph["nodes"]}
            effective = {n["id"]: n for n in doc["graph"]["nodes"]}
            notes = []
            for nid, new_node in new_nodes.items():
                state = doc["execution"].get(nid)
                if state is None:
                    doc["execution"][nid] = self._fresh_node_state(new_node)
                    effective[nid] = new_node
                    continue
                if state["state"] == "completed":
                    # Completed evidence is retained and never replayed, even
                    # if the authored definition changed underneath it.
                    if state["definition_sha256"] != _node_hash(new_node):
                        notes.append(f"Node '{nid}' definition changed after completion; evidence retained, not replayed")
                    effective[nid] = old_nodes.get(nid, new_node)
                    continue
                if self._node_has_active_attempt(state):
                    state["pending_definition"] = new_node
                    notes.append(f"Node '{nid}' revision applies at the next safe boundary")
                    continue
                effective[nid] = new_node
                state["pending_definition"] = None
                state["definition_sha256"] = _node_hash(new_node)
                if state["state"] in ("blocked", "failed", "review_failed", "interrupted"):
                    state["state"] = "pending"
                    self._iteration(doc, nid)["state"] = "pending"
            for nid in list(effective):
                if nid not in new_nodes:
                    state = doc["execution"].get(nid)
                    if state is not None and state["state"] == "completed":
                        doc.setdefault("retired", {})[nid] = {
                            "node": effective[nid],
                            "evidence": self._latest_evidence(doc, nid),
                        }
                        notes.append(f"Completed node '{nid}' retired by revision; evidence retained")
                    elif state is not None and self._node_has_active_attempt(state):
                        state["pending_definition"] = None
                        notes.append(f"Node '{nid}' removal applies after its active attempt settles")
                        continue
                    doc["execution"].pop(nid, None)
                    del effective[nid]
            doc["graph"] = {
                "nodes": [effective[n["id"]] for n in graph["nodes"] if n["id"] in effective]
                + [effective[k] for k in effective if k not in new_nodes],
                "completion_condition": graph.get("completion_condition"),
            }
            if doc["state"] in ("blocked", "stopped"):
                doc["state"] = "running"
                doc["reason"] = None
                doc["stop_latched"] = False
                for state in doc["execution"].values():
                    if state["state"] in ("blocked", "failed"):
                        state["state"] = "pending"
            doc["revision_notes"] = notes
            self._save(doc)
            self.wake.set()
            return self._public(doc, True)

    def _node_has_active_attempt(self, state):
        for iteration in state["iterations"].values():
            units = [iteration] + list(iteration.get("workers", {}).values())
            for unit in units:
                for attempt in unit.get("attempts", []):
                    if attempt.get("run") and attempt.get("outcome") is None:
                        return True
                    if attempt.get("outcome") == "interrupted":
                        return True
        return False

    # -- binding resolution with substitution/failback (s13.C.19-20) --------


    def _profile_facts(self, doc, key):
        return doc["config"]["profiles"].get(key)

    def _eligibility(self, doc, unit, key, *, group_id, is_fallback):
        facts = self._profile_facts(doc, key)
        if facts is None:
            return False, "unregistered profile"
        if is_fallback:
            group = doc["config"]["fallback_groups"].get(group_id, {})
            if group.get("take_over", {}).get(key) is False or facts.get("take_over") is False:
                return False, "takeover not enabled for this fallback profile"
        required_role = unit.get("required_role")
        if required_role and facts.get("role") and facts["role"] != required_role:
            return False, f"profile role '{facts['role']}' is not '{required_role}'"
        when = unit.get("when_to_load") or facts.get("when_to_load", "automatically")
        model_of = getattr(self.ctx, "model", None)
        row = None
        if callable(model_of):
            try:
                row = model_of(facts["model"])
            except Fault as exc:
                return False, f"model unavailable ({exc})"
            if row.get("manual_suspended") or row.get("pressure_suspended"):
                return False, "model is suspended"
            if when in ("manual", "on_demand", "when_idle", "custom") and row.get("state") != "loaded":
                return False, f"when_to_load '{when}' requires the model to be loaded first"
            if when == "on_failover" and not is_fallback:
                return False, "when_to_load 'on_failover' admits this profile only as a fallback"
        profiles_of = getattr(self.ctx, "profiles", None)
        if callable(profiles_of):
            try:
                known = {p["id"] for p in profiles_of(facts["model"])}
            except Fault as exc:
                return False, f"profile resolution failed ({exc})"
            if facts["profile"] not in known:
                return False, "unknown profile for model"
        expected = unit.get("expected_context")
        if expected and row is not None:
            capacity = row.get("context") or row.get("context_length")
            if capacity and expected > capacity:
                return False, "expected context exceeds the model profile capacity"
        return True, "eligible"

    def _chain(self, doc, unit):
        """Ordered candidate chain for one binding, scoped to its group."""
        config = doc["config"]
        authored = unit.get("profile_key")
        if authored is None and unit.get("role"):
            authored = config["role_bindings"].get(unit["role"])
        group_id = unit.get("fallback_group")
        if group_id is None and authored:
            facts = self._profile_facts(doc, authored)
            group_id = (facts or {}).get("fallback_group")
        group_id = group_id or "default"
        group = config["fallback_groups"].get(group_id, {})
        chain = []
        primary = group.get("primary")
        if authored:
            chain.append(authored)
        elif primary:
            chain.append(primary)
        # Direct references (no authored model) start at the primary. An
        # authored reference keeps the authored model first even when it is
        # not the group's primary (s13.C.20); failover then walks the chain.
        for key in group.get("fallbacks", []):
            if key not in chain:
                chain.append(key)
        if not unit.get("failover", True):
            chain = chain[:1]
        return authored, group_id, chain

    def _resolve_binding(self, doc, binding_key, unit):
        """Resolve the effective profile, persisting substitution/failback.

        Returns (profile_key, reasons) -- profile_key is None when the scoped
        chain is exhausted; no other group is ever substituted.
        """
        authored, group_id, chain = self._chain(doc, unit)
        binding = doc["bindings"].get(binding_key)
        if binding is None:
            binding = {
                "authored": authored,
                "fallback_group": group_id,
                "chain": chain,
                "effective": None,
                "history": [],
            }
            doc["bindings"][binding_key] = binding
        else:
            binding["chain"] = chain
            binding["fallback_group"] = group_id

        def probe(key, is_fallback):
            return self._eligibility(doc, unit, key, group_id=group_id, is_fallback=is_fallback)

        effective = binding.get("effective")
        if effective and effective in chain:
            index = chain.index(effective)
            # Bounded readiness probe of higher-priority candidates before
            # this load/delegation (s13.C.19). The probe is a state/profile
            # check only; successful Scheduler admission confirms usability.
            for candidate in chain[:index]:
                is_fallback = candidate != authored and not (
                    authored is None and candidate == chain[0]
                )
                ok, _reason = probe(candidate, is_fallback)
                if ok:
                    binding["history"].append(
                        {"event": "failback", "from": effective, "to": candidate,
                         "reason": "higher-priority candidate recovered", "at": time.time()}
                    )
                    binding["effective"] = candidate
                    effective = candidate
                    break
            ok, _reason = probe(effective, effective != authored and effective != chain[0])
            if ok:
                return effective, []
            binding["history"].append(
                {"event": "effective_unavailable", "from": effective, "at": time.time()}
            )
            binding["effective"] = None
            effective = None
            start = chain.index(binding["history"][-1]["from"]) + 1 if binding["history"] else 0
        else:
            last_failed = next(
                (
                    h["from"]
                    for h in reversed(binding["history"])
                    if h.get("event") in ("effective_failed", "effective_unavailable")
                    and h.get("from") in chain
                ),
                None,
            )
            start = chain.index(last_failed) + 1 if last_failed else 0

        reasons = []
        for position in range(start, len(chain)):
            candidate = chain[position]
            is_fallback = candidate != authored and not (authored is None and candidate == chain[0])
            ok, reason = probe(candidate, is_fallback)
            if not ok:
                reasons.append(f"{candidate}: {reason}")
                continue
            if candidate != effective:
                binding["history"].append(
                    {
                        "event": "substitution" if position else "resolved",
                        "from": effective,
                        "to": candidate,
                        "authored": authored,
                        "reason": "; ".join(reasons) or "highest-priority eligible candidate",
                        "at": time.time(),
                    }
                )
                binding["effective"] = candidate
            return candidate, reasons
        binding["effective"] = None
        return None, reasons or ["no eligible candidate in scoped fallback chain"]

    def _advance_binding_after_failure(self, doc, binding_key, unit, failed_key):
        binding = doc["bindings"].get(binding_key)
        if binding and binding.get("effective") == failed_key:
            binding["history"].append(
                {"event": "effective_failed", "from": failed_key, "at": time.time()}
            )
            binding["effective"] = None

    # -- VRAM-aware failover fallback (s13.C.13, conservative deterministic) --
    # This supervisor never unloads models itself (residency is the controller/
    # Swarm owners' authority) and never discards work: on a VRAM-specific
    # admission/load failure it checkpoints (durable doc save), records the
    # resident/protected snapshot and a 60s notice intent, defers ONE retry of
    # the same candidate, then deterministically skips to the next fitting
    # candidate. Protected residents (residency-owned or suspended) are listed
    # as excluded from any eviction consideration. Bounded: one defer per
    # candidate per binding; an explicit stop wins over the defer.

    _VRAM_MARKERS = ("vram", "out of memory", "insufficient memory",
                     "not enough memory", "memory allocation failed")

    @classmethod
    def _is_vram_failure(cls, text):
        lowered = str(text).lower()
        return any(marker in lowered for marker in cls._VRAM_MARKERS)

    def _vram_residents(self, candidate_key):
        residents, protected = [], []
        models = getattr(self.ctx, "models", {}) or {}
        model_of = getattr(self.ctx, "model", None)
        for mid in list(models):
            try:
                row = model_of(mid) if callable(model_of) else dict(models[mid])
            except Fault:
                continue
            if not isinstance(row, dict) or row.get("state") != "loaded":
                continue
            residents.append(mid)
            if row.get("swarm_residency") or row.get("manual_suspended") or row.get("pressure_suspended"):
                protected.append(mid)
        return residents, protected

    def _vram_decision(self, doc, binding_key, candidate_key, reason):
        """Return "defer" (retry same candidate once) or "skip" (advance chain)."""
        binding = doc["bindings"].get(binding_key)
        if binding is None:
            return "skip"
        facts = doc["config"]["profiles"].get(candidate_key)
        candidate_model = facts["model"] if facts else None
        residents, protected = self._vram_residents(candidate_key)
        residents = [m for m in residents if m != candidate_model]
        protected = [m for m in protected if m != candidate_model]
        prior_defers = sum(
            1 for event in binding.get("history", [])
            if event.get("event") == "vram_defer" and event.get("to") == candidate_key
        )
        stopped = doc.get("state") == "stopped" or doc.get("stop_latched")
        if prior_defers == 0 and not stopped:
            binding["history"].append({
                "event": "vram_defer", "from": candidate_key, "to": candidate_key,
                "candidate": candidate_key, "reason": str(reason)[:500],
                "residents": residents, "protected_residents": protected,
                "notice_seconds": 60, "checkpointed": True,
                "decision": "defer_one_retry_same_candidate",
                "at": time.time(),
            })
            return "defer"
        binding["history"].append({
            "event": "vram_skip", "from": candidate_key, "to": None,
            "candidate": candidate_key, "reason": str(reason)[:500],
            "residents": residents, "protected_residents": protected,
            "notice_seconds": 60, "checkpointed": True,
            "decision": "skip_to_next_fitting_candidate",
            "at": time.time(),
        })
        return "skip"

    # -- runtime state helpers ----------------------------------------------

    def _nodes_by_id(self, doc):
        return {n["id"]: n for n in doc["graph"]["nodes"]}

    def _body_of(self, doc):
        """Map node -> tuple of owning repeat ids, outermost first."""
        direct = {}
        for node in doc["graph"]["nodes"]:
            if node["kind"] == "repeat":
                for member in node["body"]:
                    direct[member] = node["id"]
        result = {}

        def chain(nid, trail=frozenset()):
            if nid in result:
                return result[nid]
            parent = direct.get(nid)
            if parent is None or parent in trail:
                result[nid] = ()
                return ()
            owners = chain(parent, trail | {nid}) + (parent,)
            result[nid] = owners
            return owners

        for nid in direct:
            chain(nid)
        return result

    def _iter_key(self, doc, nid):
        """Dotted loop-iteration identity: owners' current counters joined.

        Non-loop nodes keep the legacy "1" key; single-loop members keep the
        plain counter ("2"); nested members use "outer.inner" ("1.2")."""
        owners = self._body_of(doc).get(nid, ())
        if not owners:
            return "1"
        return ".".join(str(doc["execution"][owner]["iteration"]) for owner in owners)

    def _iteration(self, doc, nid):
        state = doc["execution"][nid]
        key = self._iter_key(doc, nid)
        if key not in state["iterations"] and key != "1":
            # Drop the pristine seed record created at admission; dotted keys
            # are authoritative for loop members.
            seed = state["iterations"].get("1")
            if seed is not None and seed.get("state") == "pending" and not seed.get("attempts") \
                    and seed.get("evidence") is None \
                    and all(not w.get("attempts") for w in seed.get("workers", {}).values()):
                del state["iterations"]["1"]
        return state["iterations"].setdefault(key, self._fresh_iteration(self._nodes_by_id(doc)[nid]))

    def _run_state(self, run):
        if not run:
            return None
        if run in getattr(self.ctx.jobs, "active", {}):
            return "running"
        row = self.ctx.state.db.execute("SELECT state FROM runs WHERE id=?", (run,)).fetchone()
        return row[0] if row else None

    def _active_run_count(self, doc):
        count = 0
        for state in doc["execution"].values():
            for iteration in state["iterations"].values():
                for unit in [iteration] + list(iteration.get("workers", {}).values()):
                    for attempt in unit.get("attempts", []):
                        if attempt.get("run") and attempt.get("outcome") is None:
                            if self._run_state(attempt["run"]) in RUN_ACTIVE:
                                count += 1
        return count

    def _recipe_dispatched(self, run):
        return bool(
            self.ctx.state.db.execute(
                "SELECT 1 FROM events WHERE run=? AND kind='dispatch' LIMIT 1", (run,)
            ).fetchone()
        )

    def _latest_evidence(self, doc, nid):
        state = doc["execution"].get(nid)
        if not state:
            return None
        iteration = state["iterations"].get(self._iter_key(doc, nid))
        return iteration.get("evidence") if iteration else None

    def _node_iteration_state(self, doc, nid, iteration_number=None):
        # iteration_number is retained for call-site compatibility; the current
        # dotted loop-path key is authoritative (see _iter_key).
        state = doc["execution"].get(nid)
        if not state:
            return "pending"
        iteration = state["iterations"].get(self._iter_key(doc, nid))
        return iteration["state"] if iteration else "pending"

    def _is_completed(self, doc, nid, body_of, *, for_node=None):
        state = doc["execution"].get(nid)
        if not state:
            return False
        owners = body_of.get(nid, ())
        if owners:
            for_owners = body_of.get(for_node, ()) if for_node is not None else ()
            if for_owners and for_owners[-1] == owners[-1]:
                return self._node_iteration_state(doc, nid) == "completed"
            if any(self._node_iteration_state(doc, owner) != "completed" for owner in owners):
                return False
            return self._node_iteration_state(doc, nid) == "completed"
        return self._node_iteration_state(doc, nid) == "completed"

    def _is_terminal(self, doc, nid, body_of, *, for_node=None):
        return self._node_iteration_state(doc, nid) in TERMINAL_NODE

    def _blocked_reason(self, doc, nid, body_of, *, for_node=None):
        state = doc["execution"].get(nid)
        if not state:
            return "unknown node"
        iteration = state["iterations"].get(self._iter_key(doc, nid), {})
        return iteration.get("reason") or f"node is {state['state']}"

    # -- evidence capture -----------------------------------------------------

    def _capture_evidence(self, doc, nid, sub_id, run, full):
        completed = full.get("completed_steps") or []
        output = None
        parsed = None
        receipts = []
        for step in completed:
            if not isinstance(step, dict):
                continue
            if "recipe" in step:
                receipts.append({k: step.get(k) for k in ("recipe", "exit_code", "log")})
            choices = step.get("choices") or []
            if choices and isinstance(choices[0], dict):
                message = choices[0].get("message") or {}
                if isinstance(message.get("content"), str):
                    output = message["content"]
        if output is not None and len(output) > MAX_OUTPUT_CHARS:
            raise Fault(422, "Model output exceeds the evidence bound")
        if output is not None:
            try:
                # Reuse the canonical strict single-JSON parser when the
                # owning run finished normally.
                last_generate = next(
                    (s for s in reversed(completed) if isinstance(s, dict) and s.get("choices")),
                    None,
                )
                parsed = response_json(last_generate) if last_generate else None
            except Fault:
                parsed = None
        evidence = {
            "node": nid,
            "worker": sub_id,
            "run": run,
            "output": output,
            "output_sha256": hashlib.sha256((output or "").encode()).hexdigest() if output is not None else None,
            "parsed": parsed,
            "recipe_receipts": receipts,
            "steps_completed": len(completed),
            "captured_at": time.time(),
        }
        doc.setdefault("evidence", []).append(
            {k: evidence[k] for k in ("node", "worker", "run", "output_sha256", "steps_completed", "captured_at")}
        )
        return evidence

    # -- dispatch --------------------------------------------------------------

    def _inputs_for(self, doc, unit, nid, body_of):
        inputs = {}
        for ref in unit.get("inputs_from", []):
            if not self._is_completed(doc, ref, body_of, for_node=nid):
                return None, f"input node '{ref}' has not completed with evidence"
            evidence = self._latest_evidence(doc, ref)
            if not evidence:
                return None, f"input node '{ref}' completed without captured evidence"
            inputs[ref] = evidence.get("output")
        return inputs, None

    def _dispatch_unit(self, doc, nid, sub_id, unit, iteration_number):
        """Admit one unit as a canonical Scheduler run. Returns True if admitted.

        The iteration record is keyed by the node's full dotted loop path;
        the payload iteration reported to the model is the innermost loop
        counter (1 outside any loop), preserving the single-loop contract."""
        nodes = self._nodes_by_id(doc)
        node = nodes[nid]
        state = doc["execution"][nid]
        owners = self._body_of(doc).get(nid, ())
        iteration_number = doc["execution"][owners[-1]]["iteration"] if owners else 1
        iteration = state["iterations"].setdefault(
            self._iter_key(doc, nid), self._fresh_iteration(node)
        )
        slot = iteration if sub_id is None else iteration["workers"][sub_id]
        binding_key = f"node:{nid}" if sub_id is None else f"node:{nid}:worker:{sub_id}"
        body_of = self._body_of(doc)
        inputs, waiting = self._inputs_for(doc, unit, nid, body_of)
        if waiting:
            return False
        last = slot["attempts"][-1] if slot["attempts"] else None
        if last is not None and last.get("outcome") is None:
            # An in-flight saved intent is resumed under its exact key.
            attempt_number = last["attempt"]
            key = last["key"]
            reused = last
        else:
            attempt_number = len(slot["attempts"]) + 1
            key = (
                f"procedure:{doc['id']}:{binding_key}:r{doc['revisions'][-1]['revision']}"
                f":i{self._iter_key(doc, nid)}:a{attempt_number}"
            )
            reused = None
        # Reconcile a lost admission acknowledgement by exact idempotency key:
        # reuse the saved attempt instead of appending a duplicate.
        row = self.ctx.state.db.execute("SELECT id FROM runs WHERE key=?", (key,)).fetchone()
        if reused is not None and row:
            reused["run"] = row[0]
            slot["state"] = "running"
            return True
        # Worker refill: attempts after the first go to the author's explicit
        # refill profiles in order, under the same assignment identity. A
        # VRAM-deferred attempt instead retries the SAME candidate once via
        # binding resolution (s13.C.13 conservative fallback).
        refill_index = attempt_number - 2
        forced = (
            unit["refill_profiles"][refill_index]
            if 0 <= refill_index < len(unit.get("refill_profiles", []))
            and not (last is not None and last.get("outcome") == "vram_deferred")
            else None
        )
        if forced is not None:
            _authored, group_id, _chain = self._chain(doc, unit)
            ok, reason = self._eligibility(
                doc, unit, forced, group_id=group_id, is_fallback=True
            )
            if not ok:
                slot["state"] = "blocked"
                slot["reason"] = f"Refill profile '{forced}' for '{binding_key}' is ineligible: {reason}"
                return False
            effective = forced
            binding = doc["bindings"].setdefault(
                binding_key,
                {"authored": _authored, "fallback_group": group_id, "chain": _chain,
                 "effective": None, "history": []},
            )
            binding["history"].append(
                {"event": "refill", "from": binding.get("effective"), "to": forced,
                 "attempt": attempt_number, "at": time.time()}
            )
            binding["effective"] = forced
            reasons = []
        else:
            effective, reasons = self._resolve_binding(doc, binding_key, unit)
        if effective is None:
            slot["state"] = "blocked"
            slot["reason"] = (
                f"Unresolved binding for '{binding_key}' in group "
                f"'{self._chain(doc, unit)[1]}': {'; '.join(reasons)}"
            )
            return False
        facts = doc["config"]["profiles"][effective]
        payload_inputs = inputs
        messages = [
            {
                "role": "system",
                "content": (
                    f"You are executing node '{nid}'"
                    + (f" worker '{sub_id}'" if sub_id else "")
                    + f" of an admitted Implementation Procedure. Instruction: {unit['instruction']} "
                    f"Completion criterion: {unit['acceptance']} "
                    "Return the actual work product as your reply; do not claim actions that have not executed."
                ),
            },
            {
                "role": "user",
                "content": json.dumps(
                    {
                        "procedure_id": doc["id"],
                        "node": nid,
                        "kind": node["kind"],
                        "worker": sub_id,
                        "iteration": iteration_number,
                        "attempt": attempt_number,
                        "instruction": unit["instruction"],
                        "acceptance": unit["acceptance"],
                        "inputs_from": payload_inputs,
                    },
                    ensure_ascii=False,
                ),
            },
        ]
        steps = [
            {
                "type": "generate",
                "payload": {
                    "messages": messages,
                    "stream": True,
                    "temperature": 0,
                    "max_tokens": 2048,
                },
            }
        ]
        for recipe in unit["recipes"]:
            steps.append({"type": "recipe", "name": recipe, "input_from_step": 0})
        request = {
            "kind": "procedure",
            "procedure_id": doc["id"],
            "node_id": nid,
            "worker": sub_id,
            "model": facts["model"],
            "objective": f"{nid} — {doc['objective']}",
            "steps": steps,
            "recovery": {"resume_on_restart": False, "max_retries": 0, "backoff_seconds": 1.0},
        }
        if reused is not None:
            attempt = reused
            attempt.update(
                profile_key=effective, model=facts["model"], profile=facts["profile"],
                intent=request, run=row[0] if row else None,
            )
        else:
            attempt = {
                "attempt": attempt_number,
                "profile_key": effective,
                "model": facts["model"],
                "profile": facts["profile"],
                "binding": binding_key,
                "key": key,
                "intent": request,
                "run": row[0] if row else None,
                "started": time.time(),
                "outcome": None,
                "reason": None,
            }
            slot["attempts"].append(attempt)
        slot["state"] = "running"
        if attempt["run"]:
            return True
        try:
            prepared = self.ctx.jobs.prepare(json.loads(json.dumps(request)))
            attempt["intent"] = prepared
            self._save(doc)
            run = self.ctx.jobs.create(prepared, key)
        except Fault as exc:
            row = self.ctx.state.db.execute("SELECT id FROM runs WHERE key=?", (key,)).fetchone()
            if not row:
                if self._is_vram_failure(str(exc)) and self._vram_decision(doc, binding_key, effective, str(exc)) == "defer":
                    attempt["outcome"] = "vram_deferred"
                    attempt["reason"] = str(exc)
                    slot["state"] = "pending"
                    slot["reason"] = str(exc)
                    self._save(doc)
                    return False
                attempt["outcome"] = "admission_failed"
                attempt["reason"] = str(exc)
                self._advance_binding_after_failure(doc, binding_key, unit, effective)
                return False
            attempt["run"] = row[0]
            return True
        attempt["run"] = run
        return True

    def _refill_key(self, doc, unit, slot):
        """Next profile for a failed unit: refill list first, then chain advance."""
        if len(slot["attempts"]) < unit["max_attempts"]:
            used = [a["profile_key"] for a in slot["attempts"]]
            for refill in unit["refill_profiles"]:
                if refill not in used:
                    return refill
            # Same effective profile may retry once when attempts remain and
            # no refill candidate exists; chain advance happens in binding
            # resolution after the failure is recorded against the binding.
            return used[-1] if used else None
        return None

    # -- reconciliation ---------------------------------------------------------

    def _settle_attempt(self, doc, nid, sub_id, unit, iteration, slot, attempt):
        run = attempt["run"]
        run_state = self._run_state(run)
        if run_state in RUN_ACTIVE:
            return False
        if run_state is None:
            attempt.update(outcome="blocked", reason="Linked Scheduler run is missing; operator review required")
            slot["state"] = "blocked"
            slot["reason"] = attempt["reason"]
            return True
        try:
            full = self.ctx.state.status(run, full=True)
        except Fault as exc:
            attempt.update(outcome="blocked", reason=str(exc))
            slot["state"] = "blocked"
            slot["reason"] = str(exc)
            return True
        binding_key = f"node:{nid}" if sub_id is None else f"node:{nid}:worker:{sub_id}"
        if run_state == "completed":
            try:
                evidence = self._capture_evidence(doc, nid, sub_id, run, full)
            except Fault as exc:
                attempt.update(outcome="failed", reason=str(exc))
                slot["state"] = "failed"
                slot["reason"] = str(exc)
                return True
            slot["evidence"] = evidence
            node = self._nodes_by_id(doc)[nid]
            if node["kind"] == "review" and node.get("require_verdict", True):
                parsed = evidence.get("parsed")
                verdict = parsed.get("verdict") if isinstance(parsed, dict) else None
                if verdict == node.get("pass_verdict", "pass"):
                    attempt["outcome"] = "completed"
                    slot["state"] = "completed"
                else:
                    attempt["outcome"] = "review_failed"
                    attempt["reason"] = f"Review verdict {verdict!r} is not the pass verdict; evidence retained"
                    slot["state"] = "review_failed"
                    slot["reason"] = attempt["reason"]
            else:
                if evidence.get("output") is None and not evidence.get("recipe_receipts"):
                    attempt.update(outcome="failed", reason="Run completed without output evidence")
                    slot["state"] = "failed"
                    slot["reason"] = attempt["reason"]
                    self._advance_binding_after_failure(doc, binding_key, unit, attempt["profile_key"])
                else:
                    attempt["outcome"] = "completed"
                    slot["state"] = "completed"
            return True
        if run_state == "review":
            attempt.update(outcome="blocked_review", reason="Scheduler run needs operator review of uncertain effects")
            slot["state"] = "blocked_review"
            slot["reason"] = attempt["reason"]
            return True
        if run_state in ("stopped", "checkpointed"):
            attempt["outcome"] = "interrupted"
            attempt["reason"] = f"Run settled {run_state} before completion; resume continues the same run without replay"
            slot["state"] = "interrupted"
            slot["reason"] = attempt["reason"]
            return True
        # failed
        if self._recipe_dispatched(run):
            attempt.update(outcome="blocked_review", reason="A recipe was dispatched; its effects are uncertain and will not be replayed")
            slot["state"] = "blocked_review"
            slot["reason"] = attempt["reason"]
            return True
        failure_reason = str(full.get("reason") or "run failed")[:1500]
        if self._is_vram_failure(failure_reason) and self._vram_decision(doc, binding_key, attempt["profile_key"], failure_reason) == "defer":
            attempt.update(outcome="vram_deferred", reason=failure_reason)
            slot["state"] = "pending"
            slot["reason"] = failure_reason
            return True
        attempt.update(outcome="failed", reason=failure_reason)
        self._advance_binding_after_failure(doc, binding_key, unit, attempt["profile_key"])
        if self._refill_key(doc, unit, slot) and len(slot["attempts"]) < unit["max_attempts"]:
            slot["state"] = "pending"
            slot["reason"] = attempt["reason"]
        else:
            slot["state"] = "failed"
            slot["reason"] = attempt["reason"]
        return True

    def _reconcile(self, doc):
        nodes = self._nodes_by_id(doc)
        changed = False
        for nid, state in doc["execution"].items():
            node = nodes.get(nid)
            if node is None:
                continue
            for _num, iteration in list(state["iterations"].items()):
                units = []
                if node["kind"] == "swarm":
                    for sub_id, slot in iteration.get("workers", {}).items():
                        spec = next(w for w in node["workers"] if w["sub_id"] == sub_id)
                        units.append((sub_id, spec, slot))
                else:
                    units.append((None, node.get("unit"), iteration))
                for sub_id, unit, slot in units:
                    if unit is None:
                        continue
                    for attempt in slot.get("attempts", []):
                        if attempt.get("run") and attempt.get("outcome") is None:
                            if self._settle_attempt(doc, nid, sub_id, unit, iteration, slot, attempt):
                                changed = True
                        elif attempt.get("outcome") == "interrupted" and doc["state"] == "running":
                            # Explicit procedure resume re-opens the same run;
                            # Scheduler continues at its saved step.
                            try:
                                self.ctx.jobs.resume(attempt["run"])
                                attempt["outcome"] = None
                                attempt["reason"] = None
                                slot["state"] = "running"
                                changed = True
                            except Fault as exc:
                                attempt["reason"] = f"Resume refused: {exc}"
                # Mirror slot state onto the iteration/node for units without workers.
                if node["kind"] != "swarm":
                    iteration["state"] = slot_state = iteration.get("state", "pending")
                    state["state"] = slot_state
                elif all(w.get("state") == "completed" for w in iteration.get("workers", {}).values()) and iteration.get("workers"):
                    # Node-level completion is decided by join evaluation;
                    # keep the mirror honest while workers settle.
                    pass
        return changed

    # -- loop / checkpoint / join evaluation -------------------------------------

    def _exit_satisfied(self, doc, repeat_node):
        cond = repeat_node["exit_condition"]
        if "all_completed" in cond:
            return all(
                self._node_iteration_state(doc, ref) == "completed"
                for ref in cond["all_completed"]
            )
        source = cond["source_node"]
        iteration = self._iteration(doc, source)
        if cond.get("completed"):
            return iteration["state"] == "completed"
        parsed = (iteration.get("evidence") or {}).get("parsed") or {}
        return parsed.get(cond.get("field", "verdict")) == cond.get("equals")

    def _iteration_hash(self, doc, repeat_node):
        parts = []
        for member in repeat_node["body"]:
            iteration = self._iteration(doc, member)
            evidence = iteration.get("evidence") or {}
            parts.append((member, iteration["state"], evidence.get("output_sha256")))
            for sub_id, slot in sorted(iteration.get("workers", {}).items()):
                ev = slot.get("evidence") or {}
                parts.append((f"{member}:{sub_id}", slot["state"], ev.get("output_sha256")))
        return hashlib.sha256(json.dumps(parts, sort_keys=True).encode()).hexdigest()

    def _evaluate_repeat(self, doc, node):
        state = doc["execution"][node["id"]]
        body_of = self._body_of(doc)
        if state["state"] in TERMINAL_NODE:
            return False
        if state["state"] == "pending":
            # Entry gate: every dependency outside this repeat's direct body
            # must be complete.
            for dep in node["depends_on"]:
                if dep in node["body"]:
                    continue
                if not self._is_completed(doc, dep, body_of, for_node=node["id"]):
                    return False
                # find blocked outside dep -> propagate below in dispatch loop
            for dep in node["depends_on"]:
                if dep in node["body"]:
                    continue
                if self._node_iteration_state(doc, dep) in ("blocked", "failed", "blocked_review", "review_failed"):
                    iteration = self._iteration(doc, node["id"])
                    iteration["state"] = "blocked"
                    iteration["reason"] = f"Dependency '{dep}' did not complete"
                    state["state"] = "blocked"
                    return True
            iteration = self._iteration(doc, node["id"])
            if state.get("loop") is None:
                state["loop"] = {
                    "iteration": state["iteration"],
                    "max_iterations": node["max_iterations"],
                    "max_no_progress_iterations": node["max_no_progress_iterations"],
                    "no_progress_count": 0,
                    "hashes": [],
                }
            iteration["loop"] = state["loop"]
            iteration["state"] = "running"
            state["state"] = "running"
            for member in node["body"]:
                m = self._iteration(doc, member)
                if m["state"] == "pending":
                    continue
            return True
        if state["state"] != "running":
            return False
        # Running: has the current body iteration settled?
        current = state["iteration"]
        settled = []
        for member in node["body"]:
            mstate = self._node_iteration_state(doc, member, current)
            # A swarm body member settles through its node iteration state.
            settled.append(mstate)
        if any(s not in TERMINAL_NODE and s != "completed" for s in settled):
            return False
        iteration = self._iteration(doc, node["id"])
        if state.get("loop") is None:
            state["loop"] = {
                "iteration": current,
                "max_iterations": node["max_iterations"],
                "max_no_progress_iterations": node["max_no_progress_iterations"],
                "no_progress_count": 0,
                "hashes": [],
            }
        loop = state["loop"]
        iteration["loop"] = loop
        if self._exit_satisfied(doc, node):
            iteration["state"] = "completed"
            iteration["evidence"] = self._latest_evidence(
                doc, node["exit_condition"].get("source_node", node["body"][0])
            )
            state["state"] = "completed"
            loop["completed_iteration"] = current
            return True
        blocked_member = next(
            (m for m in node["body"] if self._node_iteration_state(doc, m, current) in ("blocked", "failed", "blocked_review")),
            None,
        )
        if blocked_member:
            iteration["state"] = "blocked"
            iteration["reason"] = f"Loop body node '{blocked_member}' ended {self._node_iteration_state(doc, blocked_member, current)}"
            state["state"] = "blocked"
            return True
        digest = self._iteration_hash(doc, node)
        if loop["hashes"] and loop["hashes"][-1] == digest:
            loop["no_progress_count"] += 1
        else:
            loop["no_progress_count"] = 0
        loop["hashes"].append(digest)
        if loop["no_progress_count"] >= node["max_no_progress_iterations"]:
            iteration["state"] = "blocked"
            iteration["reason"] = (
                f"Bounded no-progress: body output repeated for "
                f"{loop['no_progress_count']} iterations without satisfying the exit condition"
            )
            state["state"] = "blocked"
            return True
        if current >= node["max_iterations"]:
            iteration["state"] = "blocked"
            iteration["reason"] = f"Repeat reached its bounded max_iterations ({node['max_iterations']}) without satisfying the exit condition"
            state["state"] = "blocked"
            return True
        # Advance to the next iteration. Prior iteration evidence is retained
        # under its own dotted iteration record; body nodes start fresh units.
        # A nested repeat member restarts its own loop from iteration 1
        # (recursively) for the new outer pass.
        state["iteration"] = current + 1
        loop["iteration"] = current + 1

        def reset_member(member_id):
            mstate = doc["execution"][member_id]
            adopted = mstate.get("pending_definition")
            member_node = self._nodes_by_id(doc)[member_id]
            if adopted is not None:
                member_node = adopted
                doc["graph"]["nodes"] = [
                    adopted if n["id"] == member_id else n for n in doc["graph"]["nodes"]
                ]
                mstate["pending_definition"] = None
                mstate["definition_sha256"] = _node_hash(adopted)
            mstate["state"] = "pending"
            # Materialize the fresh record for the new dotted key so mirrors
            # and dispatch see the new pass immediately.
            mstate["iterations"][self._iter_key(doc, member_id)] = self._fresh_iteration(member_node)
            if member_node["kind"] == "repeat":
                mstate["iteration"] = 1
                mstate["loop"] = None
                for child in member_node["body"]:
                    reset_member(child)

        for member in node["body"]:
            reset_member(member)
        iteration["state"] = "running"
        return True

    def _evaluate_gate(self, doc, node):
        """Checkpoint and join nodes need no run; completion is evidence-gated."""
        state = doc["execution"][node["id"]]
        if state["state"] in TERMINAL_NODE:
            return False
        body_of = self._body_of(doc)
        iteration = self._iteration(doc, node["id"])
        if node["kind"] == "checkpoint":
            required = node["completion_condition"]["all_of"]
            if all(self._is_completed(doc, ref, body_of, for_node=node["id"]) for ref in required):
                refs = {}
                for ref in required:
                    ev = self._latest_evidence(doc, ref)
                    refs[ref] = {
                        "run": ev.get("run") if ev else None,
                        "output_sha256": ev.get("output_sha256") if ev else None,
                    }
                iteration["evidence"] = {
                    "node": node["id"],
                    "worker": None,
                    "run": None,
                    "output": None,
                    "output_sha256": _digest(refs),
                    "parsed": {"checkpoint": refs},
                    "recipe_receipts": [],
                    "steps_completed": 0,
                    "captured_at": time.time(),
                }
                iteration["state"] = "completed"
                state["state"] = "completed"
                return True
            finished = [
                r for r in required
                if self._node_iteration_state(doc, r) in ("blocked", "failed", "blocked_review", "review_failed")
                or (r in body_of and self._node_iteration_state(doc, body_of[r]) == "blocked")
            ]
            if finished:
                iteration["state"] = "blocked"
                iteration["reason"] = f"Checkpoint evidence node '{finished[0]}' did not complete"
                state["state"] = "blocked"
                return True
            return False
        # join
        deps = node["depends_on"]
        completed = [d for d in deps if self._is_completed(doc, d, body_of, for_node=node["id"])]
        threshold = (
            len(deps) if node["join_policy"] == "all"
            else 1 if node["join_policy"] == "any"
            else node["quorum"]
        )
        if len(completed) >= threshold:
            refs = {d: (self._latest_evidence(doc, d) or {}).get("output_sha256") for d in completed}
            iteration["evidence"] = {
                "node": node["id"],
                "worker": None,
                "run": None,
                "output": None,
                "output_sha256": _digest(refs),
                "parsed": {"joined": refs},
                "recipe_receipts": [],
                "steps_completed": 0,
                "captured_at": time.time(),
            }
            iteration["state"] = "completed"
            state["state"] = "completed"
            return True
        if all(
            self._is_completed(doc, d, body_of, for_node=node["id"])
            or self._node_iteration_state(doc, d) in ("blocked", "failed", "blocked_review", "review_failed")
            for d in deps
        ):
            iteration["state"] = "blocked"
            iteration["reason"] = "Join threshold was not met by completed inputs"
            state["state"] = "blocked"
            return True
        return False

    def _evaluate_swarm_node(self, doc, node):
        state = doc["execution"][node["id"]]
        iteration = self._iteration(doc, node["id"])
        workers = iteration.get("workers", {})
        if not workers or any(w["state"] not in TERMINAL_NODE for w in workers.values()):
            return False
        done = [sid for sid, w in workers.items() if w["state"] == "completed"]
        if node["join_policy"] == "all":
            satisfied = len(done) == len(workers)
        elif node["join_policy"] == "any":
            satisfied = len(done) >= 1
        else:
            satisfied = len(done) >= node["quorum"]
        if satisfied:
            refs = {
                sid: (workers[sid].get("evidence") or {}).get("output_sha256") for sid in done
            }
            joined_output = "\n".join(
                (workers[sid].get("evidence") or {}).get("output") or "" for sid in done
            )
            iteration["evidence"] = {
                "node": node["id"],
                "worker": None,
                "run": None,
                "output": joined_output,
                "output_sha256": _digest(refs),
                "parsed": {"workers": refs},
                "recipe_receipts": [],
                "steps_completed": 0,
                "captured_at": time.time(),
            }
            iteration["state"] = "completed"
            state["state"] = "completed"
        else:
            iteration["state"] = "blocked"
            iteration["reason"] = f"Swarm join '{node['join_policy']}' not satisfied ({len(done)}/{len(workers)} workers completed)"
            state["state"] = "blocked"
        return True

    # -- dispatch readiness ------------------------------------------------------

    def _deps_ready(self, doc, node, body_of):
        """(ready, blocked_reason) for ordinary depends_on readiness."""
        for dep in node["depends_on"]:
            if self._is_completed(doc, dep, body_of, for_node=node["id"]):
                continue
            dep_state = self._node_iteration_state(doc, dep)
            for_owners = body_of.get(node["id"], ())
            for owner in body_of.get(dep, ()):
                if owner not in for_owners and self._node_iteration_state(doc, owner) == "blocked":
                    return False, f"dependency '{dep}' is blocked inside repeat '{owner}'"
            if dep_state in ("blocked", "failed", "blocked_review", "review_failed"):
                return False, f"dependency '{dep}' did not complete ({dep_state})"
            return False, None
        return True, None

    def _dispatch_ready(self, doc):
        changed = False
        body_of = self._body_of(doc)
        nodes = self._nodes_by_id(doc)
        limit = doc["config"]["limits"]["max_parallel"]
        for node in doc["graph"]["nodes"]:
            if self._active_run_count(doc) >= limit:
                break
            nid = node["id"]
            state = doc["execution"].get(nid)
            if state is None or state["state"] in TERMINAL_NODE:
                continue
            if node["kind"] in ("checkpoint", "join"):
                continue
            if node["kind"] == "repeat":
                continue
            # Body members dispatch only while every owning repeat loop is
            # running (their dotted iteration key derives from those counters).
            owners = body_of.get(nid, ())
            if owners and any(doc["execution"][owner]["state"] != "running" for owner in owners):
                continue
            ready, blocked = self._deps_ready(doc, node, body_of)
            if blocked:
                iteration = self._iteration(doc, nid)
                if iteration["state"] not in TERMINAL_NODE:
                    iteration["state"] = "blocked"
                    iteration["reason"] = blocked
                    state["state"] = "blocked"
                    changed = True
                continue
            if not ready:
                continue
            iteration = self._iteration(doc, nid)
            if node["kind"] == "swarm":
                if iteration["state"] == "pending":
                    iteration["state"] = "running"
                    state["state"] = "running"
                    changed = True
                for worker in node["workers"]:
                    if self._active_run_count(doc) >= limit:
                        break
                    slot = iteration["workers"][worker["sub_id"]]
                    if slot["state"] in TERMINAL_NODE:
                        continue
                    if slot["state"] == "running" and any(
                        a.get("run") and a.get("outcome") is None for a in slot["attempts"]
                    ):
                        continue
                    if slot["state"] == "interrupted":
                        continue
                    if self._dispatch_unit(
                        doc, nid, worker["sub_id"], worker, state["iteration"]
                    ):
                        changed = True
                    elif slot["state"] == "blocked":
                        changed = True
                continue
            # execute / review single unit
            if iteration["state"] == "interrupted":
                continue
            if iteration["state"] == "running" and any(
                a.get("run") and a.get("outcome") is None for a in iteration["attempts"]
            ):
                continue
            if iteration["attempts"] and iteration["attempts"][-1].get("outcome") == "admission_failed":
                # Binding resolution advances the chain on the next dispatch;
                # admission failures do not fabricate evidence.
                iteration["state"] = "pending"
            if self._dispatch_unit(doc, nid, None, node["unit"], state["iteration"]):
                state["state"] = "running"
                iteration["state"] = "running"
                changed = True
        return changed

    def _propagate_and_finish(self, doc):
        nodes = self._nodes_by_id(doc)
        body_of = self._body_of(doc)
        # A repeat that is blocked blocks its downstream through _deps_ready
        # on the next pass; terminal audit here only settles the procedure.
        states = []
        for nid, state in doc["execution"].items():
            if nid not in nodes:
                continue
            if nid in body_of:
                if any(doc["execution"][owner]["state"] == "running" for owner in body_of[nid]):
                    states.append("running")
                else:
                    states.append(state["state"])
            else:
                states.append(state["state"])
        if all(s == "completed" for s in states):
            doc["state"] = "completed"
            doc["reason"] = None
            return True
        if doc["state"] == "running" and all(s in TERMINAL_NODE or s == "interrupted" for s in states):
            blocked = [n for n, s in zip(doc["execution"], states) if s not in ("completed",)]
            doc["state"] = "blocked"
            doc["reason"] = "Procedure did not complete: " + ", ".join(
                f"{n}={doc['execution'][n]['state']}" for n in blocked
            )
            return True
        return False

    def _step(self, doc):
        if doc["state"] in ("completed", "blocked", "stopped", "paused"):
            self._reconcile(doc) if doc["state"] == "stopped" else None
            return
        changed = self._reconcile(doc)
        for _ in range(8):
            progress = self._reconcile(doc)
            for node in list(doc["graph"]["nodes"]):
                if node["kind"] == "repeat":
                    progress = self._evaluate_repeat(doc, node) or progress
                elif node["kind"] in ("checkpoint", "join"):
                    progress = self._evaluate_gate(doc, node) or progress
                elif node["kind"] == "swarm":
                    progress = self._evaluate_swarm_node(doc, node) or progress
            progress = self._dispatch_ready(doc) or progress
            progress = self._reconcile(doc) or progress
            if changed:
                progress = True
            changed = False
            if not progress:
                break
        self._propagate_and_finish(doc)
        self._save(doc)

    def tick(self):
        with self.lock:
            for doc in self._all():
                try:
                    self._step(doc)
                except (Fault, ValueError, TypeError, KeyError, OSError) as exc:
                    if doc["state"] not in ("completed", "blocked", "stopped"):
                        doc["state"] = "blocked"
                        doc["reason"] = str(exc)
                    self._error(doc, str(exc))
                    self._save(doc)

    # -- operator commands ---------------------------------------------------------

    def stop(self, pid, reason="Operator stopped procedure"):
        with self.lock:
            doc = self._get(pid)
            if doc["state"] == "completed":
                raise Fault(409, "A completed procedure cannot be stopped")
            doc["state"] = "stopped"
            doc["reason"] = reason
            doc["stop_latched"] = True
            self._save(doc)
            for state in doc["execution"].values():
                for iteration in state["iterations"].values():
                    for slot in [iteration] + list(iteration.get("workers", {}).values()):
                        for attempt in slot.get("attempts", []):
                            if attempt.get("run") and attempt.get("outcome") is None:
                                try:
                                    self.ctx.jobs.stop(run=attempt["run"], emergency=True)
                                except Fault as exc:
                                    self._error(doc, str(exc), attempt["run"])
            self._reconcile(doc)
            self._save(doc)
            return self._public(doc, True)

    def resume(self, pid):
        with self.lock:
            doc = self._get(pid)
            if doc["state"] == "completed":
                raise Fault(409, "A completed procedure cannot be resumed")
            if self.ctx.state.get("stop_all", False) or getattr(self.ctx, "phase", "ready") != "ready":
                raise Fault(409, "Service admission is stopped")
            for nid, state in doc["execution"].items():
                if state["state"] == "blocked_review":
                    raise Fault(409, f"Node '{nid}' needs operator review of uncertain effects before resume")
                for iteration in state["iterations"].values():
                    if iteration.get("state") == "blocked_review":
                        raise Fault(409, f"Node '{nid}' needs operator review before resume")
            doc["state"] = "running"
            doc["reason"] = None
            doc["stop_latched"] = False
            # Explicit resume re-opens blocked/failed (never completed or
            # review-blocked) units for re-evaluation. Attempt history and
            # evidence are retained; Scheduler runs resume at saved steps.
            for nid, state in doc["execution"].items():
                if state["state"] in ("blocked", "failed", "review_failed"):
                    state["state"] = "pending"
                    iteration = self._iteration(doc, nid)
                    iteration["state"] = "pending"
                    iteration.pop("reason", None)
            self._save(doc)
            self.wake.set()
            return self._public(doc, True)

    def checkpoint(self, reason="Service lifecycle checkpoint"):
        with self.lock:
            for doc in self._all():
                if doc["state"] == "running":
                    doc["state"] = "paused"
                    doc["reason"] = reason
                    self._save(doc)

    def handle(self, method, route, body=None, key=None):
        body = body or {}
        with self.lock:
            if route == ["procedures"] and method == "GET":
                return 200, {"items": [self._public(d, False) for d in self._all()]}
            if route == ["procedures"] and method == "POST":
                return 202, self.create(body, key)
            if len(route) == 2 and method == "GET":
                return 200, self._public(self._get(route[1]), True)
            if len(route) == 3 and method == "POST":
                action = route[2]
                if action == "stop":
                    return 200, self.stop(route[1], body.get("reason") or "Operator stopped procedure")
                if action == "resume":
                    return 200, self.resume(route[1])
                if action == "revise":
                    return 200, self.revise(route[1], body)
                raise Fault(404, "Unknown procedure operation")
            raise Fault(404, "Unknown procedure route")

    # -- public projection ----------------------------------------------------------

    def _public(self, doc, full):
        nodes = self._nodes_by_id(doc)
        body_of = self._body_of(doc)
        projected = {}
        for nid, state in doc["execution"].items():
            node = nodes.get(nid)
            if node is None:
                continue
            iteration = state["iterations"].get(self._iter_key(doc, nid), {})
            attempts = list(iteration.get("attempts", []))
            workers = {}
            for sub_id, slot in iteration.get("workers", {}).items():
                workers[sub_id] = {
                    "state": slot["state"],
                    "attempts": len(slot.get("attempts", [])),
                    "evidence_run": (slot.get("evidence") or {}).get("run"),
                }
            active_run = None
            for attempt in attempts + [
                a for slot in iteration.get("workers", {}).values() for a in slot.get("attempts", [])
            ]:
                if attempt.get("run") and attempt.get("outcome") is None:
                    active_run = attempt["run"]
            projected[nid] = {
                "kind": node["kind"],
                "state": state["state"],
                "iteration": state["iteration"],
                "attempts": len(attempts),
                "workers": workers,
                "active_run": active_run,
                "active_run_state": self._run_state(active_run) if active_run else None,
                "evidence_run": (iteration.get("evidence") or {}).get("run"),
                "reason": iteration.get("reason"),
            }
        result = {
            "id": doc["id"],
            "objective": doc["objective"],
            "state": doc["state"],
            "reason": doc.get("reason"),
            "revision": doc["revisions"][-1]["revision"],
            "nodes": projected,
            "bindings": doc.get("bindings", {}),
            "errors": doc.get("errors", []),
            "created": doc["created"],
            "updated": doc.get("updated"),
        }
        if full:
            result.update(
                config=doc["config"],
                graph=doc["graph"],
                revisions=doc["revisions"],
                completion_condition=doc["graph"].get("completion_condition"),
                evidence=doc.get("evidence", []),
                retired=doc.get("retired", {}),
                revision_notes=doc.get("revision_notes", []),
            )
        return result
