#!/usr/bin/python3
"""Prepare and verify an inert, two-task local Swarm qualification.

The live recipe registry, model and Swarm are never started here. Recipe wrappers
accept only the existing artifact-json contract. They stage detached candidates
and evaluate a deliberately small pure-Python subset under maintained Landlock.
"""
from __future__ import annotations

import argparse
import ast
import hashlib
import inspect
import json
import os
from pathlib import Path
import random
import re
import resource
import sqlite3
import stat
import subprocess
import sys
import tempfile
from types import SimpleNamespace

SCHEMA = "dulche-local-swarm-qualification-v1"
HERE = Path(__file__).resolve()
ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9_-]{0,127}\Z")
MAX_INPUT = 128 * 1024
INFERENCE_ROUTES = {
    "cpu": {"model": "qwen3.8-27b-cpu", "profile": "current", "gpu": "CPU",
            "engine": "Lightning / llama.cpp", "context": 32768, "reasoning": "disabled"},
    "strata": {"model": "qwen3.8-flash-next-unsloth-ud-iq4_xs", "profile": "current",
               "gpu": "RTX 5080", "engine": "Thunder / Strata", "context": 32768,
               "reasoning": "disabled"},
}
ROLES = {
    "intervals": {"path": "intervals.py", "function": "merge_intervals", "argument": "intervals",
                  "stub": 'def merge_intervals(intervals):\n    """Merge overlapping closed integer intervals without changing the input."""\n    raise NotImplementedError\n',
                  "requirement": "Return a sorted list of (start, end) tuples merging all overlapping closed integer intervals. Inputs are pairs with start <= end in any order; intervals sharing an endpoint overlap, but adjacent non-overlapping integers do not. Empty input returns []. Do not mutate the input."},
    "runs": {"path": "runs.py", "function": "encode_runs", "argument": "values",
             "stub": 'def encode_runs(values):\n    """Encode consecutive equal integers as (value, count) tuples."""\n    raise NotImplementedError\n',
             "requirement": "Return a list of (value, positive count) tuples for consecutive runs of equal integers, preserving order. Non-adjacent equal values stay separate. Empty input returns []. Do not mutate the input."},
}
PURE_RULES = ("Use exactly the named function with one argument, no imports, decorators, annotations, "
              "attributes/method calls, classes or globals. Allowed builtins: len, sorted, range, list, "
              "tuple, min, max, abs, all, any, enumerate, zip, ValueError, TypeError. Use result += [item] "
              "instead of append. Ordinary loops, comparisons, indexing, slicing and list comprehensions "
              "are supported. Return only the requested unified Git patch as the JSON deliverable; "
              "no Markdown fences. The patch must start with diff --git and preserve valid hunk counts.")
BUILTINS = {name: getattr(__import__("builtins"), name) for name in
            ("len", "sorted", "range", "list", "tuple", "min", "max", "abs",
             "all", "any", "enumerate", "zip", "ValueError", "TypeError")}


class CandidateRejected(ValueError):
    """A settled, isolated syntax/behaviour failure, never a permission failure."""

    def __init__(self, category, diagnostic):
        super().__init__(diagnostic)
        self.category = category
        self.diagnostic = diagnostic


def require(value, message):
    if not value:
        raise ValueError(message)


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def read_regular(path, maximum=8 * 1024 * 1024):
    path = Path(path)
    require(path.is_absolute() and ".." not in path.parts, "Ordinary absolute input path required")
    fd = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for part in path.parts[1:-1]:
            child = os.open(part, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=fd)
            os.close(fd)
            fd = child
        leaf = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=fd)
    finally:
        os.close(fd)
    with os.fdopen(leaf, "rb") as stream:
        before = os.fstat(stream.fileno())
        require(stat.S_ISREG(before.st_mode) and before.st_size <= maximum, "Input must be a bounded regular file")
        raw = stream.read(maximum + 1)
        after = os.fstat(stream.fileno())
    require(len(raw) <= maximum and all(getattr(before, key) == getattr(after, key) for key in
            ("st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns")),
            "Input changed while reading")
    return raw


def read_pin(reference, maximum=8 * 1024 * 1024):
    raw = read_regular(reference["path"], maximum)
    require(hashlib.sha256(raw).hexdigest() == reference["sha256"], "Pinned input changed")
    return raw


def pin(path):
    path = Path(path).resolve(strict=True)
    return {"path": str(path), "sha256": digest(path.read_bytes())}


def write_new(path, value, mode=0o400):
    raw = value if isinstance(value, bytes) else (json.dumps(value, sort_keys=True, indent=2) + "\n").encode()
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC, mode)
    with os.fdopen(fd, "wb") as stream:
        stream.write(raw)
        stream.flush()
        os.fsync(stream.fileno())
    directory = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        os.fsync(directory)
    finally:
        os.close(directory)
    return pin(path)


def load(reference, name):
    namespace = {"__name__": name, "__file__": reference["path"]}
    exec(compile(read_pin(reference), reference["path"], "exec"), namespace)
    return SimpleNamespace(**namespace)


def source_snapshot(helper, repo):
    repo = Path(repo).resolve(strict=True)
    require(helper.git(repo, "rev-parse", "--show-toplevel").decode().strip() == str(repo),
            "Exact original repository root required")
    status = helper.git(repo, "status", "--porcelain=v1", "--untracked-files=all")
    require(not status, "Original repository must be clean before qualification")
    return {"path": str(repo), "head": helper.git(repo, "rev-parse", "HEAD").decode().strip(),
            "tree": helper.git(repo, "rev-parse", "HEAD^{tree}").decode().strip(), "clean": True}


