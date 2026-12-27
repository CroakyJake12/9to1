using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using HavenOS.Apps.Dev;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private const int MaximumAnnotationNoteCharacters = 12_000;
    private const int MaximumAnnotationElementCount = 500;
    private string _annotationProfileId = "";
    private readonly object _annotationGate = new();
    private readonly List<Action<BuildAnnotationTargetSnapshot?>> _annotationSubscribers = [];

    internal void BindAnnotationProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) throw new ArgumentException("The original profile identity is required.", nameof(profileId));
        Dispatcher.UIThread.VerifyAccess();
        lock (_annotationGate)
        {
            if (_active) throw new InvalidOperationException("Bind the Build annotation profile before workbench activation.");
            _annotationProfileId = profileId;
        }
    }

    private sealed class AnnotationSubscription(DeveloperProjectWorkbenchPage owner,
        Action<BuildAnnotationTargetSnapshot?> callback) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (owner._annotationGate) owner._annotationSubscribers.Remove(callback);
        }
    }

    public IDisposable SubscribeChanged(Action<BuildAnnotationTargetSnapshot?> onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        lock (_annotationGate) _annotationSubscribers.Add(onChanged);
        return new AnnotationSubscription(this, onChanged);
    }

    private void NotifyAnnotationChanged()
    {
        Action<BuildAnnotationTargetSnapshot?>[] callbacks;
        lock (_annotationGate)
        {
            if (_annotationSubscribers.Count == 0) return;
            callbacks = _annotationSubscribers.ToArray();
        }
        BuildAnnotationTargetSnapshot? snapshot = null;
        if (_active && !_work.IsRetiring && Dispatcher.UIThread.CheckAccess() &&
            TryGetAnnotationTarget(out var current)) snapshot = current;
        foreach (var callback in callbacks)
        {
            try { callback(snapshot); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("Build annotation subscriber failed: {0}", error); }
        }
    }

    public bool TryGetAnnotationTarget(out BuildAnnotationTargetSnapshot? snapshot)
    {
        snapshot = null;
        if (!Dispatcher.UIThread.CheckAccess()) return false;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || !ShowsCuiVisualEditor ||
                CurrentSourceTab() is not { } tab || _cuiPreviewHost?.Content is not Control scene ||
                !HasMountedCuiPreviewForCurrentSource()) return false;
            var path = tab.Path;
            var text = CurrentEditorText();
            var sourceHash = AnnotationHash(text);
            var analysis = CurrentCuiAnalysis();
            var previewMounted = _cuiPreviewLastValid;
            var currentValid = IsCurrentCuiPreviewMounted() && analysis is not null &&
                StringComparer.Ordinal.Equals(analysis.RelativePath, path) &&
                StringComparer.OrdinalIgnoreCase.Equals(analysis.ContentSha256, sourceHash);
            var state = currentValid ? BuildAnnotationPreviewState.CurrentValid
                : HasCuiPreviewAttemptForCurrentSource() && _cuiPreviewAttempt is { Diagnostics.Count: > 0 }
                    ? BuildAnnotationPreviewState.Error
                : HasMountedCuiPreviewForCurrentSource() ? BuildAnnotationPreviewState.LastValid
                : BuildAnnotationPreviewState.Stale;
            IReadOnlyList<BuildAnnotationElement> elements = [];
            if (currentValid && analysis is not null && scene.Bounds.Width > 0 && scene.Bounds.Height > 0)
                elements = BuildAnnotationElements(scene, analysis);
            var selected = elements.Where(element => element.IsSelected).ToArray();
            var reference = _project.Reference;
            var project = new BuildAnnotationProjectIdentity(reference.WorkspaceId, reference.WorkspaceRevision,
                reference.ProjectId, reference.ProjectRevision, reference.RootId, reference.RepositoryBindingId,
                _project.Project.Name);
            var previewText = _cuiPreviewText;
            snapshot = new BuildAnnotationTargetSnapshot(
                _annotationProfileId, project, path, sourceHash, CurrentDraftRevision(), state,
                previewMounted?.RelativePath ?? "", previewText is null ? "" : AnnotationHash(previewText),
                currentValid ? scene.Bounds.Width : 0, currentValid ? scene.Bounds.Height : 0,
                elements, selected);
            return true;
        }
    }

    private static string AnnotationHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static bool IsAnnotationHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    private IReadOnlyList<BuildAnnotationElement> BuildAnnotationElements(Control scene,
        DeveloperCuiSourceObservation analysis)
    {
        var outline = analysis.Outline;
        if (outline.Count == 0) return [];
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in outline)
            if (!string.IsNullOrWhiteSpace(item.AuthoredId))
                counts[item.AuthoredId!] = counts.TryGetValue(item.AuthoredId!, out var count) ? count + 1 : 1;
        var selectedKey = _cuiSelectedOutlineKey;
        var inspection = CurrentCuiPropertyInspection();
        var elements = new List<BuildAnnotationElement>(Math.Min(outline.Count, MaximumAnnotationElementCount));
        for (var index = 0; index < outline.Count && index < MaximumAnnotationElementCount; index++)
        {
            var element = outline[index];
            var range = new BuildAnnotationSourceRange(analysis.RelativePath,
                element.Range.Start.Line + 1, element.Range.Start.Character + 1,
                element.Range.End.Line + 1, element.Range.End.Character + 1);
            var uniqueAuthored = !string.IsNullOrWhiteSpace(element.AuthoredId) &&
                counts.TryGetValue(element.AuthoredId!, out var count) && count == 1;
            var identity = uniqueAuthored
                ? "cui:" + element.AuthoredId
                : FormattableString.Invariant($"src:{range.RelativePath}:{range.StartLine}:{range.StartColumn}:{element.Type}:{element.Name}:{index}");
            BuildAnnotationBounds? bounds = null;
            if (uniqueAuthored)
            {
                var controls = scene.GetVisualDescendants().OfType<Control>().Prepend(scene)
                    .Where(candidate => StringComparer.Ordinal.Equals(candidate.Name, element.AuthoredId))
                    .Take(2).ToArray();
                if (controls.Length == 1) bounds = AnnotationBounds(scene, controls[0]);
            }
            var selected = (selectedKey is not null && selectedKey == Key(analysis, "e", index)) ||
                (uniqueAuthored && inspection is not null &&
                    StringComparer.Ordinal.Equals(inspection.AuthoredId, element.AuthoredId));
            elements.Add(new BuildAnnotationElement(identity, uniqueAuthored ? element.AuthoredId : null,
                element.Type, element.Name, element.Depth, range, bounds, selected));
        }
        return elements;
    }

    private static BuildAnnotationBounds? AnnotationBounds(Control scene, Control selected)
    {
        try
        {
            if (selected.Bounds.Width <= 0 || selected.Bounds.Height <= 0 ||
                scene.Bounds.Width <= 0 || scene.Bounds.Height <= 0 ||
                selected.TransformToVisual(scene) is not { } transform) return null;
            var frame = new Rect(selected.Bounds.Size).TransformToAABB(transform)
                .Intersect(new Rect(scene.Bounds.Size));
            foreach (var ancestor in selected.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, scene)))
            {
                if (!ancestor.ClipToBounds || ancestor.TransformToVisual(scene) is not { } clipTransform) continue;
                var clip = new Rect(ancestor.Bounds.Size).TransformToAABB(clipTransform);
                frame = frame.Intersect(clip);
            }
            frame = frame.Intersect(new Rect(scene.Bounds.Size));
            if (frame.Width <= 0 || frame.Height <= 0 || !double.IsFinite(frame.X) || !double.IsFinite(frame.Y) ||
                !double.IsFinite(frame.Width) || !double.IsFinite(frame.Height)) return null;
            return new BuildAnnotationBounds(
                Math.Clamp(frame.X, 0, scene.Bounds.Width),
                Math.Clamp(frame.Y, 0, scene.Bounds.Height),
                Math.Clamp(frame.Width, 0, scene.Bounds.Width),
                Math.Clamp(frame.Height, 0, scene.Bounds.Height));
        }
        catch (InvalidOperationException) { return null; }
    }

    public bool TryResolveElement(string elementIdentity, out BuildAnnotationElement? element)
    {
        element = null;
        if (string.IsNullOrWhiteSpace(elementIdentity) || !TryGetAnnotationTarget(out var snapshot) || snapshot is null)
            return false;
        element = snapshot.Elements.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(candidate.ElementIdentity, elementIdentity));
        return element is not null;
    }

    public async Task<BuildAnnotationAcceptance> SubmitNoteAsync(BuildAnnotationNoteRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null)
            return new(BuildAnnotationAcceptanceStatus.Refused, "An annotation note is required.");
        if (Dispatcher.UIThread.CheckAccess()) return SubmitNoteOnUi(request, cancellationToken);
        return await Dispatcher.UIThread.InvokeAsync(() => SubmitNoteOnUi(request, cancellationToken))
            .GetTask().ConfigureAwait(false);
    }

    private BuildAnnotationAcceptance SubmitNoteOnUi(BuildAnnotationNoteRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var note = request.Note?.Trim() ?? "";
        if (note.Length == 0)
            return new(BuildAnnotationAcceptanceStatus.Refused, "Enter a note before sending.");
        if (note.Length > MaximumAnnotationNoteCharacters)
            return new(BuildAnnotationAcceptanceStatus.Refused, $"Keep the annotation note within {MaximumAnnotationNoteCharacters} characters.");
        if (request.Target is null || !TryGetAnnotationTarget(out var current) || current is null)
            return new(BuildAnnotationAcceptanceStatus.Stale, "The Build preview is no longer active. Reopen the project preview and try again.");
        if (current.PreviewState != BuildAnnotationPreviewState.CurrentValid)
            return new(BuildAnnotationAcceptanceStatus.Stale, "Refresh the CUI preview so it matches the current draft before sending this note.");
        if (!SameAnnotationTarget(request.Target, current))
            return new(BuildAnnotationAcceptanceStatus.Stale, "The Build project, source draft or preview changed after the element was selected. Select it again.");
        var requested = (request.ElementIdentities ?? [])
            .Where(identity => !string.IsNullOrWhiteSpace(identity))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
            requested = current.SelectedElements.Select(element => element.ElementIdentity)
                .Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
            return new(BuildAnnotationAcceptanceStatus.Refused, "Select at least one rendered element before sending an annotation note.");
        if (requested.Length > MaximumAnnotationElementCount)
            return new(BuildAnnotationAcceptanceStatus.Refused, "Too many selected elements for one annotation note.");
        var selected = new List<BuildAnnotationElement>(requested.Length);
        foreach (var identity in requested)
        {
            var element = current.Elements.FirstOrDefault(candidate =>
                StringComparer.Ordinal.Equals(candidate.ElementIdentity, identity));
            if (element is null)
                return new(BuildAnnotationAcceptanceStatus.Stale, "A selected element is no longer rendered in the current preview. Select it again.");
            selected.Add(element);
        }
        FloatingAiBarState? bar;
        lock (_gate) bar = _aiBarState;
        if (bar is null)
            return new(BuildAnnotationAcceptanceStatus.Unavailable,
                "The shared Build worker request bar is unavailable in this window; no request was sent.");
        if (bar.RequestState is AppAiRequestState.CapturingContext or AppAiRequestState.Generating
            or AppAiRequestState.WaitingForApproval or AppAiRequestState.ExecutingAction)
            return new(BuildAnnotationAcceptanceStatus.Refused,
                "A worker request is already running. Wait for it to finish or stop it before sending this note.");
        var text = ComposeAnnotationPrompt(current, selected, note);
        var existing = bar.Prompt ?? "";
        bar.Prompt = string.IsNullOrWhiteSpace(existing) ? text : existing.TrimEnd() + "\n\n" + text;
        var submission = bar.SubmitAsync(CancellationToken.None);
        _ = submission.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (bar.RequestState is AppAiRequestState.Failed || !string.IsNullOrWhiteSpace(bar.Error))
            return new(BuildAnnotationAcceptanceStatus.Refused,
                "The existing Build worker bar refused the request: " + (bar.Error ?? "unknown error"));
        return new(BuildAnnotationAcceptanceStatus.Accepted,
            "Annotation note sent to the current Build worker request bar.");
    }

    private static bool SameAnnotationTarget(BuildAnnotationTargetSnapshot left, BuildAnnotationTargetSnapshot right) =>
        StringComparer.Ordinal.Equals(left.ProfileId, right.ProfileId) &&
        left.Project == right.Project &&
        StringComparer.Ordinal.Equals(left.RelativePath, right.RelativePath) &&
        StringComparer.OrdinalIgnoreCase.Equals(left.SourceTextSha256, right.SourceTextSha256) &&
        left.DraftRevision == right.DraftRevision &&
        StringComparer.Ordinal.Equals(left.PreviewRevisionIdentity, right.PreviewRevisionIdentity);

    private static string ComposeAnnotationPrompt(BuildAnnotationTargetSnapshot target,
        IReadOnlyList<BuildAnnotationElement> elements, string note)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Build annotation note:");
        builder.AppendLine(note);
        builder.AppendLine();
        builder.AppendLine("Project: " + target.Project.ProjectName);
        builder.AppendLine(FormattableString.Invariant(
            $"Source: {target.RelativePath} · draft {target.DraftRevision} · sha256 {target.SourceTextSha256}"));
        builder.AppendLine("Preview: " + target.PreviewRevisionIdentity);
        foreach (var element in elements)
        {
            builder.AppendLine(FormattableString.Invariant(
                $"Element: {element.Name} [{element.Type}] at {element.Range.RelativePath}:{element.Range.StartLine}:{element.Range.StartColumn} ({element.ElementIdentity})"));
        }
        return builder.ToString().TrimEnd();
    }

    public async Task<BuildPreviewReloadResult> NotifyOwnedEditCommittedAsync(BuildOwnedEditReceipt receipt,
        CancellationToken cancellationToken)
    {
        if (receipt is null)
            return new(false, BuildAnnotationPreviewState.Stale, "An owned edit receipt is required.", 0, "");
        cancellationToken.ThrowIfCancellationRequested();
        var applied = await Dispatcher.UIThread.InvokeAsync(() => ApplyOwnedAnnotationEditOnUi(receipt))
            .GetTask().ConfigureAwait(false);
        if (!applied.CanReload) return applied.Result;
        Task? reload = null;
        var unavailable = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (IsActionAvailable("dev.preview-cui-draft") != true) return "The CUI preview editor is not mounted or refresh is paused; the committed edit is retained in the draft.";
            reload = DispatchCuiPreviewAsync(cancellationToken).AsTask();
            return null;
        }).GetTask().ConfigureAwait(false);
        if (unavailable is not null)
        {
            var state = await CaptureAnnotationReloadStateAsync(receipt).ConfigureAwait(false);
            return state with { Message = unavailable };
        }
        if (reload is not null)
        {
            try { await reload.ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) { return new(false, BuildAnnotationPreviewState.Stale, "The preview reload failed: " + error.Message, 0, ""); }
        }
        return await CaptureAnnotationReloadStateAsync(receipt).ConfigureAwait(false);
    }

    private async Task<BuildPreviewReloadResult> CaptureAnnotationReloadStateAsync(BuildOwnedEditReceipt receipt)
    {
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!TryGetAnnotationTarget(out var snapshot) || snapshot is null)
                return new BuildPreviewReloadResult(false, BuildAnnotationPreviewState.Stale,
                    "The workbench closed before the preview could be captured.", 0, "");
            var current = snapshot.PreviewState == BuildAnnotationPreviewState.CurrentValid &&
                StringComparer.Ordinal.Equals(snapshot.RelativePath, receipt.RelativePath) &&
                StringComparer.OrdinalIgnoreCase.Equals(snapshot.SourceTextSha256, receipt.NewTextSha256);
            return new BuildPreviewReloadResult(current, snapshot.PreviewState,
                current ? "Preview reloaded from the confirmed owned edit."
                    : "The committed edit is in the draft, but the preview is not current. Inspect Problems before continuing.",
                snapshot.DraftRevision, snapshot.PreviewRevisionIdentity);
        }).GetTask().ConfigureAwait(false);
    }

    private (bool CanReload, BuildPreviewReloadResult Result) ApplyOwnedAnnotationEditOnUi(BuildOwnedEditReceipt receipt)
    {
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || CurrentSourceTab() is not { } tab)
                return (false, new(false, BuildAnnotationPreviewState.Stale, "The Build workbench is not active.", 0, ""));
            if (!string.IsNullOrEmpty(_annotationProfileId) &&
                !StringComparer.Ordinal.Equals(_annotationProfileId, receipt.ProfileId))
                return (false, new(false, BuildAnnotationPreviewState.Stale, "The owned edit belongs to a different profile.", CurrentDraftRevision(), ""));
            var reference = _project.Reference;
            var expected = new BuildAnnotationProjectIdentity(reference.WorkspaceId, reference.WorkspaceRevision,
                reference.ProjectId, reference.ProjectRevision, reference.RootId, reference.RepositoryBindingId,
                _project.Project.Name);
            if (receipt.Project != expected)
                return (false, new(false, BuildAnnotationPreviewState.Stale, "The owned edit belongs to a different Build project revision.", CurrentDraftRevision(), ""));
            if (!StringComparer.Ordinal.Equals(tab.Path, receipt.RelativePath))
                return (false, new(false, BuildAnnotationPreviewState.Stale, "The owned edit targets a different open source file.", CurrentDraftRevision(), ""));
            if (!IsAnnotationHash(receipt.BaseTextSha256) || !IsAnnotationHash(receipt.NewTextSha256) ||
                !StringComparer.OrdinalIgnoreCase.Equals(AnnotationHash(receipt.NewText ?? ""), receipt.NewTextSha256) ||
                (receipt.NewText?.Length ?? 0) > 256_000)
                return (false, new(false, BuildAnnotationPreviewState.Stale, "The owned edit receipt content does not match its declared SHA-256.", CurrentDraftRevision(), ""));
            var currentText = CurrentEditorText();
            var currentHash = AnnotationHash(currentText);
            if (StringComparer.OrdinalIgnoreCase.Equals(currentHash, receipt.NewTextSha256))
                return (true, default!);
            if (!StringComparer.OrdinalIgnoreCase.Equals(currentHash, receipt.BaseTextSha256))
                return (false, new(false, CurrentAnnotationPreviewStateLocked(),
                    "A local draft differs from the committed edit base. The draft was kept and the preview was not overwritten.",
                    CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked()));
            if (_manual && _editor is null)
            {
                if (!StringComparer.Ordinal.Equals(currentText, _manualDraftBaseline))
                    return (false, new(false, CurrentAnnotationPreviewStateLocked(),
                        "The local unsaved draft differs from the committed edit base. The draft was kept.",
                        CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked()));
                _manualDraftText = receipt.NewText!;
                _manualDraftBaseline = receipt.NewText!;
                _manualBeforeText = receipt.NewText!;
                _manualBeforeSha256 = receipt.NewTextSha256;
                _manualAfterText = ""; _manualAfterSha256 = ""; _manualReviewed = false; _manualReviewRevision = -1;
                _manualDraftRevision++;
                tab.CuiAnalysis = null; tab.CuiAnalysisText = null;
                StoreSelectedTab();
                return (true, default!);
            }
            if (_editor is { IsDirty: true })
                return (false, new(false, CurrentAnnotationPreviewStateLocked(),
                    "The local unsaved draft differs from the committed edit base. The draft was kept.",
                    CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked()));
            return (false, new(false, CurrentAnnotationPreviewStateLocked(),
                "This task workbench draft cannot safely adopt an external committed edit. Reopen the source to read the committed file.",
                CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked()));
        }
    }

    private BuildAnnotationPreviewState CurrentAnnotationPreviewStateLocked() =>
        IsCurrentCuiPreviewMounted() ? BuildAnnotationPreviewState.CurrentValid
        : HasCuiPreviewAttemptForCurrentSource() && _cuiPreviewAttempt is { Diagnostics.Count: > 0 }
            ? BuildAnnotationPreviewState.Error
        : HasMountedCuiPreviewForCurrentSource() ? BuildAnnotationPreviewState.LastValid
        : BuildAnnotationPreviewState.Stale;

    private string CurrentAnnotationPreviewRevisionLocked() =>
        _cuiPreviewText is { } preview ? AnnotationHash(preview) : "";
}
