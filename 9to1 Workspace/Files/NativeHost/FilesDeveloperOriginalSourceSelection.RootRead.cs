using Haven.Application;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSourceSelection
{
    /// <summary>Genuine unregistered metadata-only preflight; no capture is attempted.
    /// Only native file/folder counts or sizes crossing a legacy capture bound can select root-only review.</summary>
    public Task<DeveloperOriginalLegacyManifestLimitObservation> ObserveOriginalLegacyManifestCountLimitAsync(
        IDeveloperProjectOriginalReadSelection sameSelection, IDeveloperProjectOriginalReadAdmission sameRead,
        CancellationToken token) => Start(async sources =>
    {
        var selection = Require(sameSelection);
        if (selection.Registered is not null || _physical is not IDeveloperOriginalLegacyManifestLimitSource source)
            return DeveloperOriginalLegacyManifestLimitObservation.NotEstablished;
        await RevalidateBody(selection, selection.Workspace.Actor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => reads.ValidateOriginalAsync(selection, sameRead, token)).ConfigureAwait(false);
        var result = await sources.Observe(() => source.ObserveLegacyManifestCountLimitAsync(selection.Root,
            selection, sameRead, token)).ConfigureAwait(false);
        await RevalidateBody(selection, selection.Workspace.Actor, sources, token).ConfigureAwait(false);
        return result;
    });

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