def check_original(manifest, helper):
    require(source_snapshot(helper, manifest["project"]) == manifest["project_snapshot"],
            "Original disposable project changed")
    require(source_snapshot(helper, manifest["original_snapshot"]["path"]) == manifest["original_snapshot"],
            "Original 9to1 source changed; retain evidence for review")


def manifest_value(reference):
    manifest = json.loads(read_pin(reference))
    require(manifest.get("schema") == SCHEMA and manifest.get("mode") == "serial-local-model"
            and manifest.get("model") in {p["model"] for p in INFERENCE_ROUTES.values()}
            and manifest.get("model_slots") == 1 and manifest.get("physical_parallelism_qualified") is False,
            "Unsupported qualification scope")
    for item in [*manifest["runtime"].values(), manifest["python"], manifest["git"],
                 *manifest["base_files"]]:
        read_pin(item)
    require(digest(read_regular(HERE)) == manifest["runtime"]["fixture"]["sha256"],
            "Qualification owner source differs from the frozen fixture")
    require(pin(Path(sys.executable).resolve()) == manifest["python"], "Qualification interpreter changed")
    require(manifest["limits"] == {"cpu_seconds": 2, "wall_seconds": 5, "address_space_bytes": 256 * 1024 * 1024,
                                   "output_bytes": 65536, "max_source_bytes": 16384},
            "Qualification bounds changed")
    return manifest


def prepare(output, original, *, max_seconds=900, inference_route="cpu"):
    """Create a new disposable project and proposed recipes, with no live dispatch."""
    require(type(max_seconds) is int and 60 <= max_seconds <= 3600,
            "Choose a bounded integer budget from 60 to 3600 seconds for a fresh qualification")
    require(type(inference_route) is str and inference_route in INFERENCE_ROUTES,
            "Choose an explicit supported CPU or Strata inference route")
    participant = dict(INFERENCE_ROUTES[inference_route])
    output = Path(output)
    require(output.is_absolute() and ".." not in output.parts and not output.exists(),
            "Choose a new absolute qualification directory")
    helper = load(pin(HERE.with_name("swarm_worktrees.py")), "qualification_worktrees")
    original_snapshot = source_snapshot(helper, original)
    output.mkdir(mode=0o700)
    frozen, project, work, receipts = (output/name for name in ("frozen", "project", "worktrees", "receipts"))
    for path in (frozen, project, work, receipts):
        path.mkdir(mode=0o700)
    readme = ("# Local development qualification\n\n"
              "This disposable repository has two independent algorithm tasks. The mentor must assign "
              "one task to role intervals and one to role runs, with no dependency between them. "
              "Each role may change only its named file. Give each task its role's stage and verify recipes. "
              "Workers must request their stage recipe; verification is appended by Swarm. "
              "During final review, declare complete only after both tasks have positive exact candidate-bound "
              "verification. A registered isolated candidate rejection permits a new task ID with supersedes; "
              "preserve the old candidate and exactly the same role, recipe set and acceptance criterion. "
              "No shell commands, model-provided tests, branch promotion or extra files.\n\n"
              + PURE_RULES + "\n\n" +
              "\n\n".join("## " + role + "\n\n" + value["requirement"] for role, value in ROLES.items()) + "\n")
    write_new(project/"README.md", readme.encode(), 0o444)
    for value in ROLES.values():
        write_new(project/value["path"], value["stub"].encode(), 0o444)
    helper.git(project, "init", "-q")
    helper.git(project, "add", "--", "README.md", *[value["path"] for value in ROLES.values()])
    helper.git(project, "commit", "-m", "Qualification base with two unimplemented algorithms")
    base = source_snapshot(helper, project)
    runtime = {key: write_new(frozen/name, HERE.with_name(name).read_bytes()) for key, name in (
        ("fixture", "swarm_qualification.py"), ("worktrees", "swarm_worktrees.py"),
        ("isolation", "training_worker_exec.py"))}
    manifest = {"schema": SCHEMA, "mode": "serial-local-model", "model": participant["model"],
                "model_slots": 1, "physical_parallelism_qualified": False, "project": str(project),
                "project_snapshot": base, "original_snapshot": original_snapshot,
                "worktrees": str(work), "receipts": str(receipts), "runtime": runtime,
                "python": pin(Path("/usr/bin/python3").resolve()), "git": pin("/usr/bin/git"),
                "base_files": [pin(project/name) for name in ("README.md", "intervals.py", "runs.py")],
                "limits": {"cpu_seconds": 2, "wall_seconds": 5, "address_space_bytes": 256*1024*1024,
                           "output_bytes": 65536, "max_source_bytes": 16384}}
    reference = write_new(frozen/"manifest.json", manifest)
    names, recipes = {}, {}
    for role in ROLES:
        names[role] = []
        for action in ("stage", "verify"):
            name = "qualify-" + output.name + "-" + role + "-" + action
            require(ID.fullmatch(name), "Qualification directory name is too long for recipe identity")
            bootstrap = ("#!" + manifest["python"]["path"] + " -I\n"
                         "import hashlib,os,stat,sys\nfrom pathlib import Path\n" +
                         inspect.getsource(require) + "\n" + inspect.getsource(read_regular) + "\n" + inspect.getsource(read_pin) +
                         "\nMANIFEST=" + repr(reference) + "\nSOURCE=" + repr(runtime["fixture"]) +
                         "\nnamespace={'__name__':'frozen_swarm_qualification','__file__':SOURCE['path']}\n"
                         "exec(compile(read_pin(SOURCE),SOURCE['path'],'exec'),namespace)\n"
                         "if sys.argv[1:]: raise ValueError('This recipe accepts only its registered artifact input')\n"
                         "namespace['recipe'](MANIFEST," + repr(role) + "," + repr(action) + ")\n")
            executable = write_new(frozen/(role+"-"+action), bootstrap.encode(), 0o500)
            inputs = [executable, reference, *runtime.values(), manifest["python"], manifest["git"], *manifest["base_files"]]
            recipes[name] = {"argv": [executable["path"]], "cwd": str(project), "timeout_s": 30,
                             "retry_safe": False, "swarm_input": "artifact-json",
                             "swarm_recovery": "isolated-candidate-v1",
                             "input_pins": sorted(inputs, key=lambda item: item["path"]),
                             **({"swarm_output": "git-patch-candidate"} if action == "stage" else {})}
            names[role].append(name)
    config = {"objective": "Implement and independently verify the two algorithm tasks in README.md. "
                          "Initially assign exactly one independent task to each of roles intervals and runs. "
                          "Each worker must return a valid unified Git patch only for its role file and request its stage recipe. "
                          + PURE_RULES,
              "completion_criteria": "Both algorithms pass the registered exact-candidate behaviour verifier; original project remains unchanged.",
              "working_directory": str(project), "references": ["README.md", "intervals.py", "runs.py"],
              "mentor": participant, "blocker_reviewer": participant, "strategy": "resident",
              "workers": [{**participant, "role": role, "autonomy": "approved_recipes",
                           "recipes": names[role], "verify_recipe": names[role][1],
                           "specialization": value["path"]+": "+value["requirement"]}
                          for role, value in ROLES.items()],
              "max_workers": 1,
              "limits": {"max_tasks": 4, "max_seconds": max_seconds, "max_output_tokens": 1536,
                         "max_check_ins": 3, "max_mentor_repairs": 2, "max_blocker_reviews": 1,
                         "min_free_ram_mib": 16384, "min_free_disk_gib": 70},
              "check_in": {"seconds": 0, "tasks": 2, "tokens": 0, "milestones": False,
                           "on_error": True, "on_conflict": True}}
    registry = write_new(frozen/"recipes.proposed.json", recipes)
    request = write_new(frozen/"swarm-request.json", config)
    bundle = write_new(frozen/"bundle.json", {"schema": SCHEMA+"-bundle", "manifest": reference,
                                                "recipes": registry, "request": request})
    return {"bundle": bundle, "manifest": reference, "proposed_recipes": registry, "swarm_request": request,
            "model_started": False, "swarm_started": False, "live_registry_written": False,
            "qualification_complete": False}


