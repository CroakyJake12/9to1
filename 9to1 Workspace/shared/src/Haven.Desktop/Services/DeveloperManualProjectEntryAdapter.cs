using System.IO;
using System.Runtime.ExceptionServices;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Dev;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>
/// A genuine manual (no-AI) Build project entry adapter. It registers a real existing project
/// folder beneath the configured Files root through the SAME private setup owners the production
/// app and the reviewed register-existing flow use (genuine Files selection, Home READ admission,
/// setup scopes/journal/permission and the kernel capture + folder setup producer) and persists the
/// resulting canonical workspace/project through the real strict store. It creates no Task, model,
/// account, grant or trusted=true shortcut, and it never treats a path or root as authorization:
/// every effect is admitted by the real broker per-action decision and the setup journal ACK.
///
/// This is a reviewed backend/domain adapter over the existing real APIs; it does not author any
/// CUI/control and does not replace the landing document. The caller (composition) supplies the
/// exact selected existing project root and the canonical destination folder identity; this adapter
/// performs the genuine register-existing journey and returns the saved project reference that the
/// existing manual-open path opens (same genuine read/review/apply owners).
///
/// The adapter retains the once-created setup/workspace identity from preparation through terminal
/// disposition. A generic retry after a persisted/partially effected failure does NOT mint a new
/// setup/workspace id and does NOT re-run steps. Successful automatic recovery requires POSITIVE
/// confirmation that this exact attempt's final original permission/READ completion closed cleanly;
/// journal step ACKs alone do not prove completion (a stored row is not completion proof). Absent
/// that positive confirmation, an acknowledged-but-unconfirmed attempt (pending/in-flight or failed
/// at completion) reports an honest blocked state that must be inspected, never replayed or
/// replaced. Every acquired READ admission and setup permission is closed on success (permission
/// first, then read) and on every failure (independently, preserving all sibling faults).
/// </summary>
public sealed class DeveloperManualProjectEntryAdapter(
    FilesDeveloperOriginalSourceSelection selections,
    IDeveloperProjectOriginalReadAdmissionSource reads,
    FilesDeveloperOriginalSetupScopeSource scopes,
    HomeDeveloperProjectSetupJournal journal,
    IDeveloperProjectOriginalSetupPermissionSource permissions,
    FilesDeveloperOriginalFolderSetupProducer steps,
    IDeveloperWorkspaceStore workspaces,
    Func<string, CancellationToken, Task>? presentReview = null,
    HomeDeveloperRootOnlyPreparatoryOwner? originalRootOnly = null,
    HomeDeveloperNativeRootRegistration? nativeLargeRegistration = null)
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _registrationGate = new(1, 1);
    private Guid? _retainedSetupId;
    private Guid? _retainedWorkspaceId;
    private string? _retainedProjectRoot;
    private bool _retainedCompletionConfirmed;   // positive terminal permission+READ completion proof for the retained attempt
    private bool _retainedCompletionUncertain;  // failure after acknowledged writes => explicit uncertain/blocked state
    private bool _retainedTemplateAttempt;
    private bool _retainedGamesSetupDeclined;
    private readonly Dictionary<string, Guid> _retainedRootOnlyAttempts = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static DeveloperManualAttemptBlockedException RootOnlyDriverUnavailable(Guid setupId) =>
        new(setupId, "The selected project folder’s setup attempt was retained for inspection, but full root-only registration is not available. No project was registered.",
            "OriginalRootRegistrationDriverUnavailable");

    /// <summary>The retained once-created setup id of the current attempt, if any. Exposed to the
    /// visible landing so a partially effected attempt can be inspected rather than replaced.</summary>
    public Guid? RetainedSetupId { get { lock (_gate) return _retainedSetupId; } }
    /// <summary>The retained once-created workspace id of the current attempt, if any.</summary>
    public Guid? RetainedWorkspaceId { get { lock (_gate) return _retainedWorkspaceId; } }
    /// <summary>The retained existing project root of the current attempt, if any.</summary>
    public string? RetainedProjectRoot { get { lock (_gate) return _retainedProjectRoot; } }
    internal bool RetainedGamesSetupDeclined { get { lock (_gate) return _retainedGamesSetupDeclined; } }
    /// <summary>Registers the exact selected existing project root beneath the configured Files
    /// store as a fresh canonical workspace/project (no source copy, no overwrite), verifies the
    /// setup journal is fully acknowledged, and returns the saved project reference for the SAME
    /// manual-open path. It uses a new once-created setup/workspace identity and never retries or
    /// replaces a pending/failed setup; a retry of the SAME folder inspects the retained journal and
    /// either recovers the completed identity or reports a blocked state for honest inspection.</summary>
    public async Task<DeveloperProjectReference> RegisterExistingFolderAsync(
        Guid filesStoreId, Guid destinationFolderId, string existingProjectRoot, CancellationToken token)
        => await RegisterExistingFolderCoreAsync(filesStoreId, destinationFolderId, existingProjectRoot, null, false, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Manual registration requires an admitted READ.");

    /// <summary>Explicitly optional Games gesture: an exact declined initial READ returns no project
    /// before a setup ID, capture, or source effect is produced. Every other fault still propagates.</summary>
    internal Task<DeveloperProjectReference?> TryRegisterGamesFolderAsync(
        Guid filesStoreId, Guid destinationFolderId, string existingProjectRoot, CancellationToken token)
        => RegisterExistingFolderCoreAsync(filesStoreId, destinationFolderId, existingProjectRoot, null, true, token);

    /// <summary>Registers an existing folder only after a caller-specific preflight has inspected
    /// the SAME real, issued Files capture. The callback runs after actual READ/capture and before
    /// allocating a retained setup identity or preparing the Home journal. It is not a permission
    /// source and cannot substitute a capture.</summary>
    public Task<DeveloperProjectReference> RegisterExistingFolderWithCapturePreflightAsync(
        Guid filesStoreId, Guid destinationFolderId, string existingProjectRoot,
        Func<IDeveloperProjectOriginalExistingSourceCapture, CancellationToken, Task> preflight,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(preflight);
        return RequireTemplateRegistrationAsync(RegisterExistingFolderCoreAsync(
            filesStoreId, destinationFolderId, existingProjectRoot, preflight, false, token));
    }

    private static async Task<DeveloperProjectReference> RequireTemplateRegistrationAsync(Task<DeveloperProjectReference?> original) =>
        await original.ConfigureAwait(false) ?? throw new DeveloperTemplateRegistrationDeclinedException();

    private async Task<DeveloperProjectReference?> RegisterExistingFolderCoreAsync(
        Guid filesStoreId, Guid destinationFolderId, string existingProjectRoot,
        Func<IDeveloperProjectOriginalExistingSourceCapture, CancellationToken, Task>? preflight,
        bool allowDeclinedRead, CancellationToken token)
    {
        // Validate pure arguments before waiting for another attempt. The gate covers capture,
        // preflight, journal preparation and terminal custody, so same-root calls cannot both
        // observe an empty retained slot and prepare independent journals.
        if (filesStoreId == Guid.Empty) throw new ArgumentException("Retain the actual configured Files store UUID.", nameof(filesStoreId));
        if (destinationFolderId == Guid.Empty) throw new ArgumentException("Select the actual configured destination folder.", nameof(destinationFolderId));
        if (!Path.IsPathFullyQualified(existingProjectRoot))
            throw new ArgumentException("Select an existing absolute project path below the configured Files root.", nameof(existingProjectRoot));
        token.ThrowIfCancellationRequested();
        await _registrationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await RegisterExistingFolderSerializedAsync(filesStoreId, destinationFolderId,
                existingProjectRoot, preflight, allowDeclinedRead, token).ConfigureAwait(false);
        }
        finally { _registrationGate.Release(); }
    }

    private async Task<DeveloperProjectReference?> RegisterExistingFolderSerializedAsync(
        Guid filesStoreId, Guid destinationFolderId, string existingProjectRoot,
        Func<IDeveloperProjectOriginalExistingSourceCapture, CancellationToken, Task>? preflight,
        bool allowDeclinedRead, CancellationToken token)
    {
        // Pure-argument validation precedes dependency null checks so an invalid request fails
        // with a precise ArgumentException/OperationCanceledException before any owner is touched.
        if (filesStoreId == Guid.Empty) throw new ArgumentException("Retain the actual configured Files store UUID.", nameof(filesStoreId));
        if (destinationFolderId == Guid.Empty) throw new ArgumentException("Select the actual configured destination folder.", nameof(destinationFolderId));
        if (!Path.IsPathFullyQualified(existingProjectRoot))
            throw new ArgumentException("Select an existing absolute project path below the configured Files root.", nameof(existingProjectRoot));
        token.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(selections);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(workspaces);

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(existingProjectRoot));

        if (preflight is null && !allowDeclinedRead)
        {
            lock (_gate)
                if (_retainedRootOnlyAttempts.TryGetValue(root, out var retainedRootOnly))
                    throw RootOnlyDriverUnavailable(retainedRootOnly);
        }
        // Once-created attempt identity retained from preparation through terminal disposition.
        // A retry of the SAME folder reuses the exact ids; a different folder starts an unrelated
        // fresh attempt (the partially effected prior attempt remains recoverable by its retained id).
        Guid setupId, workspaceId; bool isRetry, retainedTemplateAttempt;
        lock (_gate)
        {
            if (_retainedSetupId is { } sid && _retainedWorkspaceId is { } wid
                && _retainedProjectRoot is { } prior && string.Equals(prior, root, StringComparison.Ordinal))
            {
                setupId = sid; workspaceId = wid; isRetry = true;
                retainedTemplateAttempt = _retainedTemplateAttempt;
            }
            else
            {
                setupId = Guid.Empty; workspaceId = Guid.Empty;
                isRetry = false;
                retainedTemplateAttempt = false;
            }
        }

        var selection = await selections.SelectOriginalExistingProjectAsync(filesStoreId, root, token).ConfigureAwait(false);
        var destination = await scopes.CaptureOriginalDestinationAsync(filesStoreId, new HostedItemId(destinationFolderId), token).ConfigureAwait(false);

        if (isRetry && allowDeclinedRead && RetainedGamesSetupDeclined) return null;

        // Generic manual retries preserve their established journal recovery path. Template retries
        // still acquire a fresh real capture and repeat the empty-target check before recovery.
        if (isRetry && preflight is null)
            return await RecoverRetainedAttemptAsync(setupId, workspaceId, root, destination.OriginalActor, token).ConfigureAwait(false);

        IDeveloperProjectOriginalReadAdmission? read = null;
        IDeveloperProjectOriginalSetupPermission? permission = null;
        bool completionMaterialized = false;
        try
        {
            if (presentReview is not null && reads is HomeDeveloperProjectReadAdmissionSource homeReads)
            {
                var ordinaryRootOpen = preflight is null && !isRetry && !allowDeclinedRead;
                read = allowDeclinedRead || ordinaryRootOpen || preflight is not null
                    ? await homeReads.TryAcquireOriginalSelectedProjectReadAsync(selection, token, presentReview).ConfigureAwait(false)
                    : await homeReads.AcquireOriginalAsync(selection, token, presentReview).ConfigureAwait(false);
                if (read is null)
                {
                    if (allowDeclinedRead || preflight is not null) return null;
                    if (ordinaryRootOpen) throw new DeveloperManualInitialReadDeclinedException();
                    throw new InvalidOperationException("The required original READ did not return an admission.");
                }
            }
            else read = await reads.AcquireOriginalAsync(selection, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The required READ owner did not return an admission.");
            // Only ordinary manual Build intake. Template and Games keep their
            // existing complete-source preflight and approval behaviour.
            if (preflight is null && !allowDeclinedRead && !isRetry)
            {
                var limit = await selections.ObserveOriginalLegacyManifestCountLimitAsync(selection, read, token)
                    .ConfigureAwait(false);
                if (limit is DeveloperOriginalLegacyManifestLimitObservation.FileCount or DeveloperOriginalLegacyManifestLimitObservation.FolderCount
                    or DeveloperOriginalLegacyManifestLimitObservation.FileBytes or DeveloperOriginalLegacyManifestLimitObservation.TotalBytes)
                {
                    if (nativeLargeRegistration is null && (originalRootOnly is null || !originalRootOnly.IsBoundToJournal(journal)))
                        throw new DeveloperManualOriginalManifestLimitException(limit);
                    await using var witnessed = await selections.CaptureOriginalExistingRootReadAsync(selection, read, token)
                        .ConfigureAwait(false);
                    var exact = await scopes.PrepareOriginalRootRegistrationSelectionAsync(destination, selection,
                        read, witnessed, Path.GetFileName(root), token).ConfigureAwait(false);
                    if (nativeLargeRegistration is not null && presentReview is not null)
                    {
                        var marker = await nativeLargeRegistration.RegisterAsync(exact, (attempt, ct) =>
                        {
                            ct.ThrowIfCancellationRequested();
                            lock (_gate)
                            {
                                if (_retainedRootOnlyAttempts.Count >= 128)
                                    throw new InvalidOperationException("Original root-only intake recovery capacity is full.");
                                _retainedRootOnlyAttempts.Add(root, attempt.SetupId);
                            }
                            return Task.CompletedTask;
                        }, presentReview, token).ConfigureAwait(false);
                        if (marker is null) throw new DeveloperManualRootRegistrationDeclinedException();
                        var saved = await workspaces.GetAsync(marker.WorkspaceId, token).ConfigureAwait(false);
                        if (!saved.Succeeded || saved.Value is not { } workspace ||
                            workspace.Projects.SingleOrDefault(project => project.ProjectId == marker.ProjectId) is not { } project ||
                            workspace.Roots.SingleOrDefault(value => value.RootId == marker.RootId)?.Location != root ||
                            marker.CanonicalRoot != root || marker.FilesStoreId != filesStoreId)
                            throw new InvalidDataException("The exact published Build project could not be confirmed.");
                        await witnessed.DisposeAsync().ConfigureAwait(false);
                        await CloseSuccessCustodyAsync(null, read).ConfigureAwait(false);
                        read = null;
                        return new DeveloperProjectReference(workspace.WorkspaceId, workspace.Revision, project.ProjectId,
                            project.Revision, marker.RootId);
                    }
                    var preparedRoot = await originalRootOnly!.PrepareOriginalAsync(exact, token).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (_retainedRootOnlyAttempts.Count >= 128)
                            throw new InvalidOperationException("Original root-only intake recovery capacity is full.");
                        _retainedRootOnlyAttempts.Add(root, preparedRoot.SetupId);
                    }
                    await originalRootOnly.RecordOriginalAsync(preparedRoot, token).ConfigureAwait(false);
                    // No full registration driver is currently composed. Never
                    // return a reference or run partial effects here.
                    throw RootOnlyDriverUnavailable(preparedRoot.SetupId);
                }
            }
            var capture = await selections.CaptureOriginalAsync(selection, read, token).ConfigureAwait(false);
            if (!selections.IsIssuedOriginal(capture) || capture.OriginalExistingProjectRoot != root)
                throw new UnauthorizedAccessException("The configured Files owner did not issue the exact selected project capture.");
            await selections.RevalidateOriginalAsync(capture, destination.OriginalActor, token).ConfigureAwait(false);
            if (preflight is not null)
                await preflight(capture, token).ConfigureAwait(false);

            if (isRetry)
            {
                if (!retainedTemplateAttempt)
                    throw new DeveloperManualAttemptBlockedException(setupId,
                        "The retained project was registered through generic manual entry, not this template request; its real target was rechecked, but the attempt cannot be returned as a template project.",
                        "RegistrationModeMismatch");
                // Same template attempt: retain its exact IDs and use the normal positive-completion
                // check. Never replay setup effects after an acknowledged/uncertain outcome.
                await read.DisposeAsync().ConfigureAwait(false);
                read = null;
                return await RecoverRetainedAttemptAsync(setupId, workspaceId, root, destination.OriginalActor, token).ConfigureAwait(false);
            }

            // A refusal/cancellation during genuine-capture preflight leaves no retained setup
            // attempt behind, so the user can correct the target and retry without journal repair.
            lock (_gate)
            {
                setupId = Guid.NewGuid(); workspaceId = Guid.NewGuid();
                _retainedSetupId = setupId; _retainedWorkspaceId = workspaceId; _retainedProjectRoot = root;
                _retainedCompletionConfirmed = false; _retainedCompletionUncertain = false;
                _retainedTemplateAttempt = preflight is not null;
                _retainedGamesSetupDeclined = false;
            }
            var prepared = await journal.PrepareExistingOriginalAsync(setupId,
                destination.OriginalActor, destination.OriginalStoreId, destination.OriginalConfigurationDigest,
                destination.OriginalFolderId, destination.OriginalFolderRevision, capture, workspaceId, 0,
                Path.GetFileName(root), token).ConfigureAwait(false);
            await scopes.BindOriginalAsync(destination, prepared, capture, token).ConfigureAwait(false);
            if (presentReview is not null && permissions is HomeDeveloperProjectSetupPermissionSource homeSetup)
                permission = allowDeclinedRead || preflight is not null
                    ? await homeSetup.TryAcquireOriginalExistingProjectSetupAsync(prepared.Intent, capture, token, presentReview).ConfigureAwait(false)
                    : await homeSetup.AcquireOriginalAsync(prepared.Intent, capture, token, presentReview).ConfigureAwait(false);
            else permission = await permissions.AcquireOriginalAsync(prepared.Intent, capture, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The required setup owner did not return a permission.");
            if (permission is null)
            {
                if (!allowDeclinedRead && preflight is null) throw new InvalidOperationException("The required original setup did not return a permission.");
                // Denial happened before capability acquisition and before any effect. Join
                // the admitted READ, but keep the same prepared journal and identities.
                await CloseSuccessCustodyAsync(null, read).ConfigureAwait(false);
                read = null;
                lock (_gate)
                    if (IsSameRetainedAttempt(setupId, workspaceId, root)) _retainedGamesSetupDeclined = true;
                return null;
            }

            FilesDeveloperOriginalFolderSetupProducer.WorkspaceMetadataStep? savedStep = null;
            foreach (var step in prepared.Intent.Steps)
            {
                switch (step.Kind)
                {
                    case DeveloperProjectSetupStepKind.CreateProjectFolder:
                    case DeveloperProjectSetupStepKind.CreateChildFolder:
                        await steps.ExecuteOriginalFolderStepAsync(prepared, capture, permission, step, token).ConfigureAwait(false); break;
                    case DeveloperProjectSetupStepKind.ObserveExistingProjectDirectory:
                    case DeveloperProjectSetupStepKind.ObserveExistingChildDirectory:
                        await steps.ExecuteOriginalExistingDirectoryStepAsync(prepared, capture, permission, step, token).ConfigureAwait(false); break;
                    case DeveloperProjectSetupStepKind.RegisterProjectFolder:
                        await steps.ExecuteOriginalProjectRegistrationStepAsync(prepared, capture, permission, step, token).ConfigureAwait(false); break;
                    case DeveloperProjectSetupStepKind.RegisterExistingFileMetadata:
                    case DeveloperProjectSetupStepKind.RegisterMaterialization:
                        await steps.ExecuteOriginalExistingFileStepAsync(prepared, capture, permission, step, token).ConfigureAwait(false); break;
                    case DeveloperProjectSetupStepKind.SaveDevWorkspace:
                        savedStep = await steps.ExecuteOriginalWorkspaceMetadataStepAsync(prepared, capture, permission, step, token).ConfigureAwait(false); break;
                    default:
                        throw new NotSupportedException("The genuine register-existing manual entry cannot dispatch a mutation/import step.");
                }
            }

            var checkpoint = await journal.ReadCheckpointAsync(setupId, destination.OriginalActor, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The original setup checkpoint is unavailable.");
            if (checkpoint.Observations.Length != prepared.Intent.Steps.Length ||
                checkpoint.Observations.Any(row => row.State != DeveloperProjectSetupStepState.Acknowledged))
                throw new InvalidOperationException("The retained setup is not fully acknowledged; preserve its original IDs without replay.");
            // Every retained step is now ACKed and the strict workspace is saved; the only remaining
            // required completion is the terminal custody close below. A failure from here on makes
            // the attempt's terminal completion uncertain (a stored row is not positive completion proof).
            completionMaterialized = true;

            var actualSaved = savedStep?.OriginalStoreResult.Workspace
                ?? throw new InvalidOperationException("No actual strict workspace save and journal ACK product was returned.");

            // Independent persistence verification through the real strict store (not a Task/resolve
            // owner). The saved workspace must still be present with the SAME once-created identity
            // after the setup journal ACK; no replacement id is minted and nothing is replayed.
            var reference = await ResolveSavedReferenceAsync(prepared.Intent, actualSaved, workspaces, token).ConfigureAwait(false);

            // SUCCESS: before returning/publishing, independently await permission closure then READ
            // closure. Both are IAsyncDisposable and run the real final audit/Home finalACK work; a
            // blocked cleanup fails the whole success (never a silent leak or fake acknowledgement).
            // Only when BOTH close cleanly is this exact attempt positively confirmed. The
            // confirmation is recorded on the SAME retained ids so a later retry of the same folder
            // recovers the completed identity instead of duplicating it or fabricating success. An
            // unconfirmed (failed/pending) close leaves the attempt unconfirmed so any retry blocks.
            await CloseSuccessCustodyAsync(permission, read).ConfigureAwait(false);
            MarkCompletionConfirmed(setupId, workspaceId, root);
            return reference;
        }
        catch (Exception bodyError)
        {
            // Once the persisted steps fully acknowledged (materialized), any failure means the
            // terminal permission/READ completion is not positively confirmed. Record that on the
            // SAME retained ids so a retry blocks honestly instead of turning failure into success.
            if (completionMaterialized)
                MarkCompletionUncertain(setupId, workspaceId, root);
            // Close every acquired original independently, preserving body + permission-close +
            // read-close faults without masking unknown siblings. Single-error paths rethrow the
            // exact original fault (including cancellations) unchanged.
            await CloseFailureCustodyAsync(permission, read, bodyError).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Recovers or reports the SAME retained once-created attempt. A fully acknowledged
    /// journal is recovered from the real strict store with no replay and no new ids; any other
    /// retained state is surfaced as an honest blocked inspection (same id, same partial effect).</summary>
    private async Task<DeveloperProjectReference> RecoverRetainedAttemptAsync(
        Guid setupId, Guid workspaceId, string root, AuthenticatedResourceActor actor, CancellationToken token)
    {
        var checkpoint = await journal.ReadCheckpointAsync(setupId, actor, token).ConfigureAwait(false)
            ?? throw new DeveloperManualAttemptBlockedException(setupId,
                $"The retained manual setup {setupId:D} has no persisted journal record; inspect the same journal instead of re-preparing.");

        var intent = checkpoint.Intent;
        var acknowledged = checkpoint.Observations.Length == intent.Steps.Length
            && checkpoint.Observations.All(row => row.State == DeveloperProjectSetupStepState.Acknowledged);
        var sameRequest = intent.Mode == DeveloperProjectSetupMode.RegisterExisting
            && intent.WorkspaceId == workspaceId
            && intent.OriginalExistingProjectRoot is not null
            && string.Equals(intent.OriginalExistingProjectRoot, root, StringComparison.Ordinal);

        // A partially acknowledged / mismatched retained attempt is surfaced as an honest blocked
        // inspection describing its observed journal state (e.g. NotStarted). Same ids are kept.
        if (!acknowledged || !sameRequest)
        {
            var state = DescribeCheckpointState(checkpoint);
            throw new DeveloperManualAttemptBlockedException(setupId,
                $"The retained manual setup {setupId:D} is not fully acknowledged ({state}); recover the same journal and original ids - do not re-run steps or mint new ids.", state);
        }

        // Journal ACKs are NOT completion. Success requires positive confirmation that THIS EXACT
        // requested attempt's FINAL original permission/READ completion closed cleanly. The
        // confirmation is observed together under the lock and bound to the requested ids, so a
        // superseded/different attempt's state can never stand in for this one. Absent that proof,
        // an acknowledged-but-unconfirmed attempt (pending, in-flight, failed at completion, or
        // superseded) blocks honestly - never auto-recover into a fabricated success.
        DemandPositiveCompletionForRequestedAttempt(setupId, workspaceId, root);

        // Positively confirmed: genuine recovery of the SAME once-created identity (no replay, no new ids).
        var persisted = await workspaces.GetAsync(workspaceId, token).ConfigureAwait(false);
        if (!persisted.Succeeded || persisted.Value is null)
            throw new InvalidOperationException("The saved workspace for the retained manual project is unavailable after the journal ACK.");
        if (persisted.Value.WorkspaceId != workspaceId)
            throw new InvalidOperationException("The retained workspace identity changed after the journal ACK.");
        var project = persisted.Value.Projects.SingleOrDefault(value => value.ProjectId == intent.ProjectId)
            ?? throw new InvalidOperationException("The saved project for the retained manual entry is missing after the journal ACK.");
        return new DeveloperProjectReference(workspaceId, persisted.Value.Revision, project.ProjectId,
            project.Revision, intent.RootId, null);
    }

    private static string DescribeCheckpointState(DeveloperProjectSetupCheckpoint checkpoint)
    {
        var counts = checkpoint.Observations.GroupBy(row => row.State)
            .ToDictionary(group => group.Key, group => group.Count());
        return "NotStarted=" + (counts.TryGetValue(DeveloperProjectSetupStepState.NotStarted, out var ns) ? ns : 0) +
            ",Admitted=" + (counts.TryGetValue(DeveloperProjectSetupStepState.Admitted, out var ad) ? ad : 0) +
            ",Acknowledged=" + (counts.TryGetValue(DeveloperProjectSetupStepState.Acknowledged, out var ak) ? ak : 0) +
            ",Unresolved=" + (counts.TryGetValue(DeveloperProjectSetupStepState.Unresolved, out var ur) ? ur : 0);
    }

    private static async Task<DeveloperProjectReference> ResolveSavedReferenceAsync(
        DeveloperProjectSetupIntent intent, DeveloperWorkspace actualSaved,
        IDeveloperWorkspaceStore workspaces, CancellationToken token)
    {
        _ = intent;
        var actualSavedProject = actualSaved.Projects.Single(value => value.ProjectId == intent.ProjectId);
        var reference = new DeveloperProjectReference(actualSaved.WorkspaceId, actualSaved.Revision, actualSavedProject.ProjectId,
            actualSavedProject.Revision, intent.RootId,
            actualSaved.SourceControlBindings.SingleOrDefault(value => value.RootId == intent.RootId)?.BindingId);

        var persisted = await workspaces.GetAsync(reference.WorkspaceId, token).ConfigureAwait(false);
        if (!persisted.Succeeded || persisted.Value is null)
            throw new InvalidOperationException("The saved workspace for the manual project is unavailable after the journal ACK.");
        if (persisted.Value.WorkspaceId != reference.WorkspaceId || persisted.Value.Revision != reference.WorkspaceRevision)
            throw new InvalidOperationException("The retained workspace identity changed after the journal ACK.");
        if (!persisted.Value.Projects.Any(value => value.ProjectId == reference.ProjectId))
            throw new InvalidOperationException("The saved project for the manual entry is missing after the journal ACK.");
        return reference;
    }

    private static async Task CloseSuccessCustodyAsync(
        IDeveloperProjectOriginalSetupPermission? permission, IDeveloperProjectOriginalReadAdmission? read)
    {
        var errors = new List<Exception>();
        if (permission is not null)
            try { await permission.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        if (read is not null)
            try { await read.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        if (errors.Count != 0)
            throw new AggregateException("The original manual-entry permission/READ custody did not close cleanly; the success was not acknowledged.", errors);
    }

    private static async Task CloseFailureCustodyAsync(
        IDeveloperProjectOriginalSetupPermission? permission, IDeveloperProjectOriginalReadAdmission? read, Exception bodyError)
    {
        var errors = new List<Exception> { bodyError };
        if (permission is not null)
            try { await permission.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        if (read is not null)
            try { await read.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        if (errors.Count == 1)
        {
            // Preserve the exact original fault (type, message, stack) when nothing else failed.
            ExceptionDispatchInfo.Capture(errors[0]).Throw();
            return;
        }
        throw new AggregateException(
            "The original manual-entry registration failed and its acquired permission/READ custody did not all close cleanly.", errors);
    }

    private bool IsSameRetainedAttempt(Guid setupId, Guid workspaceId, string root)
        => _retainedSetupId == setupId && _retainedWorkspaceId == workspaceId
           && string.Equals(_retainedProjectRoot, root, StringComparison.Ordinal);

    private void MarkCompletionConfirmed(Guid setupId, Guid workspaceId, string root)
    {
        lock (_gate)
        {
            // Only the SAME retained attempt may be confirmed; an older in-flight attempt cannot
            // mark or clear a different newer attempt.
            if (IsSameRetainedAttempt(setupId, workspaceId, root))
            { _retainedCompletionConfirmed = true; _retainedCompletionUncertain = false; }
        }
    }

    private void MarkCompletionUncertain(Guid setupId, Guid workspaceId, string root)
    {
        lock (_gate)
        {
            // Only the SAME retained attempt may be marked uncertain; an older in-flight attempt
            // cannot poison a different newer attempt.
            if (IsSameRetainedAttempt(setupId, workspaceId, root))
                _retainedCompletionUncertain = true;
        }
    }

    /// <summary>Requires POSITIVE confirmation that the requested attempt's final permission/READ
    /// completion closed cleanly. The confirmation and uncertainty flags are observed together under
    /// the lock and bound to the exact requested setup/workspace/root, so a superseded or different
    /// attempt's state can never stand in for this one. Without that positive confirmation the
    /// requested attempt blocks honestly (no replay, remint, or fabricated success).</summary>
    private void DemandPositiveCompletionForRequestedAttempt(Guid setupId, Guid workspaceId, string root)
    {
        bool confirmed; string? reason;
        lock (_gate)
        {
            if (!IsSameRetainedAttempt(setupId, workspaceId, root))
            {
                // The retained slot now belongs to a different/superseded attempt (or none). This
                // requested attempt's completion is unknown; never read another attempt's true state.
                confirmed = false; reason = "CompletionSuperseded";
            }
            else
            {
                confirmed = _retainedCompletionConfirmed;
                reason = _retainedCompletionUncertain ? "CompletionUncertain" : "CompletionPendingUnknown";
            }
        }
        if (!confirmed)
            throw new DeveloperManualAttemptBlockedException(setupId,
                $"The retained manual setup {setupId:D} has acknowledged journal steps but its final permission/READ completion is not positively confirmed for this exact attempt ({reason}); inspect the same journal/ids - do not auto-replay or publish.",
                reason);
    }
}

public sealed class DeveloperManualOriginalManifestLimitException(DeveloperOriginalLegacyManifestLimitObservation limit)
    : InvalidOperationException("This folder exceeds the project's supported source count. Full root-only registration is not available; no project was registered.")
{
    public DeveloperOriginalLegacyManifestLimitObservation Limit { get; } = limit;
}

/// <summary>The retained manual attempt cannot be safely re-run or replaced: it reached a partial/
/// uncertain persisted state and must be inspected under its SAME once-created setup id. This is an
/// honest blocked state, never fake success or replay.</summary>
public sealed class DeveloperManualAttemptBlockedException : Exception
{
    public DeveloperManualAttemptBlockedException(Guid setupId, string message, string? state = null)
        : base(message)
    { SetupId = setupId; State = state; }

    public Guid SetupId { get; }
    public string? State { get; }
}

internal sealed class DeveloperManualRootRegistrationDeclinedException() : Exception("The new Build project was not registered.");

internal sealed class DeveloperTemplateRegistrationDeclinedException() : Exception("Project setup was declined.");

internal sealed class DeveloperManualInitialReadDeclinedException() : Exception("Read access wasn’t granted.");
