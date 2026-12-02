using Xunit;

namespace CakeOS.Apps.Boards.App.Tests;

/// <summary>
/// Several tests use the shared in-memory board store and clear it during setup.
/// Keep those tests out of parallel execution so one test cannot erase another's
/// just-saved board between save and reopen. Bootstrap the UI thread before any
/// test creates a view model: session callbacks can touch the dispatcher even
/// when a test never creates a control.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BoardSessionTestCollection : ICollectionFixture<BoardUiFixture>
{
    public const string Name = "Board session store";
}

public sealed class BoardUiFixture
{
    public BoardUiFixture() => TestUiThread.Run(static () => { });
}
