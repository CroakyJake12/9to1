"""Enter an exact installed v8 supervisor in the actual worker process.

The fixed adapter lives inside the already approved rank archive. Registration
does not install an adapter, qualify a GPU, or grant compute. A real adapter
must acquire the original independent local authority and return the maintained
typed binding; a JSON request or a bare rank CLI cannot create that authority.
"""
from __future__ import annotations

import ast
import base64
from dataclasses import dataclass
import fcntl
import hashlib
import importlib
import io
import json
import os
import re
import stat
import threading
import zipfile

from .artifacts import CustodyError, _encode_record, canonical_id
from .v8_joint_registration import JointRegistration, verify_joint_registration
from .v8_owned_endpoints import WORKER_ID

ABI = "v8-process-local-supervisor-v1"
SCHEMA = "v8-installed-supervisor-v1"
ADAPTER_MODULE = "custody.v8_application_supervisor"
ADAPTER_FILE = ADAPTER_MODULE.replace(".", "/") + ".py"
MAX_BUNDLE = 32 * 1024**2
MAX_RECORD = 64 * 1024
MAX_MODULE = 1024**2
_SOURCE = re.compile(r"custody/(?:[A-Za-z_][A-Za-z_0-9]*/)*[A-Za-z_][A-Za-z_0-9]*\.py\Z")
_ROLES = ("early", "tail", "weights")
_REQUIRED = {"custody/__init__.py", "custody/v8_supervised_bootstrap.py",
             "custody/v8_installed_joint_owner.py", "custody/v8_registered_rank.py", ADAPTER_FILE}
_DISPATCH_LOCK = threading.Lock()
_DISPATCHED = False


def _need(value, message):
    if not value:
        raise CustodyError(message)


def _document(raw):
    def pairs(items):
        value = {}
        for key, item in items:
            _need(key not in value, "Duplicate installed supervisor field.")
            value[key] = item
        return value
    try:
        _need(type(raw) is bytes and 0 < len(raw) <= MAX_RECORD,
              "The installed supervisor record is not bounded.")
        return json.loads(raw, object_pairs_hook=pairs,
                          parse_constant=lambda _: _need(False, "Nonfinite supervisor record."))
    except (UnicodeError, ValueError, RecursionError) as error:
        raise CustodyError("Unreadable installed supervisor record.") from error


def _adapter(bundle):
    _need(type(bundle) is bytes and 0 < len(bundle) <= MAX_BUNDLE,
          "The installed v8 source archive is not bounded.")
    try:
        with zipfile.ZipFile(io.BytesIO(bundle)) as archive:
            entries = archive.infolist()
            names = [entry.filename for entry in entries]
            _need(0 < len(entries) <= 512 and len({n.casefold() for n in names}) == len(names)
                  and _REQUIRED <= set(names)
                  and sum(entry.file_size for entry in entries) <= MAX_BUNDLE
                  and all(_SOURCE.fullmatch(entry.filename) and not entry.flag_bits & 1
                          and 0 <= entry.file_size <= MAX_MODULE
                          and stat.S_IFMT(entry.external_attr >> 16) in (0, stat.S_IFREG)
                          for entry in entries),
                  "The approved archive has no complete fixed v8 supervisor module.")
            raw, tree = None, None
            for name in names:
                source = archive.read(name)
                try:
                    parsed = ast.parse(source, filename=name)
                except (SyntaxError, UnicodeError, ValueError, RecursionError) as error:
                    raise CustodyError("Malformed installed v8 Python source.") from error
                package = name.split("/")[:-1]
                for node in ast.walk(parsed):
                    targets = []
                    if isinstance(node, ast.Import):
                        targets = [alias.name for alias in node.names if alias.name.startswith("custody.")]
                    elif isinstance(node, ast.ImportFrom):
                        if node.level:
                            _need(node.level <= len(package), "Installed source imports outside its custody package.")
                            prefix = package[:len(package)-node.level+1]
                            targets = [".".join(prefix + (node.module.split(".") if node.module else [alias.name]))
                                       for alias in node.names]
                        elif node.module == "custody":
                            targets = ["custody." + alias.name for alias in node.names]
                        elif node.module and node.module.startswith("custody."):
                            targets = [node.module]
                    _need(all(target.replace(".", "/") + ".py" in names
                              or target.replace(".", "/") + "/__init__.py" in names for target in targets),
                          "Installed v8 archive is missing an imported custody source.")
                if name == ADAPTER_FILE:
                    raw, tree = source, parsed
    except CustodyError:
        raise
    except (OSError, ValueError, zipfile.BadZipFile, RuntimeError, NotImplementedError) as error:
        raise CustodyError("The installed supervisor archive could not be read.") from error
    try:
        values = {}
        factory = []
        for node in tree.body:
            if isinstance(node, ast.Assign):
                for target in node.targets:
                    if isinstance(target, ast.Name) and target.id in ("V8_SUPERVISOR_ABI", "V8_BACKEND_ID", "V8_ROLES"):
                        _need(target.id not in values, "Duplicate supervisor declaration.")
                        values[target.id] = ast.literal_eval(node.value)
            if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)) and node.name == "open_worker":
                factory.append(node)
        roles = values.get("V8_ROLES")
        _need(values.get("V8_SUPERVISOR_ABI") == ABI and values.get("V8_BACKEND_ID") == WORKER_ID
              and type(roles) is tuple and roles and len(set(roles)) == len(roles)
              and all(type(role) is str and role in _ROLES for role in roles)
              and len(factory) == 1 and type(factory[0]) is ast.FunctionDef
              and len(factory[0].args.posonlyargs + factory[0].args.args) == 1
              and not factory[0].args.vararg and not factory[0].args.kwarg
              and not factory[0].args.kwonlyargs and not factory[0].args.defaults,
              "The fixed installed supervisor does not declare its callable v8 operations.")
    except CustodyError:
        raise
    except (SyntaxError, UnicodeError, TypeError, ValueError, RecursionError) as error:
        raise CustodyError("Malformed fixed v8 supervisor declarations.") from error
    return hashlib.sha256(raw).hexdigest(), tuple(role for role in _ROLES if role in roles)


