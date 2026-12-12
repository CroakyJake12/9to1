using Xunit;

namespace HavenOS.Files.Tests;

public sealed class FilesFavouritesStoreTests : IDisposable
{
	private readonly string _tempDir;

	public FilesFavouritesStoreTests()
	{
		_tempDir = Path.Combine(Path.GetTempPath(), $"files-fav-tests-{Guid.NewGuid():N}");
		Directory.CreateDirectory(_tempDir);
	}

	public void Dispose()
	{
		if (Directory.Exists(_tempDir))
			Directory.Delete(_tempDir, recursive: true);
	}

	private string StorePath => Path.Combine(_tempDir, "favourites.json");

	[Fact]
	public async Task AddFavourite_PersistsAndReloads_ExactSetAndOrder()
	{
		var id1 = HostedItemId.New();
		var id2 = HostedItemId.New();
		var id3 = HostedItemId.New();

		var store = new FilesFavouritesStore(StorePath);
		await store.AddFavouriteAsync(id1);
		await store.AddFavouriteAsync(id2);
		await store.AddFavouriteAsync(id3);

		// Reload fresh session
		var reloaded = new FilesFavouritesStore(StorePath);
		var favourites = await reloaded.GetFavouritesAsync();

		Assert.Equal(3, favourites.Count);
		Assert.Equal(id1.ToString(), favourites[0]);
		Assert.Equal(id2.ToString(), favourites[1]);
		Assert.Equal(id3.ToString(), favourites[2]);
	}

	[Fact]
	public async Task AddDuplicateFavourite_DoesNotDuplicate()
	{
		var id = HostedItemId.New();
		var store = new FilesFavouritesStore(StorePath);
		await store.AddFavouriteAsync(id);
		await store.AddFavouriteAsync(id);

		var favourites = await store.GetFavouritesAsync();
		Assert.Single(favourites);
		Assert.Equal(id.ToString(), favourites[0]);
	}

	[Fact]
	public async Task RemoveFavourite_RoundTrips()
	{
		var id1 = HostedItemId.New();
		var id2 = HostedItemId.New();

		var store = new FilesFavouritesStore(StorePath);
		await store.AddFavouriteAsync(id1);
		await store.AddFavouriteAsync(id2);
		await store.RemoveFavouriteAsync(id1);

		// Reload fresh session
		var reloaded = new FilesFavouritesStore(StorePath);
		var favourites = await reloaded.GetFavouritesAsync();

		Assert.Single(favourites);
		Assert.Equal(id2.ToString(), favourites[0]);
	}

	[Fact]
	public async Task RemoveNonExistentFavourite_IsNoOp()
	{
		var id1 = HostedItemId.New();
		var id2 = HostedItemId.New();

		var store = new FilesFavouritesStore(StorePath);
		await store.AddFavouriteAsync(id1);
		await store.RemoveFavouriteAsync(id2);

		var favourites = await store.GetFavouritesAsync();
		Assert.Single(favourites);
		Assert.Equal(id1.ToString(), favourites[0]);
	}

	[Fact]
	public async Task IsFavourite_ReturnsCorrectStatus()
	{
		var id = HostedItemId.New();
		var otherId = HostedItemId.New();

		var store = new FilesFavouritesStore(StorePath);
		Assert.False(await store.IsFavouriteAsync(id));

		await store.AddFavouriteAsync(id);
		Assert.True(await store.IsFavouriteAsync(id));
		Assert.False(await store.IsFavouriteAsync(otherId));

		await store.RemoveFavouriteAsync(id);
		Assert.False(await store.IsFavouriteAsync(id));
	}

	[Fact]
	public async Task EmptyStore_ReturnsEmptyList()
	{
		var store = new FilesFavouritesStore(StorePath);
		var favourites = await store.GetFavouritesAsync();
		Assert.Empty(favourites);
	}

	[Fact]
	public async Task AddFavourite_WithEmptyId_Throws()
	{
		var store = new FilesFavouritesStore(StorePath);
		await Assert.ThrowsAsync<ArgumentException>(() => store.AddFavouriteAsync(new HostedItemId(Guid.Empty)));
	}

	[Fact]
	public async Task RemoveFavourite_WithEmptyId_Throws()
	{
		var store = new FilesFavouritesStore(StorePath);
		await Assert.ThrowsAsync<ArgumentException>(() => store.RemoveFavouriteAsync(new HostedItemId(Guid.Empty)));
	}

	[Fact]
	public async Task FileAndFolderFavourites_CoexistInOrder()
	{
		var fileId = HostedItemId.New();
		var folderId = HostedItemId.New();
		var anotherFileId = HostedItemId.New();

		var store = new FilesFavouritesStore(StorePath);
		await store.AddFavouriteAsync(fileId);
		await store.AddFavouriteAsync(folderId);
		await store.AddFavouriteAsync(anotherFileId);

		// Reload fresh session
		var reloaded = new FilesFavouritesStore(StorePath);
		var favourites = await reloaded.GetFavouritesAsync();

		Assert.Equal(3, favourites.Count);
		Assert.Equal(fileId.ToString(), favourites[0]);
		Assert.Equal(folderId.ToString(), favourites[1]);
		Assert.Equal(anotherFileId.ToString(), favourites[2]);
	}
}