def artifact_input(role):
    raw = sys.stdin.buffer.read(MAX_INPUT + 1)
    require(len(raw) <= MAX_INPUT, "Worker artifact exceeds its bounded input allowance")
    value = json.loads(raw)
    require(type(value) is dict and value.get("role") == role
            and all(type(value.get(key)) is str and ID.fullmatch(value[key]) for key in ("swarm_id", "task_id")),
            "Worker artifact identity differs from the registered role")
    patch = value.get("deliverable")
    require(type(patch) is str and 0 < len(patch.encode()) <= 65536
            and digest(patch.encode()) == value.get("artifact_sha256"),
            "Worker artifact bytes changed")
    return value


def receipt_path(manifest, artifact, action):
    name = artifact["swarm_id"]+"-"+artifact["task_id"]+"-"+action+".json"
    return Path(manifest["receipts"])/name


def compile_function(raw, role):
    require(len(raw) <= 16384, "Candidate function is oversized")
    tree = ast.parse(raw, filename=ROLES[role]["path"])
    functions = [node for node in tree.body if isinstance(node, ast.FunctionDef)]
    require(len(tree.body) == 1 and len(functions) == 1, "Candidate must contain exactly its declared function")
    function = functions[0]
    require(function.name == ROLES[role]["function"] and not function.decorator_list
            and function.returns is None and not function.args.posonlyargs and not function.args.vararg
            and not function.args.kwarg and not function.args.kwonlyargs and not function.args.defaults
            and len(function.args.args) == 1 and function.args.args[0].arg == ROLES[role]["argument"]
            and function.args.args[0].annotation is None, "Candidate function signature changed")
    allowed = (ast.Module, ast.FunctionDef, ast.arguments, ast.arg, ast.Return, ast.Assign, ast.AugAssign,
               ast.For, ast.While, ast.If, ast.Raise, ast.Expr, ast.List, ast.Tuple, ast.Constant,
               ast.Name, ast.Load, ast.Store, ast.Subscript, ast.Slice, ast.BinOp, ast.UnaryOp,
               ast.BoolOp, ast.Compare, ast.Call, ast.Add, ast.Sub, ast.Mult, ast.FloorDiv, ast.Mod,
               ast.USub, ast.UAdd, ast.And, ast.Or, ast.Not, ast.Eq, ast.NotEq, ast.Lt, ast.LtE,
               ast.Gt, ast.GtE, ast.In, ast.NotIn, ast.IfExp, ast.Break, ast.Continue, ast.Pass,
               ast.ListComp, ast.GeneratorExp, ast.comprehension)
    nodes = list(ast.walk(tree))
    require(len(nodes) <= 1024, "Candidate syntax exceeds its bounded allowance")
    for node in nodes:
        require(isinstance(node, allowed), "Candidate uses syntax outside the declared pure-code subset")
        if isinstance(node, ast.FunctionDef):
            require(node is function, "Nested functions are outside the declared subset")
        if isinstance(node, (ast.Name, ast.arg)):
            require(not (node.id if isinstance(node, ast.Name) else node.arg).startswith("__"),
                    "Private interpreter names are outside the declared subset")
        if isinstance(node, ast.Call):
            require(isinstance(node.func, ast.Name) and node.func.id in BUILTINS
                    and not node.keywords and not any(isinstance(arg, ast.Starred) for arg in node.args),
                    "Candidate call is outside the declared builtins")
        if isinstance(node, ast.Constant):
            require(type(node.value) in (str, int, bool, type(None))
                    and (not isinstance(node.value, str) or len(node.value) <= 2048),
                    "Candidate constant is outside its bounds")
    namespace = {"__builtins__": BUILTINS.copy()}
    exec(compile(tree, ROLES[role]["path"], "exec"), namespace)
    return namespace[function.name]


