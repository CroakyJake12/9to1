using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Infrastructure;
using HavenOS.Apps.Browse;
using HavenOS.Apps.Spaces;
using HavenOS.Home.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaTheory]
    [InlineData("missing")]
    [InlineData("wrong-mode")]
    [InlineData("wrong-kind")]
    [InlineData("temporary")]
    [InlineData("archived")]
    [InlineData("moved")]
    [InlineData("missing-space")]
    [InlineData("malformed")]
    public async Task Unavailable_saved_Chat_preserves_its_address_and_can_close_without_a_replacement(string scenario)
        => await VerifyUnavailableSavedChatAsync(scenario, readFailure: false);

    [AvaloniaTheory]
    [InlineData("space-missing")]
    [InlineData("space-archived")]
    [InlineData("space-malformed")]
    public async Task Unavailable_selected_Space_preserves_its_address_and_can_close_without_a_replacement(string scenario)
        => await VerifyUnavailableSavedChatAsync(scenario, readFailure: false);

    [AvaloniaFact]
    public async Task Saved_Chat_repository_failure_remains_an_original_failure_at_close()
        => await VerifyUnavailableSavedChatAsync("missing", readFailure: true);

    private static async Task VerifyUnavailableSavedChatAsync(string scenario, bool readFailure)
    {
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(15);
        await using var rig = new Rig(temporary: false);
        using var paths = new ObservationPaths();
        Directory.CreateDirectory(paths.DataDirectory);
        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(paths.DataDirectory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var principal = new OperatingSystemPrincipalSource();
        await using var home = new HomeNativeWindowsComposition(
            new FileHomeCoreStateStore(Path.Combine(paths.DataDirectory, "home.json")), principal, paths,
            new("9to1.home.spaces.unavailable." + Guid.NewGuid().ToString("N")));
        var spaces = new SpaceRegistry(new ObservationSettings());
        var space = await spaces.CreateAsync("Saved target scope", cancellationToken: token);
        var spaceTarget = scenario.StartsWith("space-", StringComparison.Ordinal);
        if (scenario == "space-archived")
            await spaces.SetArchivedAsync(space.Id, true, token);
        var conversation = rig.Conversation with
        {
            Id = Guid.NewGuid(), Mode = HavenMode.Chat, Kind = ConversationKind.Chat,
            SpaceId = space.Id, IsTemporary = false, IsArchived = false
        };
        conversation = scenario switch
        {
            "wrong-mode" => conversation with { Mode = HavenMode.Tasks },
            "wrong-kind" => conversation with { Kind = ConversationKind.Task },
            "temporary" => conversation with { IsTemporary = true },
            "archived" => conversation with { IsArchived = true },
            "moved" or "missing-space" => conversation with { SpaceId = Guid.NewGuid() },
            _ => conversation
        };
        rig.Conversations.Current = scenario == "missing" ? null : conversation;
        var expectedAddress = AppContentAddress.Parse(scenario switch
        {
            "space-missing" => $"9to1://spaces/selected/{Guid.NewGuid():D}",
            "space-archived" => $"9to1://spaces/selected/{space.Id:D}",
            "space-malformed" => "9to1://spaces/selected/not-a-guid",
            "malformed" => "9to1://spaces/chat/not-a-guid",
            "missing-space" => $"9to1://spaces/chat/{conversation.Id:D}",
            _ => $"9to1://spaces/selected/{space.Id:D}/chat/{conversation.Id:D}"
        });
        var injectedFailure = new IOException("Controlled saved Chat read failure.");
        var repository = readFailure
            ? NativeComposerProxy<IConversationRepository>((name, _) => name switch
            {
                "GetAsync" => Task.FromException<Conversation?>(injectedFailure),
                "GetBySpaceAsync" or "GetRecentAsync" => Task.FromResult<IReadOnlyList<Conversation>>([]),
                _ => throw new InvalidOperationException("Unexpected repository operation: " + name)
            })
            : rig.Conversations;
        var services = new ServiceCollection();
        services.AddHavenInfrastructure();
        services.AddHavenOwnedWindowsHomeDomain(home, paths, principal);
        services.AddSingleton(spaces);
        services.AddSingleton<HavenEventBus>();
        services.AddSingleton(rig.Service);
        services.AddSingleton<IConversationSafetyService>(new Safety());
        services.AddSingleton<IConversationRepository>(repository);
        services.AddSingleton(new NativeComposerDraftStore().Source);
        services.AddSingleton(new UserPreferencesService(paths));
        var modelReads = 0;
        services.AddSingleton(NativeComposerProxy<IProviderModelClient>((name, _) =>
        {
            modelReads++;
            throw new InvalidOperationException("Unavailable saved Chat cannot request a model: " + name);
        }));
        await using var provider = services.BuildServiceProvider();
        using var appLifetime = new CancellationTokenSource();
        using var windowLifetime = new CancellationTokenSource();
        await provider.GetRequiredService<IAppDatabase>().InitializeAsync(token);
        await home.StartOriginalAsync().WaitAsync(timeout, token);
        var actor = (await home.Profiles.GetCurrentAsync(token))!;
        var factory = SpacesBrowseAppContentFactory.BindOriginalSameProcess(provider, home,
            appLifetime.Token, windowLifetime.Token);
        var session = Assert.IsType<SpacesBrowseAppContentSession>(factory.CreateSession(
            new(Guid.NewGuid(), expectedAddress, actor.ProfileId, BrowserTabPrivacy.Standard)));
        var writes = rig.Conversations.Writes;
        CuiSceneHost? diagnostic = null;
        Exception? closed = null;
        try
        {
            var initialized = session.InitializeAsync(token);
            var initializationFailure = await Record.ExceptionAsync(() => initialized.WaitAsync(timeout, token));
            Assert.Equal(expectedAddress, session.Address);
            Assert.Equal(writes, rig.Conversations.Writes);
            Assert.Equal(0, modelReads);
            if (readFailure)
            {
                Assert.Same(injectedFailure, initializationFailure);
                Assert.True(initialized.IsFaulted);
                Assert.Null(session.UnavailableConversationHost);
            }
            else
            {
                Assert.Null(initializationFailure);
                Assert.True(initialized.IsCompletedSuccessfully);
                Assert.True(session.IsPublicationCurrent);
                diagnostic = Assert.IsType<CuiSceneHost>(session.UnavailableConversationHost);
                Assert.Equal(CuiSceneAvailabilityState.Unavailable, diagnostic.Availability!.State);
                Assert.Equal(spaceTarget ? "spaces-selected-space-unavailable" : "spaces-saved-chat-unavailable", diagnostic.Availability.Code);
                Assert.Contains(spaceTarget ? "This Space is unavailable" : "This saved chat is unavailable", diagnostic.Availability.Message);
                Assert.Null(session.CaptureSelectedChatModelTarget());
                Assert.True(await session.TryPrepareToCloseAsync(token).WaitAsync(timeout, token));
            }
        }
        finally
        {
            closed = await Record.ExceptionAsync(() => session.CloseAndDrainAsync().WaitAsync(timeout, token));
        }
        if (readFailure)
        {
            var retained = Assert.IsType<AggregateException>(closed);
            Assert.Contains(injectedFailure, retained.Flatten().InnerExceptions);
            Assert.False(session.CanRetireOriginalView);
        }
        else
        {
            Assert.Null(closed);
            Assert.True(session.CanRetireOriginalView);
            Assert.True(diagnostic!.OriginalClose!.IsCompletedSuccessfully);
        }
        Assert.Equal(writes, rig.Conversations.Writes);
        Assert.Equal(0, modelReads);
    }
}
