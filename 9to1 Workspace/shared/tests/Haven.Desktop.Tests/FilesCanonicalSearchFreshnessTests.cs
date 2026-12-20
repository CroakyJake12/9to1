using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using NineToOne.V10.Contracts;
using NineToOne.V10.Information;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class FilesCanonicalSearchFreshnessTests
{
    [Fact]
    public async Task Canonical_search_reports_updated_since_search_and_rejects_a_stale_anchor()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "astra-files-canonical-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var service = new V10FoundationService(new Paths(root));
            var runtime = await service.GetRuntimeAsync(token);
            var folderId = Guid.NewGuid();
            var storeId = Guid.NewGuid();
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["files.itemId"] = folderId.ToString("D"),
                ["files.storeId"] = storeId.ToString("D")
            };
            var resource = new ResourceRef($"files:{folderId:D}", runtime.Owner.PrincipalId, "folder");
            var registered = await runtime.Resources.RegisterAsync(
                new RegisterResourceRequest(resource, "Original Search Folder", "folder", "1.0.0", "folder",
                    Classification.Private, "", null, metadata),
                runtime.OwnerContext, token);
            await runtime.Search.UpsertAsync(
                new SearchDocument(registered.Ref, registered.Ref.Revision!, Classification.Private,
                    runtime.Owner.PrincipalId, registered.Title, "canonical search freshness keyword",
                    metadata, [new SearchAnchor("anchor", "Folder · Original Search Folder · exact anchor", 0, 20)]),
                runtime.OwnerContext, token);

            var before = await service.SearchAsync("freshness", token);
            var beforeResult = Assert.Single(before);
            Assert.Equal("Original Search Folder", beforeResult.Title);
            Assert.False(beforeResult.UpdatedSinceSearch);
            Assert.Equal("1", beforeResult.CurrentRevision);
            Assert.True((await service.ResolveAnchorAsync(beforeResult.ResultId, "anchor", token)).Available);

            await runtime.Resources.CommitAsync(registered.Ref, registered.Ref.Revision!,
                new ChangeSet("Rename folder", null, metadata, Title: "Updated Search Folder"),
                runtime.OwnerContext, token);

            var after = await service.SearchAsync("freshness", token);
            var updated = Assert.Single(after);
            Assert.Equal("Updated Search Folder", updated.Title);
            Assert.True(updated.UpdatedSinceSearch);
            Assert.Equal("2", updated.CurrentRevision);
            Assert.Contains("Updated since search", updated.AnchorLabel);
            Assert.Equal(storeId, updated.StoreId);
            Assert.Equal(folderId, updated.ItemId);

            var anchor = await service.ResolveAnchorAsync(updated.ResultId, "anchor", token);
            Assert.False(anchor.Available);
            Assert.Equal("stale", anchor.State);
            Assert.Contains("changed since the search", anchor.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Canonical_document_items_are_indexed_and_support_direct_grants_and_revocation()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "astra-files-canonical-document-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var service = new V10FoundationService(new Paths(root));
            var fileId = Guid.NewGuid();
            var parentId = Guid.NewGuid();
            var storeId = Guid.NewGuid();
            await service.EnsureItemAsync(fileId, "Quarterly Report.txt", parentId, storeId, "File", token);

            var results = await service.SearchAsync("Quarterly", token);
            var result = Assert.Single(results);
            Assert.Equal("Quarterly Report.txt", result.Title);
            Assert.Equal("Document · Quarterly Report.txt · exact anchor", result.AnchorLabel);
            Assert.Equal(fileId, result.ItemId);
            Assert.Equal(parentId, result.ParentId);
            Assert.Equal(storeId, result.StoreId);
            Assert.False(result.UpdatedSinceSearch);
            Assert.True((await service.ResolveAnchorAsync(result.ResultId, "anchor", token)).Available);

            var initial = await service.ListGrantsAsync(fileId, token);
            Assert.Contains(initial, item => item.PrincipalId == "user:local-owner" && item.Role == "Editor");
            var grant = await service.GrantAsync(fileId, "user:second@example.com", "Viewer", token);
            Assert.Equal("user:second@example.com", grant.PrincipalId);
            Assert.Equal("Viewer", grant.Role);
            Assert.Contains("read", grant.Scopes);
            Assert.Contains("search", grant.Scopes);
            Assert.DoesNotContain("write", grant.Scopes);
            var listed = await service.ListGrantsAsync(fileId, token);
            Assert.Equal(initial.Count + 1, listed.Count);
            Assert.Contains(listed, item => item.GrantId == grant.GrantId &&
                item.PrincipalId == "user:second@example.com" && item.Role == "Viewer");

            await service.EnsureItemAsync(fileId, "Quarterly Report.txt", parentId, storeId, "File", token);
            Assert.Single(await service.SearchAsync("Quarterly", token));
            Assert.True(await service.RevokeAsync(fileId, grant.GrantId, token));
            var afterRevoke = await service.ListGrantsAsync(fileId, token);
            Assert.DoesNotContain(afterRevoke, item => item.GrantId == grant.GrantId);
            Assert.Contains(afterRevoke, item => item.PrincipalId == "user:local-owner" && item.Role == "Editor");

            await service.EnsureItemAsync(fileId, "Annual Report.txt", parentId, storeId, "File", token);
            var renamed = Assert.Single(await service.SearchAsync("Annual", token));
            Assert.Equal("Annual Report.txt", renamed.Title);
            Assert.Equal("Document · Annual Report.txt · exact anchor", renamed.AnchorLabel);
            Assert.Empty(await service.SearchAsync("Quarterly", token));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private sealed record Paths(string DataDirectory) : IAppPaths
    {
        public string DatabasePath => Path.Combine(DataDirectory, "unused-test-database.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "unused-legacy-state.json");
    }
}
