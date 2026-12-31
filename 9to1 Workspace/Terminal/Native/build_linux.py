"""Compile the 9to1 Linux x64 terminal bridge without running donor build scripts."""
import hashlib
import os
from pathlib import Path
import platform
import subprocess
import sys
import tempfile

PIN = "934bc2fbf21800ac3458a499df8820ca5fb45fd3"
NATIVE = Path(__file__).resolve().parent
TERMINAL = NATIVE.parent
SOURCE = TERMINAL / "Source" / "libvterm"
REPO = TERMINAL.parents[1]


def git(folder, *args):
    return subprocess.check_output(
        ["git", "--no-optional-locks", "-C", folder, *args], text=True
    ).strip()


def verify():
    if sys.platform != "linux" or platform.machine() != "x86_64":
        raise SystemExit("Use a native Linux x64 builder for Terminal.")
    if not (SOURCE / ".git").exists() or SOURCE.is_symlink():
        raise SystemExit("Initialise the pinned Terminal/Source/libvterm submodule before building.")
    if (git(REPO, "rev-parse", "HEAD:" + SOURCE.relative_to(REPO).as_posix()) != PIN
            or git(SOURCE, "rev-parse", "HEAD") != PIN
            or git(SOURCE, "status", "--porcelain", "--ignored")
            or git(REPO, "status", "--porcelain", "--", str(NATIVE))):
        raise SystemExit("Terminal requires the exact committed bridge and unmodified libvterm pin.")


def main():
    verify()
    target = Path(sys.argv[1]).resolve()
    if (target.name != "libnine_terminal.so"
            or target.parent.parent != TERMINAL / "obj" / "terminal-linux-x64"):
        raise SystemExit("Unexpected Terminal build destination.")
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target.parent) as folder:
        image = Path(folder) / target.name
        subprocess.run([
            "cc", "-std=gnu11", "-O2", "-fPIC", "-fstack-protector-strong", "-D_FORTIFY_SOURCE=2",
            "-Werror=incompatible-pointer-types", "-Werror=implicit-function-declaration",
            "-shared", "-Wl,-z,defs,-z,relro,-z,now,-z,noexecstack", "-Wl,-soname,libnine_terminal.so",
            "-I", SOURCE / "include", NATIVE / "terminal.c", *sorted((SOURCE / "src").glob("*.c")),
            "-lutil", "-o", image
        ], check=True)
        verify()
        digest = hashlib.sha256(image.read_bytes()).hexdigest()
        os.replace(image, target)
        print(f"Terminal ABI Linux x64 · libvterm {PIN} · SHA-256 {digest}")


if __name__ == "__main__":
    main()
