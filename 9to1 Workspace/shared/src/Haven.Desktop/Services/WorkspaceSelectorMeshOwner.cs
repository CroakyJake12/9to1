#if !ANDROID
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Spaces;

namespace Haven.Desktop.Services;

/// <summary>Only the portable Space selector choice is shared. The receiving profile keeps
/// its own layout geometry, accounts, model connections, credentials and recovery controls.</summary>
internal sealed class WorkspaceSelectorMeshOwner(WorkspaceMeshAccess authority, IVersionedSettingsStore settings)
    : WorkspaceMeshOwner(authority, MeshSyncScope.Settings, "settings.space-selector.v1")
{
    // A schema identity common to devices, never a local user's store ID.
    private static readonly Guid SelectorId = new("e82c814b-110c-49fd-afdb-f7381e20ec13");
    private sealed record Choice(SpacesSelectorPresentation Presentation);

    private async Task<SpacesSelectorPreferences> OpenPreferencesAsync(CancellationToken token)
    {
        var session = await Access.OpenAsync(token).ConfigureAwait(false);
        return new(settings, session.Actor.ProfileId, t => Access.CheckActorAsync(session, t));
    }

    public override async ValueTask<bool> IsAllowedAsync(Guid peerDeviceId, Guid resourceId, bool outbound,
        CancellationToken cancellationToken) =>
        peerDeviceId != Guid.Empty && resourceId == SelectorId &&
        (await OpenPreferencesAsync(cancellationToken).ConfigureAwait(false)).CanEdit;

    private MeshSyncMutation CapturePreference(SpacesSelectorPreference value) =>
        Describe(SelectorId, checked(value.Revision + 1), new Choice(value.Presentation));

    public override async Task<IReadOnlyList<MeshSyncChoice>> ListChoicesAsync(Guid peerDeviceId, CancellationToken cancellationToken)
    {
        var preferences = await OpenPreferencesAsync(cancellationToken).ConfigureAwait(false);
        if (peerDeviceId == Guid.Empty || !preferences.CanEdit) return [];
        var saved = await preferences.ReadAsync(cancellationToken).ConfigureAwait(false);
        var capture = CapturePreference(saved.Preference);
        return [new(SelectorId, $"Space selector · {saved.Preference.Presentation}", capture.Revision, capture.ContentHash)];
    }

    public override async Task<MeshSyncMutation?> CaptureAsync(Guid resourceId, CancellationToken cancellationToken)
    {
        if (resourceId != SelectorId) return null;
        var preferences = await OpenPreferencesAsync(cancellationToken).ConfigureAwait(false);
        return CapturePreference((await preferences.ReadAsync(cancellationToken).ConfigureAwait(false)).Preference);
    }

    public override async Task<bool> TryApplyAsync(MeshSyncMutation mutation, CancellationToken cancellationToken)
    {
        var choice = Read<Choice>(mutation);
        if (mutation.ResourceId != SelectorId || !Enum.IsDefined(choice.Presentation)) return false;
        var preferences = await OpenPreferencesAsync(cancellationToken).ConfigureAwait(false);
        var saved = await preferences.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!preferences.CanEdit || checked(saved.Preference.Revision + 1) != mutation.BaseRevision) return false;
        var result = await preferences.SaveAsync(saved, saved.Preference with { Presentation = choice.Presentation },
            cancellationToken).ConfigureAwait(false);
        return result.Saved && result.Current.Preference.Revision == mutation.Revision - 1 &&
            result.Current.Preference.Presentation == choice.Presentation;
    }
}
#endif
