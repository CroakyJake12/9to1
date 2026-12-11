using Xunit;

namespace HavenOS.Files.CUI.Tests;

public class FavouritesStoreTests
{
    [Fact]
    public async Task FavouritesRoundTripAcrossReopenAndRemoval()
    {
        var directory = Path.Combine(Path.GetTempPath(), "files-favourites-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "presentations.json");
            var first = new HostedItemId(Guid.NewGuid());
            var second = new HostedItemId(Guid.NewGuid());
            var store = new FilesFolderPresentationStore(path);
            Assert.Empty(await store.ListFavouriteIdsAsync());
            await store.SetFavouriteAsync(first, true);
            await store.SetFavouriteAsync(second, true);
            await store.SetFavouriteAsync(first, true); // idempotent

            var reopened = new FilesFolderPresentationStore(path);
            var ids = await reopened.ListFavouriteIdsAsync();
            Assert.Equal(2, ids.Count);
            Assert.Contains(first, ids);
            Assert.Contains(second, ids);

            await reopened.SetFavouriteAsync(first, false);
            var after = await new FilesFolderPresentationStore(path).ListFavouriteIdsAsync();
            Assert.Single(after);
            Assert.Equal(second, after[0]);
        }
        finally { Directory.Delete(directory, true); }
    }
}
