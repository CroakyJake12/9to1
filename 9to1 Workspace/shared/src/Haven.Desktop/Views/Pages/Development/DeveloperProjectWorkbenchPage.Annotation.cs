using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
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
            catch { System.Diagnostics.Trace.TraceError("Build annotation subscriber failed."); }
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
            var viewport = AnnotationVisibleViewport(scene);
            var currentValid = IsCurrentCuiPreviewMounted() && analysis is not null && viewport is not null &&
                StringComparer.Ordinal.Equals(analysis.RelativePath, path) &&
                StringComparer.OrdinalIgnoreCase.Equals(analysis.ContentSha256, sourceHash);
            var state = currentValid ? BuildAnnotationPreviewState.CurrentValid
                : HasCuiPreviewAttemptForCurrentSource() && _cuiPreviewAttempt is { Diagnostics.Count: > 0 }
                    ? BuildAnnotationPreviewState.Error
                : HasMountedCuiPreviewForCurrentSource() ? BuildAnnotationPreviewState.LastValid
                : BuildAnnotationPreviewState.Stale;
            IReadOnlyList<BuildAnnotationElement> elements = [];
            if (currentValid && analysis is not null && viewport is { } visible)
                elements = BuildAnnotationElements(scene, analysis, visible);
            var selected = elements.Where(element => element.IsSelected).ToArray();
            var reference = _project.Reference;
            var project = new BuildAnnotationProjectIdentity(reference.WorkspaceId, reference.WorkspaceRevision,
                reference.ProjectId, reference.ProjectRevision, reference.RootId, reference.RepositoryBindingId,
                _project.Project.Name);
            var previewText = _cuiPreviewText;
            snapshot = new BuildAnnotationTargetSnapshot(
                _annotationProfileId, project, path, sourceHash, CurrentDraftRevision(), state,
                previewMounted?.RelativePath ?? "", previewText is null ? "" : AnnotationHash(previewText),
                currentValid && viewport is { } size ? size.Width : 0,
                currentValid && viewport is { } size2 ? size2.Height : 0,
                elements, selected);
            return true;
        }
    }

    private static string AnnotationHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static bool IsAnnotationHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    // The visible preview viewport expressed in scene coordinates. It intersects the
    // scene bounds with every clipping ancestor (scroll viewport, canvas clip, window)
    // so returned rectangles never escape the visible preview.
    private static Rect? AnnotationVisibleViewport(Control scene)
    {
        try
        {
            if (scene.Bounds.Width <= 0 || scene.Bounds.Height <= 0) return null;
            var frame = new Rect(scene.Bounds.Size);
            foreach (var ancestor in scene.GetVisualAncestors().OfType<Control>())
            {
                if (!ancestor.ClipToBounds || ancestor.Bounds.Width <= 0 || ancestor.Bounds.Height <= 0) continue;
                if (ancestor.TransformToVisual(scene) is not { } transform) continue;
                frame = frame.Intersect(new Rect(ancestor.Bounds.Size).TransformToAABB(transform));
            }
            return frame.Width > 0 && frame.Height > 0 ? frame : null;
        }
        catch (InvalidOperationException) { return null; }
    }

    private IReadOnlyList<BuildAnnotationElement> BuildAnnotationElements(Control scene,
        DeveloperCuiSourceObservation analysis, Rect viewport)
    {
        var outline = analysis.Outline;
        if (outline.Count == 0) return [];
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in outline)
            if (!string.IsNullOrWhiteSpace(item.AuthoredId))
                counts[item.AuthoredId!] = counts.TryGetValue(item.AuthoredId!, out var count) ? count + 1 : 1;

        // Index mounted controls once. Hidden and duplicate names are ambiguous for
        // lasso/source mapping and therefore never receive a fabricated rectangle.
        var mounted = new Dictionary<string, Control>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in scene.GetVisualDescendants().OfType<Control>().Prepend(scene))
        {
            if (!candidate.IsEffectivelyVisible ||
                CuiControlLoader.DescribeDeclaration(candidate)?.Id is not { Length: > 0 } id) continue;
            if (!mounted.TryAdd(id, candidate)) duplicates.Add(id);
        }
        foreach (var duplicate in duplicates) mounted.Remove(duplicate);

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
            if (uniqueAuthored && mounted.TryGetValue(element.AuthoredId!, out var control))
                bounds = AnnotationBounds(scene, control, viewport);
            var selected = (selectedKey is not null && selectedKey == Key(analysis, "e", index)) ||
                (uniqueAuthored && inspection is not null &&
                    StringComparer.Ordinal.Equals(inspection.AuthoredId, element.AuthoredId));
            elements.Add(new BuildAnnotationElement(identity, uniqueAuthored ? element.AuthoredId : null,
                element.Type, element.Name, element.Depth, range, bounds, selected));
        }
        return elements;
    }

    private static BuildAnnotationBounds? AnnotationBounds(Control scene, Control selected, Rect viewport)
    {
        try
        {
            if (!selected.IsEffectivelyVisible || selected.Bounds.Width <= 0 || selected.Bounds.Height <= 0 ||
                selected.TransformToVisual(scene) is not { } transform) return null;
            var frame = new Rect(selected.Bounds.Size).TransformToAABB(transform);
            foreach (var ancestor in selected.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, scene)))
            {
                if (!ancestor.ClipToBounds || ancestor.Bounds.Width <= 0 || ancestor.Bounds.Height <= 0 ||
                    ancestor.TransformToVisual(scene) is not { } clipTransform) continue;
                frame = frame.Intersect(new Rect(ancestor.Bounds.Size).TransformToAABB(clipTransform));
            }
            frame = frame.Intersect(viewport);
            if (frame.Width <= 0 || frame.Height <= 0 || !double.IsFinite(frame.X) || !double.IsFinite(frame.Y) ||
                !double.IsFinite(frame.Width) || !double.IsFinite(frame.Height)) return null;
            return new BuildAnnotationBounds(
                Math.Clamp(frame.X - viewport.X, 0, viewport.Width),
                Math.Clamp(frame.Y - viewport.Y, 0, viewport.Height),
                Math.Clamp(frame.Width, 0, viewport.Width),
                Math.Clamp(frame.Height, 0, viewport.Height));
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
        var route = await Dispatcher.UIThread.InvokeAsync(() => AnnotationRoute).GetTask().ConfigureAwait(false);
        return await SubmitNoteCoreAsync(request, route, cancellationToken).ConfigureAwait(false);
    }

    private async Task<BuildAnnotationAcceptance> SubmitNoteCoreAsync(BuildAnnotationNoteRequest request,
        AppAiModelOption? route, CancellationToken cancellationToken)
    {
        if (request is null)
            return new(BuildAnnotationAcceptanceStatus.Refused, "An annotation note is required.");
        var prepared = await Dispatcher.UIThread.InvokeAsync(() => PrepareAnnotationSubmission(request, cancellationToken))
            .GetTask().ConfigureAwait(false);
        if (prepared.Acceptance is not null) return prepared.Acceptance;
        var bar = prepared.Bar!;
        if (route is null) return new(BuildAnnotationAcceptanceStatus.Refused, "Choose a model in Build first.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _businessToken);
        var token = lifetime.Token;
        try
        {
            var refresh = await Dispatcher.UIThread.InvokeAsync<Task>(() => bar.RefreshModelsAsync(token).AsTask())
                .GetTask().ConfigureAwait(false);
            await refresh.ConfigureAwait(false);
            BuildAnnotationAcceptance? refusal = null;
            Task? submission = null;
            string? sentPrompt = null;
            var before = -1;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested || token.IsCancellationRequested)
                {
                    refusal = new(BuildAnnotationAcceptanceStatus.Refused, "The annotation request was cancelled before it was sent.");
                    return;
                }
                if (!TryGetAnnotationTarget(out var live) || live is not { } now ||
                    now.PreviewState != BuildAnnotationPreviewState.CurrentValid ||
                    !SameAnnotationTarget(request.Target, now) ||
                    !SameAnnotationTarget(prepared.Target!, now))
                {
                    refusal = new(BuildAnnotationAcceptanceStatus.Stale,
                        "The Build project, source draft or preview changed before the note could be sent. Select the element again.");
                    return;
                }
                if (bar.RequestState is AppAiRequestState.CapturingContext or AppAiRequestState.Generating
                    or AppAiRequestState.WaitingForApproval or AppAiRequestState.ExecutingAction)
                {
                    refusal = new(BuildAnnotationAcceptanceStatus.Refused,
                        "A worker request is already running. Wait for it to finish or stop it before sending this note.");
                    return;
                }
                if (HasUnsentAnnotationDraft(bar))
                {
                    refusal = new(BuildAnnotationAcceptanceStatus.Refused,
                        "The shared worker request bar already has an unsent draft. Send or clear it before sending an annotation note.");
                    return;
                }
                if (route != AnnotationRoute || !IsEffectivelyVisible || !this.IsAttachedToVisualTree() ||
                    bar.ModelSelection is not { } selection || string.IsNullOrWhiteSpace(selection.ModelId) ||
                    !bar.Models.Any(model => model.IsAvailable && string.Equals(model.Id, selection.ModelId, StringComparison.Ordinal)))
                {
                    refusal = new(BuildAnnotationAcceptanceStatus.Refused,
                        "No configured AI model route is available for the shared Build worker. Choose a model in 9to1 before sending.");
                    return;
                }
                sentPrompt = ComposeAnnotationPrompt(prepared.Target!, prepared.Elements!, prepared.Note!);
                before = bar.Turns.Count;
                bar.Prompt = sentPrompt;
                submission = bar.SubmitAsync(token);
            }).GetTask().ConfigureAwait(false);
            if (refusal is not null) return refusal;
            if (submission is null)
                return new(BuildAnnotationAcceptanceStatus.Refused, "The shared Build worker bar did not accept the annotation note.");
            await submission.ConfigureAwait(false);
            return await Dispatcher.UIThread.InvokeAsync<BuildAnnotationAcceptance>(() =>
            {
                var completed = bar.RequestState == AppAiRequestState.Completed &&
                    sentPrompt is not null && bar.Turns.Count == before + 1 &&
                    StringComparer.Ordinal.Equals(bar.Turns[^1].Prompt, sentPrompt);
                if (completed && bar.Prompt == sentPrompt) bar.Prompt = "";
                return completed
                    ? new(BuildAnnotationAcceptanceStatus.Accepted,
                        "The reply is ready in Build. No files were saved.")
                    : bar.RequestState switch
                    {
                        AppAiRequestState.Cancelled => new(BuildAnnotationAcceptanceStatus.Refused,
                            "The annotation note request was stopped before completion."),
                        AppAiRequestState.Failed => new(BuildAnnotationAcceptanceStatus.Refused,
                            "The shared Build worker could not complete the annotation note request."),
                        _ => new(BuildAnnotationAcceptanceStatus.Refused,
                            "The shared Build worker did not confirm completion of the annotation note request.")
                    };
            }).GetTask().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(BuildAnnotationAcceptanceStatus.Refused,
                "The annotation note request was cancelled before completion.");
        }
        catch
        {
            return new(BuildAnnotationAcceptanceStatus.Refused,
                "The shared Build worker request could not be completed. Inspect the request bar state before retrying.");
        }
    }

    private static bool HasUnsentAnnotationDraft(FloatingAiBarState bar) =>
        !string.IsNullOrEmpty(bar.Prompt) || bar.Compose.Tokens.Count != 0;

    private sealed record PreparedAnnotationSubmission(BuildAnnotationNoteRequest? Request,
        BuildAnnotationTargetSnapshot? Target, IReadOnlyList<BuildAnnotationElement>? Elements,
        string? Note, FloatingAiBarState? Bar, BuildAnnotationAcceptance? Acceptance);

    private PreparedAnnotationSubmission PrepareAnnotationSubmission(BuildAnnotationNoteRequest request,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Refused, "The annotation request was cancelled before it was sent."));
        var note = request.Note?.Trim() ?? "";
        if (note.Length == 0)
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Refused, "Enter a note before sending."));
        if (note.Length > MaximumAnnotationNoteCharacters)
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Refused, $"Keep the annotation note within {MaximumAnnotationNoteCharacters} characters."));
        if (string.IsNullOrEmpty(_annotationProfileId))
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Unavailable, "The current Build profile is not bound for annotation."));
        if (request.Target is null || !TryGetAnnotationTarget(out var current) || current is null)
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Stale, "The Build preview is no longer active. Reopen the project preview and try again."));
        if (current.PreviewState != BuildAnnotationPreviewState.CurrentValid)
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Stale, "Refresh the 9UI preview so it matches the current draft before sending this note."));
        if (!SameAnnotationTarget(request.Target, current) ||
            !StringComparer.Ordinal.Equals(request.Target.ProfileId, _annotationProfileId))
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Stale, "The Build project, source draft or preview changed after the element was selected. Select it again."));
        var requested = (request.ElementIdentities ?? [])
            .Where(identity => !string.IsNullOrWhiteSpace(identity))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
            requested = current.SelectedElements.Select(element => element.ElementIdentity)
                .Distinct(StringComparer.Ordinal).ToArray();
        if (requested.Length == 0)
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Refused, "Select at least one rendered element before sending an annotation note."));
        if (requested.Length > MaximumAnnotationElementCount)
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Refused, "Too many selected elements for one annotation note."));
        var selected = new List<BuildAnnotationElement>(requested.Length);
        foreach (var identity in requested)
        {
            var element = current.Elements.FirstOrDefault(candidate =>
                StringComparer.Ordinal.Equals(candidate.ElementIdentity, identity));
            if (element is not { Bounds: not null, AuthoredId: not null })
                return new(null, null, null, null, null,
                    new(BuildAnnotationAcceptanceStatus.Stale, "Select a visible item with a unique ID in the current preview."));
            selected.Add(element);
        }
        FloatingAiBarState? bar;
        lock (_gate) bar = _aiBarState;
        if (bar is null)
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Unavailable,
                    "The shared Build worker request bar is unavailable in this window; no request was sent."));
        if (HasUnsentAnnotationDraft(bar))
            return new(null, null, null, null, null,
                new(BuildAnnotationAcceptanceStatus.Refused,
                    "The shared worker request bar already has an unsent draft. Send or clear it before sending an annotation note."));
        return new(request, current, selected.AsReadOnly(), note, bar, null);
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
        if (cancellationToken.IsCancellationRequested)
            return new(false, BuildAnnotationPreviewState.Stale,
                "The committed edit check was cancelled; the local draft was kept.", 0, "");
        if (!IsAnnotationHash(receipt.BaseTextSha256) || !IsAnnotationHash(receipt.NewTextSha256) ||
            !string.Equals(AnnotationHash(receipt.NewText ?? ""), receipt.NewTextSha256, StringComparison.OrdinalIgnoreCase) ||
            (receipt.NewText?.Length ?? 0) > 256_000)
            return await AnnotationReloadStateAsync(receipt, false,
                "The owned edit receipt content does not match its declared SHA-256; the local draft was kept.").ConfigureAwait(false);
        long generation; Guid tabId; DeveloperProjectReference reference; string path; long draftRevision; string beforeHash;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || CurrentSourceTab() is not { } tab)
                return new(false, BuildAnnotationPreviewState.Stale, "The Build workbench is not active.", 0, "");
            if (string.IsNullOrEmpty(_annotationProfileId))
                return new(false, BuildAnnotationPreviewState.Stale, "The Build profile is not bound for annotation.", CurrentDraftRevision(), "");
            if (!StringComparer.Ordinal.Equals(_annotationProfileId, receipt.ProfileId))
                return new(false, BuildAnnotationPreviewState.Stale, "The owned edit belongs to a different profile; the local draft was kept.", CurrentDraftRevision(), "");
            var expected = CurrentAnnotationProjectLocked();
            if (receipt.Project != expected)
                return new(false, BuildAnnotationPreviewState.Stale, "The owned edit belongs to a different Build project revision; the local draft was kept.", CurrentDraftRevision(), "");
            if (!StringComparer.Ordinal.Equals(tab.Path, receipt.RelativePath))
                return new(false, BuildAnnotationPreviewState.Stale, "The owned edit targets a different open source file; the local draft was kept.", CurrentDraftRevision(), "");
            if (!_manual || _editor is not null || _manualReader is null)
                return new(false, CurrentAnnotationPreviewStateLocked(),
                    "The committed edit was not adopted: an authoritative project source read is unavailable for this open editor. The local draft was kept.",
                    CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked());
            if (IsTabDirty(tab))
                return new(false, CurrentAnnotationPreviewStateLocked(),
                    "The local unsaved draft was kept; the committed edit was not adopted to the preview.",
                    CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked());
            var localText = CurrentEditorText();
            beforeHash = AnnotationHash(localText);
            if (!StringComparer.Ordinal.Equals(localText, _manualDraftBaseline) ||
                !StringComparer.OrdinalIgnoreCase.Equals(AnnotationHash(_manualDraftBaseline), receipt.BaseTextSha256))
                return new(false, CurrentAnnotationPreviewStateLocked(),
                    "The saved baseline does not match the committed edit base; the local draft was kept.",
                    CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked());
            generation = _generation; tabId = tab.Id; reference = _project.Reference;
            path = tab.Path; draftRevision = _manualDraftRevision;
        }
        BuildPreviewReloadResult? refusal = null;
        var adopted = false;
        try
        {
            await _work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, original.Token, _businessToken);
                var token = linked.Token;
                try
                {
                    original.DemandPublication(); token.ThrowIfCancellationRequested();
                    var project = await ResolveProjectAsync(original, token).ConfigureAwait(false);
                    if (project.Reference != reference || project.Reference.RepositoryBindingId != receipt.Project.RepositoryBindingId ||
                        project.Reference.WorkspaceRevision != receipt.Project.WorkspaceRevision ||
                        project.Reference.ProjectRevision != receipt.Project.ProjectRevision ||
                        !StringComparer.Ordinal.Equals(project.Project.Name, receipt.Project.ProjectName))
                    {
                        refusal = await AnnotationReloadStateAsync(receipt, false,
                            "The Build project revision changed; the local draft was kept and the preview was not reloaded.", token).ConfigureAwait(false);
                        return;
                    }
                    string authoritativeText;
                    try
                    {
                        authoritativeText = await original.AwaitAsync(InvokeOriginalSource(() =>
                            _manualReader!.ReadFileAsync(project, path, token, _presentOriginalProjectRead))).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch
                    {
                        refusal = await AnnotationReloadStateAsync(receipt, false,
                            "The committed edit could not be authoritatively re-read; the local draft was kept.", token).ConfigureAwait(false);
                        return;
                    }
                    var authoritativeHash = AnnotationHash(authoritativeText);
                    if (!StringComparer.OrdinalIgnoreCase.Equals(authoritativeHash, receipt.NewTextSha256))
                    {
                        refusal = await AnnotationReloadStateAsync(receipt, false,
                            "The saved file does not match the committed edit receipt; the local draft was kept and the preview was not reloaded.", token).ConfigureAwait(false);
                        return;
                    }
                    await PublishAsync(original, () =>
                    {
                        if (CurrentSourceTab() is not { } current || current.Id != tabId ||
                            !StringComparer.Ordinal.Equals(current.Path, path) ||
                            _project.Reference != reference || _manualDraftRevision != draftRevision ||
                            IsTabDirty(current) ||
                            !StringComparer.OrdinalIgnoreCase.Equals(AnnotationHash(CurrentEditorText()), beforeHash))
                        {
                            refusal = new(false, CurrentAnnotationPreviewStateLocked(),
                                "The local draft or tab changed while the committed edit was being verified; the draft was kept.",
                                CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked());
                            return;
                        }
                        _manualDraftText = authoritativeText;
                        _manualDraftBaseline = authoritativeText;
                        _manualBeforeText = authoritativeText;
                        _manualBeforeSha256 = authoritativeHash;
                        _manualAfterText = ""; _manualAfterSha256 = ""; _manualReviewed = false; _manualReviewRevision = -1;
                        _manualDraftRevision++;
                        current.CuiAnalysis = null; current.CuiAnalysisText = null;
                        StoreSelectedTab();
                        adopted = true;
                        _status = "Confirmed saved edit loaded from the project source. Refreshing the preview.";
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    refusal = new(false, CurrentAnnotationPreviewStateLocked(),
                        "The committed edit check was cancelled; the local draft was kept.",
                        CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked());
                }
                catch
                {
                    refusal = new(false, BuildAnnotationPreviewState.Stale,
                        "The committed edit could not be authoritatively verified; the local draft was kept.", 0, "");
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(false, BuildAnnotationPreviewState.Stale,
                "The committed edit check was cancelled; the local draft was kept.", 0, "");
        }
        catch
        {
            return new(false, BuildAnnotationPreviewState.Stale,
                "The committed edit could not be authoritatively verified; the local draft was kept.", 0, "");
        }
        if (!adopted)
            return refusal ?? new(false, BuildAnnotationPreviewState.Stale,
                "The committed edit was not adopted; the local draft was kept.", 0, "");
        Task? reload = null;
        string? unavailable = null;
        using var previewLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _businessToken);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (IsActionAvailable("dev.preview-cui-draft") != true)
            {
                unavailable = "The CUI preview editor is not mounted or refresh is paused; the committed edit is retained in the draft.";
                return;
            }
            reload = DispatchCuiPreviewAsync(previewLifetime.Token).AsTask();
        }).GetTask().ConfigureAwait(false);
        if (reload is not null)
        {
            try { await reload.ConfigureAwait(false); }
            catch (OperationCanceledException) when (previewLifetime.IsCancellationRequested)
            {
                return await AnnotationReloadStateAsync(receipt, false,
                    "The preview reload was cancelled; the committed edit remains in the draft.").ConfigureAwait(false);
            }
            catch
            {
                return await AnnotationReloadStateAsync(receipt, false,
                    "The preview reload did not complete; the committed edit remains in the draft.").ConfigureAwait(false);
            }
        }
        if (unavailable is not null)
            return await AnnotationReloadStateAsync(receipt, false, unavailable).ConfigureAwait(false);
        return await CaptureAnnotationReloadStateAsync(receipt).ConfigureAwait(false);
    }

    private BuildAnnotationProjectIdentity CurrentAnnotationProjectLocked()
    {
        var reference = _project.Reference;
        return new BuildAnnotationProjectIdentity(reference.WorkspaceId, reference.WorkspaceRevision,
            reference.ProjectId, reference.ProjectRevision, reference.RootId, reference.RepositoryBindingId,
            _project.Project.Name);
    }

    private async Task<BuildPreviewReloadResult> AnnotationReloadStateAsync(BuildOwnedEditReceipt receipt,
        bool reloaded, string message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            lock (_gate)
            {
                return new BuildPreviewReloadResult(reloaded, CurrentAnnotationPreviewStateLocked(), message,
                    CurrentDraftRevision(), CurrentAnnotationPreviewRevisionLocked());
            }
        }).GetTask().ConfigureAwait(false);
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

    private BuildAnnotationPreviewState CurrentAnnotationPreviewStateLocked() =>
        IsCurrentCuiPreviewMounted() ? BuildAnnotationPreviewState.CurrentValid
        : HasCuiPreviewAttemptForCurrentSource() && _cuiPreviewAttempt is { Diagnostics.Count: > 0 }
            ? BuildAnnotationPreviewState.Error
        : HasMountedCuiPreviewForCurrentSource() ? BuildAnnotationPreviewState.LastValid
        : BuildAnnotationPreviewState.Stale;

    private string CurrentAnnotationPreviewRevisionLocked() =>
        _cuiPreviewText is { } preview ? AnnotationHash(preview) : "";
}
