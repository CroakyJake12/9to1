using System.Collections.Frozen;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Avalonia.Threading;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Apps.Flow;

/// <summary>Original native Flow authoring custody. The actual Notes input holds an unsaved
/// draft; the sole Home engine transforms only the reviewed run; Files owns the durable CAS.
/// Public native editing methods belong to the mounting UI thread. The mounting owner must
/// resolve dirty input before closing; CloseAndDrainAsync retires/joins, never discards its text.
/// No returned intent/result is a transferable original grant.</summary>
public sealed class FlowOriginalFileSession : IAsyncDisposable
{
    private sealed class Pending(FlowHomeFileIntent intent)
    {
        internal FlowHomeFileIntent Intent { get; } = intent;
        internal HomePermissionAuthorization? Authorization;
        internal HomeResourceExecutionCapability? Capability;
        internal bool ReviewAttempted, BeginAttempted, CommitAttempted, Claimed;
        internal bool AuditAttempted, AuditRecorded;
        internal HomeExecutionOutcome? Outcome;
        internal FlowOriginalFileCommit? Commit;
        internal FlowOriginalOperationResult? Result;
    }

    // A private link between this owner's exact old input and its acknowledged save.
    // It retains local draft custody only; it is neither a grant nor a new journal.
    private sealed record RunContinuation(HomeProductivityCuiNotesRunSession Editor,
        Pending Saved, FlowOriginalFileCommit Commit);

    private readonly FlowOriginalFileFactory _factory;
    private readonly FlowArtifactByteBudget _budget;
    private readonly Action<Action> _source;
    private readonly CancellationTokenSource _lifetime;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<Task> _operations = [];
    private readonly List<CloudflareOriginalTaskLedger> _sources = [];
    private readonly List<Exception> _ownerErrors = [];
    private readonly Dictionary<FlowHomeFileIntent, Pending> _intents = new(ReferenceEqualityComparer.Instance);
    private Pending? _pending;
    private Task? _close;
    private bool _retiring;
    private bool _hasUiOwnership;
    private NativeFilesWorkspace? _workspace;
    private FilesWorkspaceDirectoryBinding? _binding;
    private IOriginalCanonicalReadContext? _read;
    private IOriginalCanonicalWriteContext? _creation;
    private FilesArtifactSnapshot? _file;
    private FlowArtifact? _artifact;
    private HomeProductivityCuiNotesRunSession? _editor;
    private RunContinuation? _runContinuation;
    private Guid _selectedObject, _selectedRun;

    public FlowArtifact Artifact => _artifact ?? throw new InvalidOperationException("Flow has not acquired its original source.");
    public HostedItemId? FileId => _file?.Metadata.Id;
    public FilesRevisionId? CasRevisionId => _file?.Metadata.CurrentRevisionId;
    public FilesArtifactContentRevision? ContentRevision => _file?.Content;
    public FlowHomeFileIntent? PendingIntent => _pending?.Intent;
    public HomePermissionAuthorization? PendingAuthorization => _pending?.Authorization;
    public HomeProductivityCuiNotesRunSession? Editor => _editor;
    /// <summary>A retained post-save draft still needs an explicit continuation/close decision,
    /// even when it equals the OLD input baseline and that retired input reports IsDirty=false.
    /// This is local custody state, not read/write authority or an acknowledgement.</summary>
    public bool HasRetainedRunDraft => _runContinuation is { } retained && ReferenceEquals(retained.Editor, _editor);
    public IReadOnlyList<Task> OriginalTasks
    {
        get { lock (_sync) return Array.AsReadOnly(_operations.Concat(_sources.SelectMany(value => value.OriginalTasks))
            .Distinct<Task>(ReferenceEqualityComparer.Instance).ToArray()); }
    }
    public IReadOnlyList<Exception> OriginalErrors
    {
        get { lock (_sync) return Array.AsReadOnly(_ownerErrors.Concat(_sources.SelectMany(value => value.OriginalErrors))
            .Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray()); }
    }
    private bool Alive => !_retiring && !_lifetime.IsCancellationRequested && !_factory.ProcessLifetime.IsCancellationRequested
        && _factory.Home.OriginalCloseTask is null;

    internal FlowOriginalFileSession(FlowOriginalFileFactory factory, FlowArtifactByteBudget budget,
        CancellationToken presentationLifetime, Action<Action> source)
    {
        _factory = factory; _budget = budget; _source = source;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(factory.ProcessLifetime, presentationLifetime);
    }