def cases(role):
    rng = random.Random(91012026)
    if role == "intervals":
        inputs = [[], [(3, 3)], [(4, 7), (1, 4)], [(1, 2), (3, 4)],
                  [(-9, -2), (-6, -3), (0, 1)], [(0, 8), (1, 3), (0, 8)]]
        inputs += [[tuple(sorted((rng.randint(-30, 30), rng.randint(-30, 30))))
                    for _ in range(rng.randint(0, 25))] for _ in range(34)]
        expected = []
        for values in inputs:
            remaining = sorted(values)
            merged = []
            for start, end in remaining:
                if merged and start <= merged[-1][1]:
                    merged[-1] = (merged[-1][0], max(merged[-1][1], end))
                else:
                    merged.append((start, end))
            expected.append(merged)
    else:
        inputs = [[], [1], [1, 1, 2, 1], [0, 0, -2, -2, -2, 0], list(range(20))]
        inputs += [[rng.randint(-3, 3) for _ in range(rng.randint(0, 80))] for _ in range(35)]
        expected = []
        for values in inputs:
            runs = []
            for value in values:
                if runs and runs[-1][0] == value:
                    runs[-1] = (value, runs[-1][1]+1)
                else:
                    runs.append((value, 1))
            expected.append(runs)
    return list(zip(inputs, expected))


def evaluate_child(source, isolation, empty_output, denied_path, role):
    """Called only in a bounded child with exact candidate bytes already captured."""
    resource.setrlimit(resource.RLIMIT_CPU, (2, 2))
    resource.setrlimit(resource.RLIMIT_AS, (256*1024*1024, 256*1024*1024))
    resource.setrlimit(resource.RLIMIT_FSIZE, (65536, 65536))
    resource.setrlimit(resource.RLIMIT_NOFILE, (32, 32))
    resource.setrlimit(resource.RLIMIT_NPROC, (0, 0))
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    restrict = load(isolation, "qualification_isolation").restrict_files
    abi = restrict([], Path(empty_output), [])
    # The inherited source filesystem and GPU devices are not granted.
    denied = False
    try:
        with open(denied_path, "rb"):
            pass
    except PermissionError:
        denied = True
    require(denied, "Candidate sandbox did not deny the original project")
    scope = {"landlock_abi": abi, "outside_read_denied": True,
             "source_sha256": digest(source.encode()), "cpu_seconds": 2,
             "address_space_bytes": 256*1024*1024}
    try:
        function = compile_function(source.encode(), role)
    except SyntaxError as error:
        return {**scope, "verified": False, "category": "syntax",
                "diagnostic": type(error).__name__ + " at line " + str(error.lineno) + ": " + str(error.msg)[:500]}
    checks = cases(role)
    for number, (value, expected) in enumerate(checks):
        before = list(value)
        actual = function(value)
        if actual != expected or value != before:
            return {**scope, "verified": False, "category": "behaviour",
                    "diagnostic": "Candidate failed behavioural or input-preservation check " + str(number)
                    + "; input=" + repr(before)[:512] + "; expected=" + repr(expected)[:512]}
    return {**scope, "verified": True, "checks": len(checks), "pure_subset": True}


def evaluate(manifest, source, role, output):
    output.mkdir(mode=0o700)
    # The trusted child bootstrap and candidate bytes are passed directly. No
    # mutable worktree source is imported or reopened after Git blob capture.
    fixture_raw = read_pin(manifest["runtime"]["fixture"])
    command = ("import json,sys\nnamespace={'__name__':'qualification_child','__file__':" +
               repr(manifest["runtime"]["fixture"]["path"]) + "}\nexec(compile(" +
               repr(fixture_raw) + "," + repr(manifest["runtime"]["fixture"]["path"]) +
               ",'exec'),namespace)\nv=json.load(sys.stdin)\n"
               "print(json.dumps(namespace['evaluate_child'](**v),sort_keys=True))\n")
    value = {"source": source.decode(), "isolation": manifest["runtime"]["isolation"],
             "empty_output": str(output), "denied_path": manifest["base_files"][0]["path"], "role": role}
    # RLIMIT_FSIZE constrains regular files, not pipes. Keep both streams in one
    # private file so even an oversized model-generated exception stays bounded.
    with tempfile.TemporaryFile(mode="w+b", dir=output) as log:
        result = subprocess.run([manifest["python"]["path"], "-I", "-S", "-B", "-c", command],
                                input=json.dumps(value), text=True, stdout=log, stderr=log, timeout=5,
                                env={"PATH": "/usr/bin:/bin", "LANG": "C.UTF-8"}, close_fds=True)
        log.seek(0)
        raw = log.read(65537)
    require(len(raw) <= 65536, "Verifier output exceeded its file bound")
    require(result.returncode == 0, "Bounded candidate verification failed: " + raw[-1000:].decode("utf-8", "replace"))
    require(len(raw) <= 4096, "Verifier output exceeded its proof bound")
    proof = json.loads(raw)
    require(type(proof) is dict and proof.get("source_sha256") == digest(source)
            and proof.get("outside_read_denied") is True and type(proof.get("landlock_abi")) is int
            and proof["landlock_abi"] >= 5, "Candidate verifier returned no exact isolation proof")
    if proof.get("verified") is False and proof.get("category") in ("syntax", "behaviour"):
        require(type(proof.get("diagnostic")) is str and 0 < len(proof["diagnostic"]) <= 2048,
                "Candidate failure diagnostic is unavailable")
        # subprocess.run has reaped this exact isolated evaluator. The enclosing
        # recipe's distinct process exit is recorded by the Scheduler.
        raise CandidateRejected(proof["category"], proof["diagnostic"])
    require(proof.get("verified") is True and proof.get("checks") == 40,
            "Candidate verifier returned no exact positive proof")
    return proof


