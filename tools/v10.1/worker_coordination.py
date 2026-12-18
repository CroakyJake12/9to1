#!/usr/bin/env python3
"""Shared persistent surface, defect and worker-notification register for V10.1.

The live register lives outside individual git worktrees so DeepSeek, Gemini and
ALORA all read and write one coordination source. A readable snapshot can be
mirrored into the repository for durable evidence.
"""

from __future__ import annotations

import argparse
import contextlib
import fcntl
import json
import os
import tempfile
import time
from pathlib import Path
from typing import Any, Iterator

DEFAULT_PATH = Path.home() / ".local/state/9to1/coordination/surface-defect-register.json"
REGISTER_PATH = Path(os.environ.get("NINE_TO_ONE_COORDINATION_REGISTER", str(DEFAULT_PATH)))
LOCK_PATH = REGISTER_PATH.with_suffix(".lock")


def now_iso() -> str:
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())


def empty_register() -> dict[str, Any]:
    return {
        "schema": "9to1.v10.1.surface-defect-register/1.0",
        "updated_at": now_iso(),
        "workers": {},
        "surfaces": {},
        "defects": [],
        "notifications": [],
        "ownership": {},
    }


@contextlib.contextmanager
def locked() -> Iterator[dict[str, Any]]:
    REGISTER_PATH.parent.mkdir(parents=True, exist_ok=True)
    os.chmod(REGISTER_PATH.parent, 0o700)
    with open(LOCK_PATH, "a+", encoding="utf-8") as lock_file:
        fcntl.flock(lock_file.fileno(), fcntl.LOCK_EX)
        data: dict[str, Any] = empty_register()
        if REGISTER_PATH.exists():
            try:
                loaded = json.loads(REGISTER_PATH.read_text(encoding="utf-8"))
                if isinstance(loaded, dict):
                    data.update(loaded)
            except Exception:
                # Preserve a corrupt register rather than silently overwriting it.
                backup = REGISTER_PATH.with_suffix(f".corrupt-{int(time.time())}.json")
                with contextlib.suppress(OSError):
                    REGISTER_PATH.replace(backup)
        data.setdefault("workers", {})
        data.setdefault("surfaces", {})
        data.setdefault("defects", [])
        data.setdefault("notifications", [])
        data.setdefault("ownership", {})
        yield data
        data["updated_at"] = now_iso()
        fd, temp_name = tempfile.mkstemp(prefix=".surface-defect-", dir=str(REGISTER_PATH.parent))
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as handle:
                json.dump(data, handle, indent=2, ensure_ascii=False)
                handle.write("\n")
                handle.flush()
                os.fsync(handle.fileno())
            os.chmod(temp_name, 0o600)
            os.replace(temp_name, REGISTER_PATH)
        finally:
            if os.path.exists(temp_name):
                os.unlink(temp_name)
        fcntl.flock(lock_file.fileno(), fcntl.LOCK_UN)


def read_register() -> dict[str, Any]:
    if not REGISTER_PATH.exists():
        return empty_register()
    return json.loads(REGISTER_PATH.read_text(encoding="utf-8"))


def upsert_worker(worker_id: str, **fields: Any) -> None:
    with locked() as data:
        worker = dict(data["workers"].get(worker_id, {}))
        worker.update(fields)
        worker["updated_at"] = now_iso()
        data["workers"][worker_id] = worker


def upsert_surface(surface_id: str, **fields: Any) -> None:
    with locked() as data:
        surface = dict(data["surfaces"].get(surface_id, {}))
        surface.update({key: value for key, value in fields.items() if value is not None})
        surface["surface_id"] = surface_id
        surface["updated_at"] = now_iso()
        data["surfaces"][surface_id] = surface


def add_notification(
    sender: str,
    recipients: list[str],
    message: str,
    *,
    surface: str | None = None,
    requirements: list[str] | None = None,
    workflows: list[str] | None = None,
    commit: str | None = None,
    build: str | None = None,
    kind: str = "surface.update",
) -> dict[str, Any]:
    with locked() as data:
        item = {
            "id": f"N-{len(data['notifications']) + 1:05d}",
            "at": now_iso(),
            "from": sender,
            "to": recipients,
            "kind": kind,
            "surface": surface,
            "requirements": requirements or [],
            "workflows": workflows or [],
            "commit": commit,
            "build": build,
            "message": message,
            "read_by": [],
        }
        data["notifications"].append(item)
        return item


