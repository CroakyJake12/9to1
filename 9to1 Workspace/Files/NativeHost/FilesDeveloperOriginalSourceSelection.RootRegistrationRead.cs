using Haven.Application;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesDeveloperOriginalSourceSelection
{
    internal void DemandOriginalRootFolderCommitCurrent(DeveloperProjectOriginalRootRegistrationObservation previouslyValidated)
    {
        var selection = Require(previouslyValidated.ReadSelection);
        if (selection.Registered is not null || selection.Workspace.Actor != previouslyValidated.Intent.OriginalActor ||
            selection.Workspace.Configuration.StoreId != previouslyValidated.FilesStoreId ||
            selection.ConfigurationDigest != previouslyValidated.FilesConfigurationDigest ||
            _physical is not IDeveloperOriginalRootRegistrationReadAuthority native)
            throw new UnauthorizedAccessException("The exact originating Files root folder selection is not available.");
        native.DemandOriginalRootFolderCommitCurrent(selection.Root, selection, previouslyValidated.ReadAdmission,
            previouslyValidated.RootWitness, previouslyValidated.NativeRootIdentity);
    }

    /// <summary>No contents, child scan, destination mutation or registration authority.</summary>
    internal Task<DeveloperOriginalRootRegistrationIdentityObservation> ObserveOriginalRootRegistrationReadAsync(
        IDeveloperProjectOriginalReadSelection original, IDeveloperProjectOriginalReadAdmission read,
        IDeveloperProjectOriginalExistingRootRead root, AuthenticatedResourceActor actor,
        Guid store, string configurationDigest, CancellationToken token) => Start(async sources =>
    {
        var selection = Require(original);
        if (selection.Registered is not null || selection.Workspace.Configuration.StoreId != store ||
            !StringComparer.Ordinal.Equals(selection.ConfigurationDigest, configurationDigest) || selection.Workspace.Actor != actor ||
            _physical is not IDeveloperOriginalRootRegistrationReadAuthority native)
            throw new UnauthorizedAccessException("The exact original unregistered Files selection and destination are required.");
        await RevalidateBody(selection, actor, sources, token).ConfigureAwait(false);
        await sources.ObserveVoid(() => reads.ValidateOriginalAsync(selection, read, token)).ConfigureAwait(false);
        var result = await sources.Observe(() => native.ObserveOriginalRootRegistrationReadAsync(selection.Root,
            selection, read, root, token)).ConfigureAwait(false);
        await RevalidateBody(selection, actor, sources, token).ConfigureAwait(false);
        if (!StringComparer.Ordinal.Equals(result.RootPath, selection.Root.OriginalProjectRoot))
            throw new UnauthorizedAccessException("The configured native registration source identified another root.");
        return result;
    });
}
