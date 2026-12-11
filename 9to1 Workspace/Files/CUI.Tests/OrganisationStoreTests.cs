using Xunit;

namespace HavenOS.Files.CUI.Tests;

public class OrganisationStoreTests
{
    [Fact]
    public async Task ProjectOrganisationRoundTripsWithSectionsAndEntries()
    {
        var directory = Path.Combine(Path.GetTempPath(), "files-org-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "organisations.json");
            var folderId = Guid.NewGuid();
            var project = FilesOrganisation.CreateProject("Journey Project", folderId.ToString("D"));
            Assert.Equal(FilesOrganisation.ProjectType, project.Type);
            Assert.Equal(FilesOrganisation.UnsectionedSectionName, project.Sections.Single().Name);

            var store = new FilesOrganisationStore(path);
            await store.AddAsync(project);

            var reopened = new FilesOrganisationStore(path);
            var loaded = Assert.Single(await reopened.ListAsync());
            Assert.Equal(project.Id, loaded.Id);
            Assert.Equal(folderId.ToString("D"), loaded.FolderId);
            Assert.Equal(project, await reopened.GetByFolderAsync(folderId.ToString("D")));
            Assert.Null(await reopened.GetByFolderAsync(Guid.NewGuid().ToString("D")));

            var itemId = Guid.NewGuid().ToString("D");
            var section = new FilesOrganisationSection("writing", "Writing", 1);
            var withEntry = loaded with
            {
                Sections = [.. loaded.Sections, section],
                Entries = [new FilesOrganisationEntry("e1", itemId, section.Id, 0)]
            };
            Assert.Equal(withEntry, await reopened.UpdateAsync(withEntry));
            var final = Assert.Single(await new FilesOrganisationStore(path).ListAsync());
            Assert.Equal("Writing", final.SectionNameForItem(itemId));
            Assert.Equal(FilesOrganisation.UnsectionedSectionName, final.SectionNameForItem(Guid.NewGuid().ToString("D")));
            Assert.Null(await reopened.UpdateAsync(withEntry with { Id = Guid.NewGuid().ToString("D") }));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ProviderCreatesProjectFolderLikeAFolder()
    {
        var directory = Path.Combine(Path.GetTempPath(), "files-org-prov-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var provider = new DurableDriveProvider(Path.Combine(directory, "files.json"),
                new FilesLocationId(Guid.NewGuid()), "org-owner");
            var now = DateTimeOffset.UtcNow;
            var operation = new FilesOperation(new(Guid.NewGuid()), "org-owner", HostedItemId.New(), null, null,
                "CreateProject", null, null, FilesOperationState.Pending, now, now, null, null);
            var created = await provider.MutateAsync(operation, "My Project", default);
            Assert.True(created.IsSuccess, created.Error?.Message);
            var item = (await provider.GetAsync(operation.ItemId, default)).Value!;
            Assert.Equal(HostedItemKind.Folder, item.Kind);
            Assert.Equal("My Project", item.Name);
        }
        finally { Directory.Delete(directory, true); }
    }
}