def add_defect(
    surface: str,
    summary: str,
    *,
    severity: str = "medium",
    owner: str = "alora",
    evidence: list[str] | None = None,
    status: str = "open",
    task_id: str | None = None,
) -> dict[str, Any]:
    with locked() as data:
        item = {
            "id": f"D-{len(data['defects']) + 1:04d}",
            "surface": surface,
            "summary": summary,
            "severity": severity,
            "owner": owner,
            "status": status,
            "evidence": evidence or [],
            "task_id": task_id,
            "created_at": now_iso(),
            "updated_at": now_iso(),
            "history": [{"at": now_iso(), "status": status, "note": "created", "by": owner}],
        }
        data["defects"].append(item)
        return item


def update_defect(defect_id: str, *, status: str | None = None, owner: str | None = None, note: str = "", evidence: list[str] | None = None) -> dict[str, Any]:
    with locked() as data:
        for item in data["defects"]:
            if item.get("id") == defect_id:
                if status:
                    item["status"] = status
                if owner:
                    item["owner"] = owner
                if evidence is not None:
                    item["evidence"] = evidence
                item["updated_at"] = now_iso()
                item.setdefault("history", []).append({"at": now_iso(), "status": item.get("status"), "note": note, "by": owner or item.get("owner")})
                return item
        raise KeyError(f"unknown defect {defect_id}")


def render_markdown(data: dict[str, Any]) -> str:
    lines = [
        "# V10.1 shared surface, defect and worker coordination register",
        "",
        f"Schema: `{data.get('schema')}`  ",
        f"Updated: `{data.get('updated_at')}`  ",
        f"Live source: `{REGISTER_PATH}`",
        "",
        "## Workers",
        "",
    ]
    for worker_id, worker in sorted(data.get("workers", {}).items()):
        lines.append(f"### {worker_id}")
        lines.append("")
        lines.append(f"- Role: {worker.get('role', '-')}")
        lines.append(f"- Status: {worker.get('status', '-')}")
        if worker.get("worktree"):
            lines.append(f"- Worktree: `{worker['worktree']}`")
        if worker.get("branch"):
            lines.append(f"- Branch: `{worker['branch']}`")
        if worker.get("instance_id"):
            lines.append(f"- Instance: `{worker['instance_id']}`")
        if worker.get("focus"):
            lines.append(f"- Focus: {', '.join(worker['focus'])}")
        if worker.get("ownership"):
            lines.append(f"- Ownership: {', '.join(worker['ownership'])}")
        if worker.get("notes"):
            lines.append(f"- Notes: {worker['notes']}")
        lines.append("")
    lines += ["## Surfaces", "", "| Surface | Status | Owner | Requirements | Commit | Notes |", "| --- | --- | --- | --- | --- | --- |"]
    for surface_id, surface in sorted(data.get("surfaces", {}).items()):
        lines.append(
            "| `{}` | `{}` | {} | {} | `{}` | {} |".format(
                surface_id,
                surface.get("status", "-"),
                surface.get("owner", "-"),
                ", ".join(surface.get("requirements", [])) or "-",
                (surface.get("commit") or "-")[:12],
                str(surface.get("notes", "")).replace("|", "/").replace("\n", " "),
            )
        )
    lines += ["", "## Defects", ""]
    if not data.get("defects"):
        lines.append("No defects recorded.")
    for defect in data.get("defects", []):
        lines.append(
            f"- **{defect.get('id')}** `{defect.get('status')}` [{defect.get('severity')}] {defect.get('surface')} — {defect.get('summary')} (owner: {defect.get('owner')})"
        )
        if defect.get("evidence"):
            lines.append(f"  - evidence: {', '.join('`' + item + '`' for item in defect['evidence'])}")
    lines += ["", "## Notifications", ""]
    notifications = data.get("notifications", [])
    if not notifications:
        lines.append("No notifications recorded.")
    for note in notifications[-40:]:
        lines.append(
            f"- **{note.get('id')}** {note.get('at')} {note.get('from')} → {', '.join(note.get('to', []))} (`{note.get('kind')}`)"
            + (f" surface `{note.get('surface')}`" if note.get("surface") else "")
        )
        lines.append(f"  - {note.get('message', '')}")
        if note.get("commit"):
            lines.append(f"  - commit: `{note['commit']}`")
        if note.get("workflows"):
            lines.append(f"  - workflows: {'; '.join(note['workflows'])}")
    lines.append("")
    return "\n".join(lines)


