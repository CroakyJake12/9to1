#!/usr/bin/env python3
"""Compose an unsigned Games HUD release input; signing and admission are independent."""
import io
import json
import sys
import zipfile
from pathlib import Path

from prepare_private_clean_hud_canary import ARCHIVE_LICENSE_SOURCE, ENGINE_FEED, MANIFEST, PACKAGE_ID, PROOF, exact
from scan_games_hud_closure import BASE_DENY, Scanner, checked_json, provenance, read_local, require, sha
from stage_games_cui_hud import nupkg

RELEASE = "0.1.0-preview.2"
CLOSURE = "50f83836b5e2b003e063bba3c972e4e67e882903dd454c14bce4913eb35ad125"
RUNTIME_SOURCE = "3e3c9b6bf433eddc4b11a1af69e3672e7eab2306"
DONOR_SOURCE = "28850f85fb586488828ab7267ed4a87e8c970b51"
DONOR_BINARY = "08b8d1fd8c3d1aa780cdc4ba431412e4cbb4219d3efe5da4cff2e44345e8f4e6"
DONOR_RECEIPT = "4e3e8a7a98c9d4141e05b9187fbdae4f6bb80ae3d450a41460e4532c12b9c536"
CONFIG = b"<configuration><packageSources><clear /></packageSources></configuration>"


def compose(closure_run, prior_notice_archive, engine_feed, output):
    exact(closure_run / "unsigned-two-root-comparison.json", PROOF)
    result = checked_json(closure_run / "unsigned-two-root-comparison.json")["closure"]
    provenance(result["provenance"])
    inventory = (Path(__file__).parent / "games-hud-linux-x64-members.txt").read_text().splitlines()
    require(len(inventory) == 33 and set(result["members"]) == set(inventory), "release runtime inventory differs")
    payload = {}
    for member in inventory:
        row = result["members"][member]
        body = exact(closure_run / "job-a/closure" / member, row["sha256"])
        require(len(body) == row["bytes"]
                and body == exact(closure_run / "job-b/closure" / member, row["sha256"]),
                "release runtime did not reproduce")
        payload[member] = body
    runtime = exact(closure_run / "proposed-unsigned-runtime-manifest.sha256", MANIFEST)
    require(runtime == "".join(f"{sha(raw)} {path}\n" for path, raw in sorted(payload.items())).encode()
            and sha(payload["MicroCom.Runtime.dll"]) == DONOR_BINARY, "release member manifest differs")

    # The historical package is a notice donor only. All executable payload
    # bytes are fresh, independently reproduced and compared above.
    known = checked_json(Path(__file__).parent / "games-cui-hud-stage-pin.json")["notice_sha256"]
    with zipfile.ZipFile(io.BytesIO(exact(prior_notice_archive, ARCHIVE_LICENSE_SOURCE))) as archive:
        notices = {name: archive.read("notices/" + (name + ".txt" if name.endswith(".nuspec") else name)) for name in known}
    require(all(sha(raw) == known[name] for name, raw in notices.items()), "release donor notices differ")
    notices["MicroCom-local-provenance.txt"] = (
        "MicroCom.Runtime.dll is an independently rebuilt MIT-licensed donor, not an official binary.\n"
        "Upstream: https://github.com/kekekeks/MicroCom\n"
        f"Source: {DONOR_SOURCE}\nReproduction receipt SHA-256: {DONOR_RECEIPT}\n").encode()
    original = f"{PACKAGE_ID}.{RELEASE}.nupkg"
    artifact = nupkg({"package_id": PACKAGE_ID, "package_version": RELEASE}, payload, notices)
    scanner = Scanner((*BASE_DENY, *(str(root) for root in (closure_run, prior_notice_archive, engine_feed, output))))
    scanner.scan(original, artifact)
    with zipfile.ZipFile(io.BytesIO(artifact)) as package:
        executable = {name for name in package.namelist() if name.endswith((".dll", ".so"))}
        expected = {key if key.endswith(".so") else "lib/net10.0/" + key: value for key, value in payload.items()}
        require(executable == set(expected) and all(package.read(key) == raw for key, raw in expected.items()),
                "release package runtime inventory or bytes differ")
    feed = {name: exact(engine_feed / name, pin) for name, pin in ENGINE_FEED.items()}
    feed.update({original: artifact, "NuGet.Config": CONFIG, "runtime-members.sha256": runtime})
    digest = sha(artifact)
    signature_message = (
        "9to1.games.hud.installed-runtime.v1\nlinux-x64\nnet10.0\n"
        f"package={digest}\nclosure={CLOSURE}\nruntime-manifest={MANIFEST}\n"
        f"runtime-source={RUNTIME_SOURCE}\nmicrocom-origin=locally-rebuilt\nmicrocom-source={DONOR_SOURCE}\n"
        f"microcom-binary={DONOR_BINARY}\nmicrocom-reproduction={DONOR_RECEIPT}\n").encode("ascii")
    output.mkdir(mode=0o700) # Fresh private directory. Never an existing installation.
    app = output / "uninstalled-feed"
    app.mkdir(mode=0o700)
    for name, value in feed.items():
        (app / name).write_bytes(value)
        (app / name).chmod(0o444)
    app.chmod(0o555)
    (output / "owner-signature-message.txt").write_bytes(signature_message)
    summary = {"state": "unsigned-uninstalled", "rid": "linux-x64", "tfm": "net10.0",
               "package": original, "release_owner_signature_present": False, "payload_members": len(payload),
               "signature_message_sha256": sha(signature_message),
               "installed_feed_inputs": {name: sha(data) for name, data in sorted(feed.items())}}
    (output / "unsigned-receipt.json").write_text(json.dumps(summary, indent=2, sort_keys=True) + "\n")
    return summary


if __name__ == "__main__":
    require(len(sys.argv) == 5, "closure, exact notices archive, reviewed engine feed, fresh output required")
    print(json.dumps(compose(*(Path(path).absolute() for path in sys.argv[1:])), sort_keys=True))
