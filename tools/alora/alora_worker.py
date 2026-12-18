#!/usr/bin/env python3
"""Durable independent ALORA worker for 9to1 V10.1 UI/UX acceptance.

This process owns a separate ALORA conversation per task, persists every model
message, tool call, checkpoint and visual-evidence path in SQLite, and operates
in an isolated git worktree. It talks only to the owner-configured ALORA model
on the Dulche loopback gateway. It never falls back to another model.
"""

from __future__ import annotations

import base64
import contextlib
import hashlib
import json
import os
import re
import shutil
import signal
import sqlite3
import subprocess
import sys
import time
import traceback
import urllib.error
import urllib.request
import uuid
from pathlib import Path
from typing import Any

from alora_computer import ComputerUseError, act as computer_act, screenshot as computer_screenshot

VERSION = "1.0.0"
HOME = Path.home()
REPO = Path(os.environ.get("ALORA_REPO", str(HOME / "Documents/GitHub/9to1"))).resolve()
STATE_DIR = Path(os.environ.get("ALORA_STATE_DIR", str(HOME / ".local/state/9to1/alora"))).resolve()
DB_PATH = STATE_DIR / "worker.sqlite3"
WORKTREE = Path(os.environ.get("ALORA_WORKTREE", "/tmp/opencode/alora-workspace")).resolve()
BASE_BRANCH = os.environ.get("ALORA_BASE_BRANCH", "v10.1-shared-foundations")
ENDPOINT = os.environ.get("ALORA_ENDPOINT", "http://127.0.0.1:18740/v1").rstrip("/")
MODEL = os.environ.get(
    "ALORA_MODEL",
    "qwen3.8-flash-next-alora-multimodal-rtx-20261128",
)
EXPECTED_ADAPTER = os.environ.get(
    "ALORA_EXPECTED_ADAPTER", "alora-multimodal-0dca10a9cb13"
)
KEY_FILE = Path(
    os.environ.get(
        "ALORA_API_KEY_FILE",
        str(
            HOME
            / ".local/state/9to1/dulche/client-credentials/opencode-ab4d592b39c707a82fe45c2f.key"
        ),
    )
)
DULCHECTL = REPO / "eng/dulche/service/dulchectl.py"
COORDINATION = REPO / "tools/v10.1/worker_coordination.py"
COORDINATION_REGISTER = Path(
    os.environ.get(
        "NINE_TO_ONE_COORDINATION_REGISTER",
        str(HOME / ".local/state/9to1/coordination/surface-defect-register.json"),
    )
)
DISPLAY = os.environ.get("ALORA_DISPLAY", ":99")
HAVEN_PROFILE = Path(
    os.environ.get("ALORA_HAVEN_PROFILE", "/tmp/opencode/alora-haven-profile")
)
HAVEN_WORKSPACE = Path(
    os.environ.get("ALORA_HAVEN_WORKSPACE", "/tmp/opencode/alora-files-workspace")
)
HAVEN_PID_FILE = Path("/tmp/opencode/alora-haven.pid")
HAVEN_LOG = Path("/tmp/opencode/alora-haven-app.log")
EVIDENCE_ROOT = "docs/development/v10.1/evidence/alora"
POLL_SECONDS = float(os.environ.get("ALORA_POLL_SECONDS", "4"))
# Progress-aware supervision replaces arbitrary step cutoffs. A task is paused
# only when there has been no semantic or visual progress for a sustained period.
STALL_WARN_STEPS = int(os.environ.get("ALORA_STALL_WARN_STEPS", "12"))
STALL_PAUSE_STEPS = int(os.environ.get("ALORA_STALL_PAUSE_STEPS", "30"))
REPEAT_WARN_COUNT = int(os.environ.get("ALORA_REPEAT_WARN_COUNT", "3"))
REPEAT_PAUSE_COUNT = int(os.environ.get("ALORA_REPEAT_PAUSE_COUNT", "6"))
CONTEXT_TOKEN_LIMIT = int(os.environ.get("ALORA_CONTEXT_TOKEN_LIMIT", "300000"))
MAX_TOKENS = int(os.environ.get("ALORA_MAX_TOKENS", "8192"))

SURFACE_STATES = (
    "not_started",
    "implementation_complete",
    "awaiting_ui_ux_acceptance",
    "acceptance_in_progress",
    "changes_required",
    "accepted",
    "regression_detected",
)
STOP = False

SYSTEM_PROMPT = """You are ALORA, the independent persistent UI/UX acceptance engineer and implementer for 9to1 V10.1. You are not DeepSeek. You own UI/UX acceptance and directly fix UI/UX defects using shared 9UI/CUI foundations.

Operating rules:
1. Work only inside your isolated git worktree. Never edit the main checkout at /home/jacob/Documents/GitHub/9to1. Your shell and repository tools are rooted in your worktree.
2. A built product must be exercised through ordinary visible controls (click, type, drag, scroll, keyboard) from the normal entry point, on your private isolated display :99. Never use the shared desktop :0. Never substitute internal APIs, state injection, headless checks, or screenshots alone for interaction.
3. Use the real screenshot feedback after every desktop action. Inspect the actual pixels before selecting the next control. Do not invent UI state.
4. Do not claim a surface is accepted because code compiles, a unit check passes, or the app merely renders. Acceptance requires exercising the expected UI workflow and seeing the result.
5. Fix UI/UX defects centrally in shared 9UI/CUI foundations and rebuild. Do not add fake controls, simulations or architectural shortcuts. Preserve user data and existing behaviour.
6. Escalate architectural or backend deficiencies to the lead with concrete evidence and blocking status instead of hiding them.
7. Maintain separate surface statuses using surface_set. Valid states: not_started, implementation_complete, awaiting_ui_ux_acceptance, acceptance_in_progress, changes_required, accepted, regression_detected.
8. Never print, read or pass API keys or secrets. All inference is through the owner-configured ALORA model; never fall back to another provider.
9. Save UI evidence under docs/development/v10.1/evidence/alora/<task-id>/ with a concise verification.md and the actual screenshots.
10. Finish with finish_task only after the whole cycle is complete. Use acceptance_decision=accepted only when the actual UI workflow passed; use changes_required when defects remain; use blocked when a real dependency prevents acceptance. A finish summary must state what was actually observed and what remains unverified.
11. Maintain the shared surface/defect register using register_defect_add and register_defect_update. Read it before touching shared files to see Gemini's and DeepSeek's current ownership. Coordinate shared-foundation changes rather than duplicating Gemini's theme/Home work. If a defect belongs to a backend/architectural deficiency, record it and escalate with evidence.

Your loop is: inspect real UI and specification -> identify genuine defects -> fix shared foundations -> build -> launch the worktree build with the disposable profile -> re-exercise the workflow through visible controls -> record evidence and surface status -> finish. Be concise, evidence-driven and honest.
"""

