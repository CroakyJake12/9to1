#!/usr/bin/env bash
# Linux x64. One Release build, then headless checks against those exact outputs.
set -euo pipefail
cd "$(dirname "$0")/../../.."
umask 077
workspace="9to1 Workspace"
tests="$workspace/shared/tests"
results=$(mktemp -d "${TMPDIR:-/tmp}/9to1-phase-b.XXXXXXXX")
echo "Phase B evidence directory is $results"

# Use the desktop workflow's serial SDK lock for one command at a time.
# Resolve both paths before switching the tests to a disposable home.
lock="${HAVEN_SDK_LOCK:-$HOME/.local/state/9to1-sdk.lock}"
mkdir -p "$(dirname "$lock")"
sdk=${HAVEN_DOTNET:-$(command -v dotnet || printf '%s' "$HOME/.dotnet/dotnet")}
run_sdk() {
    local log="$results/$1.log"
    shift
    echo "Running $1, full output in $log"
    if ! flock --close -w 300 "$lock" python3 -B eng/development/guarded_lowmem_build.py \
            --timeout 3600 --log "$log" -- "$sdk" "$@"; then
        if test -f "$log"; then tail -60 "$log" >&2; fi
        return 1
    fi
    tail -6 "$log"
}

# Keep build and test outputs separate from normal Desktop.Tests runs.
scope=-p:HavenDesktopTestScope=PhaseB
# This solution names the test and app entry points. Keep Release when the
# SDK visits project references outside the solution, including 9UI and Haven.
run_sdk build build eng/development/phase-b/Headless.slnx -m:1 -c Release "$scope" \
    -p:UseSharedCompilation=false -p:ShouldUnsetParentConfigurationAndPlatform=false
if grep -E ' -> .*/bin/([^/]+/)*Debug/' "$results/build.log"; then
    echo 'Unexpected Debug output in the Release build.' >&2
    exit 1
fi
desktop=bin/x64/Release
cmp "$tests/Haven.Desktop.Tests/$desktop/PhaseB/net10.0/libcakeos_canvas_rnote_poc.so" \
    "$workspace/shared/src/Haven.Desktop/$desktop/net10.0/libcakeos_canvas_rnote_poc.so"

# Avoid reading or updating the developer's desktop settings during the checks.
export HOME="$results/home" TMPDIR="$results/tmp" HAVEN_VISUAL_CAPTURE_DIR="$results/captures"
export XDG_CACHE_HOME="$HOME/.cache" XDG_DATA_HOME="$HOME/.local/share" XDG_CONFIG_HOME="$HOME/.config"
mkdir -p "$HOME" "$TMPDIR" "$HAVEN_VISUAL_CAPTURE_DIR"
# The shared guard strips standalone -- arguments. Pass VSTest options via
# a settings file and invoke each built specs assembly directly.
cat >"$results/phase-b.runsettings" <<'XML'
<RunSettings>
  <RunConfiguration>
    <TreatNoTestsAsError>true</TreatNoTestsAsError>
  </RunConfiguration>
</RunSettings>
XML
run_tests() {
    local project=$1
    shift
    local selection=()
    if (( $# )); then
        local clauses=() term
        for term in "$@"; do clauses+=("FullyQualifiedName~$term"); done
        local IFS='|'
        selection=(--filter "${clauses[*]}")
    fi
    run_sdk "$(basename "$project" .csproj)" test "$project" -c Release -f net10.0 --no-build --no-restore -m:1 "$scope" \
        --logger "trx;LogFileName=$(basename "$project" .csproj).trx" --results-directory "$results" \
        "${selection[@]}" --settings "$results/phase-b.runsettings"
}

run_tests "$tests/Haven.Core.Tests/Haven.Core.Tests.csproj" \
    Haven.Core.Tests.Play Haven.Core.Tests.Planner Haven.Core.Tests.Data Haven.Core.Tests.Games \
    MapsStoreLogicTests WebMercatorProjectionTests MapRouteSummaryTests NominatimRateLimiterTests \
    CallCoordinatorTests CallVoiceLatencyTests VoiceProfileCatalogTests VoiceReactionRuntimeTests TrainingJudgeTests
run_tests "$tests/Haven.Infrastructure.Tests/Haven.Infrastructure.Tests.csproj" \
    Haven.Infrastructure.Tests.Planner Haven.Infrastructure.Tests.Games Haven.Infrastructure.Tests.Maps \
    DataProductionTests DataRecordSessionTests CallRepositoryTests
run_tests "$tests/Haven.Application.Tests/Haven.Application.Tests.csproj" Haven.Application.Tests.Games
run_tests "$tests/Haven.Desktop.Tests/Haven.Desktop.Tests.csproj"
run_tests "$workspace/Files/NativeUI.Tests/HavenOS.Files.NativeUI.Tests.csproj"
run_tests "$workspace/Files/CUI.Tests/HavenOS.Files.CUI.Tests.csproj"
run_tests "$workspace/Home/Tests/HavenOS.Home.Tests.csproj" HomeThemePreferenceServiceTests HomeNativePreferenceFileTests

run_specs() {
    local directory=$1 assembly=$2
    shift 2
    run_sdk "$assembly" exec "$directory/bin/Release/net10.0/$assembly.dll" "$@"
}
run_specs "$workspace/Home/ThemeIntegration.Tests" HavenOS.Home.ThemeIntegration.Tests
run_specs "$workspace/Accounts/Tests" Accounts.Specs
run_specs "$workspace/Accounts/Remote/Tests" NineToOne.Accounts.Remote.Specs
run_specs apps/Web/Files/Tests FilesBrowser.Tests "$results/drive"
run_specs "$workspace/shared/src/NineToOne.V10/Host" v10 verify --json "$results/v10.json"

node --check apps/Web/Files/files-browser.js
node --test apps/Web/Files/Tests/*.test.mjs
npm --prefix cloud/files-drive test
python3 -B eng/development/check_games_workspace_shell.py
python3 -B -m unittest discover -s eng/development -p 'test_games*.py'
python3 -B -m unittest discover -s eng/release-validation -p test_arm64_package_inventory.py
python3 -B -m unittest discover -s eng/development -p test_native_files_package_admission.py
python3 -B -m unittest discover -s "$workspace/shared/scripts/linux" -p test_package_haven.py
desktop-file-validate packaging/haven.desktop
python3 -B packaging/test_deb.py -v
echo "Phase B headless checks completed. Evidence is in $results."
