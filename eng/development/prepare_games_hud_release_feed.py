#!/usr/bin/env python3
"""Compose an unsigned Games HUD release input; signing and admission are independent."""
import io
import json
import sys
import zipfile
from pathlib import Path

from prepare_private_clean_hud_canary import ARCHIVE_LICENSE_SOURCE, ENGINE_FEED, MANIFEST, PACKAGE_ID, PROOF, exact
from scan_games_hud_closure import BASE_DENY, Scanner, checked_json, provenance, read_local, require, sha
from stage_games_cui_hud import add_zip, nupkg

RELEASE = "0.1.0-preview.2"
CLOSURE = "50f83836b5e2b003e063bba3c972e4e67e882903dd454c14bce4913eb35ad125"
RUNTIME_SOURCE = "3e3c9b6bf433eddc4b11a1af69e3672e7eab2306"
DONOR_SOURCE = "28850f85fb586488828ab7267ed4a87e8c970b51"
DONOR_BINARY = "08b8d1fd8c3d1aa780cdc4ba431412e4cbb4219d3efe5da4cff2e44345e8f4e6"
DONOR_RECEIPT = "4e3e8a7a98c9d4141e05b9187fbdae4f6bb80ae3d450a41460e4532c12b9c536"
CONFIG = b"<configuration><packageSources><clear /></packageSources></configuration>"


def compose(closure_run, prior_notice_archive, engine_feed, prepared_starter, output):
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
    starter = {}
    for name, digest in (
        ("project.godot", "badb3c4454249cba66e6d9cec6464258b9290f6853e7b394cc4e5316173b797e"),
        ("GamesHudStarter.csproj", "7635114f683def1d080b17ef94e7c7ae46d153d2d5ec0753b4a98d0524375eb9"),
        ("StarterGame.cs", "9e0baf4ed42a385392b48d36f91b0d262e1178458836e0337880344e89d28457"),
        ("GameCuiHud.cs", "bd7b3f615706cf3de5773bf989c444464cc8b89c2e73764df5730f150be7a2a7"),
        ("Hud/Starter.cui", "be9b751d0772fd13c3070a2674481819f625ba92d82b171590c3c6ed7512fc23"),
        ("Hud/9to1-game-hud-runtime.sha256", MANIFEST),
        ("scenes/main.tscn", "59d30c1a405cc08789d6dd7ab2d6d437bfae3def1fb55abfceab8cdb2cbca9c2"),
    ):
        starter[name] = exact(prepared_starter / name, digest)
    old_marker = b"[0.1.0-private.357e.1]"
    settings = starter["GamesHudStarter.csproj"]
    require(settings.count(old_marker) == 1 and b"GameCuiHud.cs" not in starter["scenes/main.tscn"],
            "release starter must start unattached and use exact C# setup")
    starter["GamesHudStarter.csproj"] = settings.replace(old_marker, b"[0.1.0-preview.2]")
    require(sha(starter["GamesHudStarter.csproj"]) == "671b888892b930aadb7a8cf85a90ec431f129a3fbc5d9d3f19b808bdc971fe7a",
            "release C# project pin differs")
    catalogue_message = (
        "9to1.games.prepared-hud-starter.v2\n" + f"closure={CLOSURE}\nruntime-manifest={MANIFEST}\n"
        + "".join(f"{sha(raw)} {name}\n" for name, raw in starter.items())).encode("ascii")
    starter_archive = io.BytesIO()
    with zipfile.ZipFile(starter_archive, "w", compresslevel=6) as archive:
        for name, raw in starter.items():
            add_zip(archive, name, raw)
    scanner.scan("starter-members.zip", starter_archive.getvalue())
    output.mkdir(mode=0o700) # Fresh private directory. Never an existing installation.
    app = output / "uninstalled-feed"
    app.mkdir(mode=0o700)
    for name, value in feed.items():
        (app / name).write_bytes(value)
        (app / name).chmod(0o444)
    app.chmod(0o555)
    starter_feed = output / "uninstalled-starter"
    starter_feed.mkdir(mode=0o700)
    (starter_feed / "starter-members.zip").write_bytes(starter_archive.getvalue())
    (starter_feed / "starter-members.zip").chmod(0o444)
    starter_feed.chmod(0o555)
    (output / "owner-signature-message.txt").write_bytes(signature_message)
    (output / "starter-signature-message.txt").write_bytes(catalogue_message)
    summary = {"state": "unsigned-uninstalled", "rid": "linux-x64", "tfm": "net10.0",
               "package": original, "release_owner_signature_present": False, "payload_members": len(payload),
               "signature_message_sha256": sha(signature_message),
               "starter_signature_message_sha256": sha(catalogue_message),
               "unsigned_starter_archive_sha256": sha(starter_archive.getvalue()),
               "installed_feed_inputs": {name: sha(data) for name, data in sorted(feed.items())}}
    (output / "unsigned-receipt.json").write_text(json.dumps(summary, indent=2, sort_keys=True) + "\n")
    return summary


if __name__ == "__main__":
    require(len(sys.argv) == 6, "closure, exact notices archive, reviewed engine feed, prepared starter, fresh output required")
    print(json.dumps(compose(*(Path(path).absolute() for path in sys.argv[1:])), sort_keys=True))