def recipe(reference, role, action):
    require(role in ROLES and action in ("stage", "verify"), "Unregistered qualification action")
    manifest = manifest_value(reference)
    helper = load(manifest["runtime"]["worktrees"], "qualification_worktrees")
    check_original(manifest, helper)
    artifact = artifact_input(role)
    target = Path(manifest["worktrees"])/("task-"+digest((artifact["swarm_id"]+":"+artifact["task_id"]).encode()))
    if action == "stage":
        # Catch only the pure parser call. A later Git/permission/I/O failure,
        # even one with the same exception type, has no pre-effect attestation.
        try:
            helper.validate_patch(artifact["deliverable"].encode())
        except helper.PatchSyntaxError as error:
            check_original(manifest, helper)
            require(not os.path.lexists(target) and not any(os.path.lexists(
                receipt_path(manifest, artifact, name)) for name in ("stage", "verify", "rejected")),
                "A prior candidate attempt exists; retain its unknown effects for review")
            rejected = {"kind": "swarm_patch_rejected", "schema_version": 1,
                        "swarm_id": artifact["swarm_id"], "task_id": artifact["task_id"],
                        "artifact_sha256": artifact["artifact_sha256"], "candidate_commits": [],
                        "verified": False, "promoted": False, "original_unchanged": True,
                        "phase": "patch-validation", "worktree_created": False, "patch_applied": False,
                        "verifier_started": False, "retry_scope": "new-task-only",
                        "category": "patch-syntax", "diagnostic": str(error),
                        "qualification_manifest": reference}
            write_new(receipt_path(manifest, artifact, "rejected"), rejected)
            print(json.dumps(rejected, sort_keys=True), flush=True)
            raise SystemExit(1)
        result = helper.stage(manifest["project"], manifest["worktrees"], manifest["project_snapshot"]["head"],
                              [ROLES[role]["path"]], artifact)
        check_original(manifest, helper)
        result["qualification_manifest"] = reference
        write_new(receipt_path(manifest, artifact, "stage"), result)
    else:
        path = receipt_path(manifest, artifact, "stage")
        staged = json.loads(read_regular(path))
        require(staged.get("qualification_manifest") == reference and staged.get("worktree") == str(target)
                and staged.get("base_commit") == manifest["project_snapshot"]["head"]
                and staged.get("artifact_sha256") == artifact["artifact_sha256"]
                and staged.get("paths") == [ROLES[role]["path"]]
                and staged.get("swarm_id") == artifact["swarm_id"] and staged.get("task_id") == artifact["task_id"],
                "Stage receipt differs from the exact worker artifact")
        candidate = helper.oid(staged["candidate_commit"])
        require(helper.git(target, "rev-parse", "HEAD").decode().strip() == candidate
                and not helper.git(target, "status", "--porcelain=v1"), "Candidate worktree changed")
        require(helper.git(target, "rev-list", "--parents", "-n", "1", candidate).decode().split()
                == [candidate, staged["base_commit"]], "Candidate parent changed")
        source = helper.git(target, "show", candidate+":"+ROLES[role]["path"])
        try:
            proof = evaluate(manifest, source, role, Path(manifest["receipts"])/(target.name+"-sandbox"))
        except CandidateRejected as error:
            # Recheck original ownership before declaring a technical failure.
            # A changed source, missing pin, isolation denial, killed child or
            # uncertain execution never emits this repair authorization.
            check_original(manifest, helper)
            rejected = {"kind": "swarm_candidate_rejected", "schema_version": 1,
                        "swarm_id": artifact["swarm_id"], "task_id": artifact["task_id"],
                        "artifact_sha256": artifact["artifact_sha256"], "candidate_commits": [candidate],
                        "verified": False, "promoted": False, "original_unchanged": True,
                        "verifier_child_settled": True, "retry_scope": "new-task-only",
                        "category": error.category, "diagnostic": error.diagnostic,
                        "qualification_manifest": reference}
            write_new(receipt_path(manifest, artifact, "rejected"), rejected)
            print(json.dumps(rejected, sort_keys=True), flush=True)
            raise SystemExit(1)
        check_original(manifest, helper)
        result = {"swarm_id": artifact["swarm_id"], "task_id": artifact["task_id"],
                  "artifact_sha256": artifact["artifact_sha256"], "candidate_commits": [candidate],
                  "verified": True, "evidence": "40 deterministic behavioural cases and input preservation passed "
                  "for the exact Git blob under Landlock and bounded pure-code execution.",
                  "qualification_manifest": reference, "proof": proof, "promoted": False}
        write_new(receipt_path(manifest, artifact, "verify"), result)
    print(json.dumps(result, sort_keys=True))


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()


def recipe_digest(recipe):
    # The maintained Scheduler and Swarm grant use this exact serialization.
    return digest(json.dumps(recipe, sort_keys=True).encode())