def sync_alora_state(db_path: Path) -> list[str]:
    """Mirror ALORA SQLite surfaces and running task summary into the shared register."""
    if not db_path.exists():
        return []
    import sqlite3

    updated: list[str] = []
    conn = sqlite3.connect(f"file:{db_path}?mode=ro", uri=True)
    conn.row_factory = sqlite3.Row
    try:
        rows = conn.execute("SELECT * FROM surfaces ORDER BY surface_id").fetchall()
        with locked() as data:
            for row in rows:
                existing = dict(data["surfaces"].get(row["surface_id"], {}))
                existing.update(
                    {
                        "surface_id": row["surface_id"],
                        "status": row["status"],
                        "requirements": json.loads(row["requirement_ids_json"] or "[]"),
                        "workflows": json.loads(row["workflows_json"] or "[]"),
                        "evidence": json.loads(row["evidence_json"] or "[]"),
                        "commit": row["commit_sha"],
                        "notes": row["notes"] or "",
                        "owner": "alora",
                        "updated_by": row["updated_by"],
                        "updated_at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(row["updated_at"])),
                    }
                )
                data["surfaces"][row["surface_id"]] = existing
                updated.append(row["surface_id"])
    finally:
        conn.close()
    return updated


def main() -> int:
    global REGISTER_PATH, LOCK_PATH
    parser = argparse.ArgumentParser(description="Shared V10.1 surface, defect and worker register")
    parser.add_argument("--register", default=str(REGISTER_PATH))
    sub = parser.add_subparsers(dest="command", required=True)

    p = sub.add_parser("init")
    p.add_argument("--reset", action="store_true")
    p.set_defaults(func=cmd_init)

    p = sub.add_parser("show")
    p.add_argument("--json", action="store_true")
    p.set_defaults(func=cmd_show)

    p = sub.add_parser("worker")
    p.add_argument("worker_id")
    p.add_argument("--role")
    p.add_argument("--status")
    p.add_argument("--worktree")
    p.add_argument("--branch")
    p.add_argument("--instance-id")
    p.add_argument("--focus", nargs="*")
    p.add_argument("--ownership", nargs="*")
    p.add_argument("--notes")
    p.set_defaults(func=cmd_worker)

    p = sub.add_parser("surface")
    p.add_argument("surface_id")
    p.add_argument("--status")
    p.add_argument("--owner")
    p.add_argument("--requirements", nargs="*")
    p.add_argument("--workflows", nargs="*")
    p.add_argument("--evidence", nargs="*")
    p.add_argument("--commit")
    p.add_argument("--notes")
    p.set_defaults(func=cmd_surface)

    p = sub.add_parser("notify")
    p.add_argument("--sender", required=True)
    p.add_argument("--to", nargs="+", required=True)
    p.add_argument("--surface")
    p.add_argument("--requirements", nargs="*")
    p.add_argument("--workflows", nargs="*")
    p.add_argument("--commit")
    p.add_argument("--build")
    p.add_argument("--kind", default="surface.update")
    p.add_argument("--message", required=True)
    p.set_defaults(func=cmd_notify)

    p = sub.add_parser("defect-add")
    p.add_argument("--surface", required=True)
    p.add_argument("--summary", required=True)
    p.add_argument("--severity", default="medium")
    p.add_argument("--owner", default="alora")
    p.add_argument("--evidence", nargs="*")
    p.add_argument("--status", default="open")
    p.add_argument("--task-id")
    p.set_defaults(func=cmd_defect_add)

    p = sub.add_parser("defect-update")
    p.add_argument("defect_id")
    p.add_argument("--status")
    p.add_argument("--owner")
    p.add_argument("--note", default="")
    p.add_argument("--evidence", nargs="*")
    p.set_defaults(func=cmd_defect_update)

    p = sub.add_parser("sync-alora")
    p.add_argument("--db", default=str(Path.home() / ".local/state/9to1/alora/worker.sqlite3"))
    p.set_defaults(func=cmd_sync_alora)

    p = sub.add_parser("snapshot")
    p.add_argument("--json-out", default="docs/development/v10.1/SURFACE-DEFECT-REGISTER.json")
    p.add_argument("--md-out", default="docs/development/v10.1/SURFACE-DEFECT-REGISTER.md")
    p.set_defaults(func=cmd_snapshot)

    args = parser.parse_args()
    REGISTER_PATH = Path(args.register).expanduser().resolve()
    LOCK_PATH = REGISTER_PATH.with_suffix(".lock")
    return int(args.func(args))


