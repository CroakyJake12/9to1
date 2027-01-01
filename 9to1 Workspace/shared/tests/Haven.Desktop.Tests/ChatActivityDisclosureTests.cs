using System.Runtime.ExceptionServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.UI;
using Haven.UI.Components;
using HavenOS.Home.Core;
using Transcript = Haven.Desktop.Tests.TranscriptControls;
using Avalonia.VisualTree;
using HavenContainer = Haven.UI.Components.Container;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Tests;

/// <summary>Actual retained message/tool templates, native input and approved theme owners.
/// Controlled tool observations qualify presentation, not external execution or artifact readiness.</summary>
public sealed class ChatActivityDisclosureTests
{
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public Task Completed_receipts_collapse_without_replacing_the_response_or_generated_owner() =>
        InSceneAsync(async rig =>
        {
            var activity = Activity("Read source", "The selected source was read.");
            var reply = Reply([activity]);
            rig.Scene.SyncMessages([reply]);
            var generated = new HavenContainer { Name = "ActualOwnedGeneratedView" };
            generated.Add(new HavenText { Content = "Retained generated view" });
            rig.Scene.SetGeneratedContent(reply.Id, [generated]);
            await PumpAsync(rig.Window);
            var message = Transcript.Message(rig.Scene, reply.Id);
            var body = Transcript.Body(message);
            var semanticActions = 0;
            rig.Scene.MessageActionRequested += (_, _) => semanticActions++;
            rig.Scene.SendRequested += (_, _) => semanticActions++;
            rig.Scene.StopRequested += (_, _) => semanticActions++;
            Assert.Empty(Transcript.Tools(message));
            Assert.Contains("1 tool call", Transcript.Summary(message));
            Transcript.Press(Transcript.History(message));
            await PumpAsync(rig.Window);
            var tool = Transcript.Tool(message, activity.Title);
            Assert.Contains("Completed", Transcript.Text(tool));
            Assert.Contains(activity.Detail, Transcript.Text(tool));
            Assert.Same(message, Transcript.Message(rig.Scene, reply.Id));
            Assert.Same(body, Transcript.Body(message));
            Assert.Same(generated, Assert.Single(Transcript.Generated(message).Children));
            Transcript.Press(Transcript.History(message));
            await PumpAsync(rig.Window);
            Assert.Empty(Transcript.Tools(message));
            Assert.Equal(0, semanticActions);
        });

    [AvaloniaFact]
    public Task Each_response_keeps_its_own_disclosure_across_updates_and_transcript_reordering() =>
        InSceneAsync(async rig =>
        {
            var firstActivity = Activity("First response", "First exact observation.");
            var secondActivity = Activity("Second response", "Second exact observation.");
            var first = Reply([firstActivity]); var second = Reply([secondActivity]);
            rig.Scene.SyncMessages([first, second]);
            await PumpAsync(rig.Window);
            var firstItem = Transcript.Message(rig.Scene, first.Id);
            var secondItem = Transcript.Message(rig.Scene, second.Id);
            Transcript.Press(Transcript.History(firstItem));
            await PumpAsync(rig.Window);
            var firstTool = Transcript.Tool(firstItem, firstActivity.Title);
            rig.Scene.SyncMessages([second, first]);
            var later = Activity("Later result", "A later observation for the same first response.");
            rig.Scene.UpdateMessage(first with { IsStreaming = true, Content = "More text", ToolActivities = [firstActivity, later] });
            await PumpAsync(rig.Window);
            Assert.Same(firstItem, Transcript.Message(rig.Scene, first.Id));
            Assert.Same(secondItem, Transcript.Message(rig.Scene, second.Id));
            Assert.Same(firstTool, Transcript.Tool(firstItem, firstActivity.Title));
            Assert.Collection(Transcript.Tools(firstItem),
                tool => Assert.Contains(firstActivity.Title, Transcript.Text(tool)),
                tool => Assert.Contains(later.Title, Transcript.Text(tool)));
            Assert.Empty(Transcript.Tools(secondItem));
            Assert.Equal(new[] { second.Id, first.Id }, Transcript.Rows(rig.Scene).Select(Transcript.MessageId));
        });