def bundle_value(reference):
    bundle = json.loads(read_pin(reference))
    require(type(bundle) is dict and set(bundle) == {"schema", "manifest", "recipes", "request"}
            and bundle["schema"] == SCHEMA+"-bundle", "Use the final frozen qualification bundle")
    manifest = manifest_value(bundle["manifest"])
    recipes = json.loads(read_pin(bundle["recipes"]))
    request = json.loads(read_pin(bundle["request"]))
    require(type(recipes) is dict and len(recipes) == 4 and type(request) is dict,
            "Frozen recipe and request definitions are unavailable")
    admitted_route = next(p for p in INFERENCE_ROUTES.values() if p["model"] == manifest["model"])
    participants = [request.get("mentor"), request.get("blocker_reviewer"), *request.get("workers", [])]
    require(len(participants) == 4 and all(isinstance(p, dict) and
            all(p.get(k) == v for k, v in admitted_route.items()) for p in participants),
            "Frozen participants differ from the selected inference route")
    for recipe in recipes.values():
        require(type(recipe) is dict and recipe.get("cwd") == manifest["project"]
                and type(recipe.get("argv")) is list and len(recipe["argv"]) == 1,
                "Frozen recipe scope differs")
        pins = recipe.get("input_pins")
        require(type(pins) is list and len({item["path"] for item in pins}) == len(pins),
                "Frozen recipe inputs are unavailable or ambiguous")
        for item in pins:
            read_pin(item)
        require(bundle["manifest"] in pins and all(item in pins for item in manifest["runtime"].values())
                and any(item["path"] == recipe["argv"][0] for item in pins),
                "Recipe has no exact executable, manifest or helper custody")
    return bundle, manifest, request, recipes


def validate_recorded_configuration(manifest, config, frozen_request, recipes):
    """Compare all policy fields; remove only the owner's known metadata additions."""
    expected = json.loads(json.dumps(frozen_request))
    actual = json.loads(json.dumps(config))
    require(type(actual) is dict and set(actual) == set(expected) | {"partial_profile", "project_state"},
            "Recorded Swarm configuration has unexpected policy fields")
    expected["partial_profile"] = None
    expected["limits"] = {**expected["limits"], "max_gpu_used_mib": 0}
    sources = []
    for name in expected["references"]:
        reference = next((item for item in manifest["base_files"]
                          if item["path"] == str(Path(manifest["project"])/name)), None)
        require(reference is not None, "Frozen project reference is unavailable")
        sources.append({"reference": name, "text": read_pin(reference).decode()})
    expected["project_state"] = {"root_entries": sorted(expected["references"]),
                                 "additional_root_entries": 0, "explicit_text_sources": sources}
    require(type(actual.get("workers")) is list and len(actual["workers"]) == 2
            and [value.get("role") for value in actual["workers"]] ==
                [value["role"] for value in expected["workers"]], "Recorded role set differs")
    pairs = [(actual[name], expected[name], False) for name in ("mentor", "blocker_reviewer")]
    pairs += [(value, declared, True) for value, declared in zip(actual["workers"], expected["workers"])]
    placement_keys = {"mode", "kind", "label", "source", "evidence", "engine", "gpu", "architecture",
                      "quantization", "gpu_layers", "vram_ceiling_mib", "estimated_cpu_weight_mib",
                      "estimated_gpu_weight_mib", "artifact_bytes"}
    for value, declared, worker_role in pairs:
        extra = {"reasoning_effort", "reasoning_protocol", "placement"}
        if worker_role:
            extra |= {"recipe_hashes", "recipe_outputs"}
            if any(recipes[name].get("swarm_recovery") for name in declared["recipes"]):
                extra.add("recipe_recovery")
        require(set(value) == set(declared) | extra, "Unexpected participant policy additions")
        strata = declared["model"] == INFERENCE_ROUTES["strata"]["model"]
        require(value.pop("reasoning_effort") is None
                and value.pop("reasoning_protocol") == ("native_strata" if strata else "gguf_enable_thinking"),
                "Recorded reasoning normalization differs")
        placement = value.pop("placement")
        require(type(placement) is dict and set(placement) == placement_keys
                and placement.get("kind") == ("native_strata_expert_cache" if strata else "cpu")
                and placement.get("mode") == ("strata_ram_experts" if strata else "llama_cpu_weights")
                and placement.get("engine") == declared["engine"] and placement.get("gpu") == declared["gpu"]
                and (strata or all(placement.get(name) is None or
                        type(placement[name]) in (int, float) and placement[name] == 0
                        for name in ("gpu_layers", "vram_ceiling_mib", "estimated_gpu_weight_mib"))),
                "Recorded selected-route placement metadata differs")
        if worker_role:
            hashes = {name: recipe_digest(recipes[name]) for name in declared["recipes"]}
            outputs = {name: recipes[name]["swarm_output"] for name in declared["recipes"]
                       if "swarm_output" in recipes[name]}
            recoveries = {name: recipes[name]["swarm_recovery"] for name in declared["recipes"]
                          if "swarm_recovery" in recipes[name]}
            require(value.pop("recipe_hashes") == hashes and value.pop("recipe_outputs") == outputs
                    and value.pop("recipe_recovery", {}) == recoveries,
                    "Recorded recipe grants differ from the frozen definitions")
    require(canonical(actual) == canonical(expected), "Recorded policy or limits differ from the frozen request")
    return {value["role"]: value for value in config["workers"]}


