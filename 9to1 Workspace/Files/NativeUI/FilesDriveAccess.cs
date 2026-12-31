using System.Text.Json;
using Haven.Application;

namespace HavenOS.Files.NativeUI;

/// <summary>Borrow the original Home profile, credential custody and network policy.
/// A browser callback, a local file or a view cache is never an account grant.</summary>
public sealed class FilesDriveAccess(
    IAuthenticatedResourceActorSource profiles, IProviderSecretStore? secrets, IPrivacyPreferenceStore? privacy)
{
    private static readonly HttpClient SharedTransport = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromMinutes(3) };
    internal HttpClient Transport { get; init; } = SharedTransport;
    internal Func<string> ClientId { get; init; } = FilesDriveAuthorization.GetClientId;

    private const string GrantName = "google-drive-oauth.v1";
    internal const string Scope = "https://www.googleapis.com/auth/drive";
    internal const string StoreUnavailable = "Secure sign-in storage is unavailable. Reopen Files when it is available. Local files are still accessible.";

    // Public API deliberately has no grant or access-token getter.
    internal sealed record Grant(string ClientId, string? RefreshToken, string Scope, DateTimeOffset ConnectedAt)
    {
        public override string ToString() => "Google Drive permission";
    }

    internal static string Key(AuthenticatedResourceActor actor)
    {
        if (!Guid.TryParseExact(actor.ProfileId, "D", out var profile) || profile == Guid.Empty ||
            actor.ActorId != $"local-profile:{profile:D}" || string.IsNullOrWhiteSpace(actor.AuthenticationRevision) ||
            actor.AccountId is not null || actor.OrganisationId is not null)
            throw new DriveFailure("Open Google Drive from the original Home device profile.");
        return $"files.drive.{profile:N}";
    }

    internal async ValueTask DemandOwnerAsync(AuthenticatedResourceActor actor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _ = Key(actor);
        if (await profiles.GetCurrentAsync(token).ConfigureAwait(false) != actor)
            throw new DriveFailure("The active profile changed. Reopen Files from the original profile.");
        token.ThrowIfCancellationRequested();
    }

    internal bool LocalOnly => privacy?.Current.LocalOnlyMode == true;

    internal void DemandNetwork()
    {
        if (privacy is null)
            throw new DriveFailure("The network preference is unavailable. Reopen Files to try again.");
        if (LocalOnly)
            throw new DriveFailure("Google Drive is unavailable in Local only mode. You can still browse files on this device.");
    }

    internal async Task<Grant?> ReadAsync(AuthenticatedResourceActor actor, CancellationToken token)
    {
        await DemandOwnerAsync(actor, token).ConfigureAwait(false);
        if (secrets is null) throw new DriveFailure(StoreUnavailable, storageUnavailable: true);
        string? data;
        try { data = await secrets.GetAsync(Key(actor), GrantName, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new DriveFailure(StoreUnavailable, storageUnavailable: true); }
        await DemandOwnerAsync(actor, token).ConfigureAwait(false);
        if (data is null) return null;
        try
        {
            using var record = JsonDocument.Parse(data, new() { AllowDuplicateProperties = false });
            if (record.RootElement.Deserialize<Grant>() is { } grant && IsValid(grant)) return grant;
        }
        catch (JsonException) { }
        throw new DriveFailure("The saved Google Drive permission is incomplete. It has been preserved for recovery.", storageUnavailable: true);
    }

    internal async Task SaveAsync(AuthenticatedResourceActor actor, Grant grant, CancellationToken token)
    {
        if (!IsValid(grant)) throw new DriveFailure("Google did not grant the requested Drive permission. Try connecting again.");
        if (await ReadAsync(actor, token).ConfigureAwait(false) is not null)
            throw new DriveFailure("A Drive sign-in already exists. Open Google Drive again to check it.");
        DemandNetwork();
        try { await secrets!.SetAsync(Key(actor), GrantName, JsonSerializer.Serialize(grant), token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new DriveFailure("Files could not confirm the secure sign-in. Reopen Google Drive to check it.", storageUnavailable: true); }
        if (await ReadAsync(actor, token).ConfigureAwait(false) != grant)
            throw new DriveFailure("Files could not confirm the secure sign-in. Reopen Google Drive to check it.", storageUnavailable: true);
    }

    internal async Task DisconnectAsync(AuthenticatedResourceActor actor, Grant expected, CancellationToken token)
    {
        if (await ReadAsync(actor, token).ConfigureAwait(false) != expected)
            throw new DriveFailure("The Google Drive connection changed. Open it again before disconnecting.");
        try { await secrets!.DeleteAsync(Key(actor), GrantName, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new DriveFailure("Files could not confirm disconnection. Reopen Google Drive to check it."); }
        if (await ReadAsync(actor, token).ConfigureAwait(false) is not null)
            throw new DriveFailure("Files could not confirm disconnection. Reopen Google Drive to check it.");
    }

    internal static bool ValidToken(string? token) => token is { Length: > 0 and <= 4096 } &&
        token.All(character => character is >= '!' and <= '~');
    private static bool IsValid(Grant grant) => grant.ConnectedAt != default && grant.Scope == Scope &&
        ValidToken(grant.ClientId) && ValidToken(grant.RefreshToken);
}

// Only messages authored here may reach the status bar. Provider bodies, OAuth
// replies, filesystem diagnostics and request URLs may contain sensitive data.
internal sealed class DriveFailure(string message, bool reconnect = false, bool storageUnavailable = false) : Exception(message)
{
    internal bool Reconnect { get; } = reconnect;
    internal bool StorageUnavailable { get; } = storageUnavailable;
}
