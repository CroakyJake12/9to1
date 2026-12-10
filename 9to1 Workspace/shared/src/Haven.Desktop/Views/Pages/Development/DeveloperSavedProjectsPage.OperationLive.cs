#if HAVEN_OPERATION_LIVE
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HavenOS.Apps.Dev;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperSavedProjectsPage
{
    internal sealed record LiveProblem(string? Target, string Code, int Line, int Column, string Message);
    internal sealed record LiveProblemReceipt(string Path, string SavedRevision, int ProcessId, long Generation,
        bool CompletedWithoutProblems, IReadOnlyList<LiveProblem> Problems);
    private LiveProblemReceipt? _liveProblems;
    private bool _liveProblemsAwaitingSourceObservation;
    // Bound to the same single host and observation epoch as the genuine Test.
    // A mixed result can display separately valid groups, but cannot attest
    // that the whole rendered page matches one exact saved source revision.
    private string? _liveAuthoringSavedRevision;

    internal Control? ReadOperationLiveAuthoringScene(string savedRevision)
    {
        Dispatcher.UIThread.VerifyAccess();
        return _operationLiveTestRoot is not null && _active && !_work.IsRetiring &&
            !_liveProblemsAwaitingSourceObservation && savedRevision.Length > 0 &&
            StringComparer.Ordinal.Equals(savedRevision, _liveAuthoringSavedRevision) &&
            OperationLiveTestReady && _host?.IsAttachedToVisualTree() == true
            ? _host.Content as Control : null;
    }

    internal LiveProblemReceipt? ReadLiveProblems() =>
        _operationLiveTestRoot is not null && !_liveProblemsAwaitingSourceObservation && _liveProblems is { } receipt &&
        receipt.ProcessId == Environment.ProcessId && IsCurrent(receipt.Generation) ? receipt : null;

    partial void EnableOperationLiveDevelopment(long generation)
    {
        var path = Environment.GetEnvironmentVariable("HAVEN_OPERATION_LIVE_SOURCE");
        if (path is null || !Path.IsPathFullyQualified(path) || Path.GetFileName(path) != "DeveloperLanding.cui") return;
        string? ReadCurrentTargetSource() =>
            _operationLiveTestRoot is null || OperationLiveTestTargetScope.Matches(_operationLiveTestRoot, path)
                ? ReadLiveSource(path) : null;
        var baseline = DeveloperLandingLiveCompiler.ReadBaseline();
        // The unmodified initial host was built from this embedded source.
        // This is not a completed Test receipt or permission to read another file.
        _liveAuthoringSavedRevision = _operationLiveTestRoot is null ? null :
            Haven.Desktop.Services.DeveloperManualSourceEditOwner.Sha256(baseline);
        string? completed = baseline;
        long detected = 0;
        long sourceObservation = 0;
        const string sourceLayer = "Operation Live: DeveloperLanding source";
        var applied = new Dictionary<string, (Button Instance, SolidColorBrush? Background, Thickness? Padding)>();
        var busy = false;
        const string debounceSetting = "HAVEN_OPERATION_LIVE_DEBOUNCE_MS";
        var debounce = int.TryParse(Environment.GetEnvironmentVariable(debounceSetting), out var ms)
            ? Math.Clamp(ms, 20, 500) : 32;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(debounce) };
        FileSystemWatcher watcher;
        try
        {
            watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("ERROR — Live Reload Stalled | LR009: cannot watch the selected CUI source.");
            return;
        }
        // A valid saved revision may be observed while the real Test slot is still
        // detached or its responsive controls are not yet mounted. A file watcher
        // cannot see that later layout change; retain only the exact reviewed IDs.
        HashSet<string>? awaitingMount = null;
        void TrackMount(HashSet<string>? ids)
        {
            if (_operationLiveTestRoot is null || _host is not { } host) return;
            if (awaitingMount is not null) host.LayoutUpdated -= OnPendingTargetLayout;
            awaitingMount = ids is { Count: > 0 } ? ids : null;
            if (awaitingMount is not null) host.LayoutUpdated += OnPendingTargetLayout;
        }

        void OnPendingTargetLayout(object? sender, EventArgs args)
        {
            if (!IsCurrent(generation)) { TrackMount(null); return; }
            if (awaitingMount is not { } ids || _host is not { } host ||
                !ReferenceEquals(sender, host) || !OperationLiveTestReady ||
                !host.IsAttachedToVisualTree() || !host.IsEffectivelyVisible) return;
            if (!MountedButtons(host).GroupBy(button => AutomationProperties.GetAutomationId(button))
                .Any(group => group.Key is { } id && ids.Contains(id) && group.Count() == 1)) return;
            // Disarm before queuing. If other IDs still aren't ready, only a fresh
            // exact-source compile can re-arm for that remaining subset.
            TrackMount(null);
            if (!timer.IsEnabled) Schedule();
        }
        static IEnumerable<Button> MountedButtons(CuiSceneHost host) => host.GetVisualDescendants().OfType<Button>();

        var heartbeat = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Schedule()
        {
            if (!IsCurrent(generation)) return;
            detected = Stopwatch.GetTimestamp();
            timer.Stop(); timer.Start();
        }
        void Queue() => Dispatcher.UIThread.Post(() =>
        {
            if (!IsCurrent(generation)) return;
            if (_operationLiveTestRoot is not null)
            {
                sourceObservation++;
                if (!_liveProblemsAwaitingSourceObservation)
                {
                    _liveProblemsAwaitingSourceObservation = true;
                    DeveloperProjectWorkbenchPage.RefreshOperationLiveProblems(this);
                }
            }
            Schedule();
        }, DispatcherPriority.Normal);
        watcher.Changed += (_, _) => Queue();
        watcher.Created += (_, _) => Queue();
        watcher.Deleted += (_, _) => Queue(); // Withdraw the same source receipt even before a replacement exists.
        watcher.Renamed += (_, _) => Queue();
        watcher.Error += (_, _) => Queue(); // Recover from missed events by reading the exact selected file again.
        heartbeat.Tick += (_, _) =>
        {
            if (IsCurrent(generation)) return;
            TrackMount(null);
            timer.Stop(); heartbeat.Stop(); watcher.Dispose();
        };
        timer.Tick += async (_, _) =>
        {
            if (!IsCurrent(generation)) { timer.Stop(); return; }
            if (busy || _host is null) return;
            timer.Stop();
            busy = true;
            try
            {
                var observation = sourceObservation;
                var source = await Task.Run(ReadCurrentTargetSource);
                if (source is null || !IsCurrent(generation) || observation != sourceObservation) return;
                if (source == completed)
                {
                    // A repeated file event can name the same exact saved bytes.
                    // Re-expose only the current generation's previously observed result.
                    if (_liveProblemsAwaitingSourceObservation)
                    {
                        _liveProblemsAwaitingSourceObservation = false;
                        DeveloperProjectWorkbenchPage.RefreshOperationLiveProblems(this);
                    }
                    return;
                }
                var batch = await Task.Run(() => DeveloperLandingLiveCompiler.CompileIndependent(baseline, source));
                if (!IsCurrent(generation) || source != await Task.Run(ReadCurrentTargetSource) ||
                    !IsCurrent(generation) || observation != sourceObservation) return;
                if (batch.Failure is { } failure)
                {
                    completed = source;
                    TrackMount(null);
                    PublishProblems(source, [new(null, failure.Code, failure.Line, failure.Column, $"{failure.Code}: {failure.Message}")]);
                    Console.Error.WriteLine($"ERROR — Live Reload Stalled | {batch.DocumentDiagnostic}");
                    Publish(DeveloperReloadState.Stalled, failure.Line, failure.Column,
                        $"ERROR — Live Reload Stalled. {failure.Message} Previous valid document retained.", failure.Code);
                    return;
                }
                var awaitingTargets = new HashSet<string>(StringComparer.Ordinal);
                DeveloperLandingLiveCompiler.Group? stalled = null;
                DeveloperLandingLiveCompiler.Group? appliedGroup = null;
                var runtimeRefused = false;
                foreach (var group in batch.Groups)
                {
                    if (!IsCurrent(generation)) return;
                    var outcome = group.Outcome;
                    if (!outcome.Applicable)
                    {
                        stalled ??= group;
                        Console.Error.WriteLine($"ERROR — Live Reload Stalled | target={group.Id} {outcome.Diagnostic} Previous valid revision retained.");
                        continue;
                    }

                    var matches = MountedButtons(_host).Where(control =>
                        AutomationProperties.GetAutomationId(control) == group.Id).Take(2).ToArray();
                    if (matches.Length != 1)
                    {
                        // A target with no requested or retained override cannot block unrelated
                        // mounted targets, for example when the sidebar is not in this layout.
                        if (outcome.Background is not null || outcome.Padding is not null ||
                            applied.TryGetValue(group.Id, out var retained) &&
                            (retained.Background is not null || retained.Padding is not null))
                            awaitingTargets.Add(group.Id);
                        continue;
                    }
                    var button = matches[0];
                    applied.TryGetValue(group.Id, out var previous);
                    if (!ReferenceEquals(previous.Instance, button)) previous = (button, null, null);
                    var colour = outcome.Background is { } value ? Color.Parse(value) : (Color?)null;
                    var padding = outcome.Padding;
                    if (previous.Background?.Color == colour && previous.Padding == padding) continue;
                    var apply = Stopwatch.GetTimestamp();
                    var background = colour is { } paint ? new SolidColorBrush(paint) : null;
                    try
                    {
                        if (group.AllowsBackground) ApplyOverride(button, "Background", background);
                        ApplyOverride(button, "Padding", padding);
                    }
                    catch (Exception error) when (error is InvalidOperationException or ArgumentException)
                    {
                        runtimeRefused = true;
                        var paddingRestored = TryRestore(button, "Padding", previous.Padding);
                        var backgroundRestored = !group.AllowsBackground || TryRestore(button, "Background", previous.Background);
                        var result = paddingRestored && backgroundRestored ? "Previous overrides restored." : "Restoration incomplete.";
                        Console.Error.WriteLine($"ERROR — Live Reload Stalled | target={group.Id} LR008: the mounted button refused an override. {result}");
                        continue;
                    }
                    appliedGroup = group;
                    applied[group.Id] = (button, background, padding);
                    Console.Error.WriteLine(FormattableString.Invariant(
                        $"operation-live native target={group.Id} pid={Environment.ProcessId} compile_ms={outcome.CompileMs:F2} apply_ms={Stopwatch.GetElapsedTime(apply).TotalMilliseconds:F2} detected_to_apply_ms={Stopwatch.GetElapsedTime(detected).TotalMilliseconds:F2}"));
                }
                TrackMount(awaitingTargets);
                PublishProblems(source, batch.Groups.Where(group => !group.Outcome.Applicable &&
                        group.Outcome.DiagnosticId is not null && group.Line > 0 && group.Column > 0)
                    .Select(group => new LiveProblem(group.Id, group.Outcome.DiagnosticId!, group.Line, group.Column, group.Outcome.Diagnostic))
                    .ToArray(),
                    completedWithoutProblems: awaitingTargets.Count == 0 && stalled is null && !runtimeRefused &&
                        _operationLiveTestRoot is not null && OperationLiveTestReady && _host.IsAttachedToVisualTree());
                if (awaitingTargets.Count == 0)
                {
                    completed = source;
                    if (stalled is not null)
                        Publish(DeveloperReloadState.Stalled, stalled.Line, stalled.Column,
                            $"ERROR — Live Reload Stalled. Cannot reload {stalled.Id} because its property revision is invalid. {stalled.Outcome.Diagnostic} Previous valid revision retained. Independent components can continue.");
                    else if (runtimeRefused)
                        Publish(DeveloperReloadState.Stalled, 0, 0, "ERROR — Live Reload Stalled. Cannot apply the revision because a mounted control refused its property. LR008.");
                    else
                        Publish(DeveloperReloadState.Saved, appliedGroup?.Line ?? 0, appliedGroup?.Column ?? 0,
                            "The actual running Build landing has the valid saved revision.");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The source may be atomically replaced. Do not change the running component.
                // The watcher will signal a complete write or rename.
            }
            finally { busy = false; }
        };
        void PublishProblems(string source, IReadOnlyList<LiveProblem> problems, bool completedWithoutProblems = false)
        {
            if (_operationLiveTestRoot is null || !IsCurrent(generation)) return;
            var wasAwaiting = _liveProblemsAwaitingSourceObservation;
            _liveProblemsAwaitingSourceObservation = false;
            completedWithoutProblems = completedWithoutProblems && problems.Count == 0;
            var previousVisualRevision = _liveAuthoringSavedRevision;
            _liveAuthoringSavedRevision = completedWithoutProblems
                ? Haven.Desktop.Services.DeveloperManualSourceEditOwner.Sha256(source) : null;
            if (_liveProblems is null && problems.Count == 0 && !completedWithoutProblems)
            {
                if (wasAwaiting || previousVisualRevision is not null)
                    DeveloperProjectWorkbenchPage.RefreshOperationLiveProblems(this);
                return;
            }
            // Hash only the same decoded immutable string the compiler just consumed, and retain
            // no source body in the receipt. The same canonical hash is used by reviewed saves.
            var revision = Haven.Desktop.Services.DeveloperManualSourceEditOwner.Sha256(source);
            if (!wasAwaiting && _liveProblems is { } prior && prior.SavedRevision == revision &&
                prior.Generation == generation && prior.CompletedWithoutProblems == completedWithoutProblems &&
                prior.Problems.SequenceEqual(problems)) return;
            _liveProblems = new(path, revision, Environment.ProcessId, generation, completedWithoutProblems, problems);
            DeveloperProjectWorkbenchPage.RefreshOperationLiveProblems(this);
        }

        void Publish(DeveloperReloadState state, int line, int column, string detail, string? code = null) =>
            DeveloperProjectWorkbenchPage.PublishOperationLiveOutcome(path,
                new(state, Path.GetFileName(path), line, column, detail, code));

        void ApplyOverride(Button button, string property, object? value)
        {
            if (value is null) { CuiPropertyPresentation.Remove(button, property, CuiPropertyLevel.Instance, sourceLayer); return; }
            if (!CuiPropertyPresentation.Set(button, property, value, CuiPropertyLevel.Instance, sourceLayer))
                throw new InvalidOperationException("The scoped CUI presentation property is not writable.");
        }
        bool TryRestore(Button button, string property, object? value)
        {
            try { ApplyOverride(button, property, value); return true; }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return false; }
        }

        try
        {
            watcher.EnableRaisingEvents = true;
            heartbeat.Start();
            Schedule(); // Apply a valid saved edit when reopening the debug page.
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            watcher.Dispose();
            Console.Error.WriteLine("ERROR — Live Reload Stalled | LR009: cannot watch the selected CUI source.");
        }
    }

    private static string? ReadLiveSource(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget is not null || file.Length > DeveloperLandingLiveCompiler.MaximumSourceChars) return null;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(input);
        var buffer = new char[DeveloperLandingLiveCompiler.MaximumSourceChars + 1];
        var count = reader.ReadBlock(buffer);
        return count <= DeveloperLandingLiveCompiler.MaximumSourceChars ? new string(buffer, 0, count) : null;
    }

}
#endif