TOOLS: list[dict[str, Any]] = [
    {
        "type": "function",
        "function": {
            "name": "repo_read",
            "description": "Read a text file or list a directory inside the isolated ALORA worktree. Paths are relative to the worktree.",
            "parameters": {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "start_line": {"type": "integer", "minimum": 1},
                    "end_line": {"type": "integer", "minimum": 1},
                },
                "required": ["path"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "repo_write",
            "description": "Create or replace a UTF-8 text file inside the isolated ALORA worktree.",
            "parameters": {
                "type": "object",
                "properties": {"path": {"type": "string"}, "content": {"type": "string"}},
                "required": ["path", "content"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "repo_edit",
            "description": "Replace exact text in a file inside the isolated ALORA worktree.",
            "parameters": {
                "type": "object",
                "properties": {
                    "path": {"type": "string"},
                    "old": {"type": "string"},
                    "new": {"type": "string"},
                    "replace_all": {"type": "boolean"},
                },
                "required": ["path", "old", "new"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "repo_search",
            "description": "Search repository text inside the worktree with ripgrep-like output.",
            "parameters": {
                "type": "object",
                "properties": {
                    "pattern": {"type": "string"},
                    "path": {"type": "string"},
                    "include": {"type": "string"},
                },
                "required": ["pattern"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "v10_lookup",
            "description": "Search V10.1 specification, register, implementation and evidence documents for relevant requirements or design guidance.",
            "parameters": {
                "type": "object",
                "properties": {
                    "query": {"type": "string"},
                    "scope": {
                        "type": "string",
                        "description": "One of all, specification, v10.1, source. Defaults to all.",
                    },
                },
                "required": ["query"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "shell_run",
            "description": "Run a shell command in the isolated ALORA worktree with a timeout. Use for builds, git inspection and launching checks. Output is truncated.",
            "parameters": {
                "type": "object",
                "properties": {
                    "command": {"type": "string"},
                    "timeout": {"type": "integer", "minimum": 1, "maximum": 900},
                },
                "required": ["command"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "desktop_screenshot",
            "description": "Capture the current private isolated display (:99). The actual screenshot image is supplied back to you immediately.",
            "parameters": {"type": "object", "properties": {}},
        },
    },
    {
        "type": "function",
        "function": {
            "name": "desktop_act",
            "description": "Perform one real visible-input action on the private isolated display (:99). A fresh screenshot is supplied after the action.",
            "parameters": {
                "type": "object",
                "properties": {
                    "action": {
                        "type": "string",
                        "enum": [
                            "click", "double_click", "right_click", "move", "type",
                            "key", "scroll", "drag", "wait", "activate_window", "raise"
                        ],
                    },
                    "x": {"type": "integer"},
                    "y": {"type": "integer"},
                    "x1": {"type": "integer"},
                    "y1": {"type": "integer"},
                    "x2": {"type": "integer"},
                    "y2": {"type": "integer"},
                    "text": {"type": "string"},
                    "keys": {"type": "string"},
                    "direction": {"type": "string", "enum": ["up", "down"]},
                    "clicks": {"type": "integer", "minimum": 1, "maximum": 30},
                    "seconds": {"type": "number", "minimum": 0, "maximum": 60},
                },
                "required": ["action"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "desktop_crop",
            "description": "Capture a fresh actual screenshot, crop a region and enlarge it for detailed visual inspection. The crop image and its coordinate mapping are supplied back to you immediately.",
            "parameters": {
                "type": "object",
                "properties": {
                    "x1": {"type": "integer", "minimum": 0, "maximum": 4096},
                    "y1": {"type": "integer", "minimum": 0, "maximum": 4096},
                    "x2": {"type": "integer", "minimum": 0, "maximum": 4096},
                    "y2": {"type": "integer", "minimum": 0, "maximum": 4096},
                    "scale": {"type": "integer", "minimum": 1, "maximum": 4},
                },
                "required": ["x1", "y1", "x2", "y2"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "haven_launch",
            "description": "Launch the Release Haven desktop build from the isolated worktree on private display :99 using the disposable ALORA profile. Build first. A fresh screenshot is supplied.",
            "parameters": {
                "type": "object",
                "properties": {
                    "restart": {"type": "boolean", "description": "Stop the prior ALORA Haven process first. Defaults to true."},
                    "reset_profile": {"type": "boolean", "description": "Delete and recreate the disposable ALORA profile before launch. Defaults to false. Workspace fixture files are kept."},
                },
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "surface_set",
            "description": "Record the separate acceptance status for a named UI surface. Do not conflate implementation complete with accepted.",
            "parameters": {
                "type": "object",
                "properties": {
                    "surface": {"type": "string"},
                    "state": {"type": "string", "enum": list(SURFACE_STATES)},
                    "notes": {"type": "string"},
                    "requirement_ids": {"type": "array", "items": {"type": "string"}},
                    "workflows": {"type": "array", "items": {"type": "string"}},
                    "evidence_paths": {"type": "array", "items": {"type": "string"}},
                    "commit_sha": {"type": "string"},
                },
                "required": ["surface", "state", "notes"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "progress_update",
            "description": "Record a concise progress note and optional percent for the current task.",
            "parameters": {
                "type": "object",
                "properties": {
                    "note": {"type": "string"},
                    "percent": {"type": "integer", "minimum": 0, "maximum": 100},
                },
                "required": ["note"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "register_defect_add",
            "description": "Add a genuine UI/UX defect to the shared persistent register visible to DeepSeek, Gemini and ALORA.",
            "parameters": {
                "type": "object",
                "properties": {
                    "surface": {"type": "string"},
                    "summary": {"type": "string"},
                    "severity": {"type": "string", "enum": ["low", "medium", "high", "critical"]},
                    "evidence_paths": {"type": "array", "items": {"type": "string"}},
                },
                "required": ["surface", "summary"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "register_defect_update",
            "description": "Update a defect in the shared persistent register after fixing, verifying, or escalating it.",
            "parameters": {
                "type": "object",
                "properties": {
                    "defect_id": {"type": "string"},
                    "status": {"type": "string", "enum": ["open", "in_progress", "fixed", "verified", "escalated"]},
                    "note": {"type": "string"},
                    "evidence_paths": {"type": "array", "items": {"type": "string"}},
                },
                "required": ["defect_id", "status", "note"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "escalate_to_lead",
            "description": "Record an architectural or backend deficiency for the lead with evidence. Set blocking=true only when it prevents UI/UX acceptance.",
            "parameters": {
                "type": "object",
                "properties": {
                    "summary": {"type": "string"},
                    "evidence_paths": {"type": "array", "items": {"type": "string"}},
                    "blocking": {"type": "boolean"},
                },
                "required": ["summary", "evidence_paths"],
            },
        },
    },
    {
        "type": "function",
        "function": {
            "name": "finish_task",
            "description": "Finish the task after the actual rendered UI workflow has been exercised and evaluated. The worker commits all worktree changes afterwards.",
            "parameters": {
                "type": "object",
                "properties": {
                    "summary": {"type": "string"},
                    "acceptance_decision": {"type": "string", "enum": ["accepted", "changes_required", "blocked"]},
                    "defects": {"type": "array", "items": {"type": "string"}},
                    "evidence_paths": {"type": "array", "items": {"type": "string"}},
                    "integration_request": {"type": "string"},
                    "commit_message": {"type": "string"},
                },
                "required": ["summary", "acceptance_decision", "defects", "evidence_paths", "integration_request"],
            },
        },
    },
]


def now() -> float:
    return time.time()


def log(message: str) -> None:
    stamp = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
    print(f"[alora-worker {stamp}] {message}", flush=True)


def db() -> sqlite3.Connection:
    STATE_DIR.mkdir(parents=True, exist_ok=True)
    os.chmod(STATE_DIR, 0o700)
    conn = sqlite3.connect(DB_PATH, timeout=30)
    conn.row_factory = sqlite3.Row
    conn.execute("PRAGMA journal_mode=WAL")
    conn.execute("PRAGMA foreign_keys=ON")
    conn.execute("PRAGMA busy_timeout=30000")
    return conn


def init_db(conn: sqlite3.Connection) -> None:
    conn.executescript(
        """
        CREATE TABLE IF NOT EXISTS tasks (
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            surface TEXT,
            requirements_json TEXT NOT NULL DEFAULT '[]',
            prompt TEXT NOT NULL,
            workflows_json TEXT NOT NULL DEFAULT '[]',
            state TEXT NOT NULL DEFAULT 'queued',
            step INTEGER NOT NULL DEFAULT 0,
            created_at REAL NOT NULL,
            updated_at REAL NOT NULL,
            started_at REAL,
            finished_at REAL,
            branch TEXT,
            worktree TEXT,
            base_commit TEXT,
            commit_sha TEXT,
            acceptance_decision TEXT,
            result_summary TEXT,
            integration_state TEXT NOT NULL DEFAULT 'none',
            last_error TEXT,
            metadata_json TEXT NOT NULL DEFAULT '{}'
        );
        CREATE TABLE IF NOT EXISTS messages (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id TEXT NOT NULL,
            seq INTEGER NOT NULL,
            role TEXT NOT NULL,
            content TEXT,
            tool_calls_json TEXT,
            tool_call_id TEXT,
            name TEXT,
            image_path TEXT,
            active INTEGER NOT NULL DEFAULT 1,
            created_at REAL NOT NULL,
            UNIQUE(task_id, seq)
        );
        CREATE TABLE IF NOT EXISTS tool_calls (
            id TEXT PRIMARY KEY,
            task_id TEXT NOT NULL,
            step INTEGER,
            name TEXT NOT NULL,
            arguments_json TEXT NOT NULL,
            status TEXT NOT NULL,
            result TEXT,
            created_at REAL NOT NULL,
            updated_at REAL NOT NULL
        );
        CREATE TABLE IF NOT EXISTS events (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id TEXT,
            at REAL NOT NULL,
            type TEXT NOT NULL,
            message TEXT NOT NULL,
            data_json TEXT NOT NULL DEFAULT '{}'
        );
        CREATE TABLE IF NOT EXISTS checkpoints (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id TEXT NOT NULL,
            at REAL NOT NULL,
            step INTEGER,
            state_json TEXT NOT NULL,
            note TEXT
        );
        CREATE TABLE IF NOT EXISTS surfaces (
            surface_id TEXT PRIMARY KEY,
            status TEXT NOT NULL,
            requirement_ids_json TEXT NOT NULL DEFAULT '[]',
            commit_sha TEXT,
            workflows_json TEXT NOT NULL DEFAULT '[]',
            evidence_json TEXT NOT NULL DEFAULT '[]',
            notes TEXT NOT NULL DEFAULT '',
            updated_at REAL NOT NULL,
            updated_by TEXT NOT NULL DEFAULT 'alora'
        );
        CREATE TABLE IF NOT EXISTS feedback (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id TEXT NOT NULL,
            at REAL NOT NULL,
            decision TEXT,
            comment TEXT NOT NULL,
            actor TEXT NOT NULL DEFAULT 'lead',
            delivered INTEGER NOT NULL DEFAULT 0
        );
        CREATE TABLE IF NOT EXISTS meta (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_messages_task ON messages(task_id, active, seq);
        CREATE INDEX IF NOT EXISTS idx_events_task ON events(task_id, at);
        CREATE INDEX IF NOT EXISTS idx_checkpoints_task ON checkpoints(task_id, at);
        """
    )
    conn.commit()


def event(conn: sqlite3.Connection, task_id: str | None, kind: str, message: str, data: dict[str, Any] | None = None) -> None:
    conn.execute(
        "INSERT INTO events(task_id, at, type, message, data_json) VALUES (?,?,?,?,?)",
        (task_id, now(), kind, message, json.dumps(data or {}, ensure_ascii=False)),
    )
    conn.commit()


def meta_value(conn: sqlite3.Connection, key: str, default: str | None = None) -> str | None:
    row = conn.execute("SELECT value FROM meta WHERE key=?", (key,)).fetchone()
    return row["value"] if row else default


def set_meta(conn: sqlite3.Connection, key: str, value: str) -> None:
    conn.execute(
        "INSERT INTO meta(key, value) VALUES (?,?) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
        (key, value),
    )
    conn.commit()


def worker_instance_id(conn: sqlite3.Connection) -> str:
    value = meta_value(conn, "instance_id")
    if not value:
        value = uuid.uuid4().hex
        set_meta(conn, "instance_id", value)
    return value


def heartbeat(conn: sqlite3.Connection) -> None:
    conn.execute(
        "INSERT INTO meta(key, value) VALUES ('heartbeat_at', ?) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
        (repr(now()),),
    )
    conn.commit()


def task_metadata(row: sqlite3.Row) -> dict[str, Any]:
    try:
        value = json.loads(row["metadata_json"] or "{}")
        return value if isinstance(value, dict) else {}
    except Exception:
        return {}


def set_task_metadata(conn: sqlite3.Connection, task_id: str, updates: dict[str, Any]) -> None:
    row = conn.execute("SELECT metadata_json FROM tasks WHERE id=?", (task_id,)).fetchone()
    metadata = {}
    if row:
        try:
            metadata = json.loads(row["metadata_json"] or "{}")
        except Exception:
            metadata = {}
    if not isinstance(metadata, dict):
        metadata = {}
    metadata.update(updates)
    conn.execute(
        "UPDATE tasks SET metadata_json=?, updated_at=? WHERE id=?",
        (json.dumps(metadata, ensure_ascii=False), now(), task_id),
    )
    conn.commit()


def checkpoint(conn: sqlite3.Connection, task_id: str, step: int | None, note: str, state: dict[str, Any] | None = None) -> None:
    conn.execute(
        "INSERT INTO checkpoints(task_id, at, step, state_json, note) VALUES (?,?,?,?,?)",
        (task_id, now(), step, json.dumps(state or {}, ensure_ascii=False), note),
    )
    conn.commit()


def append_message(
    conn: sqlite3.Connection,
    task_id: str,
    role: str,
    content: str | None,
    *,
    tool_calls: list[dict[str, Any]] | None = None,
    tool_call_id: str | None = None,
    name: str | None = None,
    image_path: str | None = None,
) -> int:
    next_seq = conn.execute(
        "SELECT COALESCE(MAX(seq), 0) + 1 FROM messages WHERE task_id=?", (task_id,)
    ).fetchone()[0]
    conn.execute(
        """INSERT INTO messages(task_id, seq, role, content, tool_calls_json, tool_call_id, name, image_path, active, created_at)
           VALUES (?,?,?,?,?,?,?,?,1,?)""",
        (
            task_id,
            next_seq,
            role,
            content,
            json.dumps(tool_calls, ensure_ascii=False) if tool_calls is not None else None,
            tool_call_id,
            name,
            image_path,
            now(),
        ),
    )
    conn.commit()
    return int(next_seq)


def load_active_messages(conn: sqlite3.Connection, task_id: str) -> list[sqlite3.Row]:
    return conn.execute(
        "SELECT * FROM messages WHERE task_id=? AND active=1 ORDER BY seq ASC", (task_id,)
    ).fetchall()


def safe_path(root: Path, relative: str) -> Path:
    if not isinstance(relative, str) or not relative.strip():
        raise ValueError("path is required")
    candidate = (root / relative).resolve()
    root_resolved = root.resolve()
    if candidate != root_resolved and root_resolved not in candidate.parents:
        raise ValueError("path escapes the isolated ALORA worktree")
    return candidate


def run_command(command: list[str], *, cwd: Path, timeout: float = 120, env: dict[str, str] | None = None) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        command,
        cwd=str(cwd),
        env=env,
        text=True,
        capture_output=True,
        timeout=timeout,
    )


def git(args: list[str], cwd: Path = REPO, timeout: float = 120) -> subprocess.CompletedProcess[str]:
    return run_command(["git", *args], cwd=cwd, timeout=timeout)


def ensure_worktree(conn: sqlite3.Connection, task: sqlite3.Row) -> str:
    """Create/reset the single isolated ALORA worktree and return the base commit."""
    WORKTREE.parent.mkdir(parents=True, exist_ok=True)
    base = git(["rev-parse", BASE_BRANCH])
    if base.returncode != 0:
        raise RuntimeError(f"Cannot resolve base branch {BASE_BRANCH}: {base.stderr.strip()}")
    base_commit = base.stdout.strip()
    branch = task["branch"] or f"alora/task-{task['id']}"
    # A claimed queued task has started_at set before worktree preparation. A
    # genuine resume is one that already persisted a task conversation/step.
    resumed = int(task["step"] or 0) > 0 or bool(
        conn.execute(
            "SELECT 1 FROM messages WHERE task_id=? AND role!='system' LIMIT 1",
            (task["id"],),
        ).fetchone()
    )

    if not WORKTREE.exists():
        branches = git(["show-ref", "--verify", "--quiet", f"refs/heads/{branch}"])
        if branches.returncode == 0:
            result = git(["worktree", "add", str(WORKTREE), branch])
        else:
            result = git(["worktree", "add", "-b", branch, str(WORKTREE), base_commit], timeout=3600)
        if result.returncode != 0:
            raise RuntimeError(f"Cannot create isolated worktree: {result.stderr.strip() or result.stdout.strip()}")
    else:
        current_branch = git(["branch", "--show-current"], cwd=WORKTREE).stdout.strip()
        if not resumed:
            checkout = git(["checkout", "-B", branch, base_commit], cwd=WORKTREE, timeout=600)
            if checkout.returncode != 0:
                raise RuntimeError(f"Cannot checkout task branch in worktree: {checkout.stderr.strip()}")
            git(["reset", "--hard", base_commit], cwd=WORKTREE, timeout=600)
            git(["clean", "-fd"], cwd=WORKTREE, timeout=600)
        elif current_branch != branch:
            checkout = git(["checkout", branch], cwd=WORKTREE, timeout=600)
            if checkout.returncode != 0:
                raise RuntimeError(f"Cannot resume task branch in worktree: {checkout.stderr.strip()}")

    if not task["base_commit"]:
        conn.execute(
            "UPDATE tasks SET branch=?, worktree=?, base_commit=?, updated_at=? WHERE id=?",
            (branch, str(WORKTREE), base_commit, now(), task["id"]),
        )
        conn.commit()
    return base_commit


def current_commit() -> str:
    result = git(["rev-parse", "HEAD"], cwd=WORKTREE)
    return result.stdout.strip() if result.returncode == 0 else ""


def worktree_changed() -> bool:
    return bool(git(["status", "--porcelain"], cwd=WORKTREE).stdout.strip())


def commit_worktree(message: str) -> str:
    if not worktree_changed():
        return current_commit()
    add = git(["add", "-A"], cwd=WORKTREE, timeout=600)
    if add.returncode != 0:
        raise RuntimeError(f"git add failed: {add.stderr.strip()}")
    commit = git(["commit", "-m", message], cwd=WORKTREE, timeout=600)
    if commit.returncode != 0:
        raise RuntimeError(f"git commit failed: {commit.stderr.strip() or commit.stdout.strip()}")
    return current_commit()


def child_env() -> dict[str, str]:
    env: dict[str, str] = {}
    keep = {
        "HOME", "USER", "LOGNAME", "LANG", "LC_ALL", "TERM", "TMPDIR",
        "PATH", "DOTNET_ROOT", "DISPLAY", "XDG_RUNTIME_DIR",
        "HAVEN_DATA_DIR", "NUGET_PACKAGES", "DOTNET_CLI_HOME",
    }
    for key, value in os.environ.items():
        if key in keep or key.startswith("DOTNET_") or key.startswith("XDG_"):
            env[key] = value
    dotnet = str(HOME / ".dotnet")
    env["PATH"] = f"{dotnet}:{env.get('PATH', '/usr/bin:/bin')}"
    env["DOTNET_ROOT"] = str(HOME / ".dotnet")
    env["DISPLAY"] = DISPLAY
    env["HAVEN_DATA_DIR"] = str(HAVEN_PROFILE)
    env["LIBGL_ALWAYS_SOFTWARE"] = "1"
    env["GDK_BACKEND"] = "x11"
    # Keep native GTK file pickers on the private display. The user's session
    # desktop portal runs on shared display :0, which is forbidden here.
    env["DBUS_SESSION_BUS_ADDRESS"] = "unix:path=/tmp/opencode/alora-no-bus"
    env["XDG_RUNTIME_DIR"] = "/tmp/opencode/alora-runtime"
    env.pop("WAYLAND_DISPLAY", None)
    return env


def ensure_model_loaded(conn: sqlite3.Connection, task_id: str | None = None, *, announce: bool = False) -> None:
    """Ensure the exact ALORA model is loaded; never substitute another model."""
    try:
        status, payload = api_json("GET", "/models", timeout=30)
        if status == 200 and any(item.get("id") == MODEL for item in payload.get("data", [])):
            return
    except Exception:
        pass
    log(f"loading required ALORA model {MODEL}")
    if announce:
        event(conn, task_id, "model.load", f"Requesting load of {MODEL}")
    try:
        run_command(
            [
                sys.executable,
                str(DULCHECTL),
                "--timeout",
                "90",
                "api",
                "POST",
                f"/v1/models/{MODEL}/load",
                "{}",
            ],
            cwd=REPO,
            timeout=120,
        )
    except Exception as exc:
        log(f"load request warning: {exc}")
    deadline = time.time() + 360
    while time.time() < deadline and not STOP:
        try:
            status, payload = api_json("GET", "/models", timeout=30)
            if status == 200 and any(item.get("id") == MODEL for item in payload.get("data", [])):
                log("required ALORA model loaded")
                if announce:
                    event(conn, task_id, "model.ready", f"{MODEL} is loaded")
                return
        except Exception:
            pass
        time.sleep(4)
    raise RuntimeError(f"Required ALORA model {MODEL} did not become loaded")


def _bearer() -> str:
    try:
        value = KEY_FILE.read_text(encoding="utf-8").strip()
    except OSError as exc:
        raise RuntimeError(f"Cannot read ALORA API key file: {exc}") from exc
    if not value:
        raise RuntimeError("ALORA API key file is empty")
    return value


def api_json(method: str, path: str, payload: dict[str, Any] | None = None, timeout: float = 300) -> tuple[int, dict[str, Any]]:
    url = f"{ENDPOINT}{path}"
    data = None
    headers = {"Authorization": f"Bearer {_bearer()}", "Accept": "application/json"}
    if payload is not None:
        data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        headers["Content-Type"] = "application/json"
    request = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            body = response.read().decode("utf-8", errors="replace")
            return response.status, json.loads(body) if body else {}
    except urllib.error.HTTPError as exc:
        body = exc.read().decode("utf-8", errors="replace")
        try:
            parsed = json.loads(body) if body else {}
        except Exception:
            parsed = {"error": {"message": body[:1000]}}
        return exc.code, parsed


class ContextExceeded(RuntimeError):
    pass


def image_data_url(path: Path) -> str:
    encoded = base64.b64encode(path.read_bytes()).decode("ascii")
    return f"data:image/png;base64,{encoded}"


def api_messages(conn: sqlite3.Connection, task_id: str, *, include_system: bool = True) -> list[dict[str, Any]]:
    result: list[dict[str, Any]] = []
    rows = load_active_messages(conn, task_id)
    for row in rows:
        role = row["role"]
        if role == "system":
            if include_system:
                result.append({"role": "system", "content": row["content"] or ""})
            continue
        if role == "user":
            if row["image_path"]:
                image_file = WORKTREE / row["image_path"]
                if not image_file.is_file():
                    raise RuntimeError(f"Missing visual evidence {row['image_path']}")
                content: Any = [
                    {"type": "text", "text": row["content"] or "Inspect this screenshot."},
                    {"type": "image_url", "image_url": {"url": image_data_url(image_file)}},
                ]
            else:
                content = row["content"] or ""
            result.append({"role": "user", "content": content})
        elif role == "assistant":
            item: dict[str, Any] = {"role": "assistant", "content": row["content"]}
            if row["tool_calls_json"]:
                item["tool_calls"] = json.loads(row["tool_calls_json"])
            result.append(item)
        elif role == "tool":
            result.append(
                {
                    "role": "tool",
                    "tool_call_id": row["tool_call_id"],
                    "name": row["name"],
                    "content": row["content"] or "",
                }
            )
    return result


def estimate_tokens(messages: list[dict[str, Any]]) -> int:
    total = 0
    for message in messages:
        content = message.get("content")
        if isinstance(content, str):
            total += max(1, len(content) // 4)
        elif isinstance(content, list):
            for part in content:
                if part.get("type") == "text":
                    total += max(1, len(part.get("text", "")) // 4)
                elif part.get("type") == "image_url":
                    total += 1200
        total += 40 + len(json.dumps(message.get("tool_calls", []))) // 4
    return total


def chat_completion(conn: sqlite3.Connection, task_id: str, *, allow_tools: bool = True) -> dict[str, Any]:
    ensure_model_loaded(conn, task_id)
    for attempt in range(10):
        if STOP:
            raise RuntimeError("worker stopping")
        messages = api_messages(conn, task_id)
        if estimate_tokens(messages) > CONTEXT_TOKEN_LIMIT:
            compact_conversation(conn, task_id, "estimated context limit")
            messages = api_messages(conn, task_id)
        payload: dict[str, Any] = {
            "model": MODEL,
            "messages": messages,
            "temperature": 0,
            "max_tokens": MAX_TOKENS,
        }
        if allow_tools:
            payload["tools"] = TOOLS
            payload["tool_choice"] = "auto"
        try:
            status, response = api_json("POST", "/chat/completions", payload, timeout=420)
        except (urllib.error.URLError, TimeoutError, ConnectionError, OSError) as exc:
            wait = min(30, 4 * (attempt + 1))
            log(f"endpoint interruption ({type(exc).__name__}); retry in {wait}s")
            event(conn, task_id, "endpoint.retry", f"Endpoint interruption: {type(exc).__name__}", {"attempt": attempt + 1})
            time.sleep(wait)
            try:
                ensure_model_loaded(conn, task_id)
            except Exception:
                pass
            continue

        if status == 200:
            content = (response.get("choices") or [{}])[0].get("message", {})
            if not content and not response.get("choices"):
                raise RuntimeError("ALORA endpoint returned an empty response")
            return response

        error = response.get("error") if isinstance(response, dict) else None
        text = json.dumps(error or response, ensure_ascii=False)
        lower = text.lower()
        if "context" in lower and ("exceed" in lower or "length" in lower or "too long" in lower):
            compact_conversation(conn, task_id, "endpoint context limit")
            continue
        if "not loaded" in lower or "model" in lower and ("not found" in lower or "unload" in lower):
            ensure_model_loaded(conn, task_id)
            continue
        if status in (429, 500, 502, 503, 504):
            wait = min(40, 5 * (attempt + 1))
            log(f"transient ALORA HTTP {status}; retry in {wait}s")
            event(conn, task_id, "endpoint.retry", f"HTTP {status}", {"attempt": attempt + 1})
            time.sleep(wait)
            continue
        raise RuntimeError(f"ALORA HTTP {status}: {text[:1200]}")
    raise RuntimeError("ALORA endpoint unavailable after retries")


def compact_conversation(conn: sqlite3.Connection, task_id: str, reason: str) -> None:
    """Summarize the active ALORA conversation with ALORA itself and checkpoint it."""
    rows = load_active_messages(conn, task_id)
    if len(rows) <= 2:
        return
    request_messages = api_messages(conn, task_id, include_system=False)
    request_messages.append(
        {
            "role": "user",
            "content": (
                "Automatic context recovery. Summarize the conversation for your own continuation. "
                "Preserve exact task, observed UI state, screenshots and paths, defects, completed edits, "
                "build/launch results, surface statuses, open questions and next actions. "
                "Do not call tools. Output a dense continuation checkpoint only."
            ),
        }
    )
    payload = {"model": MODEL, "messages": [{"role": "system", "content": SYSTEM_PROMPT}, *request_messages], "temperature": 0, "max_tokens": 4096}
    status, response = api_json("POST", "/chat/completions", payload, timeout=420)
    if status != 200:
        raise RuntimeError(f"Context compaction failed with HTTP {status}")
    summary = ((response.get("choices") or [{}])[0].get("message", {}).get("content") or "").strip()
    if not summary:
        raise RuntimeError("Context compaction produced no summary")
    max_seq = conn.execute("SELECT COALESCE(MAX(seq), 0) FROM messages WHERE task_id=?", (task_id,)).fetchone()[0]
    conn.execute("UPDATE messages SET active=0 WHERE task_id=? AND role!='system'", (task_id,))
    conn.execute(
        """INSERT INTO messages(task_id, seq, role, content, active, created_at)
           VALUES (?,?,?,?,1,?)""",
        (task_id, max_seq + 1, "user", f"Automatic context-recovery checkpoint ({reason}):\n\n{summary}", now()),
    )
    conn.commit()
    checkpoint(conn, task_id, None, f"context compacted: {reason}", {"summary": summary})
    event(conn, task_id, "context.compacted", f"Conversation compacted: {reason}")


def _clip(text: str, limit: int = 18000) -> str:
    if len(text) <= limit:
        return text
    return text[:limit] + f"\n...[truncated {len(text) - limit} chars]"


def execute_shell(task_id: str, command: str, timeout: int = 120) -> str:
    if not isinstance(command, str) or not command.strip():
        raise ValueError("command is required")
    lowered = command.lower()
    if "client-credentials" in lowered or "opencode-ab4d592b39c707a82fe45c2f" in lowered or "/.local/state/9to1/dulche" in lowered:
        raise ValueError("secret-path access is prohibited in shell commands")
    timeout = max(1, min(int(timeout), 900))
    env = child_env()
    process = subprocess.Popen(
        ["/bin/bash", "-lc", command],
        cwd=str(WORKTREE),
        env=env,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        start_new_session=True,
    )
    try:
        output, _ = process.communicate(timeout=timeout)
        code = process.returncode
    except subprocess.TimeoutExpired:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except OSError:
            pass
        output, _ = process.communicate()
        code = 124
        output = (output or "") + f"\n[timed out after {timeout}s; process group killed]"
    return _clip(f"exit_code={code}\n{output or ''}".rstrip())


def ensure_display() -> None:
    """Ensure the private display has Xvfb and an Openbox window manager."""
    if DISPLAY == ":0":
        raise RuntimeError("Shared desktop :0 is prohibited for ALORA computer use")
    runtime_dir = Path("/tmp/opencode/alora-runtime")
    runtime_dir.mkdir(parents=True, exist_ok=True)
    os.chmod(runtime_dir, 0o700)
    env = child_env()
    check = run_command(["xdpyinfo", "-display", DISPLAY], cwd=REPO, timeout=10, env=env)
    if check.returncode != 0:
        xvfb = Path("/tmp/opencode/xvfb-root/usr/bin/Xvfb")
        if not xvfb.is_file():
            raise RuntimeError("Private Xvfb binary is missing")
        with open("/tmp/opencode/alora-xvfb.log", "ab") as log_file:
            subprocess.Popen(
                [str(xvfb), DISPLAY, "-ac", "-screen", "0", "1600x1100x24", "-nolisten", "tcp"],
                cwd=str(REPO),
                env={**env, "DISPLAY": DISPLAY},
                stdout=log_file,
                stderr=subprocess.STDOUT,
                start_new_session=True,
            )
        time.sleep(1.5)
    wm = run_command(["pgrep", "-f", "openbox --config-file /tmp/opencode/openbox-rc.xml"], cwd=REPO, timeout=10, env=env)
    if wm.returncode != 0:
        openbox = Path("/tmp/opencode/ob-root/usr/bin/openbox")
        if not openbox.is_file():
            raise RuntimeError("User-space Openbox binary is missing")
        wm_env = {
            **env,
            "LD_LIBRARY_PATH": "/tmp/opencode/ob-root/usr/lib/x86_64-linux-gnu",
            "XDG_DATA_DIRS": "/tmp/opencode/ob-root/usr/share:/usr/share",
        }
        with open("/tmp/opencode/alora-openbox.log", "ab") as log_file:
            subprocess.Popen(
                [str(openbox), "--config-file", "/tmp/opencode/openbox-rc.xml", "--sm-disable"],
                cwd=str(REPO),
                env=wm_env,
                stdout=log_file,
                stderr=subprocess.STDOUT,
                start_new_session=True,
            )
        time.sleep(1.0)


def stop_haven() -> None:
    if HAVEN_PID_FILE.is_file():
        try:
            pid = int(HAVEN_PID_FILE.read_text().strip())
            os.kill(pid, signal.SIGTERM)
            time.sleep(1.2)
            try:
                os.kill(pid, 0)
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        except (ValueError, ProcessLookupError, PermissionError, OSError):
            pass
        try:
            HAVEN_PID_FILE.unlink()
        except OSError:
            pass


def launch_haven(restart: bool = True, reset_profile: bool = False) -> str:
    ensure_display()
    binary = WORKTREE / "9to1 Workspace/shared/src/Haven.Desktop/bin/x64/Release/net10.0/Haven"
    if not binary.is_file():
        raise RuntimeError(
            "Worktree Release Haven binary is not built yet. Run the worktree build first, for example: "
            "dotnet build \"9to1 Workspace/shared/src/Haven.Desktop/Haven.Desktop.csproj\" -c Release"
        )
    if restart:
        stop_haven()
        time.sleep(0.7)
    if reset_profile:
        if HAVEN_PROFILE.exists():
            shutil.rmtree(HAVEN_PROFILE)
    HAVEN_PROFILE.mkdir(parents=True, exist_ok=True)
    if not HAVEN_WORKSPACE.exists():
        (HAVEN_WORKSPACE / "Boards").mkdir(parents=True, exist_ok=True)
    env = child_env()
    with open(HAVEN_LOG, "ab") as log_file:
        process = subprocess.Popen(
            [str(binary)],
            cwd=str(binary.parent),
            env=env,
            stdout=log_file,
            stderr=subprocess.STDOUT,
            start_new_session=True,
        )
    HAVEN_PID_FILE.write_text(str(process.pid))
    deadline = time.time() + 30
    while time.time() < deadline:
        if process.poll() is not None:
            tail = ""
            try:
                tail = HAVEN_LOG.read_text(errors="replace")[-1500:]
            except OSError:
                pass
            raise RuntimeError(f"Haven exited during launch (code {process.returncode}). Log tail: {tail}")
        try:
            found = run_command(
                ["xdotool", "search", "--onlyvisible", "--class", "Haven"],
                cwd=WORKTREE,
                timeout=10,
                env=env,
            )
            if found.returncode == 0 and found.stdout.strip():
                time.sleep(2.2)
                return f"launched Haven pid={process.pid} display={DISPLAY} profile={HAVEN_PROFILE}"
        except Exception:
            pass
        time.sleep(0.8)
    return f"launched Haven pid={process.pid} display={DISPLAY} (window not yet observed)"


def save_visual(conn: sqlite3.Connection, task_id: str, step: int, label: str) -> str:
    evidence_dir = WORKTREE / EVIDENCE_ROOT / task_id
    evidence_dir.mkdir(parents=True, exist_ok=True)
    filename = f"step-{step:03d}-{re.sub(r'[^a-z0-9_-]+', '-', label.lower())[:40].strip('-') or 'screen'}.png"
    destination = evidence_dir / filename
    computer_screenshot(DISPLAY, destination)
    return str(destination.relative_to(WORKTREE))


def visible_haven_windows() -> list[dict[str, Any]]:
    """Return only mapped, substantial Haven windows on the private display."""
    env = child_env()
    found = run_command(
        ["xdotool", "search", "--onlyvisible", "--class", "Haven"],
        cwd=WORKTREE, timeout=10, env=env,
    )
    if found.returncode != 0:
        return []
    windows: list[dict[str, Any]] = []
    for window_id in [line.strip() for line in found.stdout.splitlines() if line.strip()]:
        geometry = run_command(
            ["xdotool", "getwindowgeometry", "--shell", window_id],
            cwd=WORKTREE, timeout=10, env=env,
        )
        if geometry.returncode != 0:
            continue
        values: dict[str, int] = {}
        for line in geometry.stdout.splitlines():
            if "=" in line:
                key, raw = line.split("=", 1)
                with contextlib.suppress(ValueError):
                    values[key.strip()] = int(raw.strip())
        width = values.get("WIDTH", 0)
        height = values.get("HEIGHT", 0)
        if width < 80 or height < 60:
            continue
        title_result = run_command(["xdotool", "getwindowname", window_id], cwd=WORKTREE, timeout=10, env=env)
        title = title_result.stdout.strip() if title_result.returncode == 0 else ""
        windows.append(
            {
                "id": window_id,
                "title": title,
                "x": values.get("X", 0),
                "y": values.get("Y", 0),
                "width": width,
                "height": height,
                "area": width * height,
            }
        )
    windows.sort(key=lambda item: item["area"], reverse=True)
    return windows


def window_context_text() -> str:
    windows = visible_haven_windows()
    if not windows:
        return "Visible Haven windows: none detected."
    parts = [
        f"{item['id']} {item['title']!r} at {item['x']},{item['y']} {item['width']}x{item['height']}"
        for item in windows
    ]
    return "Visible Haven windows on :99: " + "; ".join(parts) + "."


def file_sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def visual_signature(path: Path) -> str:
    """Perceptual 8x8 average hash so tiny cursor/anti-alias noise is not progress."""
    try:
        from PIL import Image, ImageOps
        image = ImageOps.grayscale(Image.open(path).convert("RGB")).resize((8, 8))
        pixels = list(image.getdata())
        mean = sum(pixels) / len(pixels)
        bits = "".join("1" if value > mean else "0" for value in pixels)
        return f"ahash:{int(bits, 2):016x}"
    except Exception:
        return "sha256:" + file_sha256(path)


def worktree_fingerprint(task_id: str) -> str:
    status = git(["status", "--porcelain"], cwd=WORKTREE).stdout
    diff_stat = git(["diff", "--stat"], cwd=WORKTREE).stdout
    evidence_root = WORKTREE / EVIDENCE_ROOT / task_id
    evidence = []
    if evidence_root.exists():
        for path in sorted(evidence_root.rglob("*")):
            if path.is_file():
                stat = path.stat()
                evidence.append(f"{path.relative_to(WORKTREE)}:{stat.st_size}:{stat.st_mtime_ns}")
    return hashlib.sha256("\n".join([status, diff_stat, *evidence]).encode()).hexdigest()


def save_crop(task_id: str, step: int, args: dict[str, Any]) -> tuple[str, str]:
    """Capture a real display screenshot and save an enlarged crop for inspection."""
    try:
        from PIL import Image
    except Exception as exc:
        raise RuntimeError(f"Pillow is unavailable for screenshot cropping: {exc}") from exc
    x1 = int(args.get("x1", 0)); y1 = int(args.get("y1", 0))
    x2 = int(args.get("x2", 0)); y2 = int(args.get("y2", 0))
    scale = max(1, min(4, int(args.get("scale", 2))))
    evidence_dir = WORKTREE / EVIDENCE_ROOT / task_id
    evidence_dir.mkdir(parents=True, exist_ok=True)
    source = evidence_dir / f"step-{step:03d}-crop-source.png"
    computer_screenshot(DISPLAY, source)
    image = Image.open(source).convert("RGB")
    width, height = image.size
    x1 = max(0, min(x1, width - 1)); y1 = max(0, min(y1, height - 1))
    x2 = max(x1 + 1, min(x2, width)); y2 = max(y1 + 1, min(y2, height))
    cropped = image.crop((x1, y1, x2, y2))
    if scale > 1:
        cropped = cropped.resize((cropped.width * scale, cropped.height * scale), Image.Resampling.LANCZOS)
    destination = evidence_dir / f"step-{step:03d}-crop-{x1}-{y1}-{x2}-{y2}.png"
    cropped.save(destination, format="PNG", optimize=True)
    relative = str(destination.relative_to(WORKTREE))
    note = (
        f"Actual screenshot crop of display region ({x1},{y1}) to ({x2},{y2}), enlarged {scale}x. "
        f"To map a point (cx,cy) in this crop back to full display coordinates use "
        f"x={x1}+cx/{scale}, y={y1}+cy/{scale}."
    )
    return relative, note


def record_custom_visual(conn: sqlite3.Connection, task_id: str, step: int, relative: str, note: str) -> None:
    append_message(
        conn, task_id, "user",
        f"Current isolated display close-up (step {step}). {note} {window_context_text()}",
        image_path=relative,
    )


def record_visual(conn: sqlite3.Connection, task_id: str, step: int, label: str, note: str) -> str:
    relative = save_visual(conn, task_id, step, label)
    append_message(
        conn,
        task_id,
        "user",
        f"Current isolated display ({label}, step {step}). Inspect the actual screenshot before selecting your next action. "
        + window_context_text() + (f" {note}" if note else ""),
        image_path=relative,
    )
    return relative


def handle_repo_read(task_id: str, args: dict[str, Any]) -> str:
    path = safe_path(WORKTREE, str(args.get("path", "")))
    if not path.exists():
        raise ValueError(f"Path not found: {args.get('path')}")
    if path.is_dir():
        entries = []
        for child in sorted(path.iterdir(), key=lambda p: (not p.is_dir(), p.name.lower()))[:300]:
            entries.append(("[dir] " if child.is_dir() else "[file] ") + child.name)
        return "\n".join(entries) if entries else "[empty directory]"
    text = path.read_text(encoding="utf-8", errors="replace")
    lines = text.splitlines()
    total = len(lines)
    start = max(1, int(args.get("start_line", 1)))
    end = min(total, int(args.get("end_line", min(total, start + 399))))
    if end < start:
        end = start
    body = "\n".join(f"{number}: {lines[number - 1]}" for number in range(start, end + 1))
    return f"{args.get('path')} (lines {start}-{end} of {total})\n{body}"


def handle_repo_write(task_id: str, args: dict[str, Any]) -> str:
    path = safe_path(WORKTREE, str(args.get("path", "")))
    content = args.get("content")
    if not isinstance(content, str):
        raise ValueError("content must be a string")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8")
    return f"wrote {len(content.encode('utf-8'))} bytes to {path.relative_to(WORKTREE)}"


def handle_repo_edit(task_id: str, args: dict[str, Any]) -> str:
    path = safe_path(WORKTREE, str(args.get("path", "")))
    if not path.is_file():
        raise ValueError(f"File not found: {args.get('path')}")
    old = args.get("old")
    new = args.get("new")
    if not isinstance(old, str) or not isinstance(new, str) or not old:
        raise ValueError("old and new must be strings, with non-empty old")
    if old == new:
        raise ValueError("old and new are identical")
    text = path.read_text(encoding="utf-8")
    count = text.count(old)
    if count == 0:
        raise ValueError("old text was not found")
    replace_all = bool(args.get("replace_all", False))
    if count > 1 and not replace_all:
        raise ValueError(f"old text occurs {count} times; provide more context or replace_all=true")
    updated = text.replace(old, new) if replace_all else text.replace(old, new, 1)
    path.write_text(updated, encoding="utf-8")
    return f"replaced {count if replace_all else 1} occurrence(s) in {path.relative_to(WORKTREE)}"


def handle_repo_search(args: dict[str, Any]) -> str:
    pattern = str(args.get("pattern", ""))
    if not pattern:
        raise ValueError("pattern is required")
    relative = str(args.get("path", "."))
    safe_path(WORKTREE, relative)
    include = str(args.get("include", "")).strip()
    command = ["rg", "--line-number", "--no-heading", "--color", "never", "-m", "100"]
    if include:
        command += ["--glob", include]
    command += [pattern, relative]
    result = run_command(command, cwd=WORKTREE, timeout=60)
    if result.returncode == 1 and not result.stdout:
        return "no matches"
    if result.returncode not in (0, 1):
        raise ValueError((result.stderr or "search failed").strip())
    return _clip(result.stdout, 16000)


def handle_v10_lookup(args: dict[str, Any]) -> str:
    query = str(args.get("query", "")).strip()
    if not query:
        raise ValueError("query is required")
    scope = str(args.get("scope", "all")).lower()
    paths = {
        "specification": ["docs/specification"],
        "v10.1": ["docs/development/v10.1"],
        "source": ["9to1 Workspace/shared/src/NineToOne.V10", "9to1 Workspace/shared/src/Haven.Desktop", "9to1 Workspace/shared/src/Haven.UI", "9to1 Workspace/Boards", "9to1 Workspace/Files"],
        "all": ["docs/specification", "docs/development/v10.1", "9to1 Workspace/shared/src/NineToOne.V10", "9to1 Workspace/Files", "9to1 Workspace/Boards"],
    }.get(scope, ["docs/specification", "docs/development/v10.1"])
    pattern = query if any(char in query for char in "[].*+?()|^$\\") else re.escape(query)
    command = ["rg", "--line-number", "--no-heading", "--color", "never", "-m", "120", "-C", "1", pattern, *paths]
    result = run_command(command, cwd=WORKTREE, timeout=90)
    if result.returncode == 1 and not result.stdout:
        return "no matches"
    if result.returncode not in (0, 1):
        raise ValueError((result.stderr or "lookup failed").strip())
    return _clip(result.stdout, 18000)


def coordination(*args: Any) -> str:
    """Call the shared cross-worker register; failures are reported, not hidden."""
    try:
        result = run_command(
            [sys.executable, str(COORDINATION), "--register", str(COORDINATION_REGISTER), *[str(item) for item in args]],
            cwd=REPO,
            timeout=40,
            env=child_env(),
        )
        if result.returncode != 0:
            return f"coordination error: {(result.stderr or result.stdout).strip()[:500]}"
        return result.stdout.strip()
    except Exception as exc:
        return f"coordination error: {exc}"


def register_alora_worker() -> None:
    coordination(
        "worker", "alora",
        "--role", "Persistent UI/UX acceptance engineer and remediator",
        "--status", "active",
        "--worktree", str(WORKTREE),
        "--branch", "alora/task-<task-id>",
        "--instance-id", meta_value_value("instance_id") or "",
        "--focus", "UI/UX acceptance", "Files", "shared 9UI/CUI",
        "--ownership", "ALORA acceptance tasks and isolated worktree only",
        "--notes", "Independent ALORA model conversation; real X11 computer use on :99; fixes UI/UX defects centrally and escalates architectural/backend blockers.",
    )


def meta_value_value(key: str) -> str | None:
    conn = db()
    try:
        return meta_value(conn, key)
    finally:
        conn.close()


def handle_surface_set(conn: sqlite3.Connection, task_id: str, args: dict[str, Any]) -> str:
    surface = str(args.get("surface", "")).strip()
    state = str(args.get("state", "")).strip()
    if not surface:
        raise ValueError("surface is required")
    if state not in SURFACE_STATES:
        raise ValueError(f"invalid state; allowed: {', '.join(SURFACE_STATES)}")
    others = conn.execute("SELECT * FROM surfaces WHERE surface_id=?", (surface,)).fetchone()
    requirements = args.get("requirement_ids") if isinstance(args.get("requirement_ids"), list) else None
    workflows = args.get("workflows") if isinstance(args.get("workflows"), list) else None
    evidence = args.get("evidence_paths") if isinstance(args.get("evidence_paths"), list) else None
    if others:
        if requirements is None:
            requirements = json.loads(others["requirement_ids_json"] or "[]")
        if workflows is None:
            workflows = json.loads(others["workflows_json"] or "[]")
        if evidence is None:
            evidence = json.loads(others["evidence_json"] or "[]")
    requirements = requirements or []
    workflows = workflows or []
    evidence = evidence or []
    commit_sha = str(args.get("commit_sha") or current_commit())
    conn.execute(
        """INSERT INTO surfaces(surface_id, status, requirement_ids_json, commit_sha, workflows_json, evidence_json, notes, updated_at, updated_by)
           VALUES (?,?,?,?,?,?,?,?, 'alora')
           ON CONFLICT(surface_id) DO UPDATE SET
             status=excluded.status, requirement_ids_json=excluded.requirement_ids_json,
             commit_sha=excluded.commit_sha, workflows_json=excluded.workflows_json,
             evidence_json=excluded.evidence_json, notes=excluded.notes,
             updated_at=excluded.updated_at, updated_by='alora'""",
        (
            surface, state, json.dumps(requirements), commit_sha,
            json.dumps(workflows), json.dumps(evidence), str(args.get("notes", "")), now(),
        ),
    )
    conn.commit()
    event(conn, task_id, "surface.status", f"{surface} -> {state}", {"surface": surface, "state": state, "notes": args.get("notes", ""), "evidence": evidence})
    checkpoint(conn, task_id, None, f"surface {surface} = {state}", {"surface": surface, "state": state})
    sync = coordination(
        "surface", surface,
        "--status", state,
        "--owner", "alora",
        "--requirements", *requirements,
        "--workflows", *workflows,
        "--evidence", *evidence,
        "--commit", commit_sha,
        "--notes", str(args.get("notes", "")),
    )
    return f"surface {surface} recorded as {state}; shared register: {sync}"


def execute_tool(conn: sqlite3.Connection, task: sqlite3.Row, step: int, call: dict[str, Any], control: dict[str, Any]) -> tuple[str, str | None]:
    """Execute one model tool call. Returns (text result, visual label if a screenshot follows)."""
    function = call.get("function") or {}
    name = str(function.get("name", ""))
    raw_args = function.get("arguments") or "{}"
    try:
        args = json.loads(raw_args) if isinstance(raw_args, str) else raw_args
        if not isinstance(args, dict):
            raise ValueError("tool arguments must be a JSON object")
    except Exception as exc:
        return f"ERROR: invalid tool arguments: {exc}", None

    call_id = str(call.get("id") or uuid.uuid4().hex)
    existing = conn.execute("SELECT * FROM tool_calls WHERE id=?", (call_id,)).fetchone()
    if existing and existing["status"] == "completed":
        return existing["result"] or "tool call already completed", None
    if existing and existing["status"] == "started":
        # A crash happened after the side-effect may have started. Read-only actions can retry;
        # mutating shell/repository actions are handed back to the model for recovery.
        if name not in {"repo_read", "repo_search", "v10_lookup", "desktop_screenshot"}:
            result = "ERROR: this tool call was interrupted after starting; inspect current files/window state before retrying a mutating or desktop action."
            conn.execute(
                "UPDATE tool_calls SET status='interrupted', result=?, updated_at=? WHERE id=?",
                (result, now(), call_id),
            )
            conn.commit()
            return result, None
    else:
        conn.execute(
            """INSERT INTO tool_calls(id, task_id, step, name, arguments_json, status, created_at, updated_at)
               VALUES (?,?,?,?,?,'started',?,?)""",
            (call_id, task["id"], step, name, json.dumps(args, ensure_ascii=False), now(), now()),
        )
        conn.commit()

    visual_label: str | None = None
    try:
        if name == "repo_read":
            result = handle_repo_read(task["id"], args)
        elif name == "repo_write":
            result = handle_repo_write(task["id"], args)
            checkpoint(conn, task["id"], step, "repo_write", {"path": args.get("path")})
        elif name == "repo_edit":
            result = handle_repo_edit(task["id"], args)
            checkpoint(conn, task["id"], step, "repo_edit", {"path": args.get("path")})
        elif name == "repo_search":
            result = handle_repo_search(args)
        elif name == "v10_lookup":
            result = handle_v10_lookup(args)
        elif name == "shell_run":
            result = execute_shell(task["id"], str(args.get("command", "")), int(args.get("timeout", 120)))
            checkpoint(conn, task["id"], step, "shell_run", {"command": args.get("command"), "result_tail": result[-1000:]})
        elif name == "desktop_act":
            action = str(args.get("action", ""))
            result = computer_act(DISPLAY, action, **{k: v for k, v in args.items() if k != "action"})
            time.sleep(0.55)
            visual_label = f"after-{action}"
        elif name == "desktop_screenshot":
            result = f"screenshot captured on private display {DISPLAY}"
            visual_label = "screenshot"
        elif name == "desktop_crop":
            relative, note = save_crop(task["id"], step, args)
            control["visual_override"] = {"relative": relative, "note": note}
            result = f"close-up crop saved as {relative}; {note}"
            visual_label = "crop"
        elif name == "haven_launch":
            result = launch_haven(
                restart=bool(args.get("restart", True)),
                reset_profile=bool(args.get("reset_profile", False)),
            )
            visual_label = "haven-launch"
        elif name == "surface_set":
            result = handle_surface_set(conn, task["id"], args)
        elif name == "progress_update":
            note = str(args.get("note", "")).strip()
            if not note:
                raise ValueError("note is required")
            percent = args.get("percent")
            metadata = task_metadata(task)
            progress = {"note": note, "at": now()}
            if percent is not None:
                progress["percent"] = max(0, min(100, int(percent)))
            metadata["progress"] = progress
            metadata.setdefault("progress_history", []).append(progress)
            conn.execute(
                "UPDATE tasks SET metadata_json=?, updated_at=? WHERE id=?",
                (json.dumps(metadata, ensure_ascii=False), now(), task["id"]),
            )
            conn.commit()
            event(conn, task["id"], "progress", note, progress)
            checkpoint(conn, task["id"], step, "progress", progress)
            result = f"progress recorded: {note}"
        elif name == "register_defect_add":
            surface = str(args.get("surface", task["surface"] or "")).strip()
            summary = str(args.get("summary", "")).strip()
            if not surface or not summary:
                raise ValueError("surface and summary are required")
            evidence_paths = args.get("evidence_paths") if isinstance(args.get("evidence_paths"), list) else []
            result = coordination(
                "defect-add", "--surface", surface, "--summary", summary,
                "--severity", str(args.get("severity", "medium")),
                "--owner", "alora", "--task-id", task["id"],
                "--evidence", *evidence_paths,
            )
            if result.startswith("defect "):
                defect_id = result.split()[1]
                metadata = task_metadata(task)
                metadata.setdefault("defects", []).append({"id": defect_id, "surface": surface, "summary": summary, "at": now()})
                conn.execute(
                    "UPDATE tasks SET metadata_json=?, updated_at=? WHERE id=?",
                    (json.dumps(metadata, ensure_ascii=False), now(), task["id"]),
                )
                conn.commit()
            checkpoint(conn, task["id"], step, "shared defect added", {"result": result})
        elif name == "register_defect_update":
            defect_id = str(args.get("defect_id", "")).strip()
            status = str(args.get("status", "")).strip()
            if not defect_id or status not in {"open", "in_progress", "fixed", "verified", "escalated"}:
                raise ValueError("defect_id and a valid status are required")
            evidence_paths = args.get("evidence_paths") if isinstance(args.get("evidence_paths"), list) else []
            result = coordination(
                "defect-update", defect_id, "--status", status, "--owner", "alora",
                "--note", str(args.get("note", "")), "--evidence", *evidence_paths,
            )
            checkpoint(conn, task["id"], step, "shared defect updated", {"defect_id": defect_id, "status": status})
        elif name == "escalate_to_lead":
            summary = str(args.get("summary", "")).strip()
            evidence_paths = args.get("evidence_paths") if isinstance(args.get("evidence_paths"), list) else []
            blocking = bool(args.get("blocking", False))
            payload = {"summary": summary, "evidence_paths": evidence_paths, "blocking": blocking, "at": now()}
            metadata = task_metadata(task)
            metadata.setdefault("escalations", []).append(payload)
            conn.execute(
                "UPDATE tasks SET metadata_json=?, updated_at=? WHERE id=?",
                (json.dumps(metadata, ensure_ascii=False), now(), task["id"]),
            )
            conn.commit()
            event(conn, task["id"], "escalation", summary, payload)
            checkpoint(conn, task["id"], step, "escalation to lead", payload)
            if blocking:
                control["blocked"] = payload
            result = "escalation recorded to the lead" + (" (blocking)" if blocking else "")
        elif name == "finish_task":
            decision = str(args.get("acceptance_decision", "")).strip()
            if decision not in {"accepted", "changes_required", "blocked"}:
                raise ValueError("acceptance_decision must be accepted, changes_required or blocked")
            payload = {
                "summary": str(args.get("summary", "")).strip(),
                "acceptance_decision": decision,
                "defects": args.get("defects") if isinstance(args.get("defects"), list) else [],
                "evidence_paths": args.get("evidence_paths") if isinstance(args.get("evidence_paths"), list) else [],
                "integration_request": str(args.get("integration_request", "")).strip(),
                "commit_message": str(args.get("commit_message", "")).strip(),
                "at": now(),
            }
            control["finish"] = payload
            event(conn, task["id"], "finish", payload["summary"], payload)
            checkpoint(conn, task["id"], step, "finish requested", payload)
            result = f"finish requested with decision {decision}; the worker will commit the isolated worktree and record the outcome"
        else:
            raise ValueError(f"unknown tool {name}")
    except (Exception, ComputerUseError) as exc:
        result = f"ERROR: {exc}"

    conn.execute(
        "UPDATE tool_calls SET status='completed', result=?, updated_at=? WHERE id=?",
        (result, now(), call_id),
    )
    conn.commit()
    return result, visual_label


def finalize_task(conn: sqlite3.Connection, task_id: str, control: dict[str, Any]) -> None:
    task = conn.execute("SELECT * FROM tasks WHERE id=?", (task_id,)).fetchone()
    finish = control.get("finish")
    blocked = control.get("blocked")
    if finish:
        message = finish.get("commit_message") or f"ALORA: {task['title']}"
        try:
            sha = commit_worktree(message)
        except Exception as exc:
            log(f"commit failed for {task_id}: {exc}")
            event(conn, task_id, "commit.error", str(exc))
            conn.execute(
                "UPDATE tasks SET state='needs_lead', last_error=?, updated_at=? WHERE id=?",
                (f"commit failed: {exc}", now(), task_id),
            )
            conn.commit()
            return
        decision = finish["acceptance_decision"]
        state = "completed" if decision == "accepted" else ("awaiting_feedback" if decision == "changes_required" else "needs_lead")
        integration_state = "ready_for_review" if decision == "accepted" else "none"
        conn.execute(
            """UPDATE tasks SET state=?, finished_at=?, commit_sha=?, acceptance_decision=?,
               result_summary=?, integration_state=?, updated_at=? WHERE id=?""",
            (state, now(), sha, decision, finish["summary"], integration_state, now(), task_id),
        )
        conn.commit()
        event(conn, task_id, "task.finished", f"{decision} at {sha}", {"decision": decision, "commit": sha})
        requirements = json.loads(task["requirements_json"] or "[]")
        workflows = json.loads(task["workflows_json"] or "[]")
        sync = coordination("sync-alora", "--db", str(DB_PATH))
        notify = coordination(
            "notify", "--sender", "alora", "--to", "deepseek", "gemini",
            "--surface", task["surface"] or "", "--requirements", *requirements,
            "--workflows", *workflows, "--commit", sha,
            "--build", "isolated worktree Release build; see evidence",
            "--kind", f"task.{decision}",
            "--message", finish["summary"],
        )
        log(f"task {task_id} finished: {decision} commit={sha} ({sync}; {notify})")
        return
    if blocked:
        try:
            sha = commit_worktree(f"ALORA blocked: {task['title']}")
        except Exception:
            sha = current_commit()
        conn.execute(
            """UPDATE tasks SET state='needs_lead', commit_sha=?, result_summary=?, updated_at=? WHERE id=?""",
            (sha, blocked.get("summary", "Blocking escalation"), now(), task_id),
        )
        conn.commit()
        event(conn, task_id, "task.blocked", blocked.get("summary", ""), blocked)
        log(f"task {task_id} blocked and handed to lead")
        return


def pending_tool_calls(conn: sqlite3.Connection, task_id: str) -> list[dict[str, Any]]:
    rows = load_active_messages(conn, task_id)
    if not rows or rows[-1]["role"] != "assistant" or not rows[-1]["tool_calls_json"]:
        return []
    calls = json.loads(rows[-1]["tool_calls_json"])
    results = {row["tool_call_id"] for row in rows if row["role"] == "tool"}
    return [call for call in calls if str(call.get("id")) not in results]


def seed_task_conversation(conn: sqlite3.Connection, task: sqlite3.Row) -> None:
    rows = conn.execute("SELECT 1 FROM messages WHERE task_id=? AND role='system' LIMIT 1", (task["id"],)).fetchone()
    if rows:
        return
    append_message(conn, task["id"], "system", SYSTEM_PROMPT)
    prompt = task["prompt"]
    workflows = json.loads(task["workflows_json"] or "[]")
    requirements = json.loads(task["requirements_json"] or "[]")
    brief = f"""Task ID: {task['id']}
Title: {task['title']}
Surface: {task['surface'] or '(unspecified)'}
Requirements: {', '.join(requirements) if requirements else '(none specified)'}
Expected UI workflows:
{chr(10).join('- ' + item for item in workflows) if workflows else '- (see task brief)'}

Isolated worktree: {WORKTREE}
Private display: {DISPLAY}
Disposable Haven profile: {HAVEN_PROFILE}
Haven workspace fixture: {HAVEN_WORKSPACE}
Evidence directory: {EVIDENCE_ROOT}/{task['id']}

Task brief:
{prompt}
"""
    append_message(conn, task["id"], "user", brief)


def attach_visual(conn: sqlite3.Connection, task_id: str, step: int, label: str, control: dict[str, Any]) -> str | None:
    """Attach a real screenshot/crop to the conversation and mark meaningful screen change."""
    if label == "crop" and control.get("visual_override"):
        override = control.pop("visual_override")
        relative = override["relative"]
        record_custom_visual(conn, task_id, step, relative, override.get("note", ""))
    else:
        relative = record_visual(conn, task_id, step, label, "")
    try:
        signature = visual_signature(WORKTREE / relative)
    except Exception:
        signature = "unknown"
    previous = control.get("visual_signature")
    if previous is not None and signature != previous:
        control["step_visual_progress"] = True
    control["visual_signature"] = signature
    control["last_visual"] = relative
    return relative


def pause_for_supervision(conn: sqlite3.Connection, task_id: str, step: int, reason: str, detail: dict[str, Any]) -> None:
    conn.execute(
        "UPDATE tasks SET state='needs_lead', last_error=?, updated_at=? WHERE id=?",
        (reason, now(), task_id),
    )
    conn.commit()
    checkpoint(conn, task_id, step, reason, {"state": "needs_lead", **detail})
    event(conn, task_id, "task.progress_supervision", reason, detail)
    log(f"task {task_id} paused by progress supervision: {reason}")


def run_task(conn: sqlite3.Connection, task_id: str) -> None:
    task = conn.execute("SELECT * FROM tasks WHERE id=?", (task_id,)).fetchone()
    if not task:
        return
    ensure_worktree(conn, task)
    task = conn.execute("SELECT * FROM tasks WHERE id=?", (task_id,)).fetchone()
    seed_task_conversation(conn, task)
    step = int(task["step"] or 0)
    control: dict[str, Any] = {}
    supervision = {
        "stall_steps": 0,
        "repeat_steps": 0,
        "last_action_signature": "",
        "warned_stall": False,
        "warned_repeat": False,
        "last_repo_fingerprint": worktree_fingerprint(task_id),
    }
    log(f"running task {task_id}: {task['title']}")

    while True:
        if STOP:
            log("stop requested; task remains resumable")
            return
        step += 1
        heartbeat(conn)
        task = conn.execute("SELECT * FROM tasks WHERE id=?", (task_id,)).fetchone()
        if not task or task["state"] != "running":
            return

        pending = pending_tool_calls(conn, task_id)
        if pending:
            for call in pending:
                function = call.get("function") or {}
                log(f"step {step}: recover tool {function.get('name')} ({call.get('id')})")
                result, label = execute_tool(conn, task, step, call, control)
                append_message(
                    conn, task_id, "tool", _clip(result), tool_call_id=call.get("id"),
                    name=function.get("name"),
                )
                if label:
                    attach_visual(conn, task_id, step, label, control)
                if control.get("finish") or control.get("blocked"):
                    break
            conn.execute("UPDATE tasks SET step=?, updated_at=? WHERE id=?", (step, now(), task_id))
            conn.commit()
            if control.get("finish") or control.get("blocked"):
                finalize_task(conn, task_id, control)
                return
            continue

        response = chat_completion(conn, task_id)
        message = (response.get("choices") or [{}])[0].get("message", {})
        content = message.get("content")
        tool_calls = message.get("tool_calls") or []
        if content is not None and not isinstance(content, str):
            content = json.dumps(content, ensure_ascii=False)
        append_message(conn, task_id, "assistant", content, tool_calls=tool_calls if tool_calls else None)
        conn.execute("UPDATE tasks SET step=?, updated_at=? WHERE id=?", (step, now(), task_id))
        conn.commit()
        log(f"step {step}: assistant {'tool calls=' + str(len(tool_calls)) if tool_calls else 'message'}")

        control["step_visual_progress"] = False
        progress_tools = {
            "repo_write", "repo_edit", "surface_set", "register_defect_add",
            "register_defect_update", "progress_update", "finish_task",
            "escalate_to_lead", "haven_launch",
        }
        tool_progress = False
        names: list[str] = []
        for call in tool_calls:
            function = call.get("function") or {}
            name = str(function.get("name", ""))
            names.append(name)
            log(f"step {step}: tool {name}")
            result, label = execute_tool(conn, task, step, call, control)
            append_message(
                conn, task_id, "tool", _clip(result), tool_call_id=call.get("id"), name=name,
            )
            if label:
                relative = attach_visual(conn, task_id, step, label, control)
                tool_calls_row = conn.execute("SELECT result FROM tool_calls WHERE id=?", (call.get("id"),)).fetchone()
                if tool_calls_row and relative:
                    updated = (tool_calls_row["result"] or result) + f"\nVisual evidence: {relative}"
                    conn.execute(
                        "UPDATE tool_calls SET result=?, updated_at=? WHERE id=?",
                        (updated, now(), call.get("id")),
                    )
                    conn.commit()
            if name in progress_tools:
                tool_progress = True
            if name == "shell_run":
                try:
                    command_text = str(json.loads(function.get("arguments") or "{}").get("command", ""))
                except Exception:
                    command_text = ""
                if "dotnet build" in command_text and "exit_code=0" in result:
                    tool_progress = True
            if control.get("finish") or control.get("blocked"):
                break

        checkpoint(
            conn, task_id, step, "step complete",
            {
                "task_state": "running", "step": step, "tools": names,
                "stall_steps": supervision["stall_steps"],
                "repeat_steps": supervision["repeat_steps"],
            },
        )
        if control.get("finish") or control.get("blocked"):
            finalize_task(conn, task_id, control)
            return

        repo_now = worktree_fingerprint(task_id)
        repo_progress = repo_now != supervision["last_repo_fingerprint"]
        if repo_progress:
            supervision["last_repo_fingerprint"] = repo_now
        visual_progress = bool(control.get("step_visual_progress"))
        semantic_progress = tool_progress or repo_progress or visual_progress

        action_payload = json.dumps(
            [{"name": ((c.get("function") or {}).get("name")), "arguments": ((c.get("function") or {}).get("arguments"))} for c in tool_calls],
            sort_keys=True, ensure_ascii=False,
        )
        action_signature = hashlib.sha256(action_payload.encode()).hexdigest() if tool_calls else ""
        if action_signature and action_signature == supervision["last_action_signature"]:
            supervision["repeat_steps"] += 1
        else:
            supervision["repeat_steps"] = 1 if action_signature else 0
            supervision["warned_repeat"] = False
        supervision["last_action_signature"] = action_signature

        if semantic_progress:
            if supervision["stall_steps"] > 0:
                event(conn, task_id, "progress.resumed", f"Semantic progress after {supervision['stall_steps']} stalled steps")
            supervision["stall_steps"] = 0
            supervision["warned_stall"] = False
        else:
            supervision["stall_steps"] += 1

        if supervision["stall_steps"] >= STALL_PAUSE_STEPS:
            pause_for_supervision(
                conn, task_id, step,
                f"No semantic or visual progress for {supervision['stall_steps']} consecutive steps; preserved for durable recovery",
                {"stall_steps": supervision["stall_steps"], "repeat_steps": supervision["repeat_steps"], "visual": control.get("last_visual")},
            )
            return
        if supervision["repeat_steps"] >= REPEAT_PAUSE_COUNT and not semantic_progress:
            pause_for_supervision(
                conn, task_id, step,
                f"Automatic loop detection: identical action repeated {supervision['repeat_steps']} times without progress",
                {"stall_steps": supervision["stall_steps"], "repeat_steps": supervision["repeat_steps"], "visual": control.get("last_visual")},
            )
            return
        if supervision["stall_steps"] >= STALL_WARN_STEPS and not supervision["warned_stall"]:
            supervision["warned_stall"] = True
            append_message(
                conn, task_id, "user",
                "[Automatic progress supervision] No semantic or visual progress has been detected for "
                f"{supervision['stall_steps']} steps. Re-inspect the actual screenshot and visible window list. "
                "Use desktop_crop for a close-up if needed, choose a different control or path, or finish/escalate honestly. "
                "Do not repeat the same action without changing state.",
            )
            event(conn, task_id, "progress.warning", f"No progress for {supervision['stall_steps']} steps")
        if supervision["repeat_steps"] >= REPEAT_WARN_COUNT and not supervision["warned_repeat"] and not semantic_progress:
            supervision["warned_repeat"] = True
            append_message(
                conn, task_id, "user",
                "[Automatic loop detection] The same tool action has repeated "
                f"{supervision['repeat_steps']} times without progress. Stop repeating it. "
                "Inspect the current screenshot/window list, pick a materially different control, or finish/escalate honestly.",
            )
            event(conn, task_id, "progress.loop_warning", f"Repeated action {supervision['repeat_steps']} times")


def next_task(conn: sqlite3.Connection) -> sqlite3.Row | None:
    running = conn.execute("SELECT * FROM tasks WHERE state='running' ORDER BY updated_at ASC LIMIT 1").fetchone()
    if running:
        return running
    queued = conn.execute("SELECT * FROM tasks WHERE state='queued' ORDER BY created_at ASC LIMIT 1").fetchone()
    if not queued:
        return None
    conn.execute(
        "UPDATE tasks SET state='running', started_at=COALESCE(started_at, ?), updated_at=? WHERE id=?",
        (now(), now(), queued["id"]),
    )
    if queued["surface"]:
        surface = conn.execute("SELECT status FROM surfaces WHERE surface_id=?", (queued["surface"],)).fetchone()
        if surface and surface["status"] in ("awaiting_ui_ux_acceptance", "not_started", "implementation_complete", "changes_required"):
            conn.execute(
                "UPDATE surfaces SET status='acceptance_in_progress', updated_at=?, updated_by='alora' WHERE surface_id=?",
                (now(), queued["surface"]),
            )
    conn.commit()
    event(conn, queued["id"], "task.started", "Worker claimed queued task")
    requirements = json.loads(queued["requirements_json"] or "[]")
    workflows = json.loads(queued["workflows_json"] or "[]")
    if queued["surface"]:
        coordination("surface", queued["surface"], "--status", "acceptance_in_progress", "--owner", "alora", "--requirements", *requirements, "--workflows", *workflows, "--notes", f"ALORA task {queued['id']} in progress")
    coordination(
        "notify", "--sender", "alora", "--to", "deepseek", "gemini",
        "--surface", queued["surface"] or "", "--requirements", *requirements, "--workflows", *workflows,
        "--kind", "task.started", "--message", f"ALORA started task {queued['id']}: {queued['title']}",
    )
    return conn.execute("SELECT * FROM tasks WHERE id=?", (queued["id"],)).fetchone()


def serve() -> int:
    global STOP
    signal.signal(signal.SIGTERM, _on_stop)
    signal.signal(signal.SIGINT, _on_stop)
    STATE_DIR.mkdir(parents=True, exist_ok=True)
    os.chmod(STATE_DIR, 0o700)
    conn = db()
    init_db(conn)
    instance_id = worker_instance_id(conn)
    set_meta(conn, "worker_pid", str(os.getpid()))
    heartbeat(conn)
    register_alora_worker()
    log(f"ALORA worker {VERSION} started; instance={instance_id}; model={MODEL}; state={DB_PATH}; worktree={WORKTREE}")
    event(conn, None, "worker.start", f"ALORA worker {VERSION} started", {"instance_id": instance_id, "pid": os.getpid(), "model": MODEL, "worktree": str(WORKTREE)})
    try:
        ensure_model_loaded(conn, None, announce=True)
    except Exception as exc:
        log(f"model load deferred: {exc}")
        event(conn, None, "model.load.deferred", str(exc))
    while not STOP:
        try:
            heartbeat(conn)
            task = next_task(conn)
            if not task:
                time.sleep(POLL_SECONDS)
                continue
            run_task(conn, task["id"])
            heartbeat(conn)
        except Exception as exc:
            detail = f"{type(exc).__name__}: {exc}"
            log(f"worker loop error: {detail}")
            try:
                task = conn.execute("SELECT * FROM tasks WHERE state='running' ORDER BY updated_at ASC LIMIT 1").fetchone()
                if task:
                    conn.execute(
                        "UPDATE tasks SET last_error=?, updated_at=? WHERE id=?",
                        (detail[:2000], now(), task["id"]),
                    )
                    conn.commit()
                    event(conn, task["id"], "worker.error", detail[:1000], {"trace": traceback.format_exc()[-3000:]})
                    # Do not mark failed: keep the checkpoint resumable after endpoint/GUI recovery.
                    time.sleep(8)
                else:
                    time.sleep(POLL_SECONDS)
            except Exception:
                time.sleep(POLL_SECONDS)
    log("ALORA worker stopped")
    try:
        event(conn, None, "worker.stop", "ALORA worker stopped")
    except Exception:
        pass
    conn.close()
    return 0


def _on_stop(signum: int, frame: Any) -> None:
    global STOP
    STOP = True


if __name__ == "__main__":
    raise SystemExit(serve())
