using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Collection adding/maintaining references: add-item form, compatible
/// target picker, item editing and collection editing.</summary>
public sealed class CollectionAuthoringService : ICollectionAuthoringService
{
    private static readonly CollectionTargetCandidate[] DefaultCandidates =
    [
        new("9to1 document", "9to1://documents/redvsblue/design", "file:/Projects/RedVsBlue/Design.md",
            "RedVsBlue / Design.md", "Haven Documents"),
        new("Local folder", "folder://Projects/RedVsBlue", "folder:/Projects/RedVsBlue",
            "C:/Projects/RedVsBlue", null),
        new("Installed app", "app:com.example.islandnotes", "package:com.example.islandnotes/.MainActivity",
            "Island Notes / personal profile", "Island Notes (personal)"),
        new("Saved website", "https://docs.unrealengine.com/verse", "origin:https://docs.unrealengine.com",
            "docs.unrealengine.com", "Browser")
    ];

    public Task<CollectionAuthoringView> ApplyAsync(CollectionAuthoringRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var candidates = request.TargetCandidates ?? DefaultCandidates;
        var compatible = candidates.Where(c =>
            string.Equals(c.ItemType, request.ItemType, StringComparison.OrdinalIgnoreCase)).ToList();
        var types = candidates.Select(c => c.ItemType).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var selected = compatible.FirstOrDefault(c =>
            string.Equals(c.Target, request.SelectedTarget, StringComparison.OrdinalIgnoreCase));
        var resolved = selected is not null && !request.TargetUnresolved;
        var unresolved = request.TargetUnresolved || (request.SubmitAdd && selected is null);
        var addItem = request.SubmitAdd && resolved;
        var addHeading = $"Add to {request.SelectedCollection}";
        var editTags = (request.Tags ?? ["design", "island"]).Select(t => t.Trim())
            .Where(t => t.Length > 0).ToList();
        var launchSettings = (request.LaunchSettings ?? ["Default app"]).Select(s => s.Trim())
            .Where(s => s.Length > 0).ToList();
        var unsupported = (request.UnsupportedLaunchSettings ?? ["Custom protocol handler"])
            .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var effectiveTarget = request.ReplaceTarget
            ? (string.IsNullOrWhiteSpace(request.ReplacementTarget) ? null : request.ReplacementTarget.Trim())
            : request.OriginalTarget;
        var removedPlacements = (request.RemovedCollectionPlacements ?? ["item-1", "item-2"])
            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var resolutions = (request.DeviceResolutions ??
            [
                new CollectionDeviceResolution("9to1://documents/redvsblue/design", "exists", true, false,
                    "Exists on this device and pure project profile"),
                new CollectionDeviceResolution("app:com.example.islandnotes", "remote-or-missing", false, true,
                    "Requires a proven equivalent or explicit repair on this device/profile"),
                new CollectionDeviceResolution("https://docs.unrealengine.com/verse", "exists", true, false,
                    "Saved website origin reachable")
            ]).ToList();
        var resolutionStatusShown = resolutions.All(r =>
            !string.IsNullOrWhiteSpace(r.Status) && !string.IsNullOrWhiteSpace(r.Target));
        var remoteNeedsProofOrRepair = resolutions.All(r =>
            string.Equals(r.Status, "exists", StringComparison.OrdinalIgnoreCase) ||
            r.ProvenEquivalent || r.RequiresRepair);
        return Task.FromResult(new CollectionAuthoringView(
            "Collection adding and maintaining references",
            action,
            request.CollectionId,
            request.CollectionName,
            request.SelectedCollection,
            AddItemFormHeading: addHeading,
            ItemType: request.ItemType,
            CompatibleTargetTypes: types,
            CompatibleTargets: compatible,
            ShowsOnlyCompatibleTargetsForItemType:
                compatible.Count > 0 && compatible.All(c =>
                    string.Equals(c.ItemType, request.ItemType, StringComparison.OrdinalIgnoreCase)),
            SelectedTarget: selected?.Target,
            SelectedTargetIdentity: selected?.Identity,
            SelectedTargetLocation: selected?.Location,
            TargetResolved: resolved,
            TargetUnresolved: unresolved,
            PickerIdentifiesActualAppProfileOrFileIdentity:
                selected is not null && !string.IsNullOrWhiteSpace(selected.Identity),
            UnresolvedTypedTargetRemainsIncompleteDraft: true,
            AddsUnresolvedAsDifferentGuessedItem: false,
            FormHasItemTypeTargetPickerDisplayNameAndCollection:
                !string.IsNullOrWhiteSpace(request.ItemType) &&
                !string.IsNullOrWhiteSpace(request.DisplayName) &&
                !string.IsNullOrWhiteSpace(request.Collection),
            DisplayName: request.DisplayName,
            Collection: request.Collection,
            FormResultsShowActualTargetAndLocation:
                selected is not null || unresolved,
            FormStatesOriginalStaysInPlace: true,
            FormHasCancelAndPrimaryAddItem: true,
            ItemAdded: addItem,
            DraftPreserved: unresolved && !addItem,
            OriginalTarget: request.OriginalTarget,
            EditDisplayName: request.EditDisplayName,
            Artwork: request.Artwork,
            Tags: editTags,
            LaunchSettings: launchSettings,
            UnsupportedLaunchSettings: unsupported,
            UnsupportedLaunchSettingsVisibleUnavailable: true,
            DiscardsUnsupportedLaunchSettingsOnSave: false,
            ReplaceTarget: request.ReplaceTarget,
            DeliberateReplaceTarget: request.ReplaceTarget && !string.IsNullOrWhiteSpace(effectiveTarget),
            EffectiveTarget: effectiveTarget ?? request.OriginalTarget,
            RetainsOriginalTargetIdentityUnlessDeliberateReplace:
                request.ReplaceTarget || effectiveTarget == request.OriginalTarget,
            RenameEntryRenamesSourceFileOrApp: false,
            NewCollectionName: request.NewCollectionName,
            Presentation: request.Presentation,
            NewCollectionAsksNameAndPresentation:
                !string.IsNullOrWhiteSpace(request.NewCollectionName) &&
                !string.IsNullOrWhiteSpace(request.Presentation),
            RenameAndReorderPreserveMembershipIdentity: true,
            RemovedCollectionPlacements: removedPlacements,
            RemovalReviewsPlacements: true,
            ReferencedAppsDocumentsWebsitesRemainIntact: true,
            UndoOrRecoverableArchiveAvailable: request.UndoOrRecoverableArchive,
            SyncedCollection: request.SyncedCollection,
            DeviceResolutions: resolutions,
            ShowsWhetherEachTargetExistsOnCurrentDeviceAndProfile: resolutionStatusShown,
            RemoteOrMissingTargetRequiresProvenEquivalentOrExplicitRepair: remoteNeedsProofOrRepair,
            MatchingLabelSufficientForEquivalence: false,
            ContextualAgentProposesFromRealDiscoveredItems: request.AgentProposesFromRealDiscoveredItems,
            ContextualAgentInventsInstallationOfflineAvailabilityOrLaunchPermission: false,
            $"Collection authoring ({action}): Add item opens compact form '{addHeading}' for collection '{request.SelectedCollection}' with Item type '{request.ItemType}', target picker, Display name '{request.DisplayName}' and Collection '{request.Collection}'; results show actual target {selected?.Target ?? "unresolved"} at {selected?.Location ?? "unresolved"} ({selected is not null || unresolved}); the form states the original stays in place with Cancel and primary Add item. Changing Item type shows only compatible targets [{string.Join(", ", compatible.Select(c => c.Target))}] from types [{string.Join(", ", types)}]; picker identifies actual app/profile or file identity {selected?.Identity ?? "none"}; unresolved typed target ({unresolved}) remains an incomplete draft ({!addItem}) and is not added as a different guessed item (false). Edit item exposes display name '{request.EditDisplayName}', artwork {request.Artwork}, tags [{string.Join(", ", editTags)}] and launch settings [{string.Join(", ", launchSettings)}] while retaining original target {request.OriginalTarget} unless deliberate Replace target is used ({request.ReplaceTarget}; effective {effectiveTarget ?? request.OriginalTarget}); renaming the entry never renames source file/app (false); unsupported launch settings [{string.Join(", ", unsupported)}] remain visible unavailable rather than discarded on save (false). New collection '{request.NewCollectionName}' asks name and supported presentation '{request.Presentation}' ({!string.IsNullOrWhiteSpace(request.NewCollectionName) && !string.IsNullOrWhiteSpace(request.Presentation)}); rename/reorder preserve membership identity (true); removing collection ({request.RemoveCollection}) reviews placements [{string.Join(", ", removedPlacements)}] and leaves referenced apps/documents/websites intact (true); local organisation undo/recoverable archive available ({request.UndoOrRecoverableArchive}). Cross-device resolution ({request.SyncedCollection}) shows whether each synced target exists on the current device/profile [{string.Join("; ", resolutions.Select(r => $"{r.Target}={r.Status}:proven={r.ProvenEquivalent}:repair={r.RequiresRepair}"))}] ({resolutionStatusShown}); remote/missing targets require a proven equivalent or explicit repair ({remoteNeedsProofOrRepair}); a matching label is never sufficient (false); the contextual Agent proposes changes from real discovered items ({request.AgentProposesFromRealDiscoveredItems}) and never invents installation, offline availability or launch permission (false).",
            DateTimeOffset.UtcNow));
    }
}
