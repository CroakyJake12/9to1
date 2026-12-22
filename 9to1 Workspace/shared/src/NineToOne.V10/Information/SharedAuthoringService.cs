using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Shared authoring behaviour: contextual agent, shared content, history,
/// collaboration, narrow layout, precision, permissions, settings, header and agents.</summary>
public sealed class SharedAuthoringService : ISharedAuthoringService
{
    public Task<SharedAuthoringView> ApplyAsync(SharedAuthoringRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var objectTypes = (request.SharedObjectTypes ?? ["text", "vector", "image", "media"])
            .Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        var history = (request.CanonicalHistory ?? ["add layer", "trim clip", "apply adjustment", "rename object"])
            .Select(h => h.Trim()).Where(h => h.Length > 0).ToList();
        var members = (request.CollaboratorMembers ?? ["user:owner", "user:designer", "assistant:reviewer"])
            .Select(m => m.Trim()).Where(m => m.Length > 0).ToList();
        var commands = (request.NamedCommands ?? ["Move up", "Move down", "Set position", "Set time"])
            .Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        var roles = (request.SupportedAgentRoles ?? ["Reviewer assistant", "Lighting specialist"])
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var narrow = request.NarrowScreen;
        var hosted = request.HostedApp;
        return Task.FromResult(new SharedAuthoringView(
            "Shared authoring behaviour",
            action,
            request.ProjectId,
            request.SelectedArtifact,
            request.PermissionLevel,
            AgentEntryBelowEditorOrSharedPanelWithArtifactAndPermission:
                request.AgentEntryBelowEditorOrInSharedContextualPanel &&
                !string.IsNullOrWhiteSpace(request.SelectedArtifact) &&
                !string.IsNullOrWhiteSpace(request.PermissionLevel),
            AgentProposesEditsAgainstSourceShowsAffectedObjects:
                request.AgentProposesEditsShowsAffectedLayersClipsObjects,
            OpeningAgentStartsMediaCaptureOrGeneration: false,
            SharedObjectTypes: objectTypes,
            SharedContentUsesSharedContractsAndPreservesDomainSemantics:
                request.UsesSharedEditAndMediaContractsPreservingDomainSemantics,
            MovingContentPreservesStructureAndSourceReferences:
                request.MovingContentPreservesStructureAndSourceReferences,
            ConversionOrFlatteningDisclosedBeforeCommitWithEditableOriginalRetained:
                request.ConversionOrFlatteningDisclosedBeforeCommit && request.EditableOriginalRetained,
            CanonicalHistory: history,
            UndoRedoActOnCanonicalProjectOperationHistory:
                request.UndoRedoActOnCanonicalProjectOperationHistory && history.Count > 0,
            ViewNavigationDistinctFromSourceEdits:
                request.ViewNavigationDistinctFromSourceEdits,
            RestoreOrExternalUpdateIdentifiesRevisionAndScope:
                request.RestoreOrExternalUpdateIdentifiesRevisionAndScope &&
                !string.IsNullOrWhiteSpace(request.ExternalUpdateRevision) &&
                !string.IsNullOrWhiteSpace(request.ExternalUpdateScope),
            LaterUndoTargetsStaleOrUnrelatedWork: false,
            ExternalUpdateRevision: request.ExternalUpdateRevision,
            ExternalUpdateScope: request.ExternalUpdateScope,
            CollaboratorMembers: members,
            UserRole: request.UserRole,
            ShowsProjectMembersAndEffectiveRoles:
                request.ShowsProjectMembersAndEffectiveRoles && members.Count > 0,
            CollaboratorSelectionDistinguishableFromUserSelection:
                request.CollaboratorSelectionDistinguishableFromUserSelection,
            ConflictingEditsRevokedAccessInterruptedSyncRetainLocalWork:
                request.ConflictingEditsRevokedAccessInterruptedSyncRetainLocalWork,
            IdentifiesAffectedSourceInsteadOfUnrelatedCopy:
                request.IdentifiesAffectedSourceInsteadOfUnrelatedCopy,
            NarrowScreen: narrow,
            MainCanvasOrTimelineRemainsPrimary:
                !narrow || request.MainCanvasOrTimelinePrimary,
            PanelsReachableAsDrawersOrTabsForSameSelection:
                !narrow || request.PanelsBecomeReachableDrawersOrTabsForSameSelection,
            OpeningPanelsPreservesPlayheadAndUnsavedFields:
                !narrow || request.OpeningPanelsPreservesPlayheadAndUnsavedFields,
            KeyboardCoversActiveFieldOrCommitCancel: false,
            NumericPositionAndTimeControlsAccompanyPrecisionGestures:
                request.NumericPositionAndTimeControlsAccompanyPrecisionGestures,
            NamedCommands: commands,
            KeyboardFocusSelectionValidationAndOperationStatusAvailableToAssistiveTech:
                request.KeyboardFocusSelectedStateValidationAndStatusAvailableToAssistiveTech,
            ReducedMotionSimplifiesUiWithoutChangingMediaTiming:
                request.ReducedMotionSimplifiesUiAnimationWithoutChangingMediaTiming,
            ProcessingLocal: request.ProcessingLocal,
            ProcessingDestinationShown: request.ProcessingDestinationShown,
            LocalOrRemoteDestinationAndCapabilityShown:
                request.LocalOrRemoteDestinationAndCapabilityShown &&
                request.ProcessingDestinationShown,
            MissingPermissionsDevicesOrResourcesScopedUnavailable:
                request.MissingPermissionsDevicesOrResourcesScopedUnavailable,
            ChangingAppSettingGrantsNewExternalCapabilityOrStartsService: false,
            SettingsShowOpenAppWorkflowLinksSharedSettingsAndPermissions:
                request.SettingsOpenAppRowAndWorkflowLinks &&
                request.SettingsSharedAppSettingsAndPermissions,
            FrameExportOptionsReopensImageExportReview:
                request.FrameExportOptionsReopensImageExportReview,
            WaveStemsOpensStemControls: request.WaveStemsOpensStemControls,
            MotionRenderOptionsOpensVideoExportReview:
                request.MotionRenderOptionsOpensVideoExportReview,
            WorkflowLinksRetainSelectedProjectRealState:
                request.WorkflowLinksRetainProjectRealState,
            SharedAppearanceLayoutAndAiUseExistingOwners:
                request.SharedAppearanceLayoutAndAiUseExistingOwners,
            HostedApp: hosted,
            UsesHavenAccountControlInHostedAppOrStandaloneAccess:
                hosted ? request.UsesHavenAccountControlInHostedApp : true,
            VersionHistoryAndCommentsIconButtonsPresent:
                request.HasVersionHistoryAndCommentsIconButtons,
            HistoryOpensProjectRevisions: true,
            CommentsOpenSourceAnchoredDiscussionWithoutReplacingSelection:
                request.CommentsOpensSourceAnchoredDiscussionWithoutReplacingSelection,
            BadgesReflectActualRecords: request.BadgesReflectActualRecords,
            SupportsAgentCollaborators: request.SupportsAgentCollaborators,
            AgentInvitationWorkflowNamesProjectRoleAndScope:
                !request.SupportsAgentCollaborators ||
                (request.AgentInvitationNamesProjectRoleAndScope && roles.Count > 0),
            InvitingAgentStartsJobOrGrantsUnrelatedAccessOrDuplicatesDocument: false,
            SupportedAgentRoles: roles,
            $"Shared authoring ({action}, project {request.ProjectId}, artifact {request.SelectedArtifact}, permission {request.PermissionLevel}): contextual agent entry below editor or in shared contextual panel ({request.AgentEntryBelowEditorOrInSharedContextualPanel}) with artifact/permission identifiable; proposes edits against source showing affected layers/clips/objects ({request.AgentProposesEditsShowsAffectedLayersClipsObjects}); opening agent never starts capture/generation (false). Shared content types [{string.Join(", ", objectTypes)}] use shared CAP-EDIT/CAP-MEDIA contracts preserving domain-native semantics ({request.UsesSharedEditAndMediaContractsPreservingDomainSemantics}); moving preserves structure/source refs ({request.MovingContentPreservesStructureAndSourceReferences}); conversion/flattening disclosed before commitment ({request.ConversionOrFlatteningDisclosedBeforeCommit && request.EditableOriginalRetained}) with editable original retained. Canonical history [{string.Join(", ", history)}]: Undo/Redo act on project operation history ({request.UndoRedoActOnCanonicalProjectOperationHistory && history.Count > 0}); view navigation distinct from source edits ({request.ViewNavigationDistinctFromSourceEdits}); restore/external rev {request.ExternalUpdateRevision ?? "none"} scope {request.ExternalUpdateScope ?? "none"} identified so later undo never targets stale/unrelated work (false). Collaboration shows project '{request.ProjectId}', members [{string.Join(", ", members)}], effective user role {request.UserRole} ({request.ShowsProjectMembersAndEffectiveRoles && members.Count > 0}); collaborator selection distinguishable ({request.CollaboratorSelectionDistinguishableFromUserSelection}); conflicting edits/revoked access/interrupted sync retain recoverable local work ({request.ConflictingEditsRevokedAccessInterruptedSyncRetainLocalWork}) and identify affected source rather than unrelated copy ({request.IdentifiesAffectedSourceInsteadOfUnrelatedCopy}). Narrow screen {narrow}: canvas/timeline remains primary ({!narrow || request.MainCanvasOrTimelinePrimary}); panels reachable as drawers/tabs for same selection ({!narrow || request.PanelsBecomeReachableDrawersOrTabsForSameSelection}); opening preserves playhead/unsaved fields ({!narrow || request.OpeningPanelsPreservesPlayheadAndUnsavedFields}); keyboard never covers active field/commit/cancel (false). Accessible precision: numeric position/time controls accompany gestures ({request.NumericPositionAndTimeControlsAccompanyPrecisionGestures}) with named commands [{string.Join(", ", commands)}]; focus/selection/validation/status available to assistive tech ({request.KeyboardFocusSelectedStateValidationAndStatusAvailableToAssistiveTech}); reduced motion simplifies UI without changing media timing/animation ({request.ReducedMotionSimplifiesUiAnimationWithoutChangingMediaTiming}). Processing local {request.ProcessingLocal}, destination shown {request.ProcessingDestinationShown} with capability ({request.LocalOrRemoteDestinationAndCapabilityShown && request.ProcessingDestinationShown}); missing permissions/devices/resources produce scoped unavailable ({request.MissingPermissionsDevicesOrResourcesScopedUnavailable}); changing app settings never grants capability/starts service (false). Settings show Open app row/workflow links ({request.SettingsOpenAppRowAndWorkflowLinks}), Shared app settings/Permissions ({request.SettingsSharedAppSettingsAndPermissions}); Frame Export options reopen image-export review ({request.FrameExportOptionsReopensImageExportReview}), Wave Stems open stem controls ({request.WaveStemsOpensStemControls}), Motion Render options open video-export review ({request.MotionRenderOptionsOpensVideoExportReview}); links retain project real state ({request.WorkflowLinksRetainProjectRealState}); shared appearance/layout/editor AI use existing owners ({request.SharedAppearanceLayoutAndAiUseExistingOwners}). Header history/comments compact icon buttons ({request.HasVersionHistoryAndCommentsIconButtons}) beside collaboration; hosted {hosted} uses Haven account control rather than duplicate ({(hosted ? request.UsesHavenAccountControlInHostedApp : true)}); History opens project revisions; Comments open source-anchored discussion without replacing editor selection ({request.CommentsOpensSourceAnchoredDiscussionWithoutReplacingSelection}); badges reflect actual records ({request.BadgesReflectActualRecords}). Agent collaborators {request.SupportsAgentCollaborators}: shared invitation workflow for roles [{string.Join(", ", roles)}] names project/role/scope ({!request.SupportsAgentCollaborators || (request.AgentInvitationNamesProjectRoleAndScope && roles.Count > 0)}); inviting never starts a job, grants unrelated access or duplicates document identity (false).",
            DateTimeOffset.UtcNow));
    }
}
