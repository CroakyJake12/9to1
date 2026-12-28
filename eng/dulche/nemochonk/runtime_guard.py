"""Emergency actions for this one Dulche service, never process-name matches."""
from pathlib import Path
import os
import re
import subprocess
import sys


def main(action):
    directory = Path(__file__).resolve().parent
    if not re.fullmatch(r"dulche-mistral-5-nano-gsq-iq3-s-[0-9a-f]{12}", directory.name):
        return 1
    unit = directory.name + ".service"
    ctl = ["systemctl", "--user"]
    query = subprocess.run([*ctl, "show", unit, "-p", "ActiveState", "-p", "MainPID",
                            "-p", "FragmentPath", "-p", "ControlGroup", "-p", "DropInPaths"],
                           capture_output=True, text=True, timeout=3, check=True)
    state = dict(row.split("=", 1) for row in query.stdout.splitlines())
    source = Path.home() / ".config/systemd/user" / unit
    if (state["FragmentPath"] != str(source) or state["DropInPaths"] or source.is_symlink()
            or source.read_bytes() != (directory / "service.unit").read_bytes()):
        return 1
    group = f"/user.slice/user-{os.getuid()}.slice/user@{os.getuid()}.service/app.slice/{unit}"
    if state["ControlGroup"] not in ("", group):
        return 1
    if state["ActiveState"] in ("failed", "inactive") and int(state["MainPID"]) == 0:
        try:
            events = (Path("/sys/fs/cgroup" + group) / "cgroup.events").read_text()
            return 0 if "populated 0" in events.splitlines() else 1
        except FileNotFoundError:
            return 0
    if action == "verify":
        return 1
    args = {"stop": ["stop", "--no-block"], "kill": ["kill", "--signal=KILL", "--kill-whom=all"]}[action]
    return subprocess.run([*ctl, *args, unit], capture_output=True, timeout=3).returncode


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
