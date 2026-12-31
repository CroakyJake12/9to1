"""Build the private Linux x64 pipe encoders from the original FFmpeg gitlink.
Run only under the repository build guard, inside the serial SDK slot.
"""
from __future__ import annotations
import gzip
import hashlib
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
SOURCE = HERE / "FFmpeg"
PIN = "74e4393595cf2b5857f0da925c4e0dd74ea306e5"
TARGET = HERE / "obj" / "linux-x64"
PACKAGES = HERE / "obj" / "headers"
HEADERS = {
    "libvpx-dev_1.14.0-1ubuntu2.3_amd64.deb":
        "2a0014edef6130e5d515242a4d42077acf2fd8928b6cacae71797b62552f69a3",
    "libmp3lame-dev_3.100-6build1_amd64.deb":
        "9c20ee84a092fbe7f2dae8b0b0a9defe8eaba54a26cd72865d728617d298643d",
}
FLAGS = [
    "--disable-everything", "--disable-autodetect", "--disable-network", "--disable-devices",
    "--disable-hwaccels", "--disable-avdevice", "--disable-ffplay", "--disable-doc", "--disable-debug",
    "--disable-x86asm", "--disable-gpl", "--disable-nonfree", "--disable-version3",
    "--enable-pthreads", "--enable-zlib", "--enable-libmp3lame", "--enable-libvpx",
    "--enable-protocol=pipe", "--enable-demuxer=wav,image2pipe,matroska,flac,mp3",
    "--enable-muxer=flac,mp3,webm,matroska", "--enable-parser=png,mpegaudio,flac,vp9",
    "--enable-decoder=pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le,png,mp3,mp3float,flac,vp9",
    "--enable-encoder=flac,libmp3lame,libvpx_vp9", "--enable-filter=aresample,scale",
]
FILES = ("ffmpeg", "ffprobe", "FFmpeg-9.1.tar.gz")


def demand(value: bool, reason: str) -> None:
    if not value:
        raise SystemExit(reason)


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def git(*args: str) -> str:
    return subprocess.check_output(["git", "-C", SOURCE, *args], text=True).strip()


def matches(directory: Path, expected: dict[str, str], notices: Path | None = None) -> bool:
    if not expected:
        return False
    for name in FILES:
        path = (notices if notices and name.endswith(".gz") else directory) / name
        if path.is_symlink() or not path.is_file() or digest(path) != expected[name]:
            return False
        if not name.endswith(".gz") and not os.access(path, os.X_OK):
            return False
    return True


def verify(directory: Path, expected: dict[str, str]) -> None:
    notices = directory / "ThirdPartyNotices" / "Create"
    demand(matches(directory / "tools" / "create", expected, notices), "Published media files differ from the pins.")
    for source in (SOURCE / "COPYING.LGPLv2.1", SOURCE / "LICENSE.md", SOURCE / "CREDITS",
                   HERE / "README.md", HERE / "build_linux.py", HERE / "linux-x64.sha256",
                   HERE / "libvpx9.copyright", HERE / "libmp3lame0.copyright"):
        published = notices / source.name
        demand(not published.is_symlink() and published.is_file() and digest(published) == digest(source),
               f"Missing or changed Create notice {source.name}.")
    print("Verified Create media, source and notices", PIN)


