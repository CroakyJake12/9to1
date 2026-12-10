using System.Globalization;
using CakeOS.Cui.Language;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>The honest on-screen Live Reload state for the open Build draft. These are the
/// only states the Build presentation names; it never derives a state from a guess.</summary>
public enum DeveloperReloadState { Unavailable, Watching, Saved, Stalled, Retained, Paused }

/// <summary>
/// One actual Live Reload outcome, as reported by the connected owner of the real running
/// application (or, with no owner wired, by this page's own compiled draft preview). The
/// presentation prints <c>State · location · DiagnosticId · Detail</c>. A source position is
/// printed only when one was genuinely reported, so the surface never invents a line; a
/// problem without a reported position says <c>Unknown location</c>.
/// </summary>
public sealed record DeveloperReloadOutcome(
    DeveloperReloadState State, string SourcePath, int SourceLine, int SourceColumn, string? Detail,
    string? DiagnosticId = null)
{
    public const int MaximumDetailCharacters = 400;
    public const int MaximumDiagnosticIdCharacters = 64;

    /// <summary>Validate a reported outcome before it can reach the screen. Fails closed on an
    /// undefined state, an inconsistent position, an unbounded detail and a malformed diagnostic
    /// identifier. It does not require a position for states whose producer genuinely has none;
    /// the presentation then says <c>Unknown location</c> for a problem instead of hiding it.</summary>
    public DeveloperReloadOutcome Capture()
    {
        if (!Enum.IsDefined(State)) throw new InvalidDataException("A Live Reload outcome requires a defined state.");
        var path = SourcePath ?? "";
        var detail = Detail ?? "";
        var diagnostic = (DiagnosticId ?? "").Trim();
        if (SourceLine < 0 || SourceColumn < 0) throw new InvalidDataException("A Live Reload source position may not be negative.");
        if (SourceColumn != 0 && SourceLine == 0) throw new InvalidDataException("A Live Reload source column requires its line.");
        if (SourceLine != 0 && string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("A Live Reload source line requires the exact source path.");
        if (detail.Length > MaximumDetailCharacters)
            throw new InvalidDataException("A Live Reload detail exceeds the bounded presentation limit.");
        if (diagnostic.Length > MaximumDiagnosticIdCharacters ||
            diagnostic.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.')))
            throw new InvalidDataException("A Live Reload diagnostic identifier must be a bounded stable id.");
        return this with { SourcePath = path, Detail = detail, DiagnosticId = diagnostic.Length == 0 ? null : diagnostic };
    }
}

public sealed partial class DeveloperProjectWorkbenchPage
{
    /// <summary>
    /// Optional typed Live Reload outcome source. When Elliot wires the actual running
    /// application's outcome here, its state and exact source position are presented verbatim.
    /// While unset, the presentation reports only this page's own real compiled draft preview
    /// (the coordinator in <c>DeveloperProjectWorkbenchPage.LiveReload.cs</c>), which never
    /// claims that the running application applied anything. The callback must be a fast read
    /// that never calls back into this page; it is evaluated while the binding gate is held.
    /// </summary>
    public Func<DeveloperReloadOutcome?>? ReloadOutcomeSource { get; set; }

    /// <summary>Re-publish the presentation after the wired outcome source changed. Uses the
    /// same original-publication guard as every other page command; a withdrawn or retiring page
    /// publishes nothing.</summary>
    public void RefreshReloadPresentation()
    {
        long generation;
        lock (_gate) { if (!_active || _work.IsRetiring) return; generation = _generation; }
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication();
            NotifyOriginal(original);
        });
    }

    /// <summary>The single shared binding used by the existing workbench CUI.</summary>
    private bool TryGetReloadPresentationValue(string path, out object? value)
    {
        if (path != "CuiReloadPresentation") { value = null; return false; }
        var reported = ReloadOutcomeSource?.Invoke();
        value = reported is not null
            ? DescribeReloadOutcome(reported.Capture(), connected: true)
            : DescribeReloadOutcome(DeriveReloadOutcome(), connected: false);
        return true;
    }

    /// <summary>Page-owned evidence only: the real compiled draft preview and its publication
    /// state. Nothing here reads the running application, a log, the network or a process, so
    /// every state derived here is labelled STATIC DRAFT and never claims the debug app.</summary>
    private DeveloperReloadOutcome DeriveReloadOutcome()
    {
        if (CurrentSourceTab() is not { } tab || _cuiPreviewSlot is null ||
            !DeveloperCuiDraftPreviewCompiler.Supports(tab.Path, CurrentEditorText()))
            return new(DeveloperReloadState.Unavailable, "", 0, 0, "open a supported CUI draft to connect Live Reload.");
        var path = tab.Path;
        var retainedForSource = HasMountedCuiPreviewForCurrentSource();
        if (_cuiLiveReloadMode == DeveloperLiveReloadMode.Paused)
            return new(DeveloperReloadState.Paused, path, 0, 0, retainedForSource
                ? "the draft and the last valid preview are retained."
                : "the draft is retained. Resume Live Reload to render this source.");
        if (ShowsSavedLandingInVisual())
            return new(DeveloperReloadState.Unavailable, path, 0, 0, "Visual shows the read-only saved rendering, not a static draft preview.");
        if (_cuiLiveReload is not { } coordinator || !IsCurrentStaticReloadCapture(tab.Id, path))
            return new(DeveloperReloadState.Unavailable, path, 0, 0, "this draft has no current preview attempt.");
        var accepted = coordinator.LastBuildResult is { } result && result.SourceRevision == _cuiLiveReloadSequence ? result : null;
        if (_cuiLiveReloadMode == DeveloperLiveReloadMode.Automatic && coordinator.PendingRevision == _cuiLiveReloadSequence &&
            (coordinator.AutomaticRetryBlocked || _cuiLiveReloadTimer is not { IsEnabled: true }))
            return Problem(DeveloperReloadState.Stalled, accepted, path,
                "Cannot preview this revision because the automatic attempt is stopped");
        if (accepted is { Succeeded: false } && !retainedForSource)
            return Problem(DeveloperReloadState.Stalled, accepted, path,
                "Cannot preview this revision because the static draft preview failed and no valid preview is retained");
        if (retainedForSource && IsCurrentCuiPreviewMounted() && !IsTabDirty(tab))
            return new(DeveloperReloadState.Saved, path, 0, 0, "the compiled draft preview matches the saved source.");
        if (retainedForSource && IsCurrentCuiPreviewMounted())
            return new(DeveloperReloadState.Watching, path, 0, 0, "the compiled draft preview is the current unsaved draft.");
        if (retainedForSource)
            return Problem(DeveloperReloadState.Retained, accepted, path,
                "Cannot preview the current draft because it has not produced a valid preview; the last valid preview is retained");
        return new(DeveloperReloadState.Watching, path, 0, 0,
            _cuiLiveReloadMode == DeveloperLiveReloadMode.Manual
                ? "manual preview; select Preview current draft to mount it."
                : coordinator.BuildingRevision is not null
                    ? "compiling the captured draft preview."
                    : "automatic preview is watching this draft.");
    }

    private bool IsCurrentStaticReloadCapture(Guid tabId, string path) =>
        _cuiLiveReloadTab == tabId && _cuiLiveReloadGeneration == _generation &&
        ReferenceEquals(_cuiLiveReloadSlot, _cuiPreviewSlot) && StringComparer.Ordinal.Equals(_cuiLiveReloadPath, path) &&
        _cuiLiveReloadDraft == CurrentDraftRevision() && StringComparer.Ordinal.Equals(_cuiLiveReloadSource, CurrentEditorText());

    /// <summary>A reported problem keeps its state and its stable diagnostic id. When the draft
    /// preview genuinely has an exact markup position (DEVCP002 from the XML preflight), that exact
    /// line and column are printed. A diagnostic with no observed position is still shown, with
    /// <c>Unknown location</c>; it is never hidden and never given an invented line.</summary>
    private DeveloperReloadOutcome Problem(DeveloperReloadState state, DeveloperBuildResult? accepted, string path, string detail)
    {
        IReadOnlyList<CuiDiagnostic> preview = HasCuiPreviewAttemptForCurrentSource()
            ? _cuiPreviewAttempt?.Diagnostics ?? Array.Empty<CuiDiagnostic>() : Array.Empty<CuiDiagnostic>();
        // The reported diagnostic belongs to the current draft only when the attempt still names
        // this exact tab, revision and text; otherwise it is labelled as an earlier attempt.
        var current = _cuiPreviewAttempt is { } attempt && CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewAttemptTab &&
            StringComparer.Ordinal.Equals(tab.Path, attempt.RelativePath) &&
            CurrentDraftRevision() == _cuiPreviewAttemptRevision &&
            StringComparer.Ordinal.Equals(CurrentEditorText(), _cuiPreviewAttemptText);
        var failure = preview.FirstOrDefault(item => item.Severity == CuiDiagnosticSeverity.Error);
        var reported = failure is null
            ? accepted?.Diagnostics.FirstOrDefault(item =>
                string.Equals(item.Severity, "error", StringComparison.OrdinalIgnoreCase))
            : null;
        var code = failure?.Code ?? reported?.Code;
        var text = (failure?.Message ?? reported?.Message) is { } message ? detail + ": " + message : detail;
        if (failure is not null && !current) text = "earlier attempt · " + text;
        var exact = preview.FirstOrDefault(item =>
            item.Severity == CuiDiagnosticSeverity.Error && string.Equals(item.Code, "DEVCP002", StringComparison.Ordinal));
        return exact is null
            ? new(state, path, 0, 0, Bound(text), code)
            : new(state, exact.Span.SourceName, exact.Span.Start.Line, exact.Span.Start.Column, Bound(text), code);
    }

    /// <summary>Bound the single summary line; the full diagnostics remain available in the
    /// existing problems list. Truncation is marked, never silent.</summary>
    private static string Bound(string text) => text.Length <= DeveloperReloadOutcome.MaximumDetailCharacters
        ? text : text[..(DeveloperReloadOutcome.MaximumDetailCharacters - 1)] + "…";

    private static string DescribeReloadOutcome(DeveloperReloadOutcome outcome, bool connected)
    {
        // A problem is titled as an error, and a static draft fallback is never presented as the
        // mounted or saved running application.
        var state = outcome.State switch
        {
            DeveloperReloadState.Watching => "Watching",
            DeveloperReloadState.Saved => "Saved",
            DeveloperReloadState.Stalled => "ERROR — Live Reload Stalled",
            DeveloperReloadState.Retained => "Retained",
            DeveloperReloadState.Paused => "Paused",
            _ => "Unavailable"
        };
        var location = outcome.SourceLine > 0
            ? outcome.SourcePath + ":" + outcome.SourceLine.ToString(CultureInfo.InvariantCulture) +
                (outcome.SourceColumn > 0 ? ":" + outcome.SourceColumn.ToString(CultureInfo.InvariantCulture) : "")
            : outcome.State is DeveloperReloadState.Stalled or DeveloperReloadState.Retained
                ? "Unknown location"
                : outcome.SourcePath;
        var parts = new List<string>(5);
        if (!connected) parts.Add("STATIC DRAFT");
        parts.Add(state);
        if (location.Length != 0) parts.Add(location);
        if (outcome.DiagnosticId is { Length: > 0 } diagnostic) parts.Add(diagnostic);
        var detail = connected || string.IsNullOrWhiteSpace(outcome.Detail)
            ? outcome.Detail
            : outcome.Detail + " The actual debug application is not connected.";
        // The connected producer already prefixes its stall detail with the same title. Keep
        // one title, not two: the state segment above is the title.
        const string stallTitle = "ERROR — Live Reload Stalled";
        if (connected && outcome.State == DeveloperReloadState.Stalled && detail is not null &&
            detail.StartsWith(stallTitle, StringComparison.Ordinal))
        {
            detail = detail[stallTitle.Length..];
            if (detail.StartsWith('.')) detail = detail[1..];
            detail = detail.TrimStart();
        }
        if (!string.IsNullOrWhiteSpace(detail)) parts.Add(detail);
        return string.Join(" · ", parts);
    }
}