@dataclass(frozen=True, slots=True)
class InstalledSupervisor:
    """An independently approved registration plus archive-inspected operations.

    This is source/configuration evidence only. It is not a live process, CUDA,
    resource-window, broker, thermal or per-step compute permit.
    """
    registration_record: bytes
    registration_sha256: str
    logical_rank: int
    bundle_sha256: str
    supervisor_sha256: str
    roles: tuple[str, ...]

    def registration(self):
        return verify_joint_registration(_document(self.registration_record),
                                         trusted_record_sha256=self.registration_sha256)


def register_supervisor(document, *, trusted_record_sha256, logical_rank, bundle):
    """Inspect both local retained archives before any native or guest Popen.

    The caller must obtain trusted_record_sha256 from its actual installation
    authority, not from a launch request. The original JointRegistration pins
    the entire archive, so the fixed adapter adds no unsigned executable path.
    """
    registration = verify_joint_registration(document, trusted_record_sha256=trusted_record_sha256)
    _need(type(logical_rank) is int and logical_rank in (0, 1), "Unknown v8 supervisor rank.")
    _need(type(bundle) is bytes and len(bundle) <= MAX_BUNDLE
          and hashlib.sha256(bundle).hexdigest() == registration.runtime_bindings[logical_rank][5],
          "Supervisor archive differs from the original joint registration.")
    source, roles = _adapter(bundle)
    required = {"early", "weights"} if logical_rank == 0 else {"tail"}
    _need(required <= set(roles), "The installed supervisor lacks this rank's required operations.")
    raw = _encode_record(document)
    _need(len(raw) <= MAX_RECORD, "The original joint registration exceeds its bound.")
    return InstalledSupervisor(raw, registration.digest, logical_rank,
                               registration.runtime_bindings[logical_rank][5], source, roles)


def verify_installation(value, registration, rank):
    _need(type(value) is InstalledSupervisor and type(registration) is JointRegistration
          and type(rank) is int and rank in (0, 1)
          and type(value.logical_rank) is int and value.logical_rank == rank
          and value.registration() == registration
          and value.bundle_sha256 == registration.runtime_bindings[rank][5]
          and type(value.supervisor_sha256) is str
          and re.fullmatch(r"[0-9a-f]{64}", value.supervisor_sha256)
          and type(value.roles) is tuple and value.roles == tuple(role for role in _ROLES if role in value.roles)
          and ({"early", "weights"} if rank == 0 else {"tail"}) <= set(value.roles),
          "A complete original installed v8 supervisor is required before process dispatch.")
    return True


def encode_installation(value):
    registration = value.registration() if type(value) is InstalledSupervisor else None
    verify_installation(value, registration, value.logical_rank if type(value) is InstalledSupervisor else -1)
    record = {"schema": SCHEMA, "registration": _document(value.registration_record),
              "registration_sha256": value.registration_sha256, "logical_rank": value.logical_rank,
              "bundle_sha256": value.bundle_sha256, "supervisor_sha256": value.supervisor_sha256,
              "roles": list(value.roles)}
    raw = _encode_record(record)
    _need(len(raw) <= MAX_RECORD, "The installed bootstrap record exceeds its bound.")
    return base64.b64encode(raw).decode("ascii")


def decode_installation(encoded, bundle):
    _need(type(encoded) is str and 0 < len(encoded) <= 2 * MAX_RECORD,
          "The installed bootstrap record is not bounded.")
    try:
        record = _document(base64.b64decode(encoded, validate=True))
    except (ValueError, UnicodeError) as error:
        raise CustodyError("Invalid installed bootstrap encoding.") from error
    _need(type(record) is dict and set(record) == {"schema", "registration", "registration_sha256",
          "logical_rank", "bundle_sha256", "supervisor_sha256", "roles"} and record["schema"] == SCHEMA,
          "Unknown installed supervisor bootstrap record.")
    value = register_supervisor(record["registration"], trusted_record_sha256=record["registration_sha256"],
                                logical_rank=record["logical_rank"], bundle=bundle)
    _need(record["bundle_sha256"] == value.bundle_sha256
          and record["supervisor_sha256"] == value.supervisor_sha256
          and type(record["roles"]) is list and record["roles"] == list(value.roles),
          "Installed supervisor bootstrap facts differ from the exact approved archive.")
    return value


