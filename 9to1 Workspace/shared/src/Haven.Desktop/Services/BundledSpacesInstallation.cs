#if !ANDROID
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Haven.Application;
using HavenOS.Apps.Spaces;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>Observes only the linked, installed Spaces binary used by this desktop
/// process. No OS launch, package installation, peer registration or app permission
/// is derived from this observation. Managed installations retain their Root owner.</summary>
internal sealed class BundledSpacesInstallation :
    IInstalledApplicationOriginalScopedObservationProvider, IOriginalAssistantSpacesPackageObservationOwner
{
    private const string ApplicationId = "9to1.desktop.spaces";
    private const string Entrypoint = "9to1://spaces";
    private readonly HomeLocalProfileIdentity _profiles;
    private readonly string? _expectedDigest;
    public string ProviderId => "9to1.desktop.bundle.linux";
    public HomeInstalledApplicationRegistry OriginalRegistry { get; }
    public IInstalledApplicationObservationProvider OriginalInventory => this;

    internal BundledSpacesInstallation(HomeNativeWindowsOwnerComponents owners)
    {
        _profiles = owners.Profiles;
        OriginalRegistry = HomeInstalledApplicationRegistry.ForDesktopBundle(owners.StateStore, owners.Profiles, this);
        _expectedDigest = typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == "9to1.Spaces.SHA256")?.Value;
    }

    internal void RegisterHome(Dictionary<Type, object> services)
    {
        services.Add(typeof(HomeInstalledApplicationRegistry), OriginalRegistry);
        services.Add(typeof(IInstalledApplicationRegistry), OriginalRegistry);
        services.Add(typeof(IInstalledApplicationOriginalActorRegistry), OriginalRegistry);
        services.Add(typeof(IInstalledApplicationOriginalScopedActorRegistry), OriginalRegistry);
        services.Add(typeof(IOriginalAssistantSpacesPackageObservationOwner), this);
        services.Add(typeof(IEnumerable<IInstalledApplicationObservationProvider>),
            new IInstalledApplicationObservationProvider[] { this });
    }

    private bool MatchesInstallation(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsLinux() || _expectedDigest is not { Length: 64 } digest ||
            !ReferenceEquals(Assembly.GetEntryAssembly(), typeof(App).Assembly)) return false;
        var spaces = typeof(SpacesHomeController).Assembly;
        var path = Path.Combine(AppContext.BaseDirectory, "HavenOS.Spaces.dll");
        if (!ReferenceEquals(AssemblyLoadContext.GetLoadContext(spaces), AssemblyLoadContext.Default) ||
            !string.Equals(spaces.Location, path, StringComparison.Ordinal) ||
            spaces.GetName().Name != "HavenOS.Spaces") return false;
        try
        {
            var source = new FileInfo(path);
            if (!source.Exists || source.LinkTarget is not null || source.Length is <= 0 or > 134217728) return false;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != source.Length ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(file)), digest, StringComparison.OrdinalIgnoreCase))
                return false;
            token.ThrowIfCancellationRequested();
            file.Position = 0;
            using var image = new PEReader(file, PEStreamOptions.LeaveOpen);
            var metadata = image.GetMetadataReader();
            return metadata.GetGuid(metadata.GetModuleDefinition().Mvid) == spaces.ManifestModule.ModuleVersionId;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return false;
        }
    }

    public ValueTask<IReadOnlyList<InstalledApplicationProfileObservation>> ObserveAsync(CancellationToken token) =>
        ObserveWithinOriginalSourceAsync(action => action(), _ => { }, token);

    public async ValueTask<IReadOnlyList<InstalledApplicationProfileObservation>> ObserveWithinOriginalSourceAsync(
        Action<Action> originalSynchronousScope, Action<Task> retainOriginalTask, CancellationToken token)
    {
        var actor = await _profiles.GetCurrentAsync(originalSynchronousScope, retainOriginalTask, token).ConfigureAwait(false);
        if (actor is not { AccountId: null, OrganisationId: null }) return [];
        bool matches = false;
        originalSynchronousScope(() => matches = MatchesInstallation(token));
        if (!matches) return [];
        if (await _profiles.GetCurrentAsync(originalSynchronousScope, retainOriginalTask, token).ConfigureAwait(false) != actor)
            throw new UnauthorizedAccessException("The Home profile changed while checking Spaces.");
        return [new(actor.ProfileId, "On this device", false, true,
            [new InstalledApplicationObservation(ApplicationId, Entrypoint, "Spaces", _expectedDigest, true)
                { StableLaunchIdentity = ApplicationId }])];
    }

    public async Task<InstalledApplicationReference?> ResolveOriginalSpacesAsync(AuthenticatedResourceActor actualActor,
        IReadOnlyList<InstalledApplicationReference> actualInventory, Action<Action> originalScope,
        Action<Task> retainOriginalTask, CancellationToken token)
    {
        var candidate = actualInventory.SingleOrDefault(row => MatchesReference(actualActor, row));
        if (candidate is null) return null;
        await DemandOriginalCurrentAsync(candidate, actualActor, originalScope, retainOriginalTask, token).ConfigureAwait(false);
        return candidate;
    }

    private bool MatchesReference(AuthenticatedResourceActor actor, InstalledApplicationReference row) =>
        actor is { AccountId: null, OrganisationId: null } && row.HomeProfileId == actor.ProfileId &&
        row.PlatformProfileId == actor.ProfileId && row.OsApplicationId == ApplicationId &&
        row.ProviderId == ProviderId && row.Entrypoint == Entrypoint && row.StableLaunchIdentity == ApplicationId &&
        row.Enabled && row.ProfileAccessible && !row.IsManaged && row.Revision > 0 &&
        row.ApplicationId != Guid.Empty && _expectedDigest is not null && row.Version == _expectedDigest;

    public async Task DemandOriginalCurrentAsync(InstalledApplicationReference sameObservedSpaces,
        AuthenticatedResourceActor actualActor, Action<Action> originalScope, Action<Task> retainOriginalTask,
        CancellationToken token)
    {
        var current = false;
        originalScope(() => current = MatchesReference(actualActor, sameObservedSpaces) && MatchesInstallation(token));
        if (!current || await _profiles.GetCurrentAsync(originalScope, retainOriginalTask, token).ConfigureAwait(false) != actualActor)
            throw new UnauthorizedAccessException("The installed Spaces component or Home profile changed.");
    }
}
#endif