def cmd_init(args: argparse.Namespace) -> int:
    with locked() as data:
        if args.reset:
            for key in ("workers", "surfaces", "defects", "notifications", "ownership"):
                data[key] = [] if key in ("defects", "notifications") else {}
    print(f"Coordination register ready at {REGISTER_PATH}")
    return 0


def cmd_show(args: argparse.Namespace) -> int:
    data = read_register()
    if args.json:
        print(json.dumps(data, indent=2, ensure_ascii=False))
    else:
        print(render_markdown(data), end="")
    return 0


def cmd_worker(args: argparse.Namespace) -> int:
    with locked() as data:
        worker = dict(data["workers"].get(args.worker_id, {}))
        for key in ("role", "status", "worktree", "branch", "instance_id", "notes"):
            value = getattr(args, key)
            if value is not None:
                worker[key] = value
        if args.focus is not None:
            worker["focus"] = args.focus
        if args.ownership is not None:
            worker["ownership"] = args.ownership
        worker["updated_at"] = now_iso()
        data["workers"][args.worker_id] = worker
    print(f"worker {args.worker_id} updated")
    return 0


def cmd_surface(args: argparse.Namespace) -> int:
    upsert_surface(
        args.surface_id,
        status=args.status,
        owner=args.owner,
        requirements=args.requirements,
        workflows=args.workflows,
        evidence=args.evidence,
        commit=args.commit,
        notes=args.notes,
        updated_by=args.owner or "coordination",
    )
    print(f"surface {args.surface_id} updated")
    return 0


def cmd_notify(args: argparse.Namespace) -> int:
    item = add_notification(
        args.sender, args.to, args.message,
        surface=args.surface, requirements=args.requirements, workflows=args.workflows,
        commit=args.commit, build=args.build, kind=args.kind,
    )
    print(f"notification {item['id']} recorded")
    return 0


def cmd_defect_add(args: argparse.Namespace) -> int:
    item = add_defect(
        args.surface, args.summary, severity=args.severity, owner=args.owner,
        evidence=args.evidence, status=args.status, task_id=args.task_id,
    )
    print(f"defect {item['id']} recorded")
    return 0


def cmd_defect_update(args: argparse.Namespace) -> int:
    item = update_defect(args.defect_id, status=args.status, owner=args.owner, note=args.note, evidence=args.evidence)
    print(f"defect {item['id']} updated to {item['status']}")
    return 0


def cmd_sync_alora(args: argparse.Namespace) -> int:
    updated = sync_alora_state(Path(args.db).expanduser())
    print(f"synced {len(updated)} ALORA surfaces: {', '.join(updated) if updated else '(none)'}")
    return 0


def cmd_snapshot(args: argparse.Namespace) -> int:
    data = read_register()
    json_out = Path(args.json_out)
    md_out = Path(args.md_out)
    json_out.parent.mkdir(parents=True, exist_ok=True)
    md_out.parent.mkdir(parents=True, exist_ok=True)
    json_out.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    md_out.write_text(render_markdown(data), encoding="utf-8")
    print(f"snapshot written to {json_out} and {md_out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
