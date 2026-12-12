using Xunit;

namespace HavenOS.Files.Tests;

public sealed class FilesRecentsStoreTests : IDisposable
{
	private readonly string _tempDir;

	public FilesRecentsStoreTests()
	{
		_tempDir = Path.Combine(Path.GetTempPath(), $"files-recents-tests-{Guid.NewGuid():N}");
		Directory.CreateDirectory(_tempDir);
	}

	public void Dispose()
	{
		if (Directory.Exists(_tempDir))
			Directory.Delete(_tempDir, recursive: true);
	}

	private string StorePath => Path.Combine(_tempDir, "recents.json");

	[Fact]
	public async Task RecordOpen_PersistsAndReloads_MostRecentFirst()
	{
		var id1 = HostedItemId.New();
		var id2 = HostedItemId.New();

		var store = new FilesRecentsStore(StorePath);
		await store.RecordOpenAsync(id1);
		await store.RecordOpenAsync(id2);

		// Reload fresh session
		var reloaded = new FilesRecentsStore(StorePath);
		var recents = await reloaded.GetRecentsAsync();

		Assert.Equal(2, recents.Count);
		Assert.Equal(id2.ToString(), recents[0]);
		Assert.Equal(id1.ToString(), recents[1]);
	}

	[Fact]
	public async Task RecordOpen_Duplicate_MovesToTop()
	{
		var id1 = HostedItemId.New();
		var id2 = HostedItemId.New();

		var store = new FilesRecentsStore(StorePath);
		await store.RecordOpenAsync(id1);
		await store.RecordOpenAsync(id2);
		await store.RecordOpenAsync(id1);

		var recents = await store.GetRecentsAsync();
		Assert.Equal(2, recents.Count);
		Assert.Equal(id1.ToString(), recents[0]);
		Assert.Equal(id2.ToString(), recents[1]);
	}

	[Fact]
	public async Task RecordOpen_EmptyStore_ReturnsEmpty()
	{
		var store = new FilesRecentsStore(StorePath);
		var recents = await store.GetRecentsAsync();
		Assert.Empty(recents);
	}

	[Fact]
	public async Task RecordOpen_EmptyId_Throws()
	{
		var store = new FilesRecentsStore(StorePath);
		await Assert.ThrowsAsync<ArgumentException>(() => store.RecordOpenAsync(default));
	}
}
