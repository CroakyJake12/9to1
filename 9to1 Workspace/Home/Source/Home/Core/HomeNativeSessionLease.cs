using System.Security.Cryptography;
using System.Text;
using Haven.Application;

namespace HavenOS.Home.Core;

/// <summary>Cross-process OS-local session lease for the designated Home host. Child apps never acquire or replace it.</summary>
public sealed class HomeNativeSessionLease : IDisposable
{
    private readonly FileStream _handle;
    private readonly IAuthenticatedResourceActorSource _originalActors;
    private readonly string _originalHomeDirectory;
    private readonly AuthenticatedResourceActor _originalActor;
    private int _disposed;
    public bool IsHeld => Volatile.Read(ref _disposed) == 0;
    /// <summary>Identity of this actually held process lease, renewed on each acquisition; it is not a transferable permission token.</summary>
    public Guid LeaseIdentity { get; } = Guid.NewGuid();
    public string ProfileId { get; }
    private HomeNativeSessionLease(FileStream handle, IAuthenticatedResourceActorSource actors,
        string homeDirectory, AuthenticatedResourceActor actor)
    {
        _handle = handle; _originalActors = actors; _originalHomeDirectory = homeDirectory;
        _originalActor = actor; ProfileId = actor.ProfileId;
    }

    // A pre-admitted Linux App must pass the actual lease for this exact original
    // actor source and trusted Home directory, not a lease for another data root
    // with a coincidentally matching profile. This is admission evidence only.
    internal bool IsHeldForOriginal(IAuthenticatedResourceActorSource actors, IAppPaths paths, AuthenticatedResourceActor actor) =>
        IsHeld && ReferenceEquals(_originalActors, actors) && _originalActor == actor &&
        string.Equals(_originalHomeDirectory, Path.GetFullPath(paths.DataDirectory), StringComparison.Ordinal);

    /// <summary>Uses trusted host paths and actual ambient profile authority, never requested usernames or application arguments.</summary>
    public static async ValueTask<HomeNativeSessionLease?> TryAcquireAsync(IAuthenticatedResourceActorSource actors,
        IAppPaths paths, CancellationToken cancellationToken = default)
    {
        var actor = await actors.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        if (actor is null || actor.OrganisationId is not null || string.IsNullOrWhiteSpace(actor.ProfileId)) return null;
        var homeDirectory = Path.GetFullPath(paths.DataDirectory);
        var root = Path.Combine(paths.DataDirectory, "Home", "Runtime");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
        else Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(actor.ProfileId)));
        var path = Path.Combine(root, key + ".lease");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Home session lease cannot follow a link.");
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        FileStream handle;
        try { handle = new FileStream(path, options); }
        catch (IOException) when (File.Exists(path)) { return null; }
        try
        {
            if (actor != await actors.GetCurrentAsync(cancellationToken).ConfigureAwait(false)) { handle.Dispose(); return null; }
            return new(handle, actors, homeDirectory, actor);
        }
        catch { handle.Dispose(); throw; }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _handle.Dispose();
    }
}
