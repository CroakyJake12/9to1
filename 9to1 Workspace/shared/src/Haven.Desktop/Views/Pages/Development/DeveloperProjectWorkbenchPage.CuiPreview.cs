using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private const int MaximumPreviewScenes = 128;
    private ContentControl? _cuiPreviewSlot;
    private CuiSceneHost? _cuiPreviewHost;
    private readonly List<CuiSceneHost> _cuiPreviewScenes = [];
    private DeveloperCuiDraftPreview? _cuiPreviewLastValid;
    private DeveloperCuiDraftPreview? _cuiPreviewAttempt;
    private Guid _cuiPreviewAttemptTab;
    private long _cuiPreviewAttemptRevision;
    private string? _cuiPreviewAttemptText;
    private Guid _cuiPreviewTab;
    private long _cuiPreviewDraftRevision;
    private string? _cuiPreviewText;
    private string _cuiPreviewRuntimeStatus = "Preview this draft to see it here.";

    // A trusted native boundary, registered only by this workbench. The authored draft
    // can never request Object renderers; only the compiled workbench owns this slot.
    private Control CreateCuiPreviewSlot()
    {
        lock (_gate)
        {
            var slot = new ContentControl { IsHitTestVisible = false, Focusable = false };
            _cuiPreviewSlot = slot;
            return slot;
        }
    }

    private bool TryGetCuiPreviewValue(string path, out object? value)
    {
        var hasSource = CurrentSourceTab() is { } tab && DeveloperCuiSourceAnalysis.Supports(tab.Path, CurrentEditorText());
        var wide = _workbenchWidth >= 940;
        var railWidth = Math.Clamp(_workbenchWidth * .30, 320, 480);
        value = path switch
        {
            "CuiDraftPreviewHasSource" => hasSource,
            "CuiDraftPreviewNeedsOutline" => hasSource && CurrentCuiAnalysis() is null,
            "CuiDraftPreviewHasDiagnostics" => _cuiPreviewAttempt is { Diagnostics.Count: > 0 },
            "CuiDraftPreviewShowHint" => !IsCurrentCuiPreviewMounted(),
            "CuiDraftPreviewHint" => !hasSource ? "Open a supported CUI file from Code."
                : _cuiLiveReloadMode == DeveloperLiveReloadMode.Paused ? "Preview refresh is paused. Change the mode under Details."
                : _cuiPreviewLastValid is not null ? "Showing the last valid preview. Refresh to show the current draft."
                : _cuiPreviewAttempt is { Diagnostics.Count: > 0 } ? "This draft could not be rendered. See Problems."
                : "Refresh preview to render the current draft.",
            "CuiDraftPreviewColumns" => wide ? $"1fr {railWidth:0}" : "1fr",
            "CuiDraftPreviewRows" => wide ? "1fr" : "1fr Auto",
            "CuiDraftPreviewRailColumn" => wide ? 1 : 0,
            "CuiDraftPreviewRailRow" => wide ? 0 : 1,
            "CuiDraftPreviewTreeMaxHeight" => wide ? Math.Clamp(_workbenchHeight * .4, 240, 420) : 160d,
            "CuiDraftPreviewRailMaxHeight" => wide ? Math.Max(236d, _workbenchHeight) : Math.Clamp(_workbenchHeight * .42, 180, 300),
            "CanPreviewCuiDraft" => IsActionAvailable("dev.preview-cui-draft"),
            "CuiDraftPreviewSubset" => DeveloperCuiDraftPreviewCompiler.SupportedSubset,
            "CuiDraftPreviewStatus" => CuiPreviewStatus(),
            "CuiDraftPreviewBadge" => _cuiPreviewLastValid is null ? "Not previewed" : IsCurrentCuiPreviewMounted() ? "Current" : "Last valid",
            "CuiDraftPreviewDiagnostics" => CuiPreviewDiagnostics(),
            _ => null
        };
        return value is not null;
    }

    private bool IsCurrentCuiPreviewMounted() => _cuiPreviewLastValid is { } valid &&
        ReferenceEquals(valid, _cuiPreviewAttempt) && _cuiPreviewSlot is { } slot && ReferenceEquals(slot.Content, _cuiPreviewHost) &&
        CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewTab && StringComparer.Ordinal.Equals(tab.Path, valid.RelativePath) &&
        CurrentDraftRevision() == _cuiPreviewDraftRevision && StringComparer.Ordinal.Equals(CurrentEditorText(), _cuiPreviewText);

    private string CuiPreviewDiagnostics()
    {
        if (_cuiPreviewAttempt is not { Diagnostics.Count: > 0 } attempt) return "";
        var current = CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewAttemptTab && tab.Path == attempt.RelativePath &&
            CurrentDraftRevision() == _cuiPreviewAttemptRevision && StringComparer.Ordinal.Equals(CurrentEditorText(), _cuiPreviewAttemptText);
        return (current ? "Current draft" : "Earlier preview attempt") + $" · {attempt.RelativePath} · draft revision {_cuiPreviewAttemptRevision}" +
            Environment.NewLine + string.Join(Environment.NewLine, attempt.Diagnostics.Take(100));
    }

    private void RevealCuiPreviewProblems()
    {
        _workbenchOutputVisible = true;
        _workbenchOutput = "problems";
    }

    private string CuiPreviewStatus()
    {
        var valid = _cuiPreviewLastValid;
        var mounted = valid is not null && _cuiPreviewSlot is { } slot &&
            ReferenceEquals(slot.Content, _cuiPreviewHost);
        var current = valid is not null && ReferenceEquals(valid, _cuiPreviewAttempt) &&
            CurrentSourceTab() is { } tab && tab.Id == _cuiPreviewTab &&
            StringComparer.Ordinal.Equals(tab.Path, valid.RelativePath) &&
            CurrentDraftRevision() == _cuiPreviewDraftRevision &&
            StringComparer.Ordinal.Equals(CurrentEditorText(), _cuiPreviewText);
        return DeveloperPreviewEvidence.Describe(_cuiPreviewRuntimeStatus, valid?.RelativePath,
            _cuiPreviewDraftRevision, mounted, current);
    }

    private bool IsCuiPreviewCaptureCurrent(Guid tab, long revision, string path, string text, ContentControl slot) =>
        CurrentSourceTab() is { } current && current.Id == tab && CurrentDraftRevision() == revision &&
        _cuiLiveReloadMode != DeveloperLiveReloadMode.Paused && StringComparer.Ordinal.Equals(current.Path, path) && StringComparer.Ordinal.Equals(CurrentEditorText(), text) &&
        ReferenceEquals(_cuiPreviewSlot, slot);

    private ValueTask DispatchCuiPreviewAsync(CancellationToken token)
    {
        long generation, revision; Guid tabId; string path, text; ContentControl slot;
        DeveloperLiveReloadIntent intent;
        lock (_gate)
        {
            if (IsActionAvailable("dev.preview-cui-draft") != true || CurrentSourceTab() is not { } tab || _cuiPreviewSlot is null)
                throw new InvalidOperationException("Open a CUI file before previewing it.");
            CaptureCuiLiveReloadDraftLocked();
            intent = _cuiLiveReload!.BuildNow();
            if (intent.Decision != DeveloperLiveReloadDecision.BuildNow) return ValueTask.CompletedTask;
            generation = _generation; revision = CurrentDraftRevision(); tabId = tab.Id; path = tab.Path; text = CurrentEditorText();
            slot = _cuiPreviewSlot; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                CuiSceneHost? candidate = null, replaced = null; var mounted = false;
                try
                {
                    // The same already-authorised in-memory draft is compiled on a retained
                    // finite CPU task. Only installed compiler identity is read; no project IO.
                    var compilation = await original.AwaitAsync(Task.Run(() =>
                        DeveloperCuiDraftPreviewCompiler.Compile(path, text, token), token)).ConfigureAwait(false);
                    Task<CuiSceneAvailability>? show = null;
                    await PublishAsync(original, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                        { _status = "The draft changed. Preview it again."; return; }
                        _cuiPreviewAttempt = compilation;
                        _cuiPreviewAttemptTab = tabId; _cuiPreviewAttemptRevision = revision; _cuiPreviewAttemptText = text;
                        if (!compilation.Succeeded || compilation.Document is null)
                        { _status = _cuiPreviewRuntimeStatus = "This draft could not be previewed. Check Problems for the reported error."; RevealCuiPreviewProblems(); return; }
                        if (_cuiPreviewScenes.Count >= MaximumPreviewScenes)
                            throw new InvalidOperationException("Some previews are still closing. Wait before previewing again.");
                        var acquired = new CuiSceneHost { IsHitTestVisible = false, Focusable = false };
                        candidate = acquired;
                        _cuiPreviewScenes.Add(acquired); // Retain before readiness/native callbacks.
                        show = InvokeOriginalSource(() => acquired.ShowAsync(new("dev.project-workbench", "Static draft preview", "Dev draft preview",
                            compilation.Document, EmptyPreviewPorts.Instance, EmptyPreviewPorts.Instance, _readiness)
                        { IsPublicationCurrent = () => IsCurrent(generation) }, token));
                    }).ConfigureAwait(false);
                    if (show is not null && candidate is not null)
                    {
                        var admitted = candidate;
                        var availability = await original.AwaitAsync(show).ConfigureAwait(false);
                        await PublishAsync(original, () =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                            { _status = "The draft changed. The previous preview is unchanged."; return; }
                            if (availability.State != CuiSceneAvailabilityState.Ready || admitted.Diagnostics.Any(value => value.Severity == CuiDiagnosticSeverity.Error))
                            {
                                _status = _cuiPreviewRuntimeStatus = "Preview is unavailable. The previous preview is unchanged.";
                                var diagnostics = compilation.Diagnostics.Concat(admitted.Diagnostics).ToList();
                                if (availability.State != CuiSceneAvailabilityState.Ready)
                                    diagnostics.Add(new("DEVCP006", CuiDiagnosticSeverity.Error, availability.Code + ": " + availability.Message, CuiSourceSpan.At(path, 1, 1)));
                                _cuiPreviewAttempt = compilation with { Document = null, Diagnostics = diagnostics.ToArray() };
                                RevealCuiPreviewProblems();
                                return;
                            }
                            // The candidate is genuinely compiled/admitted and has finished its
                            // actual readiness/native load before replacing the retained scene.
                            var previousContent = slot.Content;
                            try { slot.Content = admitted; }
                            catch (Exception publication)
                            {
                                try { slot.Content = previousContent; }
                                catch (Exception restoration) { throw new AggregateException("Preview publication and prior-scene restoration failed.", publication, restoration); }
                                throw;
                            }
                            if (!IsCuiPreviewCaptureCurrent(tabId, revision, path, text, slot))
                            {
                                slot.Content = previousContent;
                                _status = "The draft changed. The previous preview is unchanged."; return;
                            }
                            replaced = _cuiPreviewHost;
                            _cuiPreviewHost = admitted; _cuiPreviewLastValid = compilation;
                            _cuiPreviewTab = tabId; _cuiPreviewDraftRevision = revision; _cuiPreviewText = text;
                            _cuiPreviewRuntimeStatus = "Preview updated.";
                            mounted = true; _status = "Preview updated.";
                        }).ConfigureAwait(false);
                    }
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    try { await PublishAsync(original, () => _status = _cuiPreviewRuntimeStatus = "Preview failed: " + error.Message).ConfigureAwait(false); }
                    catch (Exception publication) { original.Retain(publication); }
                }
                finally
                {
                    foreach (var host in new[] { mounted ? null : candidate, replaced }.OfType<CuiSceneHost>())
                    {
                        try
                        {
                            var close = InvokeOriginalSource(host.CloseOriginalAsync);
                            await original.AwaitAsync(close).ConfigureAwait(false);
                            lock (_gate) _cuiPreviewScenes.Remove(host);
                        }
                        catch (Exception error) { original.Retain(error); }
                    }
                    lock (_gate)
                    {
                        _cuiLiveReload!.ApplyBuildResult(intent.AttemptId!.Value, new(intent.BuildRevision!.Value, mounted, []));
                        _pending = false;
                    }
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch
        {
            lock (_gate) { _cuiLiveReload!.CancelBuild(intent.AttemptId!.Value); _pending = false; }
            throw;
        }
    }

    private async Task CloseCuiPreviewScenesAsync()
    {
        CuiSceneHost[] scenes; lock (_gate) scenes = _cuiPreviewScenes.ToArray();
        var errors = new List<Exception>();
        foreach (var host in scenes)
        {
            Task? close = null;
            try { close = InvokeOriginalSource(host.CloseOriginalAsync); }
            catch (Exception error) { errors.Add(error); }
            if (close is null) continue;
            try { await close.ConfigureAwait(false); lock (_gate) _cuiPreviewScenes.Remove(host); }
            catch (Exception error) { errors.Add(close.Exception ?? error); }
        }
        if (errors.Count != 0) throw new AggregateException("Compiled preview scenes did not drain cleanly.", errors);
    }

    private sealed class EmptyPreviewPorts : ICuiBindingContext, ICuiActionDispatcher
    {
        public static EmptyPreviewPorts Instance { get; } = new();
        public bool TryGetValue(string path, out object? value) { value = null; return false; }
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new NotSupportedException("Static draft preview never dispatches application actions."));
    }
}