def build(work: Path) -> None:
    src = work / "source"
    out = work / "delivery"
    src.mkdir()
    out.mkdir()
    raw = work / "ffmpeg.tar"
    with raw.open("xb") as archive:
        subprocess.run(["git", "-C", SOURCE, "archive", "--format=tar", "--prefix=FFmpeg-9.1/", PIN],
                       stdout=archive, check=True)
    with raw.open("rb") as source, (out / FILES[-1]).open("xb") as dest:
        with gzip.GzipFile(fileobj=dest, filename="", mode="wb", mtime=0) as packed:
            shutil.copyfileobj(source, packed)
    subprocess.run(["tar", "xf", raw, "--strip-components=1", "-C", src], check=True)
    env = {"PATH": "/usr/bin:/bin", "HOME": str(work), "LC_ALL": "C", "TZ": "UTC", "TMPDIR": str(work),
           "SOURCE_DATE_EPOCH": git("show", "-s", "--format=%ct", PIN),
           "CUDA_VISIBLE_DEVICES": "-1", "NVIDIA_VISIBLE_DEVICES": "none", "LIBGL_ALWAYS_SOFTWARE": "1"}
    if PACKAGES.is_dir():
        # Verify Ubuntu development packages, then expose only the headers
        # and links to the system's shared ABIs. No installation or static codec archive.
        for name, sha in HEADERS.items():
            package = PACKAGES / name
            demand(package.is_file() and not package.is_symlink() and digest(package) == sha,
                   f"Missing or changed development package {name}. See the Create media build instructions.")
            subprocess.run(["dpkg-deb", "-x", package, work / "headers"], check=True, env=env)
        libs = work / "lib"
        libs.mkdir()
        for name, soname in (("libmp3lame", "libmp3lame.so.0"), ("libvpx", "libvpx.so.9")):
            original = (Path("/usr/lib/x86_64-linux-gnu") / soname).resolve(strict=True)
            (libs / (name + ".so")).symlink_to(original)
        env.update(CPATH=str(work / "headers/usr/include"), LIBRARY_PATH=str(libs))
    subprocess.run(["./configure", *FLAGS], check=True, cwd=src, env=env)
    config = (src / "config.h").read_text()
    for feature in ("GPL", "NONFREE", "VERSION3", "NETWORK", "AVDEVICE"):
        demand(f"#define CONFIG_{feature} 0" in config, f"Unexpected FFmpeg configuration: {feature}")
    subprocess.run(["make", "-j3", "ffmpeg", "ffprobe"], cwd=src, env=env, check=True)
    for name in FILES[:2]:
        binary = src / name
        deps = subprocess.check_output(["readelf", "-d", binary], env=env, text=True)
        demand("libmp3lame.so.0" in deps and "libvpx.so.9" in deps and
               "RUNPATH" not in deps and "RPATH" not in deps, "Unexpected dynamic codec libraries.")
        version = subprocess.check_output([binary, "-version"], env=env, text=True)
        demand(version.startswith(f"{name} version 9.1 "), "Unexpected media runtime version.")
        shutil.copyfile(binary, out / name)
        (out / name).chmod(0o755)
    report = subprocess.check_output([out / "ffmpeg", "-hide_banner", "-encoders"], env=env, text=True)
    encoders = {line.split()[1] for line in report.splitlines() if len(line.split()) > 1}
    demand({"libmp3lame", "libvpx-vp9", "flac"} <= encoders, "Missing required audio or video encoder.")


def main() -> None:
    demand(platform.system() == "Linux" and platform.machine() == "x86_64", "Linux x64 required.")
    demand(SOURCE.is_dir() and not SOURCE.is_symlink() and
           Path(git("rev-parse", "--show-toplevel")).resolve() == SOURCE and git("rev-parse", "HEAD") == PIN,
           "Initialise the Create FFmpeg gitlink at its pinned revision.")
    demand(not git("--no-optional-locks", "status", "--porcelain"), "Preserve and review changed FFmpeg sources.")
    demand(not (HERE / "obj").is_symlink() and not TARGET.is_symlink(), "Invalid Create output path.")
    lock = HERE / "linux-x64.sha256"
    expected: dict[str, str] = {}
    if lock.exists():
        for line in lock.read_text().splitlines():
            sha, name = line.split()
            demand(name not in expected, "Duplicate checked media path.")
            expected[name] = sha
        demand(set(expected) == set(FILES), "Invalid media digest list.")
    if len(sys.argv) == 3 and sys.argv[1] == "--verify":
        verify(Path(sys.argv[2]), expected)
        return
    candidate = sys.argv[1:] == ["--candidate"]
    demand(candidate or len(sys.argv) == 1, "Expected --candidate, --verify DIR, or no arguments.")
    demand(candidate or bool(expected), "Review the candidate media hashes first.")
    if not candidate and matches(TARGET, expected):
        print("Create media package matches the pinned build", PIN)
        return
    with tempfile.TemporaryDirectory(prefix="nine-create-", dir="/tmp") as private:
        work = Path(private)
        build(work)
        out = work / "delivery"
        manifest = "".join(f"{digest(out / name)}  {name}\n" for name in FILES)
        print(manifest, end="")
        if candidate:
            return
        demand(matches(out, expected), "Review the rebuilt package before updating the pinned hashes.")
        TARGET.mkdir(parents=True, exist_ok=True)
        for name in FILES:
            with tempfile.NamedTemporaryFile(dir=TARGET, delete=False) as target:
                with (out / name).open("rb") as source:
                    shutil.copyfileobj(source, target)
            temp = Path(target.name)
            temp.chmod(0o644 if name.endswith(".gz") else 0o755)
            temp.replace(TARGET / name)
        demand(matches(TARGET, expected), "Create output changed during staging.")


if __name__ == "__main__":
    main()
