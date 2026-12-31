using System.Text.Json;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>Calendar and Connect share the same grant. Bind it to the original
/// Home profile and account in the existing protected Linux credential store.</summary>
internal sealed class LinuxCalendarTokenStore : ICalendarTokenStore
{
    private const string SecretName = "calendar-oauth.v1";
    private readonly IAuthenticatedResourceActorSource? _profiles;
    private readonly LinuxProviderSecretStore? _secrets;
    private AuthenticatedResourceActor? _original;

    internal LinuxCalendarTokenStore(IAuthenticatedResourceActorSource? profiles, IProviderSecretStore? secrets,
        IAppPaths paths)
    {
        _profiles = profiles;
        if (secrets is LinuxProviderSecretStore linux && linux.HasOriginalComposition(paths)) _secrets = linux;
    }

    internal bool Available => _profiles is not null && _secrets is not null;

    internal async ValueTask<Guid> DemandOwnerAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Available || await _profiles!.GetCurrentAsync(token).ConfigureAwait(false) is not { } actor ||
            !Guid.TryParseExact(actor.ProfileId, "D", out var profile) || profile == Guid.Empty ||
            Interlocked.CompareExchange(ref _original, actor, null) is { } original && actor != original)
            throw new UnauthorizedAccessException("Reopen the account in its original local profile.");
        return profile;
    }

    private async ValueTask<string> AccountAsync(Guid accountId, CancellationToken token)
    {
        if (accountId == Guid.Empty) throw new ArgumentException("Choose a connected account.", nameof(accountId));
        var profile = await DemandOwnerAsync(token).ConfigureAwait(false);
        return $"calendar.{profile:N}.{accountId:N}";
    }

    public async Task SaveAsync(Guid accountId, CalendarTokenEnvelope value, CancellationToken cancellationToken)
    {
        Validate(value);
        var key = await AccountAsync(accountId, cancellationToken).ConfigureAwait(false);
        await _secrets!.SetAsync(key, SecretName, JsonSerializer.Serialize(value), cancellationToken).ConfigureAwait(false);
        await DemandOwnerAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<CalendarTokenEnvelope?> GetAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var key = await AccountAsync(accountId, cancellationToken).ConfigureAwait(false);
        var json = await _secrets!.GetAsync(key, SecretName, cancellationToken).ConfigureAwait(false);
        await DemandOwnerAsync(cancellationToken).ConfigureAwait(false);
        if (json is null) return null;
        return Validate(JsonSerializer.Deserialize<CalendarTokenEnvelope>(json));
    }

    public async Task DeleteAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var key = await AccountAsync(accountId, cancellationToken).ConfigureAwait(false);
        await _secrets!.DeleteAsync(key, SecretName, cancellationToken).ConfigureAwait(false);
    }

    private static CalendarTokenEnvelope Validate(CalendarTokenEnvelope? value) =>
        value is not null && !string.IsNullOrWhiteSpace(value.AccessToken) &&
        value.ExpiresAt != default && !string.IsNullOrWhiteSpace(value.Scope) ? value :
        throw new InvalidDataException("The saved account session is incomplete. Reconnect the account.");
}
