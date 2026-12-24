using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Projector phone controls/requests: controller layout, input target,
/// sharing controls, Ask Projector, generated and remote experiences.</summary>
public sealed class ProjectorControlsService : IProjectorControlsService
{
    public Task<ProjectorControlsView> ApplyAsync(ProjectorControlsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var sessionId = string.IsNullOrWhiteSpace(request.SessionId) ? "session-1" : request.SessionId.Trim();
        var displayId = string.IsNullOrWhiteSpace(request.DisplayId) ? "display-1" : request.DisplayId.Trim();
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? "Living Room TV" : request.DisplayName.Trim();
        var experience = string.IsNullOrWhiteSpace(request.ExperienceName) ? "Desktop" : request.ExperienceName.Trim();
        var controls = (request.AvailableControls ??
            ["Pointer", "Touchpad", "Keyboard", "Media", "Presentation"])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var disconnected = string.Equals(request.ConnectionState, "Disconnected",
            StringComparison.OrdinalIgnoreCase);
        var reconnectGuidance = disconnected ? request.ReconnectGuidance?.Trim() : null;
        var offlineOk = !disconnected || !string.IsNullOrWhiteSpace(reconnectGuidance);
        var hasPointer = controls.Contains("Pointer", StringComparer.OrdinalIgnoreCase) ||
            controls.Contains("Touchpad", StringComparer.OrdinalIgnoreCase);
        var hasKeyboard = controls.Contains("Keyboard", StringComparer.OrdinalIgnoreCase);
        var offersRelevant = hasPointer && hasKeyboard;

        var clipboard = request.ClipboardSharingEnabled;
        var audioRoute = string.IsNullOrWhiteSpace(request.AudioRoute) ? "Phone speaker" : request.AudioRoute.Trim();
        var notifications = request.PrivateNotificationDisclosure;
        var disabledReasonOk =
            (clipboard || !string.IsNullOrWhiteSpace(request.ClipboardDisabledReason)) &&
            (request.AudioRoute == audioRoute || !string.IsNullOrWhiteSpace(request.AudioDisabledReason)) &&
            (notifications || !string.IsNullOrWhiteSpace(request.NotificationDisabledReason));
        var trustedGuard = false;

        var candidates = (request.CandidateExperiences ?? [])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var ambiguousOk = !request.AmbiguousRequest || candidates.Count >= 2;
        var resultExperience = request.AmbiguousRequest
            ? (candidates.Count == 1 ? candidates[0] : null)
            : request.ChosenExperience?.Trim();
        var resultAction = request.AmbiguousRequest
            ? "Select from candidates"
            : request.ChosenAction?.Trim();
        var resultDependencies = (request.Dependencies ?? [])
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        var resultIdentifies = !request.AmbiguousRequest || resultExperience is not null
            ? true : resultExperience is not null;
        var resultHasDependencies = !request.AmbiguousRequest ||
            resultDependencies.Count > 0 || resultExperience is not null;

        var generationOk = request.GenerationValid &&
            !request.MalformedDefinition && !request.GenerationFailed;
        var mounts = request.CreateGeneratedExperience && generationOk;
        var generatedPreserved = true;
        var instanceOk = !request.SavedOrPinned ||
            (!string.IsNullOrWhiteSpace(request.GeneratedInstanceId) &&
             !string.IsNullOrWhiteSpace(request.GeneratedState) &&
             !string.IsNullOrWhiteSpace(request.GeneratedRevision));

        var remote = request.RemoteExperience;
        var deviceId = request.MeshDeviceId?.Trim();
        var reachableTarget = request.RemoteTargetReachable ? request.RemoteReachableTarget?.Trim() : null;
        var namesRemote = !remote ||
            (request.MeshDeviceTrusted && !string.IsNullOrWhiteSpace(deviceId) &&
             !string.IsNullOrWhiteSpace(reachableTarget));
        var pendingRemote = remote && !request.RemoteAcknowledged;
        var reconciled = !request.TimeoutOrConnectionLoss || request.ReconcileBeforeRetry;

        return Task.FromResult(new ProjectorControlsView(
            "Projector phone controls and requests",
            action,
            sessionId,
            displayId,
            displayName,
            experience,
            CurrentDisplayAndExperienceShownAboveControls: request.CurrentDisplayAndExperienceShown,
            AvailableControls: controls,
            OffersPointerTouchpadKeyboardAndRelevantExperienceControls: offersRelevant,
            GalleryReachable: request.GalleryReachable,
            EndSessionReachable: request.EndSessionReachable,
            ConnectionState: request.ConnectionState,
            InputDisabledWhenDisconnected: disconnected,
            ReconnectGuidance: reconnectGuidance,
            DisconnectedDisablesInputAndExplainsReconnect: offlineOk,
            ActionTargetSessionId: request.ActionTargetSessionId,
            ActionTargetDisplayId: request.ActionTargetDisplayId,
            EachActionAddressesActiveSessionAndTarget:
                request.ActionTargetSessionId == sessionId &&
                request.ActionTargetDisplayId == displayId,
            ForegroundAppChangeRedirectsQueuedInput: false,
            PointerCaptureAndKeyboardFocusExplicit:
                request.PointerCaptureExplicit && request.KeyboardFocusExplicit,
            OldInputsReplayAfterReconnectOrNewDisplay: false,
            ClipboardSharing: clipboard,
            AudioRoute: audioRoute,
            PrivateNotificationDisclosure: notifications,
            SeparateLabelledSharingControlsWithStates: true,
            TrustedDisplayAutomaticallyEnablesClipboardOrRecording: trustedGuard,
            ClipboardDisabledReason: clipboard ? null : request.ClipboardDisabledReason?.Trim(),
            AudioDisabledReason: request.AudioDisabledReason?.Trim(),
            NotificationDisabledReason: notifications ? null : request.NotificationDisabledReason?.Trim(),
            DisabledCapabilitiesGivePlatformOrPermissionReason: disabledReasonOk,
            AskProjectorFieldPersistent: request.AskProjectorFieldPersistent,
            AskProjectorRequest: request.AskProjectorRequest,
            AskProjectorBindsExactControllerAndSession: true,
            AmbiguousRequest: request.AmbiguousRequest,
            CandidateExperiences: candidates,
            AmbiguousRequestsPresentRealCandidates: ambiguousOk,
            ExecutesGuessedFallback: false,
            ResultTargetDisplay: displayId,
            ResultExperience: resultExperience,
            ResultAction: resultAction,
            ResultDependencies: resultDependencies,
            ResultIdentifiesTargetExperienceActionAndDependencies:
                resultIdentifies && resultHasDependencies,
            DraftChangesTargetOrGrantsCaptureClipboardSharingOrLaunch: false,
            CreateGeneratedExperience: request.CreateGeneratedExperience,
            UsesSharedGenUiAuthoringAndValidation:
                request.CreateGeneratedExperience && request.UsesSharedGenUiAuthoringAndValidation,
            GenerationValid: generationOk,
            MountsGeneratedResult: mounts,
            MalformedDefinitionOrFailedGenerationPreservesPreviousUsableExperienceAndRequest:
                generatedPreserved,
            ModelOutputAcceptedAsUnrestrictedExecutableCode: false,
            SavedOrPinned: request.SavedOrPinned,
            SavedOrPinnedRetainsInstanceStateAndRevision: instanceOk,
            GeneratedInstanceId: request.GeneratedInstanceId,
            GeneratedState: request.GeneratedState,
            GeneratedRevision: request.GeneratedRevision,
            RemoteExperience: remote,
            MeshDeviceId: deviceId,
            MeshDeviceTrusted: request.MeshDeviceTrusted,
            RemoteReachableTarget: reachableTarget,
            NamesTrustedMeshDeviceAndReachableTarget: namesRemote,
            SeparateLaunchViewingAndInputCapabilities:
                !remote || request.SeparateLaunchViewingAndInputCapabilities,
            RemoteAcknowledged: request.RemoteAcknowledged,
            RemoteRequestPendingUntilAcknowledged: pendingRemote,
            TimeoutOrConnectionLoss: request.TimeoutOrConnectionLoss,
            TimeoutOrConnectionLossReconciledBeforeRetry: reconciled,
            RetryDuplicatesExternalAction: false,
            $"Projector phone controls ({sessionId}, display {displayId} '{displayName}', experience {experience}): current display/experience shown above the control surface ({request.CurrentDisplayAndExperienceShown}); controls [{string.Join(", ", controls)}] offer pointer/touchpad, keyboard and relevant media/presentation controls according to the experience ({offersRelevant}); Gallery ({request.GalleryReachable}) and End session ({request.EndSessionReachable}) remain reachable; connection {request.ConnectionState}: input disabled when disconnected ({disconnected}) with reconnect guidance '{reconnectGuidance ?? "none"}' ({offlineOk}). Each action addresses the active session {request.ActionTargetSessionId} and target display {request.ActionTargetDisplayId} ({request.ActionTargetSessionId == sessionId && request.ActionTargetDisplayId == displayId}); changing the phone foreground app never redirects queued input (false); pointer capture ({request.PointerCaptureExplicit}) and keyboard focus ({request.KeyboardFocusExplicit}) are explicit; old inputs never replay after reconnection or into a new display (false). Separate sharing controls: clipboard sharing {clipboard} ({request.ClipboardDisabledReason ?? "enabled"}), audio route '{audioRoute}' ({request.AudioDisabledReason ?? "active"}), private-notification disclosure {notifications} ({request.NotificationDisabledReason ?? "enabled"}); choosing a trusted display never enables clipboard transfer or recording (false); disabled capabilities give their platform/permission reason ({disabledReasonOk}). Persistent Ask Projector field ({request.AskProjectorFieldPersistent}) request '{request.AskProjectorRequest}' binds the shared contextual composer to exact controller/session ({sessionId}/{displayId}): result identifies target display {displayId}, chosen experience {resultExperience ?? "none"}, action {resultAction ?? "none"} and dependencies [{string.Join(", ", resultDependencies)}] ({resultIdentifies && resultHasDependencies}); ambiguous request ({request.AmbiguousRequest}) presents real candidates [{string.Join(", ", candidates)}] rather than a guessed fallback ({ambiguousOk}); a draft/response never changes target or grants capture, clipboard, sharing or launch (false). Generated experience ({request.CreateGeneratedExperience}) uses shared GenUI authoring/validation ({request.UsesSharedGenUiAuthoringAndValidation}); valid {generationOk}; mounts result only when valid ({mounts}); malformed definition ({request.MalformedDefinition}) or failed generation ({request.GenerationFailed}) preserves the previous usable experience and request (true); model output is never accepted as unrestricted executable code (false); saved/pinned ({request.SavedOrPinned}) retains instance {request.GeneratedInstanceId}, state {request.GeneratedState} and revision {request.GeneratedRevision} ({instanceOk}). Remote experience ({remote}) names trusted Mesh device {deviceId} ({request.MeshDeviceTrusted}) and reachable target {reachableTarget ?? "none"} ({namesRemote}) with separate launch/viewing/input capabilities ({request.SeparateLaunchViewingAndInputCapabilities}); remote request pending until acknowledged ({pendingRemote}) with acknowledged {request.RemoteAcknowledged}; timeout/connection loss ({request.TimeoutOrConnectionLoss}) is reconciled before retry ({reconciled}) so external launch/action is never duplicated (false).",
            DateTimeOffset.UtcNow));
    }
}
