namespace HavenOS.Files;

/// <summary>First-party action metadata consumed by the Home permission-broker adapter.</summary>
public static class FilesServiceActionCatalog
{
	private static readonly IReadOnlyList<FilesActionDefinition> Actions =
	[
		Read("ListLocations", "location metadata", "locations"),
		Read("GetProviderCapabilities", "location ID", "provider capabilities"),
		Read("List", "location, optional parent, query and page token", "paged item metadata"),
		Read("Get", "item ID", "item metadata"),
		Mutate("CreateFolder", "parent ID and name", "folder metadata", "folder"),
		Mutate("CreateProject", "parent ID and name", "folder metadata", "project folder"),
		Mutate("CreateTree", "parent ID and name", "folder metadata", "tree folder"),
		Mutate("CreateSmart", "parent ID and name", "folder metadata", "smart folder"),
		Mutate("CreateTimeline", "parent ID and name", "folder metadata", "timeline folder"),
		Mutate("CreatePipeline", "parent ID and name", "folder metadata", "pipeline folder"),
		Mutate("CreateCatalogue", "parent ID and name", "folder metadata", "catalogue folder"),
		Mutate("CreateStash", "parent ID and name", "folder metadata", "stash folder"),
		Mutate("CreateMatrix", "parent ID and name", "folder metadata", "matrix folder"),
		Mutate("CreateSheet", "parent ID and name", "folder metadata", "sheet folder"),
		Mutate("AddOrganisationSection", "organisation folder ID, section name and expected revision", "organisation section appended", "organisation sections"),
		Mutate("MoveOrganisationItem", "organisation folder ID, item ID, destination section name and expected revisions", "organisation entry moved to section", "organisation entries"),
		Mutate("AddSmartRule", "smart organisation folder ID, rule term and expected revision", "smart query rule appended", "smart organisation rules"),
		Mutate("RemoveSmartRule", "smart organisation folder ID, rule term and expected revision", "smart query rule removed", "smart organisation rules"),
		Mutate("SetSmartMode", "smart organisation folder ID, target mode and expected revision", "smart rules mode switched", "smart organisation mode"),
		Mutate("SetTimelineDateSource", "timeline organisation folder ID, target date source and expected revision", "timeline date source switched", "timeline date source"),
		Mutate("SetTimelineAssignedDate", "timeline organisation folder ID, item ID, assigned date and expected revisions", "local timeline assigned date saved", "timeline assigned dates"),
		Mutate("SetTimelineDeadlineDate", "timeline organisation folder ID, item ID, deadline date and expected revisions", "local timeline deadline saved", "timeline deadlines"),
		Mutate("AddCatalogueField", "catalogue organisation folder ID, field definition and expected revision", "catalogue field appended", "catalogue fields"),
		Mutate("SetCatalogueLocalValue", "catalogue organisation folder ID, item ID, field name and local value and expected revisions", "catalogue local value saved for this catalogue only", "catalogue local values"),
		Mutate("SetSheetOpeningPolicy", "sheet organisation folder ID, target opening policy and expected revision", "sheet opening policy switched", "sheet opening policy"),
		Mutate("RemoveSheetAppearance", "sheet organisation folder ID, item ID and expected revisions", "sheet appearance placement removed; original preserved", "sheet appearances"),
		Mutate("ConnectTreeItem", "tree organisation folder ID, item ID, parent item name and expected revisions", "tree item connected under parent", "tree connections"),
		Mutate("DisconnectTreeItem", "tree organisation folder ID, item ID and expected revisions", "tree item connection removed", "tree connections"),
		Mutate("ReorderStashItem", "stash organisation folder ID, item ID, direction and expected revisions", "stash entry reordered", "stash organisation entries"),
		Mutate("RenameOrganisationSection", "organisation folder ID, item ID, new section name and expected revisions", "organisation section renamed", "organisation sections"),
		Mutate("AddMatrixColumn", "matrix organisation folder ID, column name and expected revision", "matrix column appended", "matrix columns"),
		Mutate("AssignMatrixColumn", "matrix organisation folder ID, item ID, column name and expected revisions", "matrix cell column assigned", "matrix cell columns"),
		Mutate("RemoveMatrixColumn", "matrix organisation folder ID, column name and expected revision", "matrix column removed; its cells unassigned", "matrix columns"),
		Mutate("RemoveOrganisationSection", "organisation folder ID, item ID and expected revisions", "organisation section removed with reassignment", "organisation sections"),
		Mutate("SortOrganisationSectionItems", "organisation folder ID, item ID, sort mode and expected revisions", "organisation section items sorted", "organisation section entries"),
		Mutate("PinSmartItem", "smart organisation folder ID, item ID and expected revisions", "item pinned in smart organisation", "smart organisation pins"),
		Mutate("UnpinSmartItem", "smart organisation folder ID, item ID and expected revisions", "item unpinned in smart organisation", "smart organisation pins"),

		Mutate("CreateArtifact", "parent ID, artifact type and config", "canonical artifact reference", "artifact"),
		Mutate("Rename", "item ID, name and expected revision", "operation and item result", "item"),
		Mutate("Move", "item ID, destination folder and expected revision", "operation and item result", "item"),
		Mutate("Copy", "item ID, destination folder and conflict policy", "transfer or operation result", "source and destination items"),
		Mutate("Delete", "item ID and expected revision", "recoverable trash result", "item", FilesRiskLevel.Elevated),
		new("Purge", "item ID and expected revision", "structured operation result", ["files.purge"], FilesRiskLevel.Destructive, false, true, "item; impact count must be previewed"),
		Mutate("Restore", "item ID", "restored item metadata", "item"),
		Mutate("SaveBoardDocument", "selected .9to1board file ID, expected revision, document ID, bounded payload size and SHA-256", "new immutable Files revision", "selected board revision history", FilesRiskLevel.Elevated),
		Mutate("CreateBoardDocument", "selected current folder, display name, document ID, bounded payload size and SHA-256", "new canonical .9to1board file and first immutable revision", "new board file", FilesRiskLevel.Elevated),
		Mutate("Upload", "destination folder, source and explicit conflict policy", "durable transfer job", "source and destination", FilesRiskLevel.Elevated),
		Mutate("Download", "item ID and destination", "durable transfer job", "item and destination", FilesRiskLevel.Elevated),
		Read("Transfer.Get", "transfer ID", "transfer state"),
		Mutate("Transfer.Pause", "transfer ID", "transfer state", "transfer"),
		Mutate("Transfer.Resume", "transfer ID", "transfer state", "transfer"),
		Mutate("Transfer.Cancel", "transfer ID", "transfer state", "transfer", FilesRiskLevel.Elevated),
		Read("Sync.GetState", "none", "sync state"),
		Read("Sync.GetItemState", "item ID", "item sync state"),
		Mutate("Sync.Now", "none", "sync state and unresolved errors", "pending eligible operations", FilesRiskLevel.Elevated),
		Mutate("Sync.Item", "item ID", "item sync state", "item", FilesRiskLevel.Elevated),
		Mutate("Sync.Folder", "folder ID", "sync state", "folder descendants", FilesRiskLevel.Elevated),
		Mutate("Sync.Pause", "none", "sync state", "device sync session"),
		Mutate("Sync.Resume", "none", "sync state", "device sync session"),
		Mutate("Sync.SetAvailability", "item ID and availability", "item sync state", "item"),
		Mutate("Sync.Hydrate", "item ID", "hydration transfer job", "item content", FilesRiskLevel.Elevated),
		Mutate("Sync.FreeUpSpace", "item ID and expected cloud revision", "verified eviction result", "local cache bytes", FilesRiskLevel.Elevated),
		Read("Sync.ListPending", "page token", "paged operations"),
		Read("Sync.ListConflicts", "page token", "paged conflicts"),
		Mutate("Sync.ResolveConflict", "conflict ID and resolution", "structured conflict result", "conflict"),
		Read("GetVersions", "item ID and page token", "paged durable revisions"),
		Mutate("RestoreVersion", "item ID and revision ID", "new current revision", "item and revision history"),
		new("CommitOwningAppRevision", "file ID, owning app and revision IDs, actor, content identity and expected base", "durable Files revision", ["files.revision.commit"], FilesRiskLevel.Ordinary, true, true, "file and revision history"),
		Read("Share.Get", "item ID and page token", "effective and direct grants"),
		new("Share.Grant", "item ID, stable principal ID and role", "share grant", ["files.share"], FilesRiskLevel.SecuritySensitive, true, true, "item and principal"),
		new("Share.Revoke", "item ID and stable principal ID", "revocation result", ["files.share"], FilesRiskLevel.SecuritySensitive, true, true, "item and principal"),
		Read("Search", "query, optional scope and page token", "permission-filtered paged item metadata"),
		Read("Changes.Subscribe", "optional durable cursor", "resumable change stream"),
		Read("Changes.GetSince", "cursor and page size", "paged change events"),
		Mutate("SetFolderColor", "folder ID and RGB color or null to reset", "folder presentation metadata", "folder"),
		Mutate("CreateStack", "folder ID and options", "canonical Stack project reference", "folder and Stack project"),
	];

