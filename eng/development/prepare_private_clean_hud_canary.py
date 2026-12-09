#!/usr/bin/env python3
"""Prepare a disposable offline Games HUD native test fixture, not an app release."""
import io
import json
import sys
import zipfile
from pathlib import Path
from xml.etree.ElementTree import Element, SubElement, tostring

from scan_games_hud_closure import BASE_DENY, Scanner, checked_json, provenance, read_local, require, sha
from stage_games_cui_hud import nupkg

PACKAGE_ID = "NineToOne.Games.CuiHud.Runtime"
VERSION = "0.1.0-private.357e.1"
PROOF = "ca563fa469681ff75c88910a7d9e3bd201d835e85f5eb84037c0508822116603"
MANIFEST = "2a2624e39422f3d2defdf152335466e25cca42041f6d062810778aea2db162cc"
ARCHIVE_LICENSE_SOURCE = "ba9204ab8ccab88011e1ee7c79dcd6bb86eb195d6a1b2d9a84fd5f7a48d5d1d6"
ENGINE_FEED = {
    "godot.net.sdk.4.7.2.nupkg": "805c4be14cffb6907498269501c2c27341553d79267beaeb4c9595d6bf216866",
    "godot.sourcegenerators.4.7.2.nupkg": "4170a0666ce2d1137a8b2c9f7aab72a6782256c8c824a35e8a249f72b4445a42",
    "godotsharp.4.7.2.nupkg": "3dfcc5c7a452d56e9ce103cac92bc46f25f23828b886064bf363474af287fad3",
    "godotsharpeditor.4.7.2.nupkg": "faf33a701fbb99d27b93bee3a999613829a5cdadafc99f32a8125bffc0c38718",
}
STARTER = {
    "GameCuiHud.cs":"bd7b3f615706cf3de5773bf989c444464cc8b89c2e73764df5730f150be7a2a7",
    "StarterGame.cs":"9e0baf4ed42a385392b48d36f91b0d262e1178458836e0337880344e89d28457",
    "Hud/Starter.cui":"be9b751d0772fd13c3070a2674481819f625ba92d82b171590c3c6ed7512fc23",
    "project.godot":"badb3c4454249cba66e6d9cec6464258b9290f6853e7b394cc4e5316173b797e",
    "scenes/main.tscn":"428517faea4c263984e75d96cdba9160f73f7093e072e90b6fd9451927fc58fb",
    "GamesHudStarter.csproj":"f94a0409f9773f1b604fd14e9cd6a647d338ac88a57f9afb3846e152f3cb7abb",
}


def exact(path, digest):
    data = read_local(path)
    require(sha(data) == digest, "exact pinned source or fixture dependency differs")
    return data


