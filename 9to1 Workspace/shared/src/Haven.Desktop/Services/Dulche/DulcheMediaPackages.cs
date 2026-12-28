using System.Security.Cryptography;
using Avalonia.Controls;
using Haven.Application;
using Haven.Core;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using NineToOne.Dulche.Den;
using Risk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;

namespace Haven.Desktop.Services;

/// <summary>The Hub transport owns downloads, Den records what was actually
/// installed on this device, and Home owns the per-download decision.</summary>
internal sealed class DulcheMediaPackages(IAppPaths paths, IHuggingFaceModelService hub,
    IPrivacyPreferenceStore privacy, IAuthenticatedResourceActorSource actors)
{
    private const string Acquire = "home.media.acquire";
    internal sealed class Policy : IHomeActionPolicySource
    {
        public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
            appId == "home" && actionId == Acquire
                ? new(Risk.High, true, false, RequiresPerActionApproval: true) : null;
    }

    private readonly LocalModelRegistry _registry = new(Path.Combine(paths.DataDirectory, "Dulche"), "desktop");
    internal bool Present(PinnedModelPackage package)
    {
        var root = package.Root(paths);
        return Directory.Exists(root) && package.Files.All(file =>
            new FileInfo(Path.Combine(root, file.Path)) is { Exists: true, LinkTarget: null } info && info.Length == file.Size);
    }

    private async Task DemandAsync(AuthenticatedResourceActor actor, CancellationToken token, bool download = false)
    {
        token.ThrowIfCancellationRequested();
        if (await actors.GetCurrentAsync(token) != actor) throw new UnauthorizedAccessException();
        if (download && privacy.Current.LocalOnlyMode)
            throw new InvalidOperationException("Local-only mode is on. Allow downloads in privacy settings first.");
    }

    internal async Task InstallAsync(PinnedModelPackage package, Window window, AuthenticatedResourceActor actor,
        HomeNativeWindowsComposition home, HomeNativeApprovalWindowOwner approvals,
        IProgress<HuggingFaceInstallProgress> progress, CancellationToken token)
    {
        await DemandAsync(actor, token, true);
        var digest = package.Digest.ToLowerInvariant();
        var target = new HomeObjectReference("home.media.model", digest);
        var caller = new HomePermissionCallerIdentity(actor.ActorId, "Dulche", actor.ProfileId, actor.AuthenticationRevision, true);
        var scope = "media-model-" + Guid.NewGuid().ToString("N");
        var preview = $"Download {package.Bytes / 1_000_000d:N0} MB from Hugging Face?\n{package.Repository}\n" +
            $"{package.License} · revision {package.Revision[..12]}\n" +
            "Only public model files are requested. No prompt, artwork or account key is sent.";
        var auth = await home.Permissions.AuthorizeAsync(new(null, caller, scope, new("home", Acquire, [target]),
            new(["home.media.model"], 1, [target], false, preview, null, digest)), token);
        if (auth.State != HomePermissionRequestState.PendingApproval)
            throw new InvalidOperationException("Home could not review this download. No files were requested.");
        await approvals.PresentInlineOriginalAsync(window, auth.RequestId, token);
        var request = await home.Permissions.ReadRequestObservationAsync(auth.RequestId, token);
        if (request is not { State: HomePermissionRequestState.Approved, AppliedGrantId: null,
                Policy: { Risk: Risk.High, RequiresPerActionApproval: true } } ||
            request.Caller != caller || request.Scope.TargetAppId != "home" || request.Scope.ActionName != Acquire ||
            request.Scope.IncludesAllObjects || request.Scope.Objects.Count != 1 || request.Scope.Objects[0] != target ||
            request.Impact.ArgumentsDigest != digest)
            throw new InvalidOperationException("Download declined. No files were requested.");
        await DemandAsync(actor, token, true);
        if (!(await home.Permissions.BeginExecutionAsync(auth.RequestId, token)).IsAllowed)
            throw new UnauthorizedAccessException();
        var status = HomePermissionRequestState.Failed;
        try
        {
            var path = await hub.InstallPackageAsync(actor.ProfileId, package, progress, token).ConfigureAwait(false);
            if (path != package.Root(paths)) throw new InvalidDataException("The media package location changed.");
            progress.Report(new(HuggingFaceInstallPhase.Importing, package.Bytes, package.Bytes));
            await _registry.RegisterGuardedAsync(package.Id, path, package.Digest, async ct =>
                await actors.GetCurrentAsync(ct).ConfigureAwait(false) == actor, token).ConfigureAwait(false);
            status = HomePermissionRequestState.Succeeded;
        }
        catch (OperationCanceledException) { status = HomePermissionRequestState.Cancelled; throw; }
        finally
        {
            var ack = await home.Permissions.RecordExecutionAsync(auth.RequestId, new(status, "MEDIA_MODEL_" + status,
                status == HomePermissionRequestState.Succeeded ? "Verified the model package." : "Installation not confirmed.",
                status == HomePermissionRequestState.Succeeded ? [target] : []), CancellationToken.None);
            if (!ack.Succeeded) throw new IOException("Home could not record this download. Reopen to verify the model.");
        }
    }

    internal async Task<bool> VerifyAsync(PinnedModelPackage package, CancellationToken token)
    {
        if (!Present(package)) return false;
        var record = await _registry.GetVerifiedAsync(package.Id, token).ConfigureAwait(false);
        return record is { IsDirectory: true } && record.AbsolutePath == package.Root(paths) && record.Sha256 == package.Digest &&
            record.Length == package.Bytes;
    }

    internal async Task<byte[]> ReadAsync(PinnedModelPackage package, string name, CancellationToken token)
    {
        var file = package.Files.Single(f => f.Path == name);
        var path = Path.Combine(package.Root(paths), file.Path);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != file.Size) throw new InvalidDataException("The installed model file size changed.");
        var bytes = GC.AllocateUninitializedArray<byte>(checked((int)file.Size));
        await input.ReadExactlyAsync(bytes.AsMemory(), token).ConfigureAwait(false);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Model verification failed. No unverified weights were loaded.");
        token.ThrowIfCancellationRequested();
        return bytes;
    }
}
