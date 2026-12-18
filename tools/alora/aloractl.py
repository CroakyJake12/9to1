#!/usr/bin/env python3
"""Operator CLI for the durable independent ALORA worker."""

from __future__ import annotations

import argparse
import json
import os
import sqlite3
import subprocess
import sys
import time
import uuid
from pathlib import Path
from typing import Any

from alora_worker import (
    BASE_BRANCH,
    DB_PATH,
    EVIDENCE_ROOT,
    MODEL,
    REPO,
    STATE_DIR,
    SURFACE_STATES,
    WORKTREE,
    api_json,
    checkpoint,
    db,
    event,
    git,
    init_db,
    meta_value,
    now,
)


def initial_surfaces() -> list[dict[str, Any]]:
    return [
        {
            "surface_id": "files.sharing",
            "status": "awaiting_ui_ux_acceptance",
            "requirement_ids": ["V10-ADD-019", "V10-ADD-020", "V10-ADD-038"],
            "workflows": [
                "Open Files -> Boards, create or select a folder, open Details and the V10 access panel.",
                "Grant viewer/editor to user:second@example.com and confirm Guardian grant status.",
                "Revoke the latest grant and confirm the UI reports revoked.",
                "Confirm multi-principal canonical search results after grant and after revoke.",
            ],
            "notes": "Existing lead UI evidence is recorded in docs/development/v10.1/evidence/product-haven-files-sharing; ALORA independent visual acceptance is pending.",
        },
        {
            "surface_id": "files.search",
            "status": "awaiting_ui_ux_acceptance",
            "requirement_ids": ["V10-ADD-019"],
            "workflows": [
                "Open Files, use canonical search, open an exact anchor and inspect the result panel.",
            ],
            "notes": "Existing lead UI evidence is recorded; ALORA independent visual acceptance is pending.",
        },
        {
            "surface_id": "files.lifecycle",
            "status": "awaiting_ui_ux_acceptance",
            "requirement_ids": ["V10-ADD-020", "V10-ADD-038"],
            "workflows": [
                "Exercise Trash, Restore, Move to Trash and Delete permanently through visible controls.",
            ],
            "notes": "Existing lead UI evidence is recorded; ALORA independent visual acceptance is pending.",
        },
    ]


def coordination(*args: Any) -> str:
    script = REPO / "tools/v10.1/worker_coordination.py"
    try:
        result = subprocess.run(
            [sys.executable, str(script), *[str(item) for item in args]],
            cwd=str(REPO), text=True, capture_output=True, timeout=40,
        )
        return (result.stdout or result.stderr or "").strip()
    except Exception as exc:
        return f"coordination error: {exc}"


