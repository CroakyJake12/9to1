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
    public async Task EveryRecordTypeCreatesWithSpecDefaultsAndRoundTrips()
    {
        var directory = Path.Combine(Path.GetTempPath(), "files-org-all-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "organisations.json");
            var folderId = Guid.NewGuid().ToString("D");
            var store = new FilesOrganisationStore(path);
            foreach (var type in FilesOrganisation.RecordTypes)
                await store.AddAsync(FilesOrganisation.CreateOrganisation(type, $"{type} One", folderId));

            var reopened = new FilesOrganisationStore(path);
            var loaded = await reopened.ListAsync();
            Assert.Equal(FilesOrganisation.RecordTypes.Count, loaded.Count);
            var byType = loaded.ToDictionary(org => org.Type);
            Assert.Equal(FilesOrganisation.UnsectionedSectionName, byType[FilesOrganisation.ProjectType].Sections.Single().Name);
            Assert.Equal("Root", byType[FilesOrganisation.TreeType].Sections.Single().Name);
            Assert.Equal("All", byType[FilesOrganisation.SmartType].Setting("mode"));
            Assert.Equal("Created", byType[FilesOrganisation.TimelineType].Setting("dateSource"));
            Assert.Equal("Stage 1", byType[FilesOrganisation.PipelineType].Sections.Single().Name);
            Assert.Contains("Name", byType[FilesOrganisation.CatalogueType].Setting("fields"));
            Assert.Equal("0", byType[FilesOrganisation.StashType].Setting("position"));
            Assert.Equal("Column 1", byType[FilesOrganisation.MatrixType].Setting("columns"));
            Assert.Equal("Pop-up", byType[FilesOrganisation.SheetType].Setting("openingPolicy"));
            Assert.Equal("Stage 1", byType[FilesOrganisation.PipelineType].SectionNameForItem(Guid.NewGuid().ToString("D")));
            Assert.All(loaded, org => Assert.Equal(org, byType[org.Type]));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                FilesOrganisation.CreateOrganisation("Folder", "Plain", folderId));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("CreatePipeline", "Pipeline")]
    [InlineData("CreateSheet", "Sheet")]
    public async Task ProviderCreatesOrganisationFolderLikeAFolder(string operationName, string type)
    {
        var directory = Path.Combine(Path.GetTempPath(), "files-org-prov2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var provider = new DurableDriveProvider(Path.Combine(directory, "files.json"),
                new FilesLocationId(Guid.NewGuid()), "org-owner");
            var now = DateTimeOffset.UtcNow;
            var operation = new FilesOperation(new(Guid.NewGuid()), "org-owner", HostedItemId.New(), null, null,
                operationName, null, null, FilesOperationState.Pending, now, now, null, null);
            var created = await provider.MutateAsync(operation, "My Organisation", default);
            Assert.True(created.IsSuccess, created.Error?.Message);
            var item = (await provider.GetAsync(operation.ItemId, default)).Value!;
            Assert.Equal(HostedItemKind.Folder, item.Kind);
            Assert.Equal(type, FilesOrganisation.CreateOrganisation(type, "x", null).Type);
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
