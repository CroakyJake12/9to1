using Haven.Application;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSourceSelection
{
    /// <summary>Proves only the selected existing root beneath the actual configured Files root.
    /// Unregistered roots and active original READs only. This is intentionally not routed to
    /// project registration, the workbench, or any complete/captured-source consumer.</summary>
    public Task<IDeveloperProjectOriginalExistingRootRead> CaptureOriginalExistingRootReadAsync(
        IDeveloperProjectOriginalReadSelection actualSelection, IDeveloperProjectOriginalReadAdmission actualReadAdmission,
        CancellationToken token) => Start<IDeveloperProjectOriginalExistingRootRead>(async sources =>
    {
        var selection = Require(actualSelection);
        if (selection.Registered is not null)
            throw new UnauthorizedAccessException("Root-only existing-project observation is not a registered source read.");
        await RevalidateBody(selection, selection.Workspace.Actor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => reads.ValidateOriginalAsync(selection, actualReadAdmission, token)).ConfigureAwait(false);
        var root = await sources.Observe(() => _physical.CaptureOriginalRootReadAsync(
            selection.Root, selection, actualReadAdmission, token)).ConfigureAwait(false);
        if (!StringComparer.Ordinal.Equals(root.OriginalProjectRoot, selection.Root.OriginalProjectRoot))
            throw new UnauthorizedAccessException("The native root observation does not identify this Files selection.");
        await RevalidateBody(selection, selection.Workspace.Actor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => root.RevalidateOriginalAsync(token)).ConfigureAwait(false);
        return root;
    });
}