    [AvaloniaFact]
    public Task A_later_failure_stays_visible_in_the_summary_without_overriding_an_explicit_collapse() =>
        InSceneAsync(async rig =>
        {
            var completed = Activity("Inspect source", "Source inspected.");
            var reply = Reply([completed]) with { IsStreaming = true };
            rig.Scene.SyncMessages([reply]);
            await PumpAsync(rig.Window);
            var item = Transcript.Message(rig.Scene, reply.Id);
            Transcript.Press(Transcript.History(item));
            await PumpAsync(rig.Window);
            Assert.Single(Transcript.Tools(item));
            Transcript.Press(Transcript.History(item));
            var failed = Activity("Run check", "The check returned an error.", succeeded: false);
            rig.Scene.UpdateMessage(reply with { IsStreaming = false, ToolActivities = [completed, failed] });
            await PumpAsync(rig.Window);
            Assert.Empty(Transcript.Tools(item));
            Assert.Contains("2 tool calls · 1 failed", Transcript.Summary(item));
            Assert.True(Transcript.History(item).IsEffectivelyVisible);
            Transcript.Press(Transcript.History(item));
            await PumpAsync(rig.Window);
            Assert.Contains("Failed", Transcript.Text(Transcript.Tool(item, failed.Title)));
        });

    [AvaloniaFact]
    public Task Observed_streaming_and_deferred_results_do_not_claim_a_completed_follow_up() =>
        InSceneAsync(async rig =>
        {
            var activity = Activity("Read input", "The input was read.");
            var reply = Reply([activity]) with { IsStreaming = true };
            rig.Scene.SyncMessages([reply]);
            await PumpAsync(rig.Window);
            var item = Transcript.Message(rig.Scene, reply.Id);
            Transcript.Press(Transcript.History(item));
            await PumpAsync(rig.Window);
            Assert.Contains(activity.Title, Transcript.Text(item));
            rig.Scene.UpdateMessage(reply with { IsStreaming = false });
            await PumpAsync(rig.Window);
            Assert.Contains("Completed", Transcript.Text(Transcript.Tool(item, activity.Title)));
            var deferred = Activity("Owned continuation", "A continuation was registered for the failed result.", succeeded: false)
                with { HasDeferredInvocations = true };
            rig.Scene.UpdateMessage(reply with { IsStreaming = false, ToolActivities = [deferred] });
            await PumpAsync(rig.Window);
            Assert.Contains("Failed · follow-up registered", Transcript.Text(Transcript.Tool(item, deferred.Title)));
            Assert.Contains("1 tool call · 1 failed · 1 follow-up registered", Transcript.Summary(item));
            Assert.DoesNotContain(activity.Title, Transcript.Text(item));
            Assert.DoesNotContain("Completed", Transcript.Text(item));
        });

    [AvaloniaFact]
    public Task Removed_response_controls_cannot_change_a_replacement_response_or_a_retired_scene() =>
        InSceneAsync(async rig =>
        {
            var activity = Activity("Old result", "Retained source.");
            var reply = Reply([activity]);
            rig.Scene.SyncMessages([reply]);
            await PumpAsync(rig.Window);
            var old = Transcript.History(Transcript.Message(rig.Scene, reply.Id));
            Transcript.Press(old);
            await PumpAsync(rig.Window);
            rig.Scene.SyncMessages([]);
            await PumpAsync(rig.Window);
            rig.Scene.SyncMessages([reply]);
            await PumpAsync(rig.Window);
            var row = Transcript.Message(rig.Scene, reply.Id);
            var replacement = Transcript.History(row);
            Assert.NotSame(old, replacement);
            Transcript.Press(old);
            await PumpAsync(rig.Window);
            Assert.Empty(Transcript.Tools(row));
            Transcript.Press(replacement);
            await PumpAsync(rig.Window);
            Assert.Single(Transcript.Tools(row));
            rig.Scene.Dispose();
            Transcript.Press(replacement);
            await PumpAsync(rig.Window);
            Assert.False(replacement.IsAttachedToVisualTree());
        });