def completed_generation(item, frozen_request):
    require(item["state"] == "completed" and len(item["steps"]) == 1,
            "A completed selected generation is required")
    request = item["request"]
    require(len(request["steps"]) == 1 and set(request["steps"][0]) == {"type", "payload"}
            and request["steps"][0]["type"] == "generate", "Selected generation request differs")
    payload = dict(request["steps"][0]["payload"])
    binding = payload.pop("adapter_binding_id", "")
    require(type(binding) is str and len(binding) <= 256, "Malformed captured adapter binding")
    messages = payload.pop("messages", None)
    require(type(messages) is list and len(messages) == 2
            and [message.get("role") for message in messages] == ["system", "user"]
            and all(type(message.get("content")) is str for message in messages),
            "Selected generation has no bounded structured prompt")
    policy = {"stream": True, "stream_options": {"include_usage": True}, "timings_per_token": True,
              **({"reasoning_effort": "none"} if frozen_request["mentor"]["model"] == INFERENCE_ROUTES["strata"]["model"]
                 else {"chat_template_kwargs": {"enable_thinking": False}}),
              "temperature": 0, "seed": 4703,
              "max_tokens": frozen_request["limits"]["max_output_tokens"], "n": 1}
    require(canonical(payload) == canonical(policy), "Selected generation policy or token budget differs")
    answer = item["steps"][0]
    require(answer.get("choices") and answer["choices"][0].get("finish_reason") == "stop",
            "Selected model generation did not finish normally")
    content = answer["choices"][0].get("message", {}).get("content")
    require(type(content) is str and len(content) <= 262144, "Bounded model response required")
    content = content.strip()
    fenced = re.fullmatch(r"```(?:json)?\s*\n(.*?)\n```", content, re.DOTALL | re.IGNORECASE)
    value = json.loads(fenced[1] if fenced else content)
    require(type(value) is dict, "Selected model response is not an object")
    return value