	public static FilesPage<FilesActionDefinition> GetPage(string? pageToken = null, int pageSize = 100)
	{
		if (pageSize is < 1 or > 500)
			throw new ArgumentOutOfRangeException(nameof(pageSize));
		int offset = ParsePageToken(pageToken);
		if (offset > Actions.Count)
			throw new ArgumentException("The Files action catalog page token is invalid.", nameof(pageToken));
		FilesActionDefinition[] page = Actions.Skip(offset).Take(pageSize).ToArray();
		int nextOffset = offset + page.Length;
		return new FilesPage<FilesActionDefinition>(page, nextOffset < Actions.Count ? nextOffset.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
	}

	private static int ParsePageToken(string? token)
	{
		if (token is null)
			return 0;
		if (int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int offset) && offset >= 0)
			return offset;
		throw new ArgumentException("The Files action catalog page token is invalid.", nameof(token));
	}

	private static FilesActionDefinition Read(string name, string arguments, string result) =>
		new(name, arguments, result, ["files.read"], FilesRiskLevel.Ordinary, true, false, "requested location, item or cursor scope");

	private static FilesActionDefinition Mutate(
		string name,
		string arguments,
		string result,
		string affected,
		FilesRiskLevel risk = FilesRiskLevel.Ordinary) =>
		new(name, arguments, result, ["files.write"], risk, risk is not FilesRiskLevel.Destructive, true, affected);
}