    [AvaloniaTheory]
    [InlineData("Glow", 720, 650)]
    [InlineData("Glow", 1440, 900)]
    [InlineData("Professional", 720, 650)]
    [InlineData("Professional", 1440, 900)]
    public Task Authored_activity_is_keyboard_reachable_and_bounded_in_both_approved_themes(string theme, int width, int height) =>
        InSceneAsync(async rig =>
        {
            var completed = Activity("Inspect selected source", "Read the selected source and recorded its current state.");
            var failed = Activity("Run the selected check", "The check returned an error. Its original result is retained.", succeeded: false);
            var reply = Reply([completed, failed]);
            rig.Scene.SyncMessages([new(Guid.NewGuid(), MessageRole.User, "Check the source and explain the result.", "", false, default), reply]);
            rig.Scene.Input.Text = "Keep this draft while I inspect the results.";
            await PumpAsync(rig.Window);
            var item = Transcript.Message(rig.Scene, reply.Id);
            var toggle = Transcript.History(item);
            Assert.Empty(Transcript.Tools(item));
            Assert.Contains("2 tool calls · 1 failed", Transcript.Summary(item));
            Capture(rig.Window, $"spaces-activity-collapsed-{theme}-{width}x{height}.png");
            Assert.True(toggle.Focus());
            rig.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            rig.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            await PumpAsync(rig.Window);
            rig.Scene.ScrollToEnd();
            await PumpAsync(rig.Window);
            var last = Transcript.Tool(item, failed.Title);
            var lastRow = Transcript.Bounds(last, rig.Window);
            var scroll = Transcript.Scroll(rig.Scene);
            var viewport = Transcript.Bounds(scroll, rig.Window);
            Assert.True(lastRow.Width > 0 && lastRow.Height > 0);
            Assert.InRange(lastRow.Top, viewport.Top, viewport.Bottom);
            Assert.True(lastRow.Bottom <= viewport.Bottom + .5);
            Assert.InRange(scroll.Extent.Width - scroll.Viewport.Width, -.5, .5);
            Assert.True(rig.Scene.ComposerHost.Bounds.Bottom <= rig.Host.SurfaceMetrics.Viewport.Height + .5);
            Assert.Equal("Keep this draft while I inspect the results.", rig.Scene.Input.Text);
            Assert.Equal(CuiThemeCatalog.Parse(theme), CuiSurfacePaletteCatalog.ActiveTheme);
            Assert.Equal((byte)255, Assert.IsAssignableFrom<ISolidColorBrush>(rig.Window.Background).Color.A);
            Capture(rig.Window, $"spaces-activity-expanded-{theme}-{width}x{height}.png");
        }, theme, width, height);

    private static ToolActivity Activity(string title, string detail, bool succeeded = true) =>
        new(Guid.NewGuid(), title, detail, succeeded, TimeSpan.FromMilliseconds(850), DateTimeOffset.UnixEpoch);
    private static ChatSceneMessage Reply(IReadOnlyList<ToolActivity> activities) =>
        new(Guid.NewGuid(), MessageRole.Assistant, "The observed results are recorded below.", "Assistant", false,
            new(ChatProgressText.Format(false, 12, "Provider detail remains in the source owner."), null, null), activities, "Observed model");
    private sealed record SceneCase(ChatHavenScene Scene, HavenSceneControl Host, Window Window);