@dataclass(frozen=True, slots=True)
class SupervisorRequest:
    registration: JointRegistration
    installation: InstalledSupervisor
    role: str
    attempt_id: str
    gpu_uuid: str
    process: object
    startup_streams: tuple


def dispatch_installed(encoded, *, bundle, archive_path, role, attempt_id, gpu_uuid,
                       inbound, outbound):
    """Call the fixed adapter once, then enter the actual typed owned rank.

    The adapter's context owns its local grant and prepared resources. It must
    validate the original job/deadline/Stop/guest/environment/thermal authority
    before yielding. A returned object is rechecked against this exact process,
    original pipes, backend registration and role before any rank entry.
    """
    from .v8_installed_joint_owner import (BoundRankWorker, BoundWeightWorker, LocalRankGrant,
        observe_process, run_owned_binding, run_owned_weight_binding)
    from .v8_joint_registration import RankProcessReceipt
    from .v8_registered_rank import RegisteredRankRun

    global _DISPATCHED
    value = decode_installation(encoded, bundle)
    registration = value.registration()
    rank = value.logical_rank
    _need(role in value.roles and ((role == "tail") == (rank == 1))
          and canonical_id(attempt_id) != "00000000-0000-0000-0000-000000000000"
          and gpu_uuid == registration.runtime_bindings[rank][3],
          "Supervisor entry differs from the exact registered role, attempt or GPU.")
    _need(type(archive_path) is str and re.fullmatch(r"/proc/self/fd/[0-9]+", archive_path),
          "The supervisor must load from the exact sealed archive descriptor.")
    try:
        descriptor = int(archive_path.rsplit("/", 1)[1])
        info = os.fstat(descriptor)
        _need(stat.S_ISREG(info.st_mode) and info.st_size == len(bundle)
              and fcntl.fcntl(descriptor, getattr(fcntl, "F_GET_SEALS", 1034)) & 0x0f == 0x0f
              and hashlib.sha256(os.pread(descriptor, MAX_BUNDLE+1, 0)).hexdigest() == value.bundle_sha256,
              "The supervisor archive descriptor is not the exact immutable source.")
    except OSError as error:
        raise CustodyError("The exact sealed supervisor archive is unavailable.") from error
    with _DISPATCH_LOCK:
        _need(not _DISPATCHED, "This process already consumed its installed supervisor entry.")
        _DISPATCHED = True
    module = importlib.import_module(ADAPTER_MODULE)
    _need(getattr(getattr(module, "__spec__", None), "origin", None) == archive_path + "/" + ADAPTER_FILE
          and getattr(module, "V8_SUPERVISOR_ABI", None) == ABI
          and getattr(module, "V8_BACKEND_ID", None) == WORKER_ID
          and tuple(role for role in _ROLES if role in getattr(module, "V8_ROLES", ())) == value.roles
          and callable(getattr(module, "open_worker", None)),
          "The fixed supervisor did not load from its admitted source archive.")
    process = observe_process(os.getpid())
    request = SupervisorRequest(registration, value, role, attempt_id, gpu_uuid,
                                process, (inbound, outbound))
    def original_streams(streams):
        return (type(streams) is tuple and len(streams) == 2
                and all(actual is expected for actual, expected in zip(streams, request.startup_streams)))
    with module.open_worker(request) as binding:
        _need(observe_process(os.getpid()) == process,
              "Original supervisor process identity changed during binding.")
        if role == "weights":
            _need(type(binding) is BoundWeightWorker and binding.registration == registration
                  and binding.process == process and binding.attempt_id == attempt_id
                  and binding.gpu_uuid == gpu_uuid and original_streams(binding.startup_streams),
                  "The installed weight binding does not belong to this actual process.")
            return run_owned_weight_binding(binding)
        _need(type(binding) is BoundRankWorker and binding.registration == registration
              and type(binding.receipt) is RankProcessReceipt and type(binding.admission) is RegisteredRankRun
              and type(binding.grant) is LocalRankGrant
              and (binding.receipt.pid, binding.receipt.start_ticks, binding.receipt.cgroup) ==
                  (process.pid, process.start_ticks, process.cgroup)
              and binding.receipt.attempt_id == attempt_id and binding.admission.role == role
              and binding.receipt.gpu_uuid == gpu_uuid and original_streams(binding.startup_streams)
              and binding.grant._authority.pid != process.pid,
              "The installed rank binding does not belong to this process and independent authority.")
        return run_owned_binding(binding)