def collect(bundle_reference, state, swarm_id, output):
    """Select accepted generations; preserve earlier failures without relabelling them."""
    require(ID.fullmatch(swarm_id), "Exact Swarm identity required")
    bundle, manifest, frozen_request, recipes = bundle_value(bundle_reference)
    reference = bundle["manifest"]
    helper = load(manifest["runtime"]["worktrees"], "qualification_worktrees")
    check_original(manifest, helper)
    path = Path(state).resolve(strict=True)/"service.sqlite3"
    history, selected = {}, set()
    with sqlite3.connect(path.as_uri()+"?mode=ro", uri=True) as db:
        db.execute("BEGIN")
        row = db.execute("SELECT request_hash,doc FROM swarms WHERE id=?", (swarm_id,)).fetchone()
        require(row is not None and row[0] == digest(canonical(frozen_request)),
                "Swarm admission differs from the exact frozen request")
        doc = json.loads(row[1])
        require(doc.get("state") == "completed" and doc.get("id") == swarm_id
                and doc.get("objective") == frozen_request["objective"],
                "Swarm has not completed the exact fixture identity and objective")
        roles = validate_recorded_configuration(manifest, doc["config"], frozen_request, recipes)
        tasks = [value for value in doc["tasks"].values() if value.get("state") != "superseded"]
        require(len(tasks) == 2 and {value["role"] for value in tasks} == set(ROLES),
                "Both independent role outputs are required")
        for key, entry in doc["jobs"].items():
            run_id = entry.get("run")
            if not run_id:
                history[key] = {"key": key, "kind": entry["kind"], "state": "not-admitted",
                                "worker": entry["worker"], "intent_sha256": digest(canonical(entry.get("intent")))}
                continue
            row = db.execute("SELECT key,model,state,request FROM runs WHERE id=?", (run_id,)).fetchone()
            require(row is not None, "A retained child receipt is absent")
            request = json.loads(row[3])
            require(row[0] == "swarm:"+swarm_id+":"+key and row[1] == manifest["model"]
                    and request.get("kind") == "swarm" and request.get("swarm_id") == swarm_id
                    and request.get("swarm_job_kind") == entry["kind"]
                    and request.get("task_id") == entry["worker"]
                    and request.get("swarm_worker") == entry["worker"],
                    "Child admission identity differs")
            require(set(request) == {"kind", "swarm_id", "swarm_worker", "task_id", "swarm_job_kind",
                                     "model", "objective", "steps", "recovery"}
                    and request["model"] == manifest["model"]
                    and request["objective"] == entry["role"]+" — "+frozen_request["objective"]
                    and request["recovery"] == {"resume_on_restart": False, "max_retries": 3, "backoff_seconds": 2.0},
                    "Child recovery or objective policy differs")
            receipts = list(db.execute("SELECT n,result FROM steps WHERE run=? ORDER BY n", (run_id,)))
            require([item[0] for item in receipts] == list(range(len(receipts))), "Child receipt sequence is incomplete")
            steps = [json.loads(item[1]) for item in receipts]
            history[key] = {"key": key, "id": run_id, "kind": entry["kind"], "worker": entry["worker"],
                            "role": entry["role"], "state": row[2], "model": row[1], "request": request, "steps": steps,
                            "request_sha256": digest(row[3].encode()), "receipts_sha256": digest(canonical(steps))}
        # The maintained Swarm uses these exact keys for the authoritative final
        # task generation and its tools. Superseded task keys remain history.
        for task in tasks:
            generation_key, tool_key = "worker:"+task["id"], "tools:"+task["id"]
            require(generation_key in history and tool_key in history, "Final task job ownership is absent")
            generation, tools = history[generation_key], history[tool_key]
            require(generation["kind"] == "worker" and tools["kind"] == "tools"
                    and generation["worker"] == tools["worker"] == task["id"]
                    and generation["role"] == tools["role"] == task["role"],
                    "Final task job ownership differs")
            response = completed_generation(generation, frozen_request)
            require(response.get("status") == "done" and response.get("deliverable") == task.get("deliverable")
                    and digest(response["deliverable"].encode()) == task.get("artifact_sha256"),
                    "Candidate does not match the exact model-produced deliverable")
            names = roles[task["role"]]["recipes"]
            expected_steps = [{"type": "recipe", "name": name, "artifact": True,
                               "recipe_hash": recipe_digest(recipes[name])} for name in names]
            require(tools["state"] == "completed" and canonical(tools["request"]["steps"]) == canonical(expected_steps)
                    and len(tools["steps"]) == len(names), "Exact admitted recipe hashes are required")
            for name, receipt in zip(names, tools["steps"]):
                registered = recipes[name]
                executable = next(item for item in registered["input_pins"] if item["path"] == registered["argv"][0])
                require(receipt.get("recipe") == name and receipt.get("exit_code") == 0
                        and receipt.get("execution") == "sealed-memfd-script-v1"
                        and receipt.get("executable_sha256") == executable["sha256"],
                        "Sealed exact recipe executable receipts are required")
            selected.update((generation_key, tool_key))
        by_run = {value["id"]: value for value in history.values() if "id" in value}
        decisions = doc.get("decisions", [])
        plans = [value for value in decisions if by_run.get(value.get("run"), {}).get("kind") == "mentor_plan"]
        require(plans and decisions and decisions[-1].get("decision") == "complete",
                "Accepted mentor plan and final completion decision are required")
        final = by_run.get(decisions[-1].get("run"))
        require(final and final["kind"] == "mentor_review", "Final mentor decision has no exact owner")
        for decision in (plans[0], decisions[-1]):
            item = by_run[decision["run"]]
            response = completed_generation(item, frozen_request)
            require(type(response.get("summary")) is str and response["summary"].strip() == decision["summary"]
                    and (item["kind"] == "mentor_plan" or response.get("decision") == "complete"),
                    "Accepted mentor decision differs from its generation")
            selected.add(item["key"])
        db.rollback()
    candidates, proofs = [], []
    for task in tasks:
        require(task.get("verified") is True and task.get("state") == "done"
                and task.get("verification_evidence", {}).get("recipe") == roles[task["role"]]["verify_recipe"]
                and task["verification_evidence"].get("artifact_sha256") == task.get("artifact_sha256"),
                "Task lacks successful exact-recipe verification")
        artifact = {"swarm_id": swarm_id, "task_id": task["id"]}
        proof = json.loads(read_regular(receipt_path(manifest, artifact, "verify")))
        require(proof.get("qualification_manifest") == reference and proof.get("verified") is True
                and proof.get("swarm_id") == swarm_id and proof.get("task_id") == task["id"]
                and proof.get("artifact_sha256") == task.get("artifact_sha256")
                and proof.get("candidate_commits") == task["verification_evidence"]["candidate_commits"],
                "Durable verification differs from its candidate")
        candidates.extend(proof["candidate_commits"])
        proofs.append(proof)
    combined = helper.combine(manifest["project"], manifest["worktrees"], manifest["project_snapshot"]["head"],
                              [value["path"] for value in ROLES.values()], candidates)
    checks = {}
    for role, value in ROLES.items():
        source = helper.git(manifest["project"], "show", combined["candidate_commit"]+":"+value["path"])
        checks[role] = evaluate(manifest, source, role,
                               Path(manifest["receipts"])/("combined-"+swarm_id+"-"+role+"-sandbox"))
    check_original(manifest, helper)
    runs = [{**{key: value for key, value in item.items() if key not in ("request", "steps")},
             "selected": key in selected} for key, item in history.items()]
    result = {"schema": SCHEMA, "bundle": bundle_reference, "manifest": reference, "swarm_id": swarm_id,
              "qualified": True, "mode": "serial-local-model", "physical_parallelism_qualified": False,
              "external_ai_services_invoked_by_fixture": False,
              "inference_provenance": "Dulche persisted local-model generation receipts; installed runtime identity is qualified separately",
              "model": manifest["model"], "model_slots": 1, "tasks": proofs, "child_runs": runs,
              "accepted_mentor_decisions": decisions, "integration": combined, "combined_checks": checks,
              "retained_task_history": [
                  {key: value.get(key) for key in ("id", "state", "superseded_by", "artifact_sha256",
                      "error", "verification", "worktree_candidates", "candidate_recovery")}
                  for value in doc["tasks"].values() if value not in tasks],
              "original_project_unchanged": True, "original_source_unchanged": True,
              "original_source": manifest["original_snapshot"], "promoted": False,
              "recovery_qualification": "separate fixture required"}
    return write_new(Path(output), result)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    prepare_p = sub.add_parser("prepare")
    prepare_p.add_argument("--output", required=True)
    prepare_p.add_argument("--original-repo", required=True)
    prepare_p.add_argument("--max-seconds", type=int, default=900,
                           help="Fresh run wall-clock budget, 60–3600 seconds; existing bundles remain immutable")
    prepare_p.add_argument("--inference-route", choices=tuple(INFERENCE_ROUTES), default="cpu",
                           help="Explicit local CPU or working Strata route; no model is loaded during preparation")
    collect_p = sub.add_parser("collect")
    for name in ("bundle", "sha256", "state", "swarm-id", "output"):
        collect_p.add_argument("--"+name, required=True)
    args = parser.parse_args(argv)
    if args.command == "prepare":
        result = prepare(args.output, args.original_repo, max_seconds=args.max_seconds,
                         inference_route=args.inference_route)
    else:
        result = collect({"path": args.bundle, "sha256": args.sha256}, args.state, args.swarm_id, args.output)
    print(json.dumps(result, sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
