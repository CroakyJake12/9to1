#!/usr/bin/env python3
"""Shared cross-process SDK lane broker (shell counterpart of the native scheduler).

Protocol shared with DeveloperSdkLaneScheduler in the native agent host:
  state dir ~/.local/state/9to1-sdk-lanes (override NINETOONE_SDK_LANE_STATE_DIR)
  broker.lock          short flock serialising admission decisions only
  lane-<n>.lock        slot flock held for the whole operation (n = 1..8)
  tree-<sha256>.lock   per-worktree flock held for the whole operation
  tickets/<id>.json    {id, tree_key, tree_root, pid, priority,
                        enqueued_unix_ms, slot, detail}

Admission: at most --max-slots (default 8) lanes, one per worktree, live
MemAvailable >= guard + reserve * (active + 1), fair FIFO within priority
bands with aging (+1 per 60s waited, cap +3); priority 2 is the owner lane.
The legacy global lock (~/.local/state/9to1-sdk.lock) is honoured only when
its holder's cwd is inside this worktree (transition drain); it is never
unlinked or taken globally by this broker.

Usage:
  sdk_lane_broker.py run --priority 2 --timeout 900 --log OUT.log \
      --floor-mib 8192 -- ~/.dotnet/dotnet build ...
  sdk_lane_broker.py status [--state-dir DIR]

Exit codes: child exit code on completion; 75 when admission deferred past
--timeout (retryable, nothing was started); 2 on usage errors.
"""
from __future__ import annotations

import argparse
import fcntl
import hashlib
import json
import os
import subprocess
import sys
import time
import uuid
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

PRIORITY_NORMAL, PRIORITY_HIGH, PRIORITY_PRIORITY = 0, 1, 2


def default_state_dir() -> Path:
    env = os.environ.get("NINETOONE_SDK_LANE_STATE_DIR")
    if env:
        return Path(env).expanduser().resolve()
    return (Path.home() / ".local" / "state" / "9to1-sdk-lanes").resolve()


def legacy_lock_path() -> Path:
    return Path.home() / ".local" / "state" / "9to1-sdk.lock"


def tree_key(root: Path) -> str:
    return hashlib.sha256(str(root.resolve()).encode()).hexdigest()


def mem_available_mib():
    try:
        for line in Path("/proc/meminfo").read_text().splitlines():
            if line.startswith("MemAvailable:"):
                return int(line.split()[1]) // 1024
    except (OSError, ValueError, IndexError):
        return None
    return None


def pid_alive(pid: int) -> bool:
    try:
        os.kill(pid, 0)
        return True
    except OSError:
        return False


