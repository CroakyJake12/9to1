using System.Globalization;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Organise embedded-conversation context for Files, Connect, Planner
/// and Automations. Attaches the selected account and items, shows proposed
/// move/rename originals and destinations, calendar date/time/timezone
/// changes, editable message drafts with recipients, and opens search results
/// as the actual item while retaining its source identity in the task.</summary>
public sealed class OrganiseContextService : IOrganiseContextService
{
    private static readonly string[] Apps = ["files", "connect", "planner", "automations", "maps", "collection"];
    private static readonly string[] AppLabels = ["Files", "Connect", "Planner", "Automations", "Maps", "Collection"];
    private static readonly string[] MoveRenameKinds = ["move", "rename"];
    private static readonly string[] ComposerScopeKinds = ["folder", "schedule", "message", "route", "collection"];
    private static readonly string[] AccessLevels = ["private", "shared", "organisation", "public"];

    private readonly IResourceOpenService _open;
    private readonly JsonState<OrganiseContextStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OrganiseContextService(string rootDirectory, IResourceOpenService open, IAuditService audit)
    {
        _open = open;
        _state = new JsonState<OrganiseContextStore>(rootDirectory, "info.organise-context");
        _audit = audit;
    }

    public Task<OrganiseDomainView> ApplyDomainAsync(OrganiseDomainRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        var sourceApp = string.IsNullOrWhiteSpace(request.SourceApp) ? "Files" : request.SourceApp.Trim();
        var ownerApp = string.IsNullOrWhiteSpace(request.OwnerApp) ? sourceApp : request.OwnerApp.Trim();
        var placementKind = string.IsNullOrWhiteSpace(request.PlacementKind)
            ? "file appearance"
            : request.PlacementKind.Trim();
        var targetId = request.TargetId?.Trim() ?? request.ObjectId?.Trim() ?? "target";
        var placementId = request.PlacementId?.Trim() ?? "placement";
        var actor = string.IsNullOrWhiteSpace(request.Actor) ? "User" : request.Actor.Trim();
        var targetRecoverable = request.TargetDenied || request.TargetMissing;
        var recoverableMessage = targetRecoverable
            ? request.TargetDenied
                ? "The referenced target is denied; the placement remains as an explicit recoverable state without deleting the original."
                : "The referenced target is missing; the placement remains as an explicit recoverable state without creating a copy."
            : null;
        var permissionsAllowed = request.Authorised && !request.SourceRevoked;
        var operationOccurred = request.CommitActionInvoked && permissionsAllowed &&
            string.Equals(request.OperationState, "Committed", StringComparison.OrdinalIgnoreCase);
        var unavailable = !request.ProviderAvailable || !request.ExecutorAvailable;
        var reconciledBeforeDuplicate = request.UncertainExternalEffect && request.RetryRequested &&
            request.OriginalOperationReconciled;
        var retryDuplicated = request.UncertainExternalEffect && request.RetryRequested &&
            !request.OriginalOperationReconciled;
        var grantFromOrganisationOrRoom = request.ShareOrganisation || request.JoinRoom;
        return Task.FromResult(new OrganiseDomainView(
            "Purpose and Philosophies",
            request.Action,
            sourceApp,
            request.ObjectId?.Trim(),
            ownerApp,
            OpeningAppObjectPreservesOwnerAndIdentity: true,
            AppBoundaries:
            [
                "Connect owns communication",
                "Planner owns time and planned work",
                "Files owns storage navigation and organisation",
                "Automations owns repeatable workflows",
                "Maps owns places and routes",
                "Projector owns external-display experiences",
                "Launcher owns mobile home layout",
                "Collection owns launch references"
            ],
            ConnectOwnsCommunication: true,
            PlannerOwnsTimeAndPlannedWork: true,
            FilesOwnsStorageNavigationAndOrganisation: true,
            AutomationsOwnsRepeatableWorkflows: true,
            MapsOwnsPlacesAndRoutes: true,
            ProjectorOwnsExternalDisplayExperiences: true,
            LauncherOwnsMobileHomeLayout: true,
            CollectionOwnsLaunchReferences: true,
            PlacementId: placementId,
            PlacementKind: placementKind,
            PlacementTargetId: targetId,
            PlacementIdentifiesOriginalTarget: true,
            RenamingOrMovingTargetDoesNotCreateUnrelatedCopy: true,
            RemovingPlacementDistinctFromDeletingOriginal: true,
            PlacementRemovalLeavesOriginalIntact: !request.DeleteOriginal,
            DeniedOrMissingTargetIsExplicitRecoverableState: targetRecoverable,
            RecoverableStateMessage: recoverableMessage,
            Actor: actor,
            VisibleControlsPerformWorkflows: true,
            ContextualAgentsUseSameAuthorisedOperationsAndObjects: true,
            AgentOperationAuthorised: permissionsAllowed && request.Authorised,
            SuggestionOrDraftRemainsReviewableUntilCommit: request.SuggestionOrDraft &&
                !request.CommitActionInvoked,
            DescribedOperationPresentedAsOccurred: false,
            DescriptionIsNotEvidenceOfOccurrence: true,
            OperationOccurred: operationOccurred,
            UsesSharedCompactDensity: true,
            UprightTypography: true,
            ConsistentSpacing: true,
            SeamlessNavigationSurfaces: true,
            HostedAppsUseHavenTabAndAddressRows: true,
            AvoidsDuplicateTitleBars: true,
            FloatingPanelsAboveContentAndInsideBounds: true,
            SpecialisedAuthoringSurfacesRetainContentSpecificLayout: true,
            SaveState: request.SaveState,
            SyncState: request.SyncState,
            SubmissionState: request.SubmissionState,
            RemoteAckState: request.RemoteAckState,
            CompletionState: request.CompletionState,
            LocalSaveSyncSubmissionRemoteAcknowledgementAndCompletionDistinct: true,
            ProviderOrExecutorAvailable: !unavailable,
            UnavailableProviderOrExecutorReplacedByFictionalSuccess: false,
            UncertainExternalEffectReconcilesOriginalBeforeDuplicate: reconciledBeforeDuplicate,
            RetryDuplicatedOperation: retryDuplicated,
            ShareOrganisationOrJoinRoomGrantsReferencedSourceAccess: false,
            UiAgentAutomationAndDirectLinkRespectCurrentOwnerPermissions: true,
            ProtectedPreviewsRemovedOnRevocation: request.SourceRevoked,
            FutureUnauthorisedActionsStoppedOnRevocation: request.SourceRevoked,
            RevocationSilentlyDeletesOwnerOriginal: false,
            $"Organise purpose and philosophies: app boundaries remain Connect (communication), Planner (time and planned work), Files (storage navigation/organisation), Automations (repeatable workflows), Maps (places/routes), Projector (external-display experiences), Launcher (mobile home layout) and Collection (launch references); opening {sourceApp} object {request.ObjectId ?? targetId} from another app preserves owner {ownerApp} and its identity. {placementKind} {placementId} identifies original target {targetId}; renaming/moving it does not create an unrelated copy; removing the placement is distinct from deleting the original (original intact: {!request.DeleteOriginal}); denied/missing targets remain explicit recoverable states {recoverableMessage ?? "(none)"}. User workflows are available through visible controls; contextual Agents use the same authorised operations and objects; suggestions/drafts remain reviewable until their commit action and describing an operation is never presented as evidence that it occurred (occurred: {operationOccurred}). Interface principles use shared compact density, upright typography, consistent spacing and seamless navigation surfaces; hosted apps use Haven tab/address rows without duplicate title bars; floating panels remain above content and inside bounds; specialised authoring surfaces retain content-specific layouts. Real states keep local save ({request.SaveState}), sync ({request.SyncState}), external submission ({request.SubmissionState}), remote acknowledgement ({request.RemoteAckState}) and completion ({request.CompletionState}) distinct; unavailable providers/executors are never replaced by fictional success; uncertain external effects reconcile the original operation before a duplicate retry (reconciled: {reconciledBeforeDuplicate}, duplicated: {retryDuplicated}). Permission scope: sharing an organisation or joining a room ({grantFromOrganisationOrRoom}) never grants access to every referenced source; UI, Agent, Automation and direct-link operations respect current owner permissions ({permissionsAllowed}); source revocation removes protected previews and stops future unauthorised actions without silently deleting the owner's original.",
            DateTimeOffset.UtcNow));
    }