def command_init(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    base = git(["rev-parse", BASE_BRANCH]).stdout.strip()
    for surface in initial_surfaces():
        existing = conn.execute("SELECT 1 FROM surfaces WHERE surface_id=?", (surface["surface_id"],)).fetchone()
        if existing and not args.reset_surfaces:
            continue
        conn.execute(
            """INSERT INTO surfaces(surface_id, status, requirement_ids_json, commit_sha, workflows_json, evidence_json, notes, updated_at, updated_by)
               VALUES (?,?,?,?,?,?,?,?, 'lead')
               ON CONFLICT(surface_id) DO UPDATE SET
                 status=excluded.status, requirement_ids_json=excluded.requirement_ids_json,
                 commit_sha=excluded.commit_sha, workflows_json=excluded.workflows_json,
                 evidence_json=excluded.evidence_json, notes=excluded.notes,
                 updated_at=excluded.updated_at, updated_by='lead'""",
            (
                surface["surface_id"], surface["status"], json.dumps(surface["requirement_ids"]), base,
                json.dumps(surface["workflows"]), "[]", surface["notes"], now(),
            ),
        )
    conn.commit()
    coordination("sync-alora", "--db", str(DB_PATH))
    print(f"ALORA state ready at {DB_PATH}")
    print(f"Surfaces:")
    for row in conn.execute("SELECT surface_id, status, updated_by FROM surfaces ORDER BY surface_id"):
        print(f"  {row['surface_id']}: {row['status']} ({row['updated_by']})")
    conn.close()
    return 0


def command_enqueue(args: argparse.Namespace) -> int:
    prompt = args.prompt or ""
    if args.prompt_file:
        prompt = Path(args.prompt_file).read_text(encoding="utf-8")
    if not prompt.strip():
        print("error: --prompt or --prompt-file is required", file=sys.stderr)
        return 2
    task_id = args.task_id or uuid.uuid4().hex[:12]
    branch = f"alora/task-{task_id}"
    conn = db()
    init_db(conn)
    if conn.execute("SELECT 1 FROM tasks WHERE id=?", (task_id,)).fetchone():
        print(f"error: task {task_id} already exists", file=sys.stderr)
        return 2
    requirements = args.requirements or []
    workflows = args.workflows or []
    conn.execute(
        """INSERT INTO tasks(id, title, surface, requirements_json, prompt, workflows_json, state, created_at, updated_at, branch, worktree)
           VALUES (?,?,?,?,?,?, 'queued', ?,?,?,?)""",
        (
            task_id, args.title, args.surface, json.dumps(requirements), prompt,
            json.dumps(workflows), now(), now(), branch, str(WORKTREE),
        ),
    )
    conn.commit()
    event(conn, task_id, "task.queued", "ALORA notified of surface work", {"surface": args.surface, "requirements": requirements, "workflows": workflows})
    base = git(["rev-parse", "HEAD"]).stdout.strip()
    coordination("sync-alora", "--db", str(DB_PATH))
    coordination(
        "notify", "--sender", "deepseek", "--to", "gemini", "alora",
        "--surface", args.surface or "", "--requirements", *requirements, "--workflows", *workflows,
        "--commit", base, "--build", "source base; isolated task build follows",
        "--kind", "task.assigned", "--message", f"ALORA assigned {task_id}: {args.title}",
    )
    print(f"ALORA notified. Task queued: {task_id}")
    print(f"  title: {args.title}")
    print(f"  surface: {args.surface or '(unspecified)'}")
    print(f"  requirements: {', '.join(requirements) if requirements else '(none)'}")
    print(f"  branch: {branch}")
    print(f"  evidence: {EVIDENCE_ROOT}/{task_id}")
    print("Worker service: alora-worker.service (polling automatically)")
    conn.close()
    return 0


def command_list(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    where = "" if args.all else "WHERE state NOT IN ('completed','cancelled')"
    rows = conn.execute(f"SELECT * FROM tasks {where} ORDER BY created_at DESC").fetchall()
    if args.json:
        print(json.dumps([dict(row) for row in rows], indent=2))
        conn.close()
        return 0
    if not rows:
        print("No tasks." if args.all else "No active tasks. Use --all.")
        conn.close()
        return 0
    for row in rows:
        step = row["step"] or 0
        meta = {}
        try:
            meta = json.loads(row["metadata_json"] or "{}")
        except Exception:
            pass
        progress = meta.get("progress", {}).get("note", "")
        print(f"{row['id']}  {row['state']:<18} step={step:<3} {row['surface'] or '-':<20} {row['title']}")
        if progress:
            print(f"   progress: {progress}")
        if row["result_summary"]:
            print(f"   result: {row['result_summary'][:200]}")
    conn.close()
    return 0


def command_show(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    task = conn.execute("SELECT * FROM tasks WHERE id=?", (args.task_id,)).fetchone()
    if not task:
        print(f"error: unknown task {args.task_id}", file=sys.stderr)
        return 2
    messages = conn.execute("SELECT * FROM messages WHERE task_id=? ORDER BY seq", (args.task_id,)).fetchall()
    events = conn.execute("SELECT * FROM events WHERE task_id=? ORDER BY id DESC LIMIT 20", (args.task_id,)).fetchall()
    checkpoints = conn.execute("SELECT * FROM checkpoints WHERE task_id=? ORDER BY id DESC LIMIT 20", (args.task_id,)).fetchall()
    tool_calls = conn.execute("SELECT * FROM tool_calls WHERE task_id=? ORDER BY created_at DESC LIMIT 20", (args.task_id,)).fetchall()
    feedback = conn.execute("SELECT * FROM feedback WHERE task_id=? ORDER BY id", (args.task_id,)).fetchall()
    if args.json:
        print(json.dumps(
            {
                "task": dict(task),
                "message_count": len(messages),
                "events": [dict(row) for row in events],
                "checkpoints": [dict(row) for row in checkpoints],
                "tool_calls": [dict(row) for row in tool_calls],
                "feedback": [dict(row) for row in feedback],
            },
            indent=2,
            default=str,
        ))
        conn.close()
        return 0
    print(f"Task {task['id']}: {task['title']}")
    print(f"  state: {task['state']}  step={task['step']}  acceptance={task['acceptance_decision'] or '-'}")
    print(f"  surface: {task['surface'] or '-'}  requirements={task['requirements_json']}")
    print(f"  branch: {task['branch']}  commit={task['commit_sha'] or '-'}  integration={task['integration_state']}")
    print(f"  worktree: {task['worktree']}")
    print(f"  base: {task['base_commit'] or '-'}")
    print(f"  result: {task['result_summary'] or '-'}")
    if task["last_error"]:
        print(f"  last_error: {task['last_error']}")
    meta = {}
    try:
        meta = json.loads(task["metadata_json"] or "{}")
    except Exception:
        pass
    if meta.get("progress"):
        print(f"  progress: {json.dumps(meta['progress'], ensure_ascii=False)}")
    if meta.get("escalations"):
        print("  escalations:")
        for item in meta["escalations"]:
            print(f"    - blocking={item.get('blocking')}: {item.get('summary')}")
    print(f"  messages: {len(messages)} (active={sum(1 for m in messages if m['active'])})")
    print(f"  evidence: {EVIDENCE_ROOT}/{task['id']}")
    print("Recent events:")
    for row in reversed(events[:10]):
        print(f"  {time.strftime('%H:%M:%S', time.gmtime(row['at']))} {row['type']}: {row['message'][:250]}")
    if checkpoints:
        print("Recent checkpoints:")
        for row in reversed(checkpoints[:5]):
            print(f"  {time.strftime('%H:%M:%S', time.gmtime(row['at']))} {row['note'] or ''} step={row['step']}")
    if tool_calls:
        print("Recent tool calls:")
        for row in reversed(tool_calls[:8]):
            print(f"  {row['name']} status={row['status']} {row['id']}")
    if feedback:
        print("Feedback:")
        for row in feedback:
            print(f"  {row['decision'] or 'comment'} by {row['actor']}: {row['comment']}")
    conn.close()
    return 0


def command_status(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    counts = {row["state"]: row["count"] for row in conn.execute("SELECT state, COUNT(*) AS count FROM tasks GROUP BY state")}
    surfaces = [dict(row) for row in conn.execute("SELECT * FROM surfaces ORDER BY surface_id")]
    running = conn.execute("SELECT id, title, step, updated_at, metadata_json FROM tasks WHERE state='running'").fetchall()
    model_loaded = False
    model_detail = "unreachable"
    try:
        status, payload = api_json("GET", "/models", timeout=15)
        ids = [item.get("id") for item in payload.get("data", [])] if status == 200 else []
        model_loaded = MODEL in ids
        model_detail = f"HTTP {status}, loaded={model_loaded}, models={ids}"
    except Exception as exc:
        model_detail = f"{type(exc).__name__}: {exc}"
    heartbeat_raw = meta_value(conn, "heartbeat_at")
    try:
        heartbeat_age = round(now() - float(heartbeat_raw), 1) if heartbeat_raw else None
    except (TypeError, ValueError):
        heartbeat_age = None
    result = {
        "worker_state_dir": str(STATE_DIR),
        "db": str(DB_PATH),
        "worker_instance_id": meta_value(conn, "instance_id"),
        "worker_pid": meta_value(conn, "worker_pid"),
        "heartbeat_age_s": heartbeat_age,
        "worktree": str(WORKTREE),
        "model": MODEL,
        "model_detail": model_detail,
        "counts": counts,
        "running": [
            {
                "id": row["id"], "title": row["title"], "step": row["step"],
                "updated_age_s": round(now() - row["updated_at"], 1),
                "progress": (json.loads(row["metadata_json"] or "{}").get("progress") or {}),
            }
            for row in running
        ],
        "surfaces": [
            {
                "surface": row["surface_id"], "status": row["status"], "updated_by": row["updated_by"],
                "requirements": json.loads(row["requirement_ids_json"] or "[]"),
                "commit": row["commit_sha"], "notes": row["notes"],
            }
            for row in surfaces
        ],
    }
    if args.json:
        print(json.dumps(result, indent=2))
    else:
        print(f"ALORA worker state: {DB_PATH}")
        print(f"Instance: {result['worker_instance_id']}  pid={result['worker_pid']}  heartbeat_age={result['heartbeat_age_s']}s")
        print(f"Model: {MODEL} ({model_detail})")
        print(f"Worktree: {WORKTREE}")
        print(f"Task counts: {counts or '{}'}")
        if not running:
            print("Running: none")
        for row in result["running"]:
            print(f"Running: {row['id']} step={row['step']} last_update={row['updated_age_s']}s ago {row['title']}")
            if row["progress"]:
                print(f"  progress: {json.dumps(row['progress'], ensure_ascii=False)}")
        print("Surfaces:")
        for row in result["surfaces"]:
            print(f"  {row['surface']}: {row['status']} (by {row['updated_by']}, {row['requirements']})")
            print(f"    {row['notes']}")
    conn.close()
    return 0


def command_surfaces(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    rows = conn.execute("SELECT * FROM surfaces ORDER BY surface_id").fetchall()
    if args.json:
        print(json.dumps([dict(row) for row in rows], indent=2))
    else:
        for row in rows:
            print(f"{row['surface_id']}: {row['status']}  by={row['updated_by']}  commit={row['commit_sha'] or '-'}")
            print(f"  requirements: {', '.join(json.loads(row['requirement_ids_json'] or '[]')) or '-'}")
            print(f"  evidence: {', '.join(json.loads(row['evidence_json'] or '[]')) or '-'}")
            print(f"  notes: {row['notes']}")
    conn.close()
    return 0


def command_set_surface(args: argparse.Namespace) -> int:
    if args.state not in SURFACE_STATES:
        print(f"error: state must be one of {', '.join(SURFACE_STATES)}", file=sys.stderr)
        return 2
    conn = db()
    init_db(conn)
    existing = conn.execute("SELECT * FROM surfaces WHERE surface_id=?", (args.surface,)).fetchone()
    requirements = args.requirement_ids if args.requirement_ids is not None else (json.loads(existing["requirement_ids_json"]) if existing else [])
    workflows = args.workflows if args.workflows is not None else (json.loads(existing["workflows_json"]) if existing else [])
    evidence = args.evidence if args.evidence is not None else (json.loads(existing["evidence_json"]) if existing else [])
    conn.execute(
        """INSERT INTO surfaces(surface_id, status, requirement_ids_json, commit_sha, workflows_json, evidence_json, notes, updated_at, updated_by)
           VALUES (?,?,?,?,?,?,?,?, 'lead')
           ON CONFLICT(surface_id) DO UPDATE SET
             status=excluded.status, requirement_ids_json=excluded.requirement_ids_json,
             commit_sha=excluded.commit_sha, workflows_json=excluded.workflows_json,
             evidence_json=excluded.evidence_json, notes=excluded.notes,
             updated_at=excluded.updated_at, updated_by='lead'""",
        (args.surface, args.state, json.dumps(requirements), args.commit_sha or (existing["commit_sha"] if existing else None), json.dumps(workflows), json.dumps(evidence), args.notes or "", now()),
    )
    conn.commit()
    event(conn, None, "surface.lead", f"{args.surface} -> {args.state}", {"notes": args.notes or "", "updated_by": "lead"})
    print(f"surface {args.surface} recorded as {args.state}")
    conn.close()
    return 0


def command_feedback(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    task = conn.execute("SELECT * FROM tasks WHERE id=?", (args.task_id,)).fetchone()
    if not task:
        print(f"error: unknown task {args.task_id}", file=sys.stderr)
        return 2
    conn.execute(
        "INSERT INTO feedback(task_id, at, decision, comment, actor, delivered) VALUES (?,?,?,?,?,0)",
        (args.task_id, now(), args.decision, args.comment, args.actor),
    )
    conn.commit()
    event(conn, args.task_id, "feedback", args.comment, {"decision": args.decision, "actor": args.actor})
    print(f"feedback recorded for {args.task_id}")
    conn.close()
    return 0


def command_resume(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    task = conn.execute("SELECT * FROM tasks WHERE id=?", (args.task_id,)).fetchone()
    if not task:
        print(f"error: unknown task {args.task_id}", file=sys.stderr)
        return 2
    if task["state"] not in {"needs_lead", "awaiting_feedback", "paused"}:
        print(f"error: task {args.task_id} is {task['state']}; only needs_lead/awaiting_feedback/paused can resume", file=sys.stderr)
        return 2
    conn.execute("UPDATE tasks SET state='running', last_error=NULL, updated_at=? WHERE id=?", (now(), args.task_id))
    conn.commit()
    event(conn, args.task_id, "task.resumed", "Lead resumed the persisted ALORA task", {"step": task["step"]})
    print(f"task {args.task_id} resumed from step {task['step']}")
    conn.close()
    return 0


def command_integrate(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    task = conn.execute("SELECT * FROM tasks WHERE id=?", (args.task_id,)).fetchone()
    if not task:
        print(f"error: unknown task {args.task_id}", file=sys.stderr)
        return 2
    problems = []
    if task["state"] != "completed":
        problems.append(f"task state is {task['state']}, expected completed")
    if task["acceptance_decision"] != "accepted":
        problems.append(f"acceptance decision is {task['acceptance_decision']}, expected accepted")
    if task["integration_state"] == "integrated":
        problems.append("task is already integrated")
    if not task["branch"] or not task["commit_sha"]:
        problems.append("task has no branch/commit")
    if task["surface"]:
        surface = conn.execute("SELECT * FROM surfaces WHERE surface_id=?", (task["surface"],)).fetchone()
        if not surface:
            problems.append(f"surface {task['surface']} has no recorded status")
        elif surface["status"] != "accepted":
            problems.append(f"surface {task['surface']} status is {surface['status']}, expected accepted")
    if problems:
        for problem in problems:
            print(f"error: {problem}", file=sys.stderr)
        conn.close()
        return 2

    current_branch = git(["branch", "--show-current"]).stdout.strip()
    if current_branch != BASE_BRANCH:
        print(f"error: main checkout is on {current_branch}, expected {BASE_BRANCH}", file=sys.stderr)
        conn.close()
        return 2
    dirty = git(["status", "--porcelain"]).stdout.strip()
    if dirty:
        print("error: main checkout has uncommitted changes; integration requires a clean tree", file=sys.stderr)
        print(dirty[:2000], file=sys.stderr)
        conn.close()
        return 2
    head = git(["rev-parse", "HEAD"]).stdout.strip()
    branch_ref = task["branch"]
    merge_base = git(["merge-base", "HEAD", branch_ref]).stdout.strip()
    if merge_base != head:
        print(f"error: main HEAD {head[:12]} is not an ancestor of {branch_ref}; controlled fast-forward integration refused", file=sys.stderr)
        print("Rebase the ALORA branch onto current main, re-run acceptance, and then integrate.", file=sys.stderr)
        conn.close()
        return 2
    commits = git(["log", "--oneline", f"{head}..{branch_ref}"]).stdout.strip()
    print(f"Controlled integration plan for task {task['id']}")
    print(f"  branch: {branch_ref}")
    print(f"  main: {BASE_BRANCH} at {head[:12]}")
    print(f"  commits to integrate:\n{commits or '  (none)'}")
    if not args.apply:
        print("Dry run. Re-run with --apply to fast-forward the main branch.")
        conn.close()
        return 0
    merge = git(["merge", "--ff-only", branch_ref], timeout=600)
    if merge.returncode != 0:
        print(f"error: fast-forward integration failed: {merge.stderr.strip() or merge.stdout.strip()}", file=sys.stderr)
        conn.close()
        return 2
    new_head = git(["rev-parse", "HEAD"]).stdout.strip()
    conn.execute(
        "UPDATE tasks SET integration_state='integrated', updated_at=? WHERE id=?",
        (now(), task["id"]),
    )
    conn.commit()
    event(conn, task["id"], "task.integrated", f"Fast-forward integrated into {BASE_BRANCH} at {new_head}", {"from": head, "to": new_head, "branch": branch_ref})
    coordination("sync-alora", "--db", str(DB_PATH))
    if task["surface"]:
        surface = conn.execute("SELECT * FROM surfaces WHERE surface_id=?", (task["surface"],)).fetchone()
        if surface and surface["status"] == "accepted":
            coordination(
                "surface", task["surface"], "--status", "accepted", "--owner", "alora",
                "--requirements", *json.loads(surface["requirement_ids_json"] or "[]"),
                "--workflows", *json.loads(surface["workflows_json"] or "[]"),
                "--evidence", *json.loads(surface["evidence_json"] or "[]"),
                "--commit", new_head,
                "--notes", f"Integrated by lead at {new_head}; {surface['notes']}",
            )
    coordination(
        "notify", "--sender", "deepseek", "--to", "gemini", "alora",
        "--surface", task["surface"] or "", "--commit", new_head, "--kind", "task.integrated",
        "--message", f"Lead integrated ALORA branch {branch_ref} into {BASE_BRANCH} at {new_head}",
    )
    print(f"Integrated {branch_ref} into {BASE_BRANCH} at {new_head}")
    conn.close()
    return 0


def command_tell(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    task = conn.execute("SELECT * FROM tasks WHERE id=?", (args.task_id,)).fetchone()
    if not task:
        print(f"error: unknown task {args.task_id}", file=sys.stderr)
        conn.close()
        return 2
    message = args.message.strip()
    if not message:
        print("error: message is required", file=sys.stderr)
        conn.close()
        return 2
    seq = conn.execute("SELECT COALESCE(MAX(seq), 0) + 1 FROM messages WHERE task_id=?", (args.task_id,)).fetchone()[0]
    conn.execute(
        "INSERT INTO messages(task_id, seq, role, content, active, created_at) VALUES (?,?, 'user', ?, 1, ?)",
        (args.task_id, seq, "[Lead coordination update]\n" + message, now()),
    )
    conn.execute(
        "INSERT INTO events(task_id, at, type, message, data_json) VALUES (?,?,?,?,?)",
        (args.task_id, now(), "lead.tell", message, json.dumps({"seq": seq, "actor": args.actor})),
    )
    conn.commit()
    print(f"message delivered to {args.task_id} at conversation seq {seq}")
    conn.close()
    return 0


def command_health(args: argparse.Namespace) -> int:
    conn = db()
    init_db(conn)
    running = conn.execute("SELECT COUNT(*) FROM tasks WHERE state='running'").fetchone()[0]
    queued = conn.execute("SELECT COUNT(*) FROM tasks WHERE state='queued'").fetchone()[0]
    last_event = conn.execute("SELECT at, type, message FROM events ORDER BY id DESC LIMIT 1").fetchone()
    print(json.dumps({
        "db": str(DB_PATH),
        "running": running,
        "queued": queued,
        "last_event": dict(last_event) if last_event else None,
        "time": now(),
    }, indent=2))
    conn.close()
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Operate the durable independent ALORA worker")
    sub = parser.add_subparsers(dest="command", required=True)

    p = sub.add_parser("init", help="Initialise SQLite state and initial surface statuses")
    p.add_argument("--reset-surfaces", action="store_true")
    p.set_defaults(func=command_init)

    p = sub.add_parser("enqueue", help="Notify ALORA and queue a new independent task")
    p.add_argument("--task-id")
    p.add_argument("--title", required=True)
    p.add_argument("--surface")
    p.add_argument("--requirements", nargs="*", default=[])
    p.add_argument("--workflows", nargs="*", default=[])
    p.add_argument("--prompt")
    p.add_argument("--prompt-file")
    p.set_defaults(func=command_enqueue)

    p = sub.add_parser("list", help="List active tasks")
    p.add_argument("--all", action="store_true")
    p.add_argument("--json", action="store_true")
    p.set_defaults(func=command_list)

    p = sub.add_parser("show", help="Show a task, checkpoints, events and recent tools")
    p.add_argument("task_id")
    p.add_argument("--json", action="store_true")
    p.set_defaults(func=command_show)

    p = sub.add_parser("status", help="Show worker, model, task and surface status")
    p.add_argument("--json", action="store_true")
    p.set_defaults(func=command_status)

    p = sub.add_parser("surfaces", help="List separate surface acceptance statuses")
    p.add_argument("--json", action="store_true")
    p.set_defaults(func=command_surfaces)

    p = sub.add_parser("set-surface", help="Set a surface status (lead)")
    p.add_argument("surface")
    p.add_argument("state")
    p.add_argument("--notes", default="")
    p.add_argument("--requirement-ids", nargs="*", default=None)
    p.add_argument("--workflows", nargs="*", default=None)
    p.add_argument("--evidence", nargs="*", default=None)
    p.add_argument("--commit-sha")
    p.set_defaults(func=command_set_surface)

    p = sub.add_parser("feedback", help="Record acceptance feedback for a task")
    p.add_argument("task_id")
    p.add_argument("--decision", choices=["accepted", "changes_required"], required=True)
    p.add_argument("--comment", required=True)
    p.add_argument("--actor", default="lead")
    p.set_defaults(func=command_feedback)

    p = sub.add_parser("tell", help="Deliver a durable lead coordination message into a task conversation")
    p.add_argument("task_id")
    p.add_argument("--message", required=True)
    p.add_argument("--actor", default="lead")
    p.set_defaults(func=command_tell)

    p = sub.add_parser("resume", help="Resume a task handed to the lead")
    p.add_argument("task_id")
    p.set_defaults(func=command_resume)

    p = sub.add_parser("integrate", help="Controlled fast-forward integration after acceptance")
    p.add_argument("task_id")
    p.add_argument("--apply", action="store_true")
    p.set_defaults(func=command_integrate)

    p = sub.add_parser("health", help="Minimal health snapshot")
    p.set_defaults(func=command_health)
    return parser


def main() -> int:
    parser = build_parser()
    args = parser.parse_args()
    return int(args.func(args))


if __name__ == "__main__":
    raise SystemExit(main())