    internal Task InitializeAsync(FlowArtifact? draft, HostedItemId? file, FilesRevisionId? revision, Guid? store,
        CancellationToken token, NativeFilesWorkspace? expectedWorkspace = null) => Start(async originals =>
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token);
        var ct = operation.Token;
        if (expectedWorkspace is null)
            _workspace = await _factory.CurrentAsync(store, originals, OriginalScope(originals), ct);
        else
        {
            // The confirmed destination is a captured observation, not authority. Admit
            // its exact actor, owners and configuration before any lazy setup effect.
            await _factory.RequireCurrentAsync(expectedWorkspace, originals, OriginalScope(originals), () => Alive, ct);
            _workspace = expectedWorkspace;
        }
        if (!_workspace.Configuration.AppFolders.ContainsKey("flow"))
        {
            var configured = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Files.EnsureFlowFolderAsync(
                _workspace, _factory.Home.Ownership, ct, OriginalScope(originals), task => originals.Track(task), () => Alive), _ => { });
            if (expectedWorkspace is null)
                _workspace = await _factory.CurrentAsync(_workspace.Configuration.StoreId, originals, OriginalScope(originals), ct);
            else
            {
                // Only the actual setup acknowledgement may advance the captured map.
                // Re-observe that exact canonical result; a later same-store replacement
                // must not silently become the confirmed creation destination.
                await _factory.RequireCurrentAsync(configured, originals, OriginalScope(originals), () => Alive, ct);
                _workspace = configured;
            }
        }
        _binding = await FlowOriginalFileFactory.ResolveBindingAsync(_workspace, originals, ct);
        if (draft is not null)
        {
            _artifact = FlowArtifactCodec.Deserialize(FlowArtifactCodec.Serialize(draft, _budget), _budget);
            _creation = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Resolver.CaptureOriginalFlowCreateAsync(
                _workspace, () => Alive, OriginalScope(originals), task => originals.Track(task), ct), _ => { });
        }
        else
        {
            if (file is not { } selectedFile || revision is not { } selectedRevision)
                throw new ArgumentException("Opening Flow requires the actual selected file and metadata revision.");
            _read = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Resolver.CaptureOriginalFlowReadAsync(
                _workspace, selectedFile, selectedRevision, () => Alive, OriginalScope(originals), task => originals.Track(task), ct), _ => { });
            await _factory.RequireReadAsync(_workspace, _read, originals, ct);
            var captured = await originals.CaptureOriginalAcquisitionAsync(() => _workspace.Provider.GetArtifactSnapshotForOriginalStoreAsync(
                _workspace.Configuration.StoreId, selectedFile, selectedRevision, ct, OriginalScope(originals), task => originals.Track(task)), _ => { });
            if (!captured.IsSuccess) throw new UnauthorizedAccessException(captured.Error!.Message);
            _file = captured.Value!;
            _artifact = await _factory.ReadAsync(_workspace, _binding, _read, _file, _budget, originals, OriginalScope(originals), () => Alive, ct);
        }
        await _factory.RequireCurrentAsync(_workspace, originals, OriginalScope(originals), () => Alive, ct);
        if (_read is not null) await _factory.RequireReadAsync(_workspace, _read, originals, ct);
        DemandAlive();
        return true;
    });

    public Task<HomeProductivityCuiNotesRunSession> SelectRunAsync(Guid objectId, Guid runId, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_sync) { DemandAlive(); _hasUiOwnership = true; }
        return Start(async originals =>
        {
            token.ThrowIfCancellationRequested(); DemandAlive();
            if (_pending is not null) throw new InvalidOperationException("Resolve the current reviewed Flow operation before changing selection.");
            await _factory.RequireCurrentAsync(_workspace!, originals, OriginalScope(originals), () => Alive, token);
            if (_read is not null) await _factory.RequireReadAsync(_workspace!, _read, originals, token);
            if (_editor is { } previous)
            {
                if (previous.IsDirty || previous.HasActiveComposition || ReferenceEquals(_runContinuation?.Editor, previous))
                    throw new InvalidOperationException("Retain or resolve the current unsaved run before changing selection.");
                await CloseEditorAsync(originals, previous); _editor = null;
                await _factory.RequireCurrentAsync(_workspace!, originals, OriginalScope(originals), () => Alive, token);
                if (_read is not null) await _factory.RequireReadAsync(_workspace!, _read, originals, token);
            }
            var paragraph = Artifact.Content.Objects.SingleOrDefault(value => value.ObjectId == objectId)
                ?? throw new ArgumentException("Select an existing Flow object.", nameof(objectId));
            if (Artifact.PlacementPolicy(objectId) is not null || paragraph.ObjectType != "text.paragraph" || paragraph.SchemaVersion != 2 ||
                HomeNotesSharedObjects.Read(paragraph).Runs.Count(value => value.Id == runId) != 1)
                throw new ArgumentException("Select one existing paragraph-v2 run.", nameof(runId));
            _selectedObject = objectId; _selectedRun = runId;
            var observation = new HomeProductivityNotesRunObservation(Context(), paragraph, runId);
            await originals.CaptureOriginalAcquisitionAsync(() => HomeProductivityCuiNotesRunSession.CreateAsync(
                _factory.Home.Productivity.Engine.RenderObject(paragraph), observation, ObserveSelection, _lifetime.Token), value => _editor = value);
            await _factory.RequireCurrentAsync(_workspace!, originals, OriginalScope(originals), () => Alive, token);
            if (_read is not null) await _factory.RequireReadAsync(_workspace!, _read, originals, token);
            DemandAlive();
            return _editor!;
        });
    }

    /// <summary>Continues this owner's exact retained native text after its reviewed save.
    /// The fresh input uses only that acknowledged canonical revision and the same object/run;
    /// another content revision is a conflict, never an implicit rebase. No write is performed.
    /// The old draft stays retained through failed admission, remount or joined cleanup.</summary>
    public Task<HomeProductivityCuiNotesRunSession> ContinueRetainedRunAsync(
        HomeProductivityCuiNotesRunSession retainedEditor, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(retainedEditor);
        DemandAlive();
        var continuation = _runContinuation;
        if (continuation is null || !ReferenceEquals(continuation.Editor, retainedEditor))
            throw new InvalidOperationException("Retain this Flow owner's original input after its acknowledged save.");
        var text = retainedEditor.DraftText;
        var objectId = retainedEditor.ObjectId;
        var runId = retainedEditor.RunId;
        var previousRevision = retainedEditor.Context.CanonicalRevision;
        DemandRetainedDraft();
        return Start(async originals =>
        {
            HomeProductivityCuiNotesRunSession? replacement = null;
            IOriginalCanonicalReadContext? read = null;
            Exception? failure = null;
            var published = false;
            try
            {
                DemandRetainedDraft();
                var workspace = continuation.Saved.Intent.Workspace;
                await _factory.RequireCurrentAsync(workspace, originals, OriginalScope(originals), () => Alive, token);
                DemandRetainedDraft();
                await originals.CaptureOriginalAcquisitionAsync(() => _factory.Resolver.CaptureOriginalFlowReadAsync(
                    workspace, continuation.Commit.FileId, continuation.Commit.CasRevisionId, () => Alive,
                    OriginalScope(originals), task => originals.Track(task), token), value => read = value);
                await _factory.RequireReadAsync(workspace, read!, originals, token);
                DemandRetainedDraft();
                var current = await originals.CaptureOriginalAcquisitionAsync(() => workspace.Provider.GetArtifactSnapshotForOriginalStoreAsync(
                    continuation.Commit.StoreId, continuation.Commit.FileId, continuation.Commit.CasRevisionId,
                    token, OriginalScope(originals), task => originals.Track(task)), _ => { });
                if (!current.IsSuccess || current.Value!.Content.Revision != continuation.Commit.Revision)
                    throw new UnauthorizedAccessException("The acknowledged Flow source changed. Its later draft is retained without rebasing.");
                await _factory.RequireCurrentAsync(workspace, originals, OriginalScope(originals), () => Alive, token);
                await _factory.RequireReadAsync(workspace, read!, originals, token);
                DemandRetainedDraft();
                var paragraph = Artifact.Content.Objects.Single(value => value.ObjectId == objectId);
                var observation = new HomeProductivityNotesRunObservation(Context(), paragraph, runId);
                await originals.CaptureOriginalAcquisitionAsync(() => HomeProductivityCuiNotesRunSession.CreateAsync(
                    _factory.Home.Productivity.Engine.RenderObject(paragraph), observation, ObserveSelection,
                    _lifetime.Token, text), value => replacement = value);
                await _factory.RequireCurrentAsync(workspace, originals, OriginalScope(originals), () => Alive, token);
                await _factory.RequireReadAsync(workspace, read!, originals, token);
                DemandRetainedDraft();
                if (!replacement!.RefreshSource() || replacement.DraftText != text || replacement.HasActiveComposition)
                    throw new InvalidOperationException("The new Flow input changed before its draft could be transferred.");
                DemandRetainedDraft();
                await CloseEditorAsync(originals, retainedEditor);
                // Actual CUI cleanup may await. Neither that wait nor a synchronous observer
                // may replace later native text, actor/read ownership or the acknowledged source.
                await _factory.RequireCurrentAsync(workspace, originals, OriginalScope(originals), () => Alive, token);
                await _factory.RequireReadAsync(workspace, read!, originals, token);
                DemandRetainedDraft();
                if (!replacement.RefreshSource() || replacement.DraftText != text || replacement.HasActiveComposition)
                    throw new InvalidOperationException("The fresh Flow input retired before publication. The original draft is retained.");
                // RefreshSource may call native/owner code synchronously. Observe the real
                // actor/read again after it, then publish only after pure local checks.
                await _factory.RequireCurrentAsync(workspace, originals, OriginalScope(originals), () => Alive, token);
                await _factory.RequireReadAsync(workspace, read!, originals, token);
                DemandRetainedDraft();
                if (replacement.RetiredReason is not null || replacement.DraftText != text || replacement.HasActiveComposition)
                    throw new InvalidOperationException("The fresh Flow draft changed during final admission. Both drafts remain retained.");
                _read = read; _editor = replacement; _runContinuation = null;
                published = true;
            }
            catch (Exception error) { failure = error; originals.Retain(error); }
            if (!published && replacement is not null)
            {
                // Keep the original editor/reference and its exact text even if its own close
                // failed. Every acquired replacement has an unconditional joined close.
                try { await CloseEditorAsync(originals, replacement); }
                catch (Exception cleanup)
                { failure = failure is null ? cleanup : new AggregateException("Flow draft continuation and its replacement cleanup failed.", failure, cleanup); }
            }
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
            return replacement!;
        });

        void DemandRetainedDraft()
        {
            token.ThrowIfCancellationRequested(); DemandAlive();
            var saved = continuation.Saved; var commit = continuation.Commit;
            var intent = saved.Intent; var action = intent.EditAction;
            if (_pending is not null || !saved.Claimed || !saved.AuditRecorded ||
                !ReferenceEquals(saved.Commit, commit) || !_intents.TryGetValue(intent, out var owned) || !ReferenceEquals(owned, saved) ||
                !ReferenceEquals(_runContinuation, continuation) || !ReferenceEquals(_editor, retainedEditor) ||
                !ReferenceEquals(_artifact, commit.Artifact) || _file is not { } file || file.Metadata.Id != commit.FileId ||
                file.Metadata.CurrentRevisionId != commit.CasRevisionId || file.Content.Revision != commit.Revision || _read is null ||
                _selectedObject != objectId || _selectedRun != runId ||
                retainedEditor.Context.AppId != "flow" || retainedEditor.Context.ArtifactId != Artifact.ArtifactId.ToString("D") ||
                retainedEditor.Context.CanonicalRevision != previousRevision || retainedEditor.RetiredReason is null ||
                intent.ExpectedArtifact?.OwnerRevision != previousRevision || previousRevision == Artifact.OwnerRevision ||
                action is null || action.ObjectIds.Count != 1 || action.ObjectIds[0] != objectId ||
                !action.Arguments.TryGetProperty("runId", out var id) || !id.TryGetGuid(out var selectedRun) || selectedRun != runId)
                throw new InvalidOperationException("Only this owner's acknowledged save can continue its exact retained run. Resolve the original operation first.");
            if (retainedEditor.HasActiveComposition)
                throw new InvalidOperationException("Finish or cancel native text composition before continuing the retained Flow draft.");
            if (!string.Equals(retainedEditor.DraftText, text, StringComparison.Ordinal))
                throw new InvalidOperationException("The retained Flow text changed during continuation. Its latest draft remains available.");
        }
    }

    public Task<FlowHomeFileIntent> PrepareCreateAsync(CancellationToken token = default)
    {
        DemandAlive();
        var editor = _editor;
        if (editor is not null) Dispatcher.UIThread.VerifyAccess();
        // A native run can be edited before its first file exists. Capture that exact
        // committed text now; an IME preedit is neither silently dropped nor saved.
        var proposal = editor?.CaptureTextProposal();
        var context = editor?.Context;
        var originalArtifact = Artifact;
        return Start(async originals =>
        {
            DemandAlive(); token.ThrowIfCancellationRequested();
            await _factory.RequireCurrentAsync(_workspace!, originals, OriginalScope(originals), () => Alive, token);
            if (_pending is { } same) return same.Intent.IsCreate ? same.Intent : throw new InvalidOperationException("A save is already under review.");
            if (_file is not null || _creation is null || _workspace is null || _binding is null ||
                !ReferenceEquals(_editor, editor) || Artifact.RevisionId != originalArtifact.RevisionId)
                throw new InvalidOperationException("This session no longer has that original unsaved Flow draft.");
            var write = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Resolver.CaptureOriginalFlowCreateAsync(
                _workspace, () => Alive, OriginalScope(originals), task => originals.Track(task), token), _ => { });
            var proposed = proposal is null ? originalArtifact : Transform(originalArtifact, proposal, Guid.NewGuid(),
                source => new HomeNotesObjectHandler("text.paragraph").Transform(source, proposal));
            var intent = new FlowHomeFileIntent(this, _workspace, _binding, write, HostedItemId.New(), proposed, _budget,
                expectedArtifact: proposal is null ? null : originalArtifact, editContext: context, editAction: proposal);
            DemandAlive(); _pending = new(intent); _intents.Add(intent, _pending);
            return intent;
        });
    }

    public Task<FlowHomeFileIntent> PrepareSaveAsync(CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        // Capture actual committed native text before any await. IME preedit cannot become a proposal.
        DemandAlive();
        var editor = _editor ?? throw new InvalidOperationException("Select an existing paragraph run before saving.");
        var proposal = editor.CaptureTextProposal();
        var originalArtifact = Artifact;
        var originalContext = editor.Context;
        return Start(async originals =>
        {
            token.ThrowIfCancellationRequested(); DemandAlive();
            await _factory.RequireCurrentAsync(_workspace!, originals, OriginalScope(originals), () => Alive, token);
            if (_pending is { } same) return !same.Intent.IsCreate ? same.Intent : throw new InvalidOperationException("Creation is already under review.");
            if (_file is null || _read is null || _workspace is null || _binding is null ||
                !ReferenceEquals(_editor, editor) || Artifact.RevisionId != originalArtifact.RevisionId)
                throw new InvalidOperationException("The original selected Flow source changed; its draft is retained.");
            var write = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Resolver.CaptureOriginalFlowWriteAsync(_read, token), _ => { });
            var proposed = Transform(originalArtifact, proposal, Guid.NewGuid(),
                source => new HomeNotesObjectHandler("text.paragraph").Transform(source, proposal));
            var intent = new FlowHomeFileIntent(this, _workspace, _binding, write, _file.Metadata.Id,
                proposed, _budget, _file, originalArtifact, originalContext, proposal);
            DemandAlive(); _pending = new(intent); _intents.Add(intent, _pending);
            return intent;
        });
    }


    /// <summary>s8.B.e.ii.6 owned-block composition through the same reviewed
    /// pipeline: on a saved Flow these prepare a block intent (EditAction
    /// null, proposed artifact is the transformed composition) for
    /// Review+Finish; on an unsaved draft with no active run they apply
    /// locally and return null. No operation is committed here.</summary>
    internal Task<FlowHomeFileIntent?> RenameAsync(string title, CancellationToken token) =>
        PrepareBlockTransformAsync(current => new FlowArtifact(current.ArtifactId, Guid.NewGuid(),
            title.Trim(), current.Content, current.Extensions), token);

    internal Task<FlowHomeFileIntent?> RestoreAsync(FlowArtifact snapshot, CancellationToken token) =>
        PrepareBlockTransformAsync(current => current.ArtifactId == snapshot.ArtifactId
            ? new FlowArtifact(current.ArtifactId, Guid.NewGuid(), snapshot.Title, snapshot.Content, snapshot.Extensions)
            : throw new InvalidOperationException("The document changed."), token);

    internal HomeProductivityEngine Engine => _factory.Home.Productivity.Engine;

    internal Task<FlowHomeFileIntent?> PasteAsync(Guid revision, Guid? anchor,
        IReadOnlyList<HomeProductivityObject> copies, CancellationToken token) =>
        PrepareBlockTransformAsync(current => current.RevisionId == revision
            ? current.WithCopiedBlocks(anchor, copies)
            : throw new InvalidOperationException("The document changed."), token);

    public Task<FlowHomeFileIntent?> InsertParagraphAfterAsync(Guid? afterObjectId, string text, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithInsertedParagraph(afterObjectId, text), token);

    public Task<FlowHomeFileIntent?> MoveObjectAsync(Guid objectId, int destinationIndex, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithMovedObject(objectId, destinationIndex), token);

    public Task<FlowHomeFileIntent?> DuplicateObjectAsync(Guid objectId, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithDuplicatedObject(objectId), token);

    public Task<FlowHomeFileIntent?> InsertSourceObjectAsync(HomeProductivityObject sourceObject, Guid? afterObjectId, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithInsertedObject(sourceObject, afterObjectId).WithPlacement(sourceObject.ObjectId, live: false), token);

    public Task<FlowHomeFileIntent?> SetPlacementPolicyAsync(Guid objectId, bool live, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithRevisionPolicy(objectId, live), token);

    public Task<FlowHomeFileIntent?> ReplacePlacedObjectsAsync(
        IReadOnlyList<HomeProductivityObject> freshObjects, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithReplacedObjects(freshObjects), token);

    public Task<FlowHomeFileIntent?> SetCaptionAsync(Guid objectId, string? caption, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithCaption(objectId, caption), token);

    public Task<FlowHomeFileIntent?> ChangeSourceAsync(Guid objectId, HomeProductivityObject freshObject, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithSourceReplacement(objectId, freshObject), token);

    public Task<FlowHomeFileIntent?> SetPlacementLayoutAsync(Guid objectId, string widthMode,
        double? customWidth, double spaceBefore, double spaceAfter, CancellationToken token = default) =>
        PrepareBlockTransformAsync(artifact => artifact.WithPlacement(objectId,
            artifact.PlacementPolicy(objectId) == "Live", widthMode, customWidth, spaceBefore, spaceAfter), token);

    private Task<FlowHomeFileIntent?> PrepareBlockTransformAsync(
        Func<FlowArtifact, FlowArtifact> transform, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        DemandAlive();
        return Start(async originals =>
        {
            token.ThrowIfCancellationRequested(); DemandAlive();
            await _factory.RequireCurrentAsync(_workspace!, originals, OriginalScope(originals), () => Alive, token);
            if (_pending is not null) throw new InvalidOperationException("Resolve the current reviewed Flow operation before changing composition.");
            var proposed = transform(Artifact);
            if (proposed.RevisionId == Artifact.RevisionId) return null;
            if (_file is null)
            {
                // Unsaved local draft: apply locally only with no active run
                // whose proposal is bound to the previous artifact revision.
                if (_editor is not null) throw new InvalidOperationException("Finish or cancel the current paragraph edit before changing composition.");
                if (_creation is null || _workspace is null || _binding is null)
                    throw new InvalidOperationException("This session no longer has that original unsaved Flow draft.");
                _artifact = proposed;
                return null;
            }
            if (_read is null || _workspace is null || _binding is null)
                throw new InvalidOperationException("The original selected Flow source changed; its draft is retained.");
            await _factory.RequireReadAsync(_workspace, _read, originals, token);
            var write = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Resolver.CaptureOriginalFlowWriteAsync(_read, token), _ => { });
            var originalArtifact = Artifact;
            var intent = new FlowHomeFileIntent(this, _workspace, _binding, write, _file.Metadata.Id,
                proposed, _budget, _file, originalArtifact, editContext: null, editAction: null);
            DemandAlive(); _pending = new(intent); _intents.Add(intent, _pending);
            return intent;
        });
    }

    public Task<HomePermissionAuthorization> ReviewAsync(FlowHomeFileIntent intent, CancellationToken token = default) => Start(async originals =>
    {
        var pending = DemandIntent(intent); DemandAlive();
        await _factory.RequireCurrentAsync(intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
        if (pending.Authorization is { } same) return same;
        if (pending.ReviewAttempted)
            throw new InvalidOperationException("The original Home authorization acknowledgement is uncertain. Retain this exact intent; do not submit another review.");
        pending.ReviewAttempted = true;
        await originals.CaptureOriginalAcquisitionAsync(() => _factory.Home.Broker.AuthorizeOriginalWriteForActorAsync(
            intent.Workspace.Actor, intent.WriteContext, "flow", intent.ActionId, intent.Scopes, intent.Arguments,
            intent.IsCreate ? "Create this native Flow document in its configured Files folder." : "Save this reviewed change in the original Flow document.",
            null, "flow-original:" + intent.OperationId.ToString("N"), token), value => pending.Authorization = value);
        await _factory.RequireCurrentAsync(intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
        return pending.Authorization!;
    });

    public Task<FlowOriginalOperationResult> FinishAsync(FlowHomeFileIntent intent, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        return Start(async originals =>
        {
            var pending = DemandIntent(intent);
            if (pending.BeginAttempted) return await ReconcileCoreAsync(pending, originals, token);
            DemandAlive();
            if (pending.Authorization is null)
                return new(FlowOriginalOperationOutcome.NeedsRecovery, "FlowReviewUnconfirmed", "Retain the original Home review acknowledgement before executing.");
            var decision = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Home.Broker.GetAuthorizationAsync(
                pending.Authorization.RequestId, token), _ => { });
            await _factory.RequireCurrentAsync(intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
            if (decision.State == HomePermissionRequestState.PendingApproval)
                return new(FlowOriginalOperationOutcome.PendingApproval, "FlowApprovalPending", "Home has not approved the reviewed Flow change.");
            if (!decision.IsAllowed)
            {
                pending.Result = new(FlowOriginalOperationOutcome.Rejected, "FlowApprovalRefused", "Home did not approve this Flow change. The local draft is retained.");
                if (ReferenceEquals(_pending, pending)) _pending = null;
                return pending.Result;
            }
            pending.BeginAttempted = true;
            try
            {
                await originals.CaptureOriginalAcquisitionAsync(() => _factory.Home.Broker.BeginExecutionCapabilityAsync(
                    pending.Authorization.RequestId, intent.Arguments, token), value => pending.Capability = value);
                if (pending.Capability is null)
                {
                    pending.Result = new(FlowOriginalOperationOutcome.Rejected, "FlowBeginRefused", "The actual Home begin did not issue a capability; the draft is retained.");
                    ReleaseKnownRejection(pending);
                    return pending.Result;
                }
                if (intent.EditAction is null) await CommitReviewedAsync(pending, originals, null, token);
                else
                {
                    var engine = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Actions.ApplyApprovedAsync(
                        _factory.Home.Productivity.Engine, intent,
                        (transform, ct) => CommitReviewedAsync(pending, originals, transform, ct), token), _ => { });
                    if (engine.Outcome != HomeProductivityArtifactOutcome.Committed && pending.Result is null)
                        pending.Result = new(FlowOriginalOperationOutcome.NeedsRecovery, engine.Code, engine.Message, pending.Commit);
                }
            }
            catch (Exception error)
            {
                originals.Retain(error);
                pending.Result = new(FlowOriginalOperationOutcome.NeedsRecovery, "FlowExecutionUnconfirmed",
                    "The exact reviewed operation requires recovery. Its retained evidence cannot authorise another submission.", pending.Commit);
            }
            if (pending.Claimed && pending.Commit is not null)
            {
                pending.Outcome ??= new(HomePermissionRequestState.Succeeded, "FlowFileCommitted",
                    "The exact reviewed native Flow revision was committed by Files.", [new("files.item", intent.FileId.ToString())]);
                await AuditAsync(pending, originals);
                return pending.Result = Alive ? await PublishKnownCommitAsync(pending, originals, token)
                    : ResultForRetiredPresentation(pending);
            }
            if (pending.Claimed && (pending.Outcome is not null || !pending.CommitAttempted))
            {
                pending.Outcome ??= new(HomePermissionRequestState.Failed, "FlowFileNotSubmitted",
                    "The reviewed operation did not reach the canonical Files commit. Any physical candidate is retained for recovery.", []);
                await AuditAsync(pending, originals);
            }
            ReleaseKnownRejection(pending);
            return pending.Result ?? new(FlowOriginalOperationOutcome.NeedsRecovery, "FlowResultUnconfirmed", "Retain the original operation and its evidence.");
        });
    }

    private async Task<FlowOriginalOperationResult> CommitReviewedAsync(Pending pending, CloudflareOriginalTaskLedger originals,
        Func<HomeProductivityObject, HomeProductivityObject>? sharedTransformation, CancellationToken token)
    {
        var intent = pending.Intent;
        if (intent.EditAction is { } action)
        {
            var baseline = intent.ExpectedArtifact ?? throw new InvalidDataException("The reviewed native run has no original Flow source.");
            if (sharedTransformation is null || Artifact.RevisionId != baseline.RevisionId ||
                _file != intent.ExpectedFile || _selectedObject != intent.EditContext!.SelectedObjectIds.Single() ||
                _selectedRun != action.Arguments.GetProperty("runId").GetGuid())
                throw new InvalidOperationException("The exact reviewed Flow source or selection changed.");
            var transformed = Transform(baseline, action, intent.RevisionId, sharedTransformation);
            if (!intent.MatchesBytes(transformed, _budget))
                throw new InvalidDataException("The actual shared transformation differs from the immutable reviewed Flow bytes.");
        }
        var claimed = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Home.Broker.ClaimExecutionObservedAsync(
            pending.Capability!, "flow", intent.ActionId, intent.Scopes, intent.Arguments, token),
            value => pending.Claimed = value.Disposition == HomeResourceClaimDisposition.Claimed && value.Actor == intent.Workspace.Actor);
        if (claimed.Disposition != HomeResourceClaimDisposition.Claimed || claimed.Actor != intent.Workspace.Actor)
            return pending.Result = new(FlowOriginalOperationOutcome.Rejected, "FlowClaimRefused", "Home did not claim the original reviewed Flow write; the draft is retained.");
        var result = await new FlowFilesArtifactBridge(_factory).CommitAsync(intent, pending.Capability!, originals,
            OriginalScope(originals), () => Alive, () => pending.CommitAttempted = true, value => pending.Commit = value, token);
        if (!result.IsSuccess)
        {
            // This is a returned negative provider acknowledgement, not an exception after an unknown effect.
            pending.Outcome = new(HomePermissionRequestState.Failed, "FlowFilesRefused", result.Error!.Message, []);
            pending.Result = new(FlowOriginalOperationOutcome.Rejected, result.Error.Code.ToString(), result.Error.Message);
            return pending.Result;
        }
        return pending.Result = new(FlowOriginalOperationOutcome.Committed, "FlowFileCommitted",
            "The exact reviewed native Flow revision is committed in Files.", pending.Commit);
    }

    public Task<FlowOriginalOperationResult> ReconcileAsync(FlowHomeFileIntent intent, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        return Start(originals => ReconcileCoreAsync(DemandIntent(intent), originals, token));
    }

    private async Task<FlowOriginalOperationResult> ReconcileCoreAsync(Pending pending, CloudflareOriginalTaskLedger originals, CancellationToken token)
    {
        var intent = pending.Intent; DemandAlive();
        await _factory.RequireCurrentAsync(intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
        if (!pending.BeginAttempted) return pending.Result ?? new(FlowOriginalOperationOutcome.NeedsRecovery,
            "FlowReviewUnconfirmed", "Recover the original Home review; reconciliation never creates another request.");
        if (pending.Commit is null && pending.CommitAttempted)
        {
            // Only positive exact current evidence can confirm an uncertain effect. Absence or
            // replacement never proves that a submission did not happen and cannot permit replay.
            var row = await originals.CaptureOriginalAcquisitionAsync(() => intent.Workspace.Provider.GetForOriginalStoreAsync(
                intent.StoreId, intent.FileId, token, OriginalScope(originals), task => originals.Track(task)), _ => { });
            if (row.IsSuccess && row.Value!.CurrentRevisionId is { } cas)
            {
                var read = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Resolver.CaptureOriginalFlowReadAsync(
                    intent.Workspace, intent.FileId, cas, () => Alive, OriginalScope(originals), task => originals.Track(task), token), _ => { });
                await _factory.RequireReadAsync(intent.Workspace, read, originals, token);
                var snapshot = await originals.CaptureOriginalAcquisitionAsync(() => intent.Workspace.Provider.GetArtifactSnapshotForOriginalStoreAsync(
                    intent.StoreId, intent.FileId, cas, token, OriginalScope(originals), task => originals.Track(task)), _ => { });
                if (snapshot.IsSuccess && snapshot.Value!.Content.ProviderContentReference == intent.RelativeContentReference &&
                    snapshot.Value.Content.Revision.OwningAppRevisionId == intent.RevisionId.ToString("D") &&
                    snapshot.Value.Content.Revision.SizeBytes == intent.SizeBytes &&
                    string.Equals(snapshot.Value.Content.Revision.ContentHash, intent.ContentHash, StringComparison.OrdinalIgnoreCase))
                {
                    var artifact = await _factory.ReadAsync(intent.Workspace, intent.Binding, read, snapshot.Value,
                        _budget, originals, OriginalScope(originals), () => Alive, token);
                    if (intent.MatchesBytes(artifact, _budget))
                        pending.Commit = new(intent.FileId, artifact, snapshot.Value.Content.Revision, cas, intent.StoreId);
                }
            }
        }
        if (pending.Commit is not null && pending.Claimed)
        {
            pending.Outcome ??= new(HomePermissionRequestState.Succeeded, "FlowFileCommitted",
                "The exact reviewed native Flow revision was committed by Files.", [new("files.item", intent.FileId.ToString())]);
            await AuditAsync(pending, originals);
            return pending.Result = Alive ? await PublishKnownCommitAsync(pending, originals, token)
                : ResultForRetiredPresentation(pending);
        }
        if (pending.Outcome is not null && pending.Claimed) await AuditAsync(pending, originals);
        ReleaseKnownRejection(pending);
        return pending.Result ?? new(FlowOriginalOperationOutcome.NeedsRecovery, "FlowResultUnconfirmed",
            "The original operation remains unconfirmed. No mutation was retried.");
    }

    private async Task AuditAsync(Pending pending, CloudflareOriginalTaskLedger originals)
    {
        if (pending.AuditRecorded || pending.Outcome is null || pending.Capability is null) return;
        try
        {
            _ = await originals.CaptureOriginalAcquisitionAsync(() =>
            {
                // A refused finite caller scope has not invoked Home or reserved an outcome.
                // Latch only the actual audit call; recovery never dispatches the Files effect.
                var retry = pending.AuditAttempted; pending.AuditAttempted = true;
                return retry ? _factory.Home.Broker.RetryCompletionAuditAsync(pending.Capability, CancellationToken.None)
                    : _factory.Home.Broker.CompleteExecutionAsync(pending.Capability, pending.Outcome, CancellationToken.None);
            },
                value => pending.AuditRecorded = value.Succeeded);
        }
        catch (Exception error) { originals.Retain(error); }
    }

    private async Task<FlowOriginalOperationResult> PublishKnownCommitAsync(Pending pending, CloudflareOriginalTaskLedger originals, CancellationToken token)
    {
        var commit = pending.Commit!;
        if (_artifact?.RevisionId == commit.Artifact.RevisionId && _file?.Metadata.CurrentRevisionId == commit.CasRevisionId)
        {
            // Audit recovery can await after this exact source was presented previously.
            // Equality with cached data does not authorise its private receipt for a new actor.
            await _factory.RequireCurrentAsync(pending.Intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
            await _factory.RequireReadAsync(pending.Intent.Workspace,
                _read ?? throw new UnauthorizedAccessException("The committed Flow source has no retained original read owner."), originals, token);
            DemandAlive();
            if (pending.AuditRecorded && ReferenceEquals(_pending, pending)) _pending = null;
            return ResultForKnownCommit(pending);
        }
        await _factory.RequireCurrentAsync(pending.Intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
        var read = await originals.CaptureOriginalAcquisitionAsync(() => _factory.Resolver.CaptureOriginalFlowReadAsync(
            pending.Intent.Workspace, commit.FileId, commit.CasRevisionId, () => Alive, OriginalScope(originals), task => originals.Track(task), token), _ => { });
        await _factory.RequireReadAsync(pending.Intent.Workspace, read, originals, token);
        var snapshot = await originals.CaptureOriginalAcquisitionAsync(() => pending.Intent.Workspace.Provider.GetArtifactSnapshotForOriginalStoreAsync(
            commit.StoreId, commit.FileId, commit.CasRevisionId, token, OriginalScope(originals), task => originals.Track(task)), _ => { });
        if (!snapshot.IsSuccess || snapshot.Value!.Content.Revision != commit.Revision || !Alive)
            throw new UnauthorizedAccessException("The committed Flow revision is retained, but its current presentation changed.");
        await _factory.RequireCurrentAsync(pending.Intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
        await _factory.RequireReadAsync(pending.Intent.Workspace, read, originals, token);
        DemandAlive();
        var previous = _editor;
        var sameText = previous is not null && !previous.HasActiveComposition && pending.Intent.EditAction is { } action &&
            previous.DraftText == action.Arguments.GetProperty("text").GetString();
        if (previous is not null && sameText)
        {
            await CloseEditorAsync(originals, previous);
            _editor = null;
        }
        // The genuine CUI close may suspend. Keep the known Files commit in Pending, then
        // re-admit the original actor/read immediately before publishing state or its result.
        await _factory.RequireCurrentAsync(pending.Intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
        await _factory.RequireReadAsync(pending.Intent.Workspace, read, originals, token);
        DemandAlive();
        _artifact = commit.Artifact; _file = snapshot.Value; _read = read; _creation = null;
        if (_editor is { } retained)
        {
            _runContinuation = new(retained, pending, commit);
            retained.RefreshSource(); // Retires the old GUID source while retaining any later native input.
            // Native binding publication can invoke synchronous owner callbacks. It cannot
            // lend a prior actor observation to the subsequent private result or pending clear.
            await _factory.RequireCurrentAsync(pending.Intent.Workspace, originals, OriginalScope(originals), () => Alive, token);
            await _factory.RequireReadAsync(pending.Intent.Workspace, read, originals, token);
            DemandAlive();
        }
        if (pending.AuditRecorded && ReferenceEquals(_pending, pending)) _pending = null;
        return ResultForKnownCommit(pending);
    }

    private static FlowOriginalOperationResult ResultForRetiredPresentation(Pending pending) =>
        new(FlowOriginalOperationOutcome.NeedsRecovery, "FlowPresentationRetired",
            "The original Flow presentation retired. Its exact operation and outcome remain retained for recovery.",
            AuditRecorded: pending.AuditRecorded);

    // Called only after final current-actor/read admission; the closed presentation result
    // above deliberately contains no private artifact or Files receipt.
    private FlowOriginalOperationResult ResultForKnownCommit(Pending pending) => !Alive
        ? ResultForRetiredPresentation(pending)
        : new(pending.AuditRecorded ? FlowOriginalOperationOutcome.Committed : FlowOriginalOperationOutcome.NeedsRecovery,
            pending.AuditRecorded ? "FlowFileCommitted" : "FlowAuditUnconfirmed",
            pending.AuditRecorded ? "The exact Flow revision is committed and Home recorded its outcome."
                : "The Flow revision is committed; retain this operation to reconcile Home's audit acknowledgement.",
            pending.Commit, pending.AuditRecorded);

    private HomeProductivityContext Context() => new("flow", Artifact.ArtifactId.ToString("D"), 0,
        Array.AsReadOnly(new[] { _selectedObject }), new[] { "text.paragraph" }.ToFrozenSet(StringComparer.Ordinal))
        { ArtifactRevision = Artifact.OwnerRevision };
    private HomeProductivityNotesRunObservation? ObserveSelection() => !Alive || _selectedObject == Guid.Empty ? null :
        Artifact.Content.Objects.SingleOrDefault(value => value.ObjectId == _selectedObject) is { } paragraph
            ? new(Context(), paragraph, _selectedRun) : null;

    private static FlowArtifact Transform(FlowArtifact source, HomeProductivityAction action, Guid newRevision,
        Func<HomeProductivityObject, HomeProductivityObject> transformation)
    {
        if (action.CanonicalExpectedRevision != source.OwnerRevision || action.ObjectIds.Count != 1 ||
            source.Content.Objects.Count(value => value.ObjectId == action.ObjectIds[0]) != 1)
            throw new InvalidDataException("Retain one exact existing Flow object and owner revision.");
        var values = source.Content.Objects.Select(value => value.ObjectId == action.ObjectIds[0] ? transformation(value) : value).ToArray();
        // Preserve the shared bundle, styles, fallback, unknown objects and extensions. The shared
        // Notes handler alone updates the selected run and the paragraph's coherent PlainText.
        return new(source.ArtifactId, newRevision, source.Title, source.Content with { Objects = Array.AsReadOnly(values) }, source.Extensions);
    }

    private static Action<Action> OriginalScope(CloudflareOriginalTaskLedger originals) =>
        body => originals.Invoke(() => { body(); return true; });

    private void ReleaseKnownRejection(Pending pending)
    {
        if (pending.Result?.Outcome != FlowOriginalOperationOutcome.Rejected || pending.Commit is not null ||
            pending.Claimed && !pending.AuditRecorded) return;
        pending.Result = pending.Result with { AuditRecorded = pending.AuditRecorded };
        if (ReferenceEquals(_pending, pending)) _pending = null;
        // _intents and actual receipts remain available. A later explicit preparation is a
        // new deliberate proposal; this never dispatches or retries the rejected operation.
    }

    private Pending DemandIntent(FlowHomeFileIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (!ReferenceEquals(intent.Origin, this) || !_intents.TryGetValue(intent, out var pending))
            throw new UnauthorizedAccessException("Retain this session's exact original Flow intent.");
        return pending;
    }
    private void DemandAlive()
    { if (!Alive) throw new InvalidOperationException("The original Flow owner retired; its draft and receipts remain retained."); }

    private Task<T> Start<T>(Func<CloudflareOriginalTaskLedger, Task<T>> body)
    {
        TaskCompletionSource<T> completion; CloudflareOriginalTaskLedger originals;
        lock (_sync)
        {
            DemandAlive();
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            originals = new(); originals.BindOriginalOwner(this); originals.BindOriginalCallerCallback(_source);
            _operations.Add(completion.Task); _sources.Add(originals);
        }
        _ = CompleteAsync(); return completion.Task;
        async Task CompleteAsync()
        {
            bool entered = false; T value = default!; Exception? failure = null;
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            try
            {
                await _gate.WaitAsync(_lifetime.Token); entered = true; DemandAlive();
                value = await originals.CaptureOriginalAcquisitionAsync(() => body(originals), _ => { });
            }
            catch (Exception error) { failure = error; originals.Retain(error); }
            finally { if (entered) _gate.Release(); }
            await originals.ObserveAllOriginalTasksAsync();
            if (failure is null) completion.TrySetResult(value);
            else completion.TrySetException(failure);
        }
    }

    private static async Task CloseEditorAsync(CloudflareOriginalTaskLedger originals, HomeProductivityCuiNotesRunSession editor)
    {
        Task actual;
        try { actual = editor.CloseAndDrainAsync(); _ = originals.Track(actual); }
        catch (Exception error) { originals.Retain(error); throw; }
        await originals.AwaitAsync(actual);
    }

    public Task CloseAndDrainAsync()
    {
        CloudflareOriginalExecutionGuard.DemandExternalJoin(this);
        TaskCompletionSource completion;
        lock (_sync)
        {
            if (_close is not null) return _close;
            // SelectRun marks UI custody before its asynchronous acquisition. Refuse an
            // off-thread first close before latching retirement; the owner can call again
            // on the mounting thread and join the genuine CUI cleanup.
            if (_hasUiOwnership) Dispatcher.UIThread.VerifyAccess();
            _retiring = true; completion = new(TaskCreationOptions.RunContinuationsAsynchronously); _close = completion.Task;
        }
        _ = CloseAsync(); return completion.Task;
        async Task CloseAsync()
        {
            List<Exception> failures = [];
            void Add(Exception error) { if (!failures.Any(value => ReferenceEquals(value, error))) failures.Add(error); }
            try { _lifetime.Cancel(); } catch (Exception error) { Add(error); }
            Task[] actuals; CloudflareOriginalTaskLedger[] sources;
            lock (_sync) { actuals = _operations.ToArray(); sources = _sources.ToArray(); }
            foreach (var actual in actuals)
                try { await actual; } catch (Exception error) { foreach (var cause in actual.Exception?.InnerExceptions ?? new[] { error }.AsEnumerable()) Add(cause); }
            foreach (var source in sources)
            {
                await source.ObserveAllOriginalTasksAsync();
                foreach (var error in source.OriginalErrors) Add(error);
            }
            if (_editor is { } editor)
            {
                Task? actual = null;
                try { actual = editor.CloseAndDrainAsync(); await actual; }
                catch (Exception error) { foreach (var cause in actual?.Exception?.InnerExceptions ?? new[] { error }.AsEnumerable()) Add(cause); }
            }
            try { _lifetime.Dispose(); } catch (Exception error) { Add(error); }
            try { _gate.Dispose(); } catch (Exception error) { Add(error); }
            lock (_sync) foreach (var failure in failures) if (!_ownerErrors.Any(value => ReferenceEquals(value, failure))) _ownerErrors.Add(failure);
            if (failures.Count == 0) completion.TrySetResult();
            else completion.TrySetException(failures.Count == 1 ? failures[0] : new AggregateException("Original Flow sources and cleanup failed.", failures));
        }
    }
    public ValueTask DisposeAsync() => new(CloseAndDrainAsync());
}