def prepare(closure_run, archived_package, old_starter, engine_store, output):
    exact(closure_run / "unsigned-two-root-comparison.json", PROOF)
    result = checked_json(closure_run / "unsigned-two-root-comparison.json")["closure"]
    provenance(result["provenance"])
    inventory = (Path(__file__).parent / "games-hud-linux-x64-members.txt").read_text().splitlines()
    require(len(inventory) == 33 and set(result["members"]) == set(inventory), "managed runtime inventory differs")
    payload = {}
    for path in inventory:
        row = result["members"][path]
        candidate = exact(closure_run / "job-a/closure" / path, row["sha256"])
        require(len(candidate) == row["bytes"] and candidate == exact(closure_run / "job-b/closure" / path, row["sha256"]),
                "independent native candidate bytes differ")
        payload[path] = candidate
    runtime_manifest = exact(closure_run / "proposed-unsigned-runtime-manifest.sha256", MANIFEST)
    require(runtime_manifest == "".join(f"{sha(raw)} {path}\n" for path, raw in sorted(payload.items())).encode(),
            "runtime manifest does not describe these fresh member bytes")
    exact(archived_package, ARCHIVE_LICENSE_SOURCE)
    old = checked_json(Path(__file__).parent / "games-cui-hud-stage-pin.json")
    with zipfile.ZipFile(archived_package) as archive:
        # Only original license/provenance notices. No old runtime or package
        # metadata is transferred into the new dependency.
        notices = {name: archive.read("notices/" + (name + ".txt" if name.endswith(".nuspec") else name))
                   for name in old["notice_sha256"]}
    require(all(sha(raw) == old["notice_sha256"][name] for name, raw in notices.items()), "donor notice changed")
    notices["MicroCom-local-provenance.txt"] = (
        "The runtime member MicroCom.Runtime.dll is an independently rebuilt, MIT licensed donor.\n"
        "Upstream: https://github.com/kekekeks/MicroCom\n"
        f"Source: {result['provenance']['microcom_source']}\n"
        f"Reproduction receipt SHA-256: {result['provenance']['microcom_two_root_receipt_sha256']}\n"
    ).encode()
    package_name = f"{PACKAGE_ID}.{VERSION}.nupkg"
    package = nupkg({"package_id": PACKAGE_ID, "package_version": VERSION}, payload, notices)
    scanner = Scanner((*BASE_DENY, *(str(root) for root in (closure_run, old_starter, engine_store, output))))
    scanner.scan(package_name, package)
    for path, raw in payload.items():
        nested = path if path.endswith(".so") else f"lib/net10.0/{path}"
        require(scanner.rows[f"{package_name}!{nested}"]["sha256"] == sha(raw), "fixture package altered member")
    with zipfile.ZipFile(io.BytesIO(package)) as made:
        members = {name for name in made.namelist() if name.endswith((".dll", ".so"))}
        require(len(members) == 33, "unexpected SDK/member mixing in private runtime artifact")

    files = {path: exact(old_starter / path, digest) for path, digest in STARTER.items()}
    old_scene = files["scenes/main.tscn"].decode()
    require(old_scene.count('[node name="NineToOneCuiHud"') == 1, "original fixture shape differs")
    no_hud = old_scene.split('[node name="NineToOneCuiHud"', 1)[0]
    no_hud = no_hud.replace('[ext_resource type="Script" path="res://GameCuiHud.cs" id="9to1_cui_hud"]\n\n', "").replace("load_steps=3", "load_steps=2")
    require("StarterGame.cs" in no_hud and "GameCuiHud.cs" not in no_hud, "starting scene must be unattached")
    files["scenes/main.tscn"] = no_hud.encode()
    settings = files["GamesHudStarter.csproj"].decode()
    require(settings.count("[0.1.0-preview.1]") == 1, "original project package pin differs")
    settings = settings.replace("[0.1.0-preview.1]", f"[{VERSION}]").replace(
        "    <Nullable>enable</Nullable>", """    <Nullable>enable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <Deterministic>true</Deterministic>
    <DebugType>none</DebugType>
    <DebugSymbols>false</DebugSymbols>
    <PathMap>$(MSBuildProjectDirectory)=/_/GamesHudStarter</PathMap>""")
    settings = settings.replace("  <ItemGroup>\n    <None Include=", """  <ItemGroup>
    <Compile Include="StarterGame.cs" />
    <Compile Include="GameCuiHud.cs" />
    <None Include=""")
    files["GamesHudStarter.csproj"] = settings.encode()
    files["Hud/9to1-game-hud-runtime.sha256"] = runtime_manifest
    files[".9to1-hud-feed/" + package_name] = package
    output.mkdir(mode=0o700)
    engine_feed = output / "offline-engine"
    engine_feed.mkdir(mode=0o700)
    for name, pin in ENGINE_FEED.items():
        matches = list(engine_store.rglob(name))
        require(len(matches) == 1, "exact managed Godot provider archive not uniquely present")
        (engine_feed / name).write_bytes(exact(matches[0], pin))
    config = Element("configuration")
    sources = SubElement(config, "packageSources")
    SubElement(sources, "clear")
    # The project copy's relative feed always points to its own exact package.
    SubElement(sources, "add", key="private-clean-hud", value=".9to1-hud-feed")
    SubElement(sources, "add", key="pinned-godot-sdk", value=str(engine_feed))
    files["NuGet.Config"] = tostring(config)
    project = output / "fixture"
    project.mkdir(mode=0o700)
    for name, raw in files.items():
        dest = project / name
        dest.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        with dest.open("xb") as handle:
            handle.write(raw)
    report = {"scope":"unsigned private test fixture only", "receipt":PROOF,
              "files": {name: sha(data) for name, data in sorted(files.items()) if name != "NuGet.Config"}}
    (output / "private-fixture-digests.json").write_text(json.dumps(report, indent=2, sort_keys=True)+"\n")
    return report


if __name__ == "__main__":
    require(len(sys.argv) == 6, "closure-run, license archive, canonical starter, exact engine store and new scratch required")
    print(json.dumps(prepare(*(Path(path).resolve() for path in sys.argv[1:])), indent=2, sort_keys=True))