    private async Task InSceneAsync(Func<SceneCase, Task> body, string theme = "Professional", int width = 1000, int height = 720)
    {
        var previousTheme = CuiSurfacePaletteCatalog.ActiveTheme;
        var previousAppearance = CuiThemeScopeApplier.DetectAppearance();
        var previousOverride = CuiSurfacePaletteCatalog.OverrideAccent;
        var previousAccent = CuiSurfacePaletteCatalog.AccentOverride;
        var previousVariant = Avalonia.Application.Current?.RequestedThemeVariant;
        var directory = Directory.CreateTempSubdirectory("spaces-activity-theme-").FullName;
        var failures = new List<Exception>();
        UserPreferencesService? preferences = null;
        NativeHomeThemePreferences? themeOwner = null;
        ChatHavenScene? scene = null;
        Window? window = null;
        IDisposable? backgroundBinding = null;
        try
        {
            preferences = new UserPreferencesService(new ThemePaths(directory));
            var file = Path.Combine(directory, "native-home.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new
            { havenUiThemeName = theme, havenUiAppearance = (int)HavenUiAppearance.Dark }), _token);
            themeOwner = new NativeHomeThemePreferences(file, new(HomeDataScope.DeviceLocal, "activity-capture"),
                UserPreferencesService.ProjectLegacyHomeTheme, _ => ValueTask.FromResult(true),
                action => Dispatcher.UIThread.Post(action), preferences.ApplyHomeThemePresentation);
            var resolver = new ChatGenUiNativeControlResolver();
            scene = new ChatHavenScene(resolver);
            var host = new HavenSceneControl(new HavenDesktopImageResolver(), resolver) { Root = scene.Root };
            window = new Window { Width = width, Height = height, Content = host };
            backgroundBinding = window.Bind(Window.BackgroundProperty, window.GetResourceObservable("CuiBackgroundBrush"));
            scene.SetConversationHeader(new object(), "Activity for this conversation", "Observed model");
            await themeOwner.RefreshAsync(_token);
            window.Show();
            await Task.WhenAll(scene.HeaderInitialization, scene.ComposerInitialization);
            await PumpAsync(window);
            Assert.Equal(theme, themeOwner.Current.Name);
            Assert.False(themeOwner.Context.Current.UsedFallback);
            await body(new(scene, host, window));
        }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            if (scene is not null)
            {
                try { scene.Dispose(); } catch (Exception error) { failures.Add(error); }
                static Task Admit(Func<Task> close)
                { try { return close(); } catch (Exception error) { return Task.FromException(error); } }
                var close = Task.WhenAll(Admit(scene.JoinHeaderCloseAndReleaseAsync),
                    Admit(scene.JoinComposerCloseAndReleaseAsync), Admit(scene.JoinRecoveryCloseAndReleaseAsync));
                try { await close; }
                catch (Exception error)
                {
                    if (close.Exception is { } aggregate) failures.AddRange(aggregate.InnerExceptions);
                    else failures.Add(error);
                }
            }
            try { if (window is not null) { window.Content = null; window.Close(); } backgroundBinding?.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            try { if (themeOwner is not null) await themeOwner.DisposeAsync(); }
            catch (Exception error) { failures.Add(error); }
            try
            {
                preferences?.ApplyAccentOverride(previousOverride,
                    previousAccent is { } accent ? CuiAccentCatalog.Name(accent) : null, save: false);
                preferences?.ApplyThemeChoice(CuiThemeCatalog.Name(previousTheme), save: false);
                preferences?.ApplyAppearance((HavenUiAppearance)previousAppearance, save: false);
                CuiSurfacePaletteCatalog.OverrideAccent = previousOverride;
                CuiSurfacePaletteCatalog.AccentOverride = previousAccent;
                CuiThemeScopeApplier.ApplyGlobalTheme(previousTheme, appearanceOverride: previousAppearance);
                if (Avalonia.Application.Current is { } application && previousVariant is not null)
                    application.RequestedThemeVariant = previousVariant;
            }
            catch (Exception error) { failures.Add(error); }
            try { Directory.Delete(directory, true); } catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Activity test and original scene cleanup failures are retained.", failures);
    }

    private static async Task PumpAsync(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        }
    }
    private static void Capture(Window window, string filename)
    {
        if (Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Width, (int)window.Height), new Vector(96, 96));
        bitmap.Render(window); bitmap.Save(Path.Combine(directory, filename));
    }
    private sealed class ThemePaths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "unused.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }
}