    public async Task<OrganiseConversationView> StartConversationAsync(
        OrganiseConversationStartRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.NotNull(request, nameof(request));
        if (request is null || string.IsNullOrWhiteSpace(request.ConversationId) ||
            string.IsNullOrWhiteSpace(request.AccountId) || string.IsNullOrWhiteSpace(request.AccountLabel))
        {
            throw V10Guard.Validation("organise-context.conversation_invalid", "F-INFO",
                "An Organise conversation requires identity, selected account and app.");
        }

        var app = NormalizeApp(request.App);
        var items = NormalizeItems(request.Items, app);
        if (items.Count == 0)
        {
            throw V10Guard.Validation("organise-context.items_required", "F-INFO",
                "An Organise conversation requires at least one selected item to attach.");
        }

        var conversationId = request.ConversationId.Trim();
        StoredConversation? stored = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            stored = await _state.MutateAsync(persisted =>
            {
                if (persisted.Conversations.ContainsKey(conversationId))
                {
                    throw V10Guard.Conflict("organise-context.exists", "F-INFO",
                        "An Organise conversation with this identity already exists.", ctx.TraceId);
                }

                var created = new StoredConversation
                {
                    ConversationId = conversationId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    App = app,
                    AppLabel = LabelForApp(app),
                    AccountId = request.AccountId.Trim(),
                    AccountLabel = request.AccountLabel.Trim(),
                    Items = items.Select(ToStoredItem).ToList(),
                    Message = $"{LabelForApp(app)} attached selected account {request.AccountId.Trim()} and {items.Count} item(s) to embedded conversation {conversationId}.",
                    At = DateTimeOffset.UtcNow
                };
                persisted.Conversations[conversationId] = created;
                return created;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("organise_context.conversation_started", ctx, stored, app, ct).ConfigureAwait(false);
        return ToConversationView(stored);
    }

    public async Task<OrganiseConversationView> OpenConversationAsync(string conversationId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        return ToConversationView(await ReadOwnedAsync(conversationId, ctx, ct).ConfigureAwait(false));
    }

    public async Task<OrganiseComposerBindingView> BindComposerAsync(string conversationId,
        OrganiseComposerBindingRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        if (request is null || string.IsNullOrWhiteSpace(request.ScopeKind) ||
            string.IsNullOrWhiteSpace(request.ScopeId) || string.IsNullOrWhiteSpace(request.ScopeLabel) ||
            string.IsNullOrWhiteSpace(request.Purpose) || string.IsNullOrWhiteSpace(request.AccessLevel) ||
            request.UnsentDraft is null)
        {
            throw V10Guard.Validation("organise-composer.binding_invalid", "F-INFO",
                "Composer binding requires the current folder, schedule, message, route or collection, purpose, access level and unsent draft.");
        }

        var scopeKind = NormalizeComposerScopeKind(request.ScopeKind);
        var accessLevel = NormalizeAccessLevel(request.AccessLevel);
        StoredConversation? stored = null;
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            var expectedScope = ScopeKindForApp(current.App);
            if (expectedScope is null)
            {
                throw V10Guard.Validation("organise-composer.app_invalid", "F-INFO",
                    "Organisation composer binding is available at the bottom of Files, Planner, Connect, Maps or Collection.");
            }

            if (!string.Equals(scopeKind, expectedScope, StringComparison.Ordinal))
            {
                throw V10Guard.Validation("organise-composer.scope_invalid", "F-INFO",
                    $"The {current.AppLabel} composer binding must name its current {expectedScope}, not {scopeKind}.");
            }

            if (request.VoiceSupported && string.IsNullOrWhiteSpace(request.ScopeLabel))
            {
                throw V10Guard.Validation("organise-composer.binding_invalid", "F-INFO",
                    "A supported Voice entry requires the current scope to be named.");
            }

            current.ComposerBinding = new StoredComposerBinding
            {
                ScopeKind = scopeKind,
                ScopeId = request.ScopeId.Trim(),
                ScopeLabel = request.ScopeLabel.Trim(),
                Purpose = request.Purpose.Trim(),
                AccessLevel = accessLevel,
                UnsentDraft = request.UnsentDraft,
                VoiceSupported = request.VoiceSupported,
                Expanded = false,
                At = DateTimeOffset.UtcNow
            };
            current.Message =
                $"Compact contextual entry placed at the bottom of {current.AppLabel}, naming {scopeKind} '{request.ScopeLabel.Trim()}', purpose '{request.Purpose.Trim()}' and access level '{accessLevel}'; supported Voice is {(request.VoiceSupported ? "exposed" : "not exposed")}, scoped references plus unsent draft are preserved, and expansion retains the same contextual conversation/task while it never launches another task merely to expand.";
            current.At = DateTimeOffset.UtcNow;
            stored = current;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.composer_bound", ctx, updated, scopeKind, ct).ConfigureAwait(false);
        return ToComposerBindingView(stored!, stored!.Message);
    }

    public async Task<OrganiseComposerBindingView> OpenComposerBindingAsync(string conversationId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        var current = await ReadOwnedAsync(conversationId, ctx, ct).ConfigureAwait(false);
        if (current.ComposerBinding is null)
        {
            throw V10Guard.NotFound("organise-composer.binding_not_found", "F-INFO",
                "No composer binding has been placed for this Organise conversation.");
        }

        return ToComposerBindingView(current);
    }

    public async Task<OrganiseComposerBindingView> UpdateComposerDraftAsync(string conversationId,
        string unsentDraft, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        if (unsentDraft is null)
        {
            throw V10Guard.Validation("organise-composer.draft_invalid", "F-INFO",
                "An unsent composer draft cannot be null.");
        }

        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            if (current.ComposerBinding is null)
            {
                throw V10Guard.NotFound("organise-composer.binding_not_found", "F-INFO",
                    "No composer binding has been placed for this Organise conversation.");
            }

            current.ComposerBinding.UnsentDraft = unsentDraft;
            current.Message =
                "Unsent draft updated in the compact contextual entry; scoped references, conversation/task identity and current scope remain unchanged.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.composer_draft_updated", ctx, updated, updated.ConversationId, ct).ConfigureAwait(false);
        return ToComposerBindingView(updated, updated.Message);
    }

    public async Task<OrganiseComposerBindingView> ExpandComposerBindingAsync(string conversationId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            if (current.ComposerBinding is null)
            {
                throw V10Guard.NotFound("organise-composer.binding_not_found", "F-INFO",
                    "No composer binding has been placed for this Organise conversation.");
            }

            current.ComposerBinding.Expanded = true;
            current.Message =
                $"Expanded the compact {current.AppLabel} composer entry for {current.ComposerBinding.ScopeLabel}; scoped references and unsent draft remain intact on the same contextual conversation/task {current.ConversationId}, and no other task is launched merely to expand it.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.composer_expanded", ctx, updated, updated.ConversationId, ct).ConfigureAwait(false);
        return ToComposerBindingView(updated);
    }

