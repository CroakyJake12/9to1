"""Snapshot the flat, local Python dependency closure of a frozen supervisor.

Imports are inspected without executing project code. Lazy imports count too:
the first restored task must not need the original development checkout. The
supervisor's explicit entry points and the separate custody package contract
remain owned by training_release, rather than inferred from an environment.
"""
from __future__ import annotations

import ast
import os
from pathlib import Path
import stat

MAX_MODULE_BYTES = 8 * 1024 * 1024
MAX_MODULES = 512


def _read_module(path):
    descriptor = os.open(path, os.O_RDONLY | os.O_CLOEXEC | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(descriptor, "rb") as stream:
        before = os.fstat(stream.fileno())
        if not stat.S_ISREG(before.st_mode) or before.st_size > MAX_MODULE_BYTES:
            raise ValueError("Supervisor dependency is not a bounded regular file: " + str(path))
        raw = stream.read(MAX_MODULE_BYTES + 1)
        after = os.fstat(stream.fileno())
    fields = ("st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns")
    if (len(raw) > MAX_MODULE_BYTES or
            tuple(getattr(before, name) for name in fields) !=
            tuple(getattr(after, name) for name in fields)):
        raise ValueError("Supervisor dependency changed while being read: " + str(path))
    return raw


def snapshot_modules(source, entry_points):
    """Return exact source bytes for every transitive local module import.

This repository's service modules are flat. Nonlocal imports retain the Python
runtime's normal dependency contract. The explicitly frozen custody package is
provided separately. Other local packages and relative imports are refused so
a new package cannot silently escape dependency capture.
    """
    source = Path(source).resolve(strict=True)
    available = {path.stem: path for path in source.glob("*.py") if path.stem.isidentifier()}
    pending = []
    for name in entry_points:
        if (type(name) is not str or not name.endswith(".py") or
                not name[:-3].isidentifier() or name[:-3] not in available):
            raise ValueError("Missing or invalid supervisor entry point: " + str(name))
        pending.append(name[:-3])
    if not pending:
        raise ValueError("A frozen supervisor requires at least one entry point")
    blobs = {}
    while pending:
        name = pending.pop()
        filename = name + ".py"
        if filename in blobs:
            continue
        if len(blobs) >= MAX_MODULES:
            raise ValueError("Supervisor dependency closure exceeds its module bound")
        raw = _read_module(available[name])
        tree = ast.parse(raw, filename=filename)
        dependencies = set()
        for node in ast.walk(tree):
            if isinstance(node, ast.Import):
                dependencies.update(alias.name.split(".", 1)[0] for alias in node.names)
            elif isinstance(node, ast.ImportFrom):
                if node.level:
                    raise ValueError("Frozen flat supervisor contains a relative import: " + filename)
                if node.module:
                    dependencies.add(node.module.split(".", 1)[0])
        for dependency in sorted(dependencies):
            if dependency in available:
                pending.append(dependency)
            elif dependency != "custody" and (source / dependency / "__init__.py").exists():
                raise ValueError("Local supervisor package needs an explicit release contract: " + dependency)
        blobs[filename] = raw
    return dict(sorted(blobs.items()))
