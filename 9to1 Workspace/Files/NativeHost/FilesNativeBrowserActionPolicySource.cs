using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using PermissionRisk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;

namespace HavenOS.Files.NativeHost;

/// <summary>Compiled Files policy for implemented native structural and existing-recipient access actions.
/// A declaration does not approve, claim or commit an operation.</summary>
public sealed class FilesNativeBrowserActionPolicySource : IHomeActionPolicySource
{
    public HomePermissionActionPolicy? TryGet(string appId, string actionId)
    {
        if (appId == "files" && actionId == FilesNativeBrowserService.StacksBranchWriteAction)
            return new(PermissionRisk.Elevated, IsReversible: true, HasExternalSideEffects: false,
                RequiresPerActionApproval: true);
        if (appId == "files" && actionId == "files.board.write")
        {
            var boardSave = FilesServiceActionCatalog.GetPage().Items.Single(item => item.Name == "SaveBoardDocument");
            return new(PermissionRisk.Elevated, boardSave.IsReversible, boardSave.HasExternalSideEffects,
                RequiresPerActionApproval: true);
        }
        if (appId == "files" && actionId == "files.board.create")
        {
            var boardCreate = FilesServiceActionCatalog.GetPage().Items.Single(item => item.Name == "CreateBoardDocument");
            return new(PermissionRisk.Elevated, boardCreate.IsReversible, boardCreate.HasExternalSideEffects,
                RequiresPerActionApproval: true);
        }
        if (appId != "files" || actionId is not ("9to1.Files.CreateFolder" or "9to1.Files.CreateProject" or "9to1.Files.CreateTree" or "9to1.Files.CreateSmart" or "9to1.Files.CreateTimeline" or "9to1.Files.CreatePipeline" or "9to1.Files.CreateCatalogue" or "9to1.Files.CreateStash" or "9to1.Files.CreateMatrix" or "9to1.Files.CreateSheet" or "9to1.Files.AddOrganisationSection" or "9to1.Files.MoveOrganisationItem" or "9to1.Files.AddSmartRule" or "9to1.Files.RemoveSmartRule" or "9to1.Files.SetSmartMode" or "9to1.Files.SetTimelineDateSource" or "9to1.Files.SetTimelineAssignedDate" or "9to1.Files.SetTimelineDeadlineDate" or "9to1.Files.AddCatalogueField" or "9to1.Files.SetCatalogueLocalValue" or "9to1.Files.SetSheetOpeningPolicy" or "9to1.Files.RemoveSheetAppearance" or "9to1.Files.ConnectTreeItem" or "9to1.Files.DisconnectTreeItem" or "9to1.Files.ReorderStashItem" or "9to1.Files.RenameOrganisationSection" or "9to1.Files.AddMatrixColumn" or "9to1.Files.AssignMatrixColumn" or "9to1.Files.RemoveMatrixColumn" or "9to1.Files.RemoveOrganisationSection" or "9to1.Files.SortOrganisationSectionItems" or "9to1.Files.PinSmartItem" or "9to1.Files.UnpinSmartItem" or "9to1.Files.Rename" or "9to1.Files.Move" or "9to1.Files.Copy" or "9to1.Files.Delete" or "9to1.Files.Restore" or "9to1.Files.Purge" or "9to1.Files.Share.Revoke" or "9to1.Files.Share.Grant")) return null;
        var name = actionId["9to1.Files.".Length..];
        var definition = FilesServiceActionCatalog.GetPage().Items.Single(item => item.Name == name);
        return new(definition.Risk == FilesRiskLevel.Ordinary ? PermissionRisk.Routine : PermissionRisk.Elevated,
            definition.IsReversible, definition.HasExternalSideEffects, RequiresPerActionApproval: true);
    }
}
