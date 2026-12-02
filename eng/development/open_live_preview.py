#!/usr/bin/env python3
"""Open the currently approved managed preview, or focus its existing window."""
import argparse
from datetime import datetime, timezone
import json
import shutil
import subprocess
import sys
import time

import live_preview as preview


def focus_owned_window(root):
    deadline = time.monotonic() + 15
    title = preview.config(root).get("window_title", "9to1")
    preview.require(shutil.which("wmctrl"), "wmctrl is required to focus the development window")
    while time.monotonic() < deadline:
        state = preview.status(root)
        preview.require(state["state"] == "RUNNING", "The managed application stopped before its window appeared")
        pid = str(state["process"]["pid"])
        listing = subprocess.run(["wmctrl", "-lp"], capture_output=True, text=True, check=True)
        for line in listing.stdout.splitlines():
            fields = line.split(None, 4)
            if len(fields) == 5 and fields[2] == pid and fields[4] == title:
                # Revalidate ownership immediately before addressing this exact window.
                current = preview.status(root)
                preview.require(current["state"] == "RUNNING" and current["process"] == state["process"],
                                "The managed process changed while its window was being selected")
                subprocess.run(["wmctrl", "-ia", fields[0]], check=True)
                return current
        time.sleep(0.2)
    raise preview.Refusal("The managed application has not exposed its main window; no replacement was started")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--state-root", required=True)
    args = parser.parse_args()
    root = None
    try:
        root = preview.private_root(args.state_root)
        state = preview.status(root)
        action = "FOCUSED"
        if state["state"] != "RUNNING":
            preview.require(state["state"] == "EXITED_CLEANLY",
                            "The managed application requires review before it can be opened")
            current = preview.current(root)
            preview.require(current and current.get("manifest") and current.get("manifest_sha256"),
                            "No approved managed runtime is configured")
            preview.require(preview.hashed(preview.absolute(current["manifest"])) == current["manifest_sha256"],
                            "The previously approved runtime manifest changed")
            preview.start(root, current["manifest"])
            action = "STARTED"
        state = focus_owned_window(root)
        result = {"at": datetime.now(timezone.utc).isoformat(), "action": action,
                  "run_id": state["run_id"], "source_revision": state["source_revision"],
                  "process": state["process"]}
        with (root / "desktop-launcher.log").open("a", encoding="utf-8") as log:
            log.write(json.dumps(result) + "\n")
        print(json.dumps(result))
    except Exception as error:
        message = "Development launcher refused: " + str(error)
        if root is not None:
            with (root / "desktop-launcher.log").open("a", encoding="utf-8") as log:
                log.write(json.dumps({"at": datetime.now(timezone.utc).isoformat(), "error": message}) + "\n")
        print(message, file=sys.stderr)
        if shutil.which("notify-send"):
            subprocess.run(["notify-send", "9to1 Development", message], check=False)
        raise SystemExit(2) from error


if __name__ == "__main__":
    main()