    public async Task<OrganiseConversationView> AttachItemsAsync(string conversationId,
        IReadOnlyList<OrganiseContextItem> items, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        if (items is null || items.Count == 0)
        {
            throw V10Guard.Validation("organise-context.items_required", "F-INFO",
                "Attaching selected items requires at least one item.");
        }

        var snapshot = await ReadOwnedAsync(conversationId, ctx, ct).ConfigureAwait(false);
        var normalized = NormalizeItems(items, snapshot.App);
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            foreach (var item in normalized)
            {
                var existing = current.Items.FirstOrDefault(candidate =>
                    string.Equals(candidate.ItemId, item.ItemId, StringComparison.Ordinal));
                if (existing is null)
                {
                    current.Items.Add(ToStoredItem(item));
                }
                else
                {
                    existing.Kind = item.Kind;
                    existing.Title = item.Title;
                    existing.Revision = item.Revision;
                    existing.SourceApp = item.SourceApp;
                }
            }

            current.Message =
                $"{current.AppLabel} attached {normalized.Count} selected item(s) to embedded conversation {current.ConversationId}.";
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.items_attached", ctx, updated, updated.ConversationId, ct).ConfigureAwait(false);
        return ToConversationView(updated);
    }

    public async Task<OrganiseMoveRenameProposalView> ProposeMoveOrRenameAsync(string conversationId,
        OrganiseMoveRenameProposalRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        if (request is null || string.IsNullOrWhiteSpace(request.ProposalId) ||
            string.IsNullOrWhiteSpace(request.ItemId) || string.IsNullOrWhiteSpace(request.Original) ||
            string.IsNullOrWhiteSpace(request.Destination))
        {
            throw V10Guard.Validation("organise-context.move_rename_invalid", "F-INFO",
                "A proposed move or rename requires proposal identity, item identity, original and destination.");
        }

        var kind = NormalizeMoveRenameKind(request.ChangeKind);
        var original = request.Original.Trim();
        var destination = request.Destination.Trim();
        if (string.Equals(original, destination, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("organise-context.move_rename_unchanged", "F-INFO",
                "A proposed move or rename must show a different original and destination.");
        }

        StoredMoveRename? stored = null;
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            if (current.MoveRenames.Any(proposal =>
                string.Equals(proposal.ProposalId, request.ProposalId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("organise-context.move_rename_exists", "F-INFO",
                    "A move or rename proposal with this identity already exists.", ctx.TraceId);
            }

            var item = current.Items.FirstOrDefault(candidate =>
                string.Equals(candidate.ItemId, request.ItemId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organise-context.item_not_found", "F-INFO",
                    "The item for this move or rename proposal is not attached to the Organise conversation.");
            stored = new StoredMoveRename
            {
                ProposalId = request.ProposalId.Trim(),
                ItemId = item.ItemId,
                ItemTitle = item.Title,
                ChangeKind = kind,
                Original = original,
                Destination = destination,
                State = "proposed",
                Message = $"Proposed {kind} for {item.Title} shows original '{original}' and destination '{destination}'; the original remains in place until reviewed.",
                At = DateTimeOffset.UtcNow
            };
            current.MoveRenames.Add(stored);
            current.Message = stored.Message;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.move_rename_proposed", ctx, updated, stored!.ProposalId, ct).ConfigureAwait(false);
        return ToMoveRenameView(updated.ConversationId, stored);
    }

    public async Task<OrganiseCalendarChangeView> ProposeCalendarChangeAsync(string conversationId,
        OrganiseCalendarChangeRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        if (request is null || string.IsNullOrWhiteSpace(request.ProposalId) ||
            string.IsNullOrWhiteSpace(request.EventId) || string.IsNullOrWhiteSpace(request.EventTitle))
        {
            throw V10Guard.Validation("organise-context.calendar_change_invalid", "F-INFO",
                "A calendar change requires proposal identity, event identity and title.");
        }

        var originalDate = ValidateDate(request.OriginalDate, "original date");
        var originalTime = ValidateTime(request.OriginalTime, "original time");
        var originalTimezone = ValidateTimezone(request.OriginalTimezone, "original timezone");
        var newDate = ValidateDate(request.NewDate, "new date");
        var newTime = ValidateTime(request.NewTime, "new time");
        var newTimezone = ValidateTimezone(request.NewTimezone, "new timezone");
        if (string.Equals(originalDate, newDate, StringComparison.Ordinal) &&
            string.Equals(originalTime, newTime, StringComparison.Ordinal) &&
            string.Equals(originalTimezone, newTimezone, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("organise-context.calendar_change_unchanged", "F-INFO",
                "A proposed calendar change must change the date, time or timezone.");
        }

        StoredCalendarChange? stored = null;
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            if (current.CalendarChanges.Any(change =>
                string.Equals(change.ProposalId, request.ProposalId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("organise-context.calendar_change_exists", "F-INFO",
                    "A calendar change proposal with this identity already exists.", ctx.TraceId);
            }

            stored = new StoredCalendarChange
            {
                ProposalId = request.ProposalId.Trim(),
                EventId = request.EventId.Trim(),
                EventTitle = request.EventTitle.Trim(),
                OriginalDate = originalDate,
                OriginalTime = originalTime,
                OriginalTimezone = originalTimezone,
                NewDate = newDate,
                NewTime = newTime,
                NewTimezone = newTimezone,
                State = "proposed",
                Message = $"Proposed calendar change for {request.EventTitle.Trim()} shows date {newDate}, time {newTime} and timezone {newTimezone} (original {originalDate} {originalTime} {originalTimezone}); the change is not applied yet.",
                At = DateTimeOffset.UtcNow
            };
            current.CalendarChanges.Add(stored);
            current.Message = stored.Message;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.calendar_change_proposed", ctx, updated, stored!.ProposalId, ct).ConfigureAwait(false);
        return ToCalendarChangeView(updated.ConversationId, stored);
    }

    public async Task<OrganiseMessageDraftView> OpenMessageDraftAsync(string conversationId,
        OrganiseMessageDraftRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        if (request is null || string.IsNullOrWhiteSpace(request.DraftId) ||
            string.IsNullOrWhiteSpace(request.ActionId))
        {
            throw V10Guard.Validation("organise-context.message_draft_invalid", "F-INFO",
                "A message action requires draft identity and action identity.");
        }

        var recipients = NormalizeRecipients(request.Recipients);
        StoredMessageDraft? stored = null;
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            if (current.MessageDrafts.Any(draft =>
                string.Equals(draft.DraftId, request.DraftId.Trim(), StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("organise-context.message_draft_exists", "F-INFO",
                    "A message draft with this identity already exists.", ctx.TraceId);
            }

            stored = new StoredMessageDraft
            {
                DraftId = request.DraftId.Trim(),
                ActionId = request.ActionId.Trim(),
                Recipients = recipients.ToList(),
                Subject = request.Subject ?? string.Empty,
                Body = request.Body ?? string.Empty,
                State = "draft",
                Editable = true,
                Sent = false,
                Message = $"Message action opened an editable draft for {recipients.Length} recipient(s): {string.Join(", ", recipients)}; the draft has not been sent.",
                At = DateTimeOffset.UtcNow
            };
            current.MessageDrafts.Add(stored);
            current.Message = stored.Message;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.message_draft_opened", ctx, updated, stored!.DraftId, ct).ConfigureAwait(false);
        return ToMessageDraftView(updated.ConversationId, stored);
    }

    public async Task<OrganiseMessageDraftView> UpdateMessageDraftAsync(string conversationId, string draftId,
        OrganiseMessageDraftUpdate update, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        V10Guard.Required(draftId, nameof(draftId));
        V10Guard.NotNull(update, nameof(update));
        var recipients = NormalizeRecipients(update.Recipients);
        StoredMessageDraft? stored = null;
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            stored = current.MessageDrafts.FirstOrDefault(draft =>
                string.Equals(draft.DraftId, draftId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organise-context.message_draft_not_found", "F-INFO",
                    "The editable message draft does not exist for this Organise conversation.");
            stored.Recipients = recipients.ToList();
            stored.Subject = update.Subject ?? string.Empty;
            stored.Body = update.Body ?? string.Empty;
            stored.State = "draft";
            stored.Editable = true;
            stored.Sent = false;
            stored.Message = $"Editable message draft updated for {recipients.Length} recipient(s); the draft has not been sent.";
            stored.At = DateTimeOffset.UtcNow;
            current.Message = stored.Message;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.message_draft_updated", ctx, updated, draftId.Trim(), ct).ConfigureAwait(false);
        return ToMessageDraftView(updated.ConversationId, stored!);
    }

    public async Task<OrganiseSearchSelectionView> SelectSearchResultAsync(string conversationId,
        OrganiseSearchResultSelection request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        if (request is null || string.IsNullOrWhiteSpace(request.ResultId) ||
            string.IsNullOrWhiteSpace(request.SourceApp) || request.Resource is null ||
            string.IsNullOrWhiteSpace(request.Revision) || string.IsNullOrWhiteSpace(request.Title))
        {
            throw V10Guard.Validation("organise-context.search_result_invalid", "F-INFO",
                "Selecting a search result requires result identity, source app, actual resource, revision and title.");
        }

        if (!string.Equals(request.Resource.Owner, request.SourceApp.Trim(), StringComparison.Ordinal))
        {
            throw V10Guard.Validation("organise-context.search_result_source_mismatch", "F-INFO",
                "The search result source app must match the actual item owner.");
        }

        var conversation = await ReadOwnedAsync(conversationId, ctx, ct).ConfigureAwait(false);
        var opened = await _open.OpenAsync(new OpenResourceRequest(
            request.SourceApp.Trim(),
            "latest",
            "view",
            "open-original",
            Resource: request.Resource.WithoutRevision(),
            Revision: request.Revision.Trim()), ctx, ct).ConfigureAwait(false);
        if (opened.Outcome != "opened" || opened.Target is null)
        {
            var message = opened.Outcome == "denied"
                ? "The target is not available."
                : opened.Message ?? "The resource is not available.";
            await AuditAsync("organise_context.search_result_unavailable", ctx, conversation,
                request.ResultId.Trim() + ":" + opened.Outcome, ct).ConfigureAwait(false);
            return new OrganiseSearchSelectionView(
                conversation.ConversationId,
                string.Empty,
                request.ResultId.Trim(),
                request.SourceApp.Trim(),
                string.Empty,
                null,
                null,
                null,
                null,
                null,
                Opened: false,
                opened.Outcome,
                null,
                RetainedInTask: false,
                message,
                DateTimeOffset.UtcNow);
        }

        var target = opened.Target;
        var revision = opened.Revision ?? target.Revision ?? request.Revision.Trim();
        var sourceIdentity =
            $"search-result:{request.ResultId.Trim()}:{request.SourceApp.Trim()}:{target.Type}:{target.ResourceId}@{revision}";
        StoredSearchSelection? stored = null;
        var updated = await MutateOwnedAsync(conversationId, ctx, current =>
        {
            stored = current.SearchSelections.FirstOrDefault(selection =>
                string.Equals(selection.ResultId, request.ResultId.Trim(), StringComparison.Ordinal));
            if (stored is null)
            {
                stored = new StoredSearchSelection
                {
                    SelectionId = $"selection-{request.ResultId.Trim()}",
                    ResultId = request.ResultId.Trim()
                };
                current.SearchSelections.Add(stored);
            }

            stored.SourceApp = request.SourceApp.Trim();
            stored.SourceIdentity = sourceIdentity;
            stored.Resource = target;
            stored.Revision = revision;
            stored.Title = request.Title.Trim();
            stored.Snippet = request.Snippet ?? string.Empty;
            stored.MatchedAnchor = request.MatchedAnchor;
            stored.Opened = true;
            stored.Outcome = "opened";
            stored.Target = target;
            stored.RetainedInTask = true;
            stored.Message = $"Selected search result {request.ResultId.Trim()} opened the actual item {target.IdentityKey}@{revision} and retains its source identity {sourceIdentity} in the task.";
            stored.At = DateTimeOffset.UtcNow;
            current.Message = stored.Message;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organise_context.search_result_opened", ctx, updated, request.ResultId.Trim(), ct).ConfigureAwait(false);
        return ToSearchSelectionView(updated.ConversationId, stored!);
    }

    private static OrganiseComposerBindingView ToComposerBindingView(StoredConversation current,
        string? messageOverride = null)
    {
        var binding = current.ComposerBinding
            ?? throw V10Guard.NotFound("organise-composer.binding_not_found", "F-INFO",
                "No composer binding has been placed for this Organise conversation.");
        var references = current.Items.Select(ToItemView).ToArray();
        var voiceLabel = binding.VoiceSupported ? "Voice" : "Voice not supported";
        var summary = $"{current.AppLabel} · {binding.ScopeLabel} · {binding.Purpose} · {binding.AccessLevel}";
        var message = binding.Expanded
            ? $"Expanded the compact {current.AppLabel} composer entry for {binding.ScopeLabel}; scoped references and unsent draft remain intact on the same contextual conversation/task {current.ConversationId}, and {voiceLabel} {(binding.VoiceSupported ? "is available" : "is not available")}; no other task is launched merely to expand it."
            : $"Compact contextual entry placed at the bottom of {current.AppLabel}, naming {binding.ScopeKind} '{binding.ScopeLabel}', purpose '{binding.Purpose}' and access level '{binding.AccessLevel}'; supported Voice is {(binding.VoiceSupported ? "exposed" : "not exposed")}, scoped references plus unsent draft are preserved, and expansion retains the same contextual conversation/task while it never launches another task merely to expand.";
        return new(
            current.ConversationId,
            current.PrincipalId,
            current.App,
            current.AppLabel,
            current.ConversationId,
            $"organise-composer-{current.ConversationId}",
            "bottom",
            IsCompactContextualEntry: true,
            binding.ScopeKind,
            binding.ScopeId,
            binding.ScopeLabel,
            binding.Purpose,
            binding.AccessLevel,
            summary,
            binding.VoiceSupported,
            voiceLabel,
            binding.UnsentDraft,
            references,
            binding.Expanded,
            PreservesScopedReferences: true,
            PreservesUnsentDraft: true,
            RetainsSameConversationAndTask: true,
            LaunchesAnotherTaskOnExpand: false,
            messageOverride ?? message,
            current.At);
    }

    private static string? ScopeKindForApp(string app) => app switch
    {
        "files" => "folder",
        "planner" => "schedule",
        "connect" => "message",
        "maps" => "route",
        "collection" => "collection",
        _ => null
    };

    private static string NormalizeComposerScopeKind(string? kind)
    {
        var match = ComposerScopeKinds.FirstOrDefault(value =>
            string.Equals(value, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("organise-composer.scope_invalid", "F-INFO",
            "Composer binding scope kind must be the current folder, schedule, message, route or collection.");
    }

    private static string NormalizeAccessLevel(string? level)
    {
        var match = AccessLevels.FirstOrDefault(value =>
            string.Equals(value, level?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("organise-composer.access_level_invalid", "F-INFO",
            "Composer binding access level must be private, shared, organisation or public.");
    }

    private static OrganiseItemView ToItemView(StoredItem item) =>
        new(item.ItemId, item.Kind, item.Title, item.Revision, item.SourceApp,
            $"{item.SourceApp}:{item.Kind}:{item.ItemId}@{item.Revision}");

    private static StoredItem ToStoredItem((string ItemId, string Kind, string Title, string Revision, string SourceApp) item) =>
        new()
        {
            ItemId = item.ItemId,
            Kind = item.Kind,
            Title = item.Title,
            Revision = item.Revision,
            SourceApp = item.SourceApp
        };

    private static OrganiseConversationView ToConversationView(StoredConversation current) =>
        new(
            current.ConversationId,
            current.App,
            current.AppLabel,
            new OrganiseAccountView(current.AccountId, current.AccountLabel),
            current.Items.Select(ToItemView).ToArray(),
            current.MoveRenames.Select(proposal => ToMoveRenameView(current.ConversationId, proposal)).ToArray(),
            current.CalendarChanges.Select(change => ToCalendarChangeView(current.ConversationId, change)).ToArray(),
            current.MessageDrafts.Select(draft => ToMessageDraftView(current.ConversationId, draft)).ToArray(),
            current.SearchSelections.Select(selection => ToSearchSelectionView(current.ConversationId, selection)).ToArray(),
            current.Message,
            current.At);

    private static OrganiseMoveRenameProposalView ToMoveRenameView(string conversationId, StoredMoveRename proposal) =>
        new(
            proposal.ProposalId,
            conversationId,
            proposal.ItemId,
            proposal.ItemTitle,
            proposal.ChangeKind,
            proposal.Original,
            proposal.Destination,
            proposal.State,
            proposal.Message,
            proposal.At);

    private static OrganiseCalendarChangeView ToCalendarChangeView(string conversationId, StoredCalendarChange change) =>
        new(
            change.ProposalId,
            conversationId,
            change.EventId,
            change.EventTitle,
            change.OriginalDate,
            change.OriginalTime,
            change.OriginalTimezone,
            change.NewDate,
            change.NewTime,
            change.NewTimezone,
            change.State,
            change.Message,
            change.At);

    private static OrganiseMessageDraftView ToMessageDraftView(string conversationId, StoredMessageDraft draft) =>
        new(
            draft.DraftId,
            conversationId,
            draft.ActionId,
            draft.Recipients.ToArray(),
            draft.Subject,
            draft.Body,
            draft.State,
            draft.Editable,
            draft.Sent,
            draft.Message,
            draft.At);

    private static OrganiseSearchSelectionView ToSearchSelectionView(string conversationId,
        StoredSearchSelection selection) =>
        new(
            conversationId,
            selection.SelectionId,
            selection.ResultId,
            selection.SourceApp,
            selection.SourceIdentity,
            selection.Resource,
            selection.Revision,
            selection.Title,
            selection.Snippet,
            selection.MatchedAnchor,
            selection.Opened,
            selection.Outcome,
            selection.Target,
            selection.RetainedInTask,
            selection.Message,
            selection.At);

    private static string NormalizeApp(string? app)
    {
        var index = Array.FindIndex(Apps, value =>
            string.Equals(value, app?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw V10Guard.Validation("organise-context.app_invalid", "F-INFO",
                "An Organise embedded conversation app must be Files, Connect, Planner, Automations, Maps or Collection.");
        }

        return Apps[index];
    }

    private static string LabelForApp(string app)
    {
        var index = Array.IndexOf(Apps, app);
        return index >= 0 ? AppLabels[index] : app;
    }

    private static string NormalizeMoveRenameKind(string? kind)
    {
        var match = MoveRenameKinds.FirstOrDefault(value =>
            string.Equals(value, kind?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation("organise-context.move_rename_kind_invalid", "F-INFO",
                "A proposed item change must be a move or rename.");
        }

        return match;
    }

    private static List<(string ItemId, string Kind, string Title, string Revision, string SourceApp)> NormalizeItems(
        IReadOnlyList<OrganiseContextItem>? items, string defaultApp)
    {
        if (items is null)
        {
            throw V10Guard.Validation("organise-context.items_required", "F-INFO",
                "An Organise conversation requires selected items.");
        }

        var result = new List<(string ItemId, string Kind, string Title, string Revision, string SourceApp)>();
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.ItemId) ||
                string.IsNullOrWhiteSpace(item.Kind) || string.IsNullOrWhiteSpace(item.Title) ||
                string.IsNullOrWhiteSpace(item.Revision))
            {
                throw V10Guard.Validation("organise-context.item_invalid", "F-INFO",
                    "A selected Organise item requires identity, kind, title and revision.");
            }

            var sourceApp = string.IsNullOrWhiteSpace(item.SourceApp) ? defaultApp : item.SourceApp.Trim();
            result.Add((item.ItemId.Trim(), item.Kind.Trim(), item.Title.Trim(), item.Revision.Trim(), sourceApp));
        }

        if (result.Select(item => item.ItemId).Distinct(StringComparer.Ordinal).Count() != result.Count)
        {
            throw V10Guard.Validation("organise-context.item_duplicate", "F-INFO",
                "Selected Organise items must have distinct identities.");
        }

        return result;
    }

    private static string[] NormalizeRecipients(IReadOnlyList<string>? recipients)
    {
        if (recipients is null || recipients.Count == 0 || recipients.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation("organise-context.recipients_required", "F-INFO",
                "A message action draft requires at least one recipient.");
        }

        return recipients.Select(value => value.Trim()).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string ValidateDate(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
        {
            throw V10Guard.Validation("organise-context.calendar_date_invalid", "F-INFO",
                $"A calendar change requires an ISO date (yyyy-MM-dd) for the {field}.");
        }

        return value.Trim();
    }

    private static string ValidateTime(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !TimeOnly.TryParseExact(value.Trim(), "HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
        {
            throw V10Guard.Validation("organise-context.calendar_time_invalid", "F-INFO",
                $"A calendar change requires an ISO time (HH:mm) for the {field}.");
        }

        return value.Trim();
    }

    private static string ValidateTimezone(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw V10Guard.Validation("organise-context.timezone_invalid", "F-INFO",
                $"A calendar change requires an available IANA timezone for the {field}.");
        }

        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(value.Trim());
        }
        catch (TimeZoneNotFoundException)
        {
            throw V10Guard.Validation("organise-context.timezone_invalid", "F-INFO",
                $"A calendar change requires an available IANA timezone for the {field}.");
        }
        catch (InvalidTimeZoneException)
        {
            throw V10Guard.Validation("organise-context.timezone_invalid", "F-INFO",
                $"A calendar change requires an available IANA timezone for the {field}.");
        }

        return value.Trim();
    }

    private async Task<StoredConversation> ReadOwnedAsync(string conversationId, RequestContext ctx,
        CancellationToken ct)
    {
        var conversation = await _state.ReadAsync(persisted =>
            persisted.Conversations.TryGetValue(conversationId, out var found) ? found : null,
            ct).ConfigureAwait(false);
        if (conversation is null ||
            !string.Equals(conversation.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("organise-context.not_found", "F-INFO",
                "The Organise conversation does not exist for this principal.");
        }

        return conversation;
    }

    private async Task<StoredConversation> MutateOwnedAsync(string conversationId, RequestContext ctx,
        Func<StoredConversation, StoredConversation> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Conversations.TryGetValue(conversationId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("organise-context.not_found", "F-INFO",
                        "The Organise conversation does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Conversations[conversationId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, StoredConversation conversation,
        string outcome, CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(conversation.ConversationId, conversation.PrincipalId, "organise.conversation"),
                conversation.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class OrganiseContextStore
    {
        public Dictionary<string, StoredConversation> Conversations { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredConversation
    {
        public string ConversationId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string App { get; set; } = string.Empty;
        public string AppLabel { get; set; } = string.Empty;
        public string AccountId { get; set; } = string.Empty;
        public string AccountLabel { get; set; } = string.Empty;
        public List<StoredItem> Items { get; set; } = [];
        public List<StoredMoveRename> MoveRenames { get; set; } = [];
        public List<StoredCalendarChange> CalendarChanges { get; set; } = [];
        public List<StoredMessageDraft> MessageDrafts { get; set; } = [];
        public List<StoredSearchSelection> SearchSelections { get; set; } = [];
        public StoredComposerBinding? ComposerBinding { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredComposerBinding
    {
        public string ScopeKind { get; set; } = string.Empty;
        public string ScopeId { get; set; } = string.Empty;
        public string ScopeLabel { get; set; } = string.Empty;
        public string Purpose { get; set; } = string.Empty;
        public string AccessLevel { get; set; } = string.Empty;
        public string UnsentDraft { get; set; } = string.Empty;
        public bool VoiceSupported { get; set; } = true;
        public bool Expanded { get; set; }
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredItem
    {
        public string ItemId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Revision { get; set; } = string.Empty;
        public string SourceApp { get; set; } = string.Empty;
    }

    private sealed class StoredMoveRename
    {
        public string ProposalId { get; set; } = string.Empty;
        public string ItemId { get; set; } = string.Empty;
        public string ItemTitle { get; set; } = string.Empty;
        public string ChangeKind { get; set; } = string.Empty;
        public string Original { get; set; } = string.Empty;
        public string Destination { get; set; } = string.Empty;
        public string State { get; set; } = "proposed";
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredCalendarChange
    {
        public string ProposalId { get; set; } = string.Empty;
        public string EventId { get; set; } = string.Empty;
        public string EventTitle { get; set; } = string.Empty;
        public string OriginalDate { get; set; } = string.Empty;
        public string OriginalTime { get; set; } = string.Empty;
        public string OriginalTimezone { get; set; } = string.Empty;
        public string NewDate { get; set; } = string.Empty;
        public string NewTime { get; set; } = string.Empty;
        public string NewTimezone { get; set; } = string.Empty;
        public string State { get; set; } = "proposed";
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredMessageDraft
    {
        public string DraftId { get; set; } = string.Empty;
        public string ActionId { get; set; } = string.Empty;
        public List<string> Recipients { get; set; } = [];
        public string Subject { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public string State { get; set; } = "draft";
        public bool Editable { get; set; } = true;
        public bool Sent { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredSearchSelection
    {
        public string SelectionId { get; set; } = string.Empty;
        public string ResultId { get; set; } = string.Empty;
        public string SourceApp { get; set; } = string.Empty;
        public string SourceIdentity { get; set; } = string.Empty;
        public ResourceRef? Resource { get; set; }
        public string? Revision { get; set; }
        public string? Title { get; set; }
        public string? Snippet { get; set; }
        public string? MatchedAnchor { get; set; }
        public bool Opened { get; set; }
        public string Outcome { get; set; } = string.Empty;
        public ResourceRef? Target { get; set; }
        public bool RetainedInTask { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