def effective_priority(ticket, now_ms) -> int:
    waited_s = max(0, (now_ms - ticket["enqueued_unix_ms"]) // 1000)
    return ticket["priority"] + min(3, waited_s // 60)


class Broker:
    def __init__(self, state_dir: Path, max_slots: int, guard_mib: int, reserve_mib: int):
        self.state = state_dir
        self.tickets_dir = state_dir / "tickets"
        self.max_slots = max_slots
        self.guard_mib = guard_mib
        self.reserve_mib = reserve_mib
        self.tickets_dir.mkdir(parents=True, exist_ok=True)

    def _broker_lock(self):
        fd = os.open(self.state / "broker.lock", os.O_RDWR | os.O_CREAT, 0o600)
        deadline = time.monotonic() + 10
        while True:
            try:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                return fd
            except OSError:
                if time.monotonic() >= deadline:
                    os.close(fd)
                    raise TimeoutError("broker lock acquisition timed out")
                time.sleep(0.005)

    def _ticket_path(self, tid: str) -> Path:
        return self.tickets_dir / f"{tid}.json"

    def _write_ticket(self, ticket):
        tmp = self._ticket_path(ticket["id"]).with_suffix(f".json.tmp-{os.getpid()}")
        tmp.write_text(json.dumps(ticket))
        os.replace(tmp, self._ticket_path(ticket["id"]))

    def _read_ticket(self, tid: str):
        try:
            return json.loads(self._ticket_path(tid).read_text())
        except (OSError, ValueError):
            return None

    def _read_all(self):
        out = []
        for p in sorted(self.tickets_dir.glob("*.json")):
            try:
                out.append(json.loads(p.read_text()))
            except (OSError, ValueError):
                continue
        return out

    def _prune(self, tickets):
        for t in tickets:
            if t["pid"] != os.getpid() and not pid_alive(t["pid"]):
                try:
                    self._ticket_path(t["id"]).unlink()
                except OSError:
                    pass

    def _legacy_same_tree(self, root: Path):
        legacy = legacy_lock_path()
        if not legacy.exists():
            return None
        try:
            locks = Path("/proc/locks").read_text()
        except OSError:
            return None
        if "FLOCK" not in locks:
            return None
        target = str(legacy.resolve())
        for proc in Path("/proc").iterdir():
            if not proc.name.isdigit():
                continue
            pid = int(proc.name)
            if pid == os.getpid():
                continue
            fd_dir = proc / "fd"
            try:
                fds = list(fd_dir.iterdir())
            except OSError:
                continue
            holds = False
            for fd in fds:
                try:
                    if os.readlink(fd) == target:
                        holds = True
                        break
                except OSError:
                    continue
            if not holds:
                continue
            try:
                cwd = Path(os.readlink(proc / "cwd")).resolve()
            except OSError:
                continue
            root_r = root.resolve()
            if cwd == root_r or root_r in cwd.parents:
                return f"legacy global SDK lock held for this worktree (PID {pid})"
        return None

    def _memory_admits(self, active: int):
        avail = mem_available_mib()
        if avail is None:
            # Fail closed: admission requires measured headroom (live broker fix).
            return False, "MemAvailable unavailable"
        required = self.guard_mib + self.reserve_mib * (active + 1)
        if avail >= required:
            return True, None
        return False, f"MemAvailable {avail} MiB < required {required} MiB"

    def _try_flock(self, path: Path):
        fd = os.open(path, os.O_RDWR | os.O_CREAT, 0o600)
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return fd
        except OSError:
            os.close(fd)
            return None

    def admit(self, mine):
        """Returns (slot, tree_fd, slot_fd) or (0, None, None); updates my detail."""
        fd = self._broker_lock()
        try:
            tickets = self._read_all()
            self._prune(tickets)
            tickets = self._read_all()
            admitted = [t for t in tickets if t["slot"] > 0]
            waiting = [t for t in tickets if t["slot"] == 0]
            now_ms = int(time.time() * 1000)
            ordered = sorted(
                waiting,
                key=lambda t: (-effective_priority(t, now_ms), t["enqueued_unix_ms"], t["id"]),
            )
            used_slots = {t["slot"] for t in admitted}
            used_trees = {t["tree_key"] for t in admitted}
            legacy = self._legacy_same_tree(Path(mine["tree_root"]))
            # Transitional shell builds hold slot flocks without native tickets.
            # Probe real flock ownership and count/skip occupied slots (live fix,
            # parity with DeveloperSdkLaneScheduler 0a345ef32).
            for n in range(1, self.max_slots + 1):
                if n in used_slots:
                    continue
                probe = self._try_flock(self.state / f"lane-{n}.lock")
                if probe is None:
                    used_slots.add(n)
                else:
                    os.close(probe)
            active = len(used_slots)
            if legacy_lock_path().exists():
                probe = self._try_flock(legacy_lock_path())
                if probe is None:
                    active += 1
                else:
                    os.close(probe)
            result = (0, None, None)
            for cand in ordered:
                reason = None
                if cand["tree_key"] in used_trees:
                    reason = "another SDK operation is admitted for this worktree"
                elif cand["id"] == mine["id"] and legacy:
                    reason = legacy
                elif active >= self.max_slots:
                    reason = f"all {self.max_slots} SDK lanes are occupied"
                else:
                    ok, mreason = self._memory_admits(active)
                    if not ok:
                        reason = mreason
                if reason:
                    if cand["id"] == mine["id"]:
                        cur = self._read_ticket(mine["id"])
                        if cur and cur.get("detail") != reason:
                            cur["detail"] = reason
                            self._write_ticket(cur)
                    continue
                slot = next(s for s in range(1, self.max_slots + 1) if s not in used_slots)
                if cand["id"] == mine["id"]:
                    tree_fd = self._try_flock(self.state / f"tree-{mine['tree_key']}.lock")
                    if tree_fd is None:
                        cur = self._read_ticket(mine["id"])
                        if cur:
                            cur["detail"] = "lane/tree flock is held by another process"
                            self._write_ticket(cur)
                        continue
                    slot_fd = self._try_flock(self.state / f"lane-{slot}.lock")
                    if slot_fd is None:
                        os.close(tree_fd)
                        continue
                    mine["slot"] = slot
                    mine["detail"] = None
                    self._write_ticket(mine)
                    result = (slot, tree_fd, slot_fd)
                # Reserve other waiting tickets in memory only. Their owners
                # acquire their own real flocks before publishing admission;
                # persisting a slot here would strand their admission loop.
                used_slots.add(slot)
                used_trees.add(cand["tree_key"])
                active += 1
                if cand["id"] == mine["id"]:
                    break
            return result
        finally:
            fcntl.flock(fd, fcntl.LOCK_UN)
            os.close(fd)

    def release(self, ticket, tree_fd, slot_fd):
        try:
            fd = self._broker_lock()
            try:
                cur = self._read_ticket(ticket["id"])
                if cur and cur.get("slot") == ticket["slot"]:
                    self._ticket_path(ticket["id"]).unlink(missing_ok=True)
            finally:
                fcntl.flock(fd, fcntl.LOCK_UN)
                os.close(fd)
        except Exception:
            try:
                self._ticket_path(ticket["id"]).unlink(missing_ok=True)
            except OSError:
                pass
        for f in (tree_fd, slot_fd):
            if f is not None:
                try:
                    fcntl.flock(f, fcntl.LOCK_UN)
                    os.close(f)
                except OSError:
                    pass


def git_toplevel() -> Path:
    out = subprocess.run(["git", "rev-parse", "--show-toplevel"],
                         capture_output=True, text=True, check=True)
    return Path(out.stdout.strip()).resolve()


def cmd_run(args) -> int:
    root = Path(args.tree_root).resolve() if args.tree_root else git_toplevel()
    broker = Broker(args.state_dir, args.max_slots, args.guard_mib, args.reserve_mib)
    ticket = {
        "id": uuid.uuid4().hex,
        "tree_key": tree_key(root),
        "tree_root": str(root),
        "pid": os.getpid(),
        "priority": args.priority,
        "enqueued_unix_ms": int(time.time() * 1000),
        "slot": 0,
        "detail": None,
    }
    broker._write_ticket(ticket)
    deadline = time.monotonic() + args.timeout
    slot, tree_fd, slot_fd = 0, None, None
    try:
        while True:
            slot, tree_fd, slot_fd = broker.admit(ticket)
            if slot:
                break
            cur = broker._read_ticket(ticket["id"]) or ticket
            if time.monotonic() >= deadline:
                print(f"SDK admission deferred: {cur.get('detail') or 'no lane available'} "
                      f"(waited {args.timeout}s); nothing was started", file=sys.stderr)
                return 75
            print(f"Waiting for SDK lane admission in {args.state_dir}...", file=sys.stderr)
            time.sleep(0.25)
        print(f"[SDK SCHEDULER] Admitted to SDK lane {slot} for {root} (priority {args.priority}).")
        from guarded_lowmem_build import guarded
        outcome = guarded(args.command, floor_mib=args.floor_mib, timeout=args.child_timeout,
                          log=args.log, nice=not args.no_nice)
        print(json.dumps(outcome, indent=2))
        if outcome["result"] == "OK":
            return 0
        return 124 if "MEM GUARD" in outcome["result"] else 1
    finally:
        if slot:
            ticket["slot"] = slot
            broker.release(ticket, tree_fd, slot_fd)
        else:
            try:
                broker._ticket_path(ticket["id"]).unlink(missing_ok=True)
            except OSError:
                pass


def cmd_status(args) -> int:
    broker = Broker(args.state_dir, args.max_slots, args.guard_mib, args.reserve_mib)
    tickets = broker._read_all()
    broker._prune(tickets)
    tickets = broker._read_all()
    print(json.dumps({
        "state_dir": str(args.state_dir),
        "mem_available_mib": mem_available_mib(),
        "guard_mib": args.guard_mib,
        "reserve_per_slot_mib": args.reserve_mib,
        "max_slots": args.max_slots,
        "admitted": [t for t in tickets if t["slot"] > 0],
        "waiting": [t for t in tickets if t["slot"] == 0],
    }, indent=2))
    return 0


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    for name in ("run", "status"):
        p = sub.add_parser(name)
        p.add_argument("--state-dir", type=Path, default=default_state_dir())
        p.add_argument("--max-slots", type=int, default=8)
        p.add_argument("--guard-mib", type=int, default=8192)
        p.add_argument("--reserve-mib", type=int, default=4096)
        if name == "run":
            p.add_argument("--priority", type=int, choices=[0, 1, 2], default=0)
            p.add_argument("--timeout", type=float, default=600, help="admission wait seconds")
            p.add_argument("--tree-root", default=None)
            p.add_argument("--floor-mib", type=int, default=8192)
            p.add_argument("--child-timeout", type=int, default=3600)
            p.add_argument("--log", default=None)
            p.add_argument("--no-nice", action="store_true")
            p.add_argument("command", nargs=argparse.REMAINDER)
    args = ap.parse_args(argv)
    if args.max_slots < 1 or args.max_slots > 8:
        ap.error("--max-slots must be between 1 and 8")
    if args.cmd == "status":
        return cmd_status(args)
    args.command = [c for c in args.command if c != "--"]
    if not args.command:
        print("REFUSED: no command given", file=sys.stderr)
        return 2
    return cmd_run(args)


if __name__ == "__main__":
    sys.exit(main())
