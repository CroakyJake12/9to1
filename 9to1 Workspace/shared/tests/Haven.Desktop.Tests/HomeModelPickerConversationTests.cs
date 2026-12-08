using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.Services;
using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class HomeModelPickerConversationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Model = "qwen3.8-flash-next-alora-multimodal-20261126";

    [Fact]
    public async Task Picker_search_retains_selected_identity_across_roles_settings_and_None_without_route_mutation()
    {
        var source = new ConversationSource();
        var routes = new Routes();
        var controller = NewController(routes, source);
        await controller.OpenAsync("User", "chat", Token);
        var bindings = new HomeModelPickerConversationBindings(controller.Surface, () => true);
        var notifications = 0;
        ((INotifyPropertyChanged)bindings).PropertyChanged += (_, _) => notifications++;
        Assert.True(bindings.TrySetValue("CompactSpecialistQuery", "beta"));
        var row = Assert.Single(Value<IReadOnlyList<HomeModelPickerSpecialistRow>>(bindings, "CompactSpecialists"));
        Assert.Equal(source.Beta.Id.ToString("D"), Value<string>(row, "Identity"));
        Assert.True(bindings.TryGetItemValue(row, "Selection", out var choice));
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactSpecialist,
            SpecialistSelection: Assert.IsType<HomeModelPickerSpecialistSelection>(choice)), Token)).Succeeded);
        Assert.Equal(source.Beta.Name, Value<string>(bindings, "CompactParticipantName"));

        Assert.True(bindings.TrySetValue("CompactSpecialistQuery", "unmatched"));
        Assert.Empty(Value<IReadOnlyList<HomeModelPickerSpecialistRow>>(bindings, "CompactSpecialists"));
        Assert.Equal(source.Beta.Name, Value<string>(bindings, "CompactParticipantName"));
        controller.Surface.SetSettingsOpen(true); controller.Surface.SetSettingsOpen(false);
        Assert.Equal("unmatched", Value<string>(bindings, "CompactSpecialistQuery"));
        await controller.ExecuteAsync(new(HomeModelPickerAction.SelectCompactRole, Category: "vision"), Token);
        Assert.False(Value<bool>(bindings, "CanChooseCompactSpecialist"));
        Assert.Contains("unavailable", Value<string>(bindings, "CompactParticipantName"), StringComparison.OrdinalIgnoreCase);
        await controller.ExecuteAsync(new(HomeModelPickerAction.SelectCompactRole, Category: "chat"), Token);
        Assert.Equal(source.Beta.Name, Value<string>(bindings, "CompactParticipantName"));
        Assert.Equal("unmatched", Value<string>(bindings, "CompactSpecialistQuery"));
        var none = Value<HomeModelPickerSpecialistSelection>(bindings, "CompactSpecialistNoneSelection");
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactSpecialist, SpecialistSelection: none), Token)).Succeeded);
        Assert.Equal("None", Value<string>(bindings, "CompactParticipantName"));
        Assert.Equal(2, source.Selections); Assert.Equal(0, routes.Writes); Assert.True(notifications > 0);
        Assert.False(bindings.TrySetValue("CompactContextCapacity", "262144"));
    }

    [Fact]
    public async Task Configured_context_uses_exact_Chat_model_and_preserves_524288_without_preferences_or_pending_route_substitution()
    {
        var source = new ConversationSource(); var routes = new Routes();
        var controller = NewController(routes, source);
        await controller.OpenAsync("User", "chat", Token);
        Assert.Equal($"Configured context: {524288:N0} tokens.", Value<string>(controller.Surface, "CompactConversationContext"));
        Assert.Contains("pinned", Value<string>(controller.Surface, "CompactContextChangeMessage"), StringComparison.Ordinal);
        source.Snapshot = source.Snapshot with { SelectedModelName = "another-provider:" + Model };
        await controller.ExecuteAsync(new(HomeModelPickerAction.RefreshConversation), Token);
        Assert.DoesNotContain($"{524288:N0}", Value<string>(controller.Surface, "CompactConversationContext"), StringComparison.Ordinal);
        Assert.Contains("no current context observation", Value<string>(controller.Surface, "CompactConversationContext"), StringComparison.Ordinal);
        Assert.Equal(0, routes.Writes);
    }

    [Fact]
    public async Task Refresh_keeps_a_removed_selected_Specialist_inspectable_without_defaulting_to_another_definition()
    {
        var source = new ConversationSource();
        source.Snapshot = source.Snapshot with { SelectedSpecialistId = source.Beta.Id,
            SelectedSpecialistName = source.Beta.Name, SelectedSpecialistVersion = source.Beta.Version };
        var controller = NewController(new Routes(), source);
        await controller.OpenAsync("User", "chat", Token);
        source.Snapshot = source.Snapshot with { Specialists = [source.Alpha] };
        await controller.ExecuteAsync(new(HomeModelPickerAction.RefreshConversation), Token);
        Assert.Equal(source.Beta.Name, Value<string>(controller.Surface, "CompactParticipantName"));
        Assert.Contains("no longer available", Value<string>(controller.Surface, "CompactParticipantMessage"), StringComparison.Ordinal);
        Assert.Equal(source.Beta.Id, Value<HomeModelPickerSpecialistSelection>(controller.Surface, "CompactSpecialistNoneSelection").ExpectedSpecialistId);
        Assert.Equal(0, source.Selections);
    }

    [Fact]
    public async Task Retired_picker_cannot_publish_a_delayed_conversation_read_or_write_its_search()
    {
        var source = new ConversationSource(); var controller = NewController(new Routes(), source);
        var current = true; controller.PublicationGate = () => current;
        await controller.OpenAsync("User", "chat", Token);
        source.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = controller.ExecuteAsync(new(HomeModelPickerAction.RefreshConversation), Token);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        current = false;
        source.Snapshot = source.Snapshot with { SelectedSpecialistId = source.Beta.Id, SelectedSpecialistName = source.Beta.Name };
        source.Held.SetResult(new(true, "Observed", "Changed source", source.Snapshot));
        await reading;
        Assert.Equal("None", Value<string>(controller.Surface, "CompactParticipantName"));
        var bindings = new HomeModelPickerConversationBindings(controller.Surface, () => current);
        Assert.False(bindings.TrySetValue("CompactSpecialistQuery", "foreign late input"));
    }

    [Fact]
    public void Requested_reasoning_slider_binding_commits_the_nearest_mapped_supported_level()
    {
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        surface.ApplyEffectiveReasoning(["low", "medium", "high"], "provider", "model", null, "medium");
        HomeModelPickerReasoningLevelSelection? committed = null;
        var bindings = new HomeModelPickerConversationBindings(surface, () => true, selection => committed = selection);

        var current = Value<double>(bindings, "CompactRequestedReasoningPercentage");
        Assert.Equal(70d, current, 3);
        Assert.Equal("70%", Value<string>(bindings, "CompactRequestedReasoning"));
        Assert.True(bindings.TrySetValue("CompactRequestedReasoningPercentage", 50d));

        Assert.NotNull(committed);
        Assert.Equal("provider", committed.ProviderId);
        Assert.Equal("model", committed.ModelId);
        Assert.Equal("low", committed.ReasoningLevelId);
        Assert.Equal("50%", Value<string>(bindings, "CompactRequestedReasoning"));
        Assert.Equal("35%", Value<string>(bindings, "CompactEffectiveReasoning"));
    }

    [AvaloniaFact]
    public void Picker_progress_and_discrete_slider_lower_through_the_registered_native_contract()
    {
        using var loader = new CuiControlLoader(new CuiControlRegistry());
        var document = new CuiRichParser().Parse("""
            <Cui><Page><Container Type="Vertical Stack">
              <Input id="probe-progress" Type="Progress" IsIndeterminate="true" />
              <Input id="probe-reasoning" Type="Slider" Minimum="0" Maximum="4" Value="2"
                     TickFrequency="2" IsSnapToTickEnabled="true" SmallChange="2" LargeChange="2" />
            </Container></Page></Cui>
            """);
        var result = loader.TryLoad(document);
        Assert.DoesNotContain(result.Diagnostics, item => item.Severity == CuiDiagnosticSeverity.Error);
        var root = Assert.IsAssignableFrom<Control>(result.Root);
        Assert.True(Find<ProgressBar>(root, "probe-progress").IsIndeterminate);
        var slider = Find<Slider>(root, "probe-reasoning");
        Assert.True(slider.IsSnapToTickEnabled);
        Assert.Equal(2d, slider.TickFrequency);
        Assert.Equal(2d, slider.SmallChange);
        Assert.Equal(2d, slider.LargeChange);
    }

    [AvaloniaTheory]
    [InlineData("Glow", 400)]
    [InlineData("Glow", 720)]
    [InlineData("Glow", 1440)]
    [InlineData("Professional", 400)]
    [InlineData("Professional", 720)]
    [InlineData("Professional", 1440)]
    [InlineData("Playful", 400)]
    [InlineData("Playful", 1440)]
    public async Task Authored_picker_keeps_actual_context_search_and_Specialist_controls_inside_viewport(string themeName, int width)
    {
        // Keep the current test cancellation token across Avalonia dispatcher continuations.
        var token = Token;
        var source = new ConversationSource(); var controller = new HomeModelPickerCuiController(
            new HomeModelPickerRouteEditor(new Routes()), conversationSource: source);
        using var theme = new CuiThemePreferenceContext(new PickerTheme(themeName));
        // Mirror the production picker loader: the authored footer glyphs (canonical settings gear
        // and chevron) resolve through the shared vector catalogue, as in the shipped host.
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry, Haven.Desktop.HavenUI.Backend.HavenPackagedSvgResolver.Resolve);
        using var loader = new CuiControlLoader(registry);
        loader.SetThemePreferenceContext(theme);
        loader.SetBindingContext(new HomeModelPickerConversationBindings(controller.Surface, () => true));
        loader.SetActionDispatcher(new PickerDispatcher(controller));
        var result = loader.TryLoad(controller.Surface.Document);
        Assert.DoesNotContain(result.Diagnostics, item => item.Severity == CuiDiagnosticSeverity.Error);
        var root = Assert.IsAssignableFrom<Control>(result.Root);
        var window = new Window { Width = width, Height = 900, Content = new ScrollViewer
            { Content = root, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        try
        {
            loader.WireBindings(root);
            await controller.OpenAsync("User", "chat", token);
            window.Show(); await PumpAsync(window);
            Assert.True(ButtonAt(root, "compact-model-main-role").TryFindResource("CuiWorkspaceBrush", out var workspaceBrush));
            window.Background = Assert.IsAssignableFrom<IBrush>(workspaceBrush);
            Assert.True(ButtonAt(root, "compact-model-main-role").TryFindResource("CuiEffectiveThemeName", out var actualTheme));
            Assert.Equal(themeName, actualTheme);
            Assert.DoesNotContain(root.GetVisualDescendants().OfType<Button>(), item => item.IsEffectivelyVisible &&
                item.Name is ("compact-model-context" or "compact-model-participant" or "compact-model-picker-edit" or "compact-model-get-more"));
            ButtonAt(root, "compact-model-collection").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
            Assert.True(ButtonAt(root, "compact-model-get-more").IsEffectivelyVisible);
            ButtonAt(root, "compact-model-context").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
            Assert.Contains($"{524288:N0}", Find<TextBlock>(root, "compact-model-configured-context").Text, StringComparison.Ordinal);
            ButtonAt(root, "compact-model-participant").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
            var search = Find<TextBox>(root, "compact-model-specialist-search");
            search.Text = "beta"; await PumpAsync(window);
            Assert.Equal("beta", Value<string>(controller.Surface, "CompactSpecialistQuery"));
            var beta = Assert.Single(root.GetVisualDescendants().OfType<Button>(),
                item => AutomationProperties.GetName(item) == source.Beta.Name);
            beta.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
            Assert.Equal(source.Beta.Name, Find<TextBlock>(root, "compact-model-participant-selection").Text);
            // The selected Specialist's accent surface must own both text inks.
            // An authored soft-chrome colour used to override the compound-button default.
            beta = Assert.Single(root.GetVisualDescendants().OfType<Button>(),
                item => AutomationProperties.GetName(item) == source.Beta.Name);
            var description = Assert.Single(beta.GetVisualDescendants().OfType<TextBlock>(),
                item => item.Text == source.Beta.Description);
            Assert.NotNull(beta.Foreground);
            Assert.Equal(beta.Foreground, description.Foreground);
            if (themeName == "Playful")
            {
                var fill = Assert.IsAssignableFrom<IGradientBrush>(beta.Background);
                var ink = Assert.IsAssignableFrom<ISolidColorBrush>(beta.Foreground).Color;
                Assert.All(fill.GradientStops, stop => Assert.True(CuiContrast.Ratio(ink, stop.Color) >= 4.5,
                    $"Selected Specialist: {ink} on {stop.Color}"));
            }

            foreach (var control in new Control[] { search, beta, ButtonAt(root, "compact-model-specialist-none"),
                Find<TextBlock>(root, "compact-model-configured-context") })
            {
                var point = control.TranslatePoint(default, window)!.Value;
                Assert.True(control.Bounds.Width > 0); Assert.True(control.Bounds.Height > 0);
                Assert.InRange(point.X, 0, width); Assert.True(point.X + control.Bounds.Width <= width + 1);
                Assert.InRange(point.Y, 0, window.Height); Assert.True(point.Y + control.Bounds.Height <= window.Height + 1);
            }
            if (Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR") is { Length: > 0 } captures)
            {
                Directory.CreateDirectory(captures);
                using var frame = window.CaptureRenderedFrame(); Assert.NotNull(frame);
                frame.Save(Path.Combine(captures, $"model-picker-{themeName.ToLowerInvariant()}-participant-context-{width}x900.png"));
            }
            ButtonAt(root, "compact-model-specialist-none").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal(2, source.Selections);
        }
        finally { loader.Dispose(); await loader.WhenActionsIdleAsync(); window.Content = null; window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(1440, 900)]
    [InlineData(720, 900)]
    [InlineData(360, 900)]
    public async Task Retained_route_editor_remains_reachable_from_the_opened_picker_list(int width, int height)
    {
        // Protect the existing route capability while moving it out of the everyday
        // picker. The retained editor is not a V7 Model Hub parity assertion.
        var token = Token;
        var source = new ConversationSource(); var routes = new Routes();
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(routes),
            HomeModelPickerCuiSurface.LoadDefault(), conversationSource: source);
        using var theme = new CuiThemePreferenceContext(new PickerTheme("Glow"));
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry, Haven.Desktop.HavenUI.Backend.HavenPackagedSvgResolver.Resolve);
        using var loader = new CuiControlLoader(registry);
        loader.SetThemePreferenceContext(theme);
        loader.SetBindingContext(new HomeModelPickerConversationBindings(controller.Surface, () => true));
        loader.SetActionDispatcher(new PickerDispatcher(controller));
        var result = loader.TryLoad(controller.Surface.Document);
        Assert.DoesNotContain(result.Diagnostics, item => item.Severity == CuiDiagnosticSeverity.Error);
        var root = Assert.IsAssignableFrom<Control>(result.Root);
        var window = new Window { Width = width, Height = height, Content = new ScrollViewer
            { Content = root, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        try
        {
            loader.WireBindings(root);
            await controller.OpenAsync("User", "chat", token);
            await controller.ExecuteAsync(new(HomeModelPickerAction.RefreshCatalogue), token);
            window.Show(); await PumpAsync(window);
            Assert.DoesNotContain(root.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "compact-model-picker-edit" && button.IsEffectivelyVisible);
            ButtonAt(root, "compact-model-collection").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
            ButtonAt(root, "compact-model-picker-edit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
            Assert.True(controller.Surface.IsSettingsOpen);

            var surface = Find<CuiContainerControl>(root, "model-settings-surface");
            Assert.True(surface.IsEffectivelyVisible);
            Assert.Equal(1120d, surface.MaxWidth);
            Assert.Equal(HorizontalAlignment.Center, surface.HorizontalAlignment);
            var columns = Find<CuiContainerControl>(root, "model-settings-columns");
            // The shipped CUI Grid uses the overlap-aware Grid subtype.
            // Preserve all exact column-ratio and viewport assertions below.
            var grid = Assert.IsAssignableFrom<Grid>(columns.Layout);
            Assert.Equal(2, grid.ColumnDefinitions.Count);
            Assert.Equal(1.1d, grid.ColumnDefinitions[0].Width.Value, 3);
            Assert.Equal(1d, grid.ColumnDefinitions[1].Width.Value, 3);
            Assert.True(Find<CuiContainerControl>(root, "settings-model-column").IsEffectivelyVisible);
            Assert.True(Find<CuiContainerControl>(root, "settings-controls-column").IsEffectivelyVisible);

            var inference = ButtonAt(root, "settings-model-inference-role");
            Assert.True(inference.IsEffectivelyVisible);
            Assert.Equal("Inference", inference.Content);
            Assert.Equal("Active route: chat.active", Find<TextBlock>(root, "settings-model-route-state").Text);
            Assert.Equal("Unavailable", Find<TextBlock>(root, "settings-model-reasoning-value").Text);
            foreach (var control in new Control[] { surface, columns, inference,
                Find<CuiContainerControl>(root, "settings-controls-column"), ButtonAt(root, "settings-model-voice-role") })
            {
                var origin = control.TranslatePoint(default, window);
                Assert.NotNull(origin);
                Assert.True(control.Bounds.Width > 0); Assert.True(control.Bounds.Height > 0);
                Assert.InRange(origin.Value.X, 0, width);
                Assert.True(origin.Value.X + control.Bounds.Width <= width + 1,
                    $"{control.Name} overflows {width}px: x={origin.Value.X}, width={control.Bounds.Width}");
            }
        }
        finally { loader.Dispose(); await loader.WhenActionsIdleAsync(); window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Authored_compact_picker_renders_the_requested_quick_deep_slider_and_effective_row()
    {
        var token = Token;
        var controller = new HomeModelPickerCuiController(
            new HomeModelPickerRouteEditor(new Routes()), HomeModelPickerCuiSurface.LoadDefault());
        using var theme = new CuiThemePreferenceContext(new PickerTheme("Glow"));
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry, Haven.Desktop.HavenUI.Backend.HavenPackagedSvgResolver.Resolve);
        using var loader = new CuiControlLoader(registry);
        loader.SetThemePreferenceContext(theme);
        loader.SetBindingContext(new HomeModelPickerConversationBindings(controller.Surface, () => true));
        loader.SetActionDispatcher(new PickerDispatcher(controller));
        var result = loader.TryLoad(controller.Surface.Document);
        Assert.DoesNotContain(result.Diagnostics, item => item.Severity == CuiDiagnosticSeverity.Error);
        var root = Assert.IsAssignableFrom<Control>(result.Root);
        var window = new Window { Width = 400, Height = 900, Content = new ScrollViewer { Content = root } };
        try
        {
            loader.WireBindings(root);
            controller.Surface.ApplyEffectiveReasoning(["low", "medium", "high"], "provider", "model", null, "medium");
            window.Show(); await PumpAsync(window);

            var slider = Find<Slider>(root, "compact-model-reasoning-slider");
            Assert.True(slider.IsEffectivelyVisible);
            Assert.Equal(0d, slider.Minimum);
            Assert.Equal(100d, slider.Maximum);
            Assert.Equal(10d, slider.TickFrequency);
            Assert.Equal(70d, slider.Value, 3);
            Assert.Equal("Quick", Find<TextBlock>(root, "compact-model-reasoning-quick").Text);
            Assert.Equal("Deep", Find<TextBlock>(root, "compact-model-reasoning-deep").Text);
            Assert.Equal("70%", Find<TextBlock>(root, "compact-model-picker-reasoning").Text);
            Assert.Equal("70%", Find<TextBlock>(root, "compact-model-reasoning-effective").Text);
        }
        finally { loader.Dispose(); await loader.WhenActionsIdleAsync(); window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Authored_compact_picker_dispatches_get_more_models_to_the_host()
    {
        var token = Token;
        var controller = new HomeModelPickerCuiController(
            new HomeModelPickerRouteEditor(new Routes()), HomeModelPickerCuiSurface.LoadDefault());
        using var theme = new CuiThemePreferenceContext(new PickerTheme("Glow"));
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry, Haven.Desktop.HavenUI.Backend.HavenPackagedSvgResolver.Resolve);
        using var loader = new CuiControlLoader(registry);
        var dispatch = new RecordingDispatcher();
        loader.SetThemePreferenceContext(theme);
        loader.SetBindingContext(new HomeModelPickerConversationBindings(controller.Surface, () => true));
        loader.SetActionDispatcher(dispatch);
        var result = loader.TryLoad(controller.Surface.Document);
        Assert.DoesNotContain(result.Diagnostics, item => item.Severity == CuiDiagnosticSeverity.Error);
        var root = Assert.IsAssignableFrom<Control>(result.Root);
        var window = new Window { Width = 400, Height = 900, Content = new ScrollViewer { Content = root } };
        try
        {
            loader.WireBindings(root);
            controller.Surface.ToggleCompactSection("model");
            window.Show(); await PumpAsync(window);
            var button = ButtonAt(root, "compact-model-get-more");
            Assert.Equal("Model Hub", button.Content);
            Assert.True(button.IsEffectivelyVisible);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Contains("GetMoreModels", dispatch.Commands);
        }
        finally { loader.Dispose(); await loader.WhenActionsIdleAsync(); window.Content = null; window.Close(); }
    }

    private static HomeModelPickerCuiController NewController(Routes routes, ConversationSource source) =>
        new(new HomeModelPickerRouteEditor(routes), new(new CuiRichParser().Parse("<Cui><Page/></Cui>")), conversationSource: source);
    private static T Value<T>(ICuiBindingContext bindings, string path)
    { Assert.True(bindings.TryGetValue(path, out var value)); return Assert.IsAssignableFrom<T>(value); }
    private static T Find<T>(Control root, string id) where T : Control => Assert.Single(root.GetVisualDescendants().OfType<T>(),
        item => item.Name == id || AutomationProperties.GetAutomationId(item) == id);
    private static Button ButtonAt(Control root, string id) => Find<Button>(root, id);
    private static async Task PumpAsync(Window window)
    {
        for (var pass = 0; pass < 3; pass++)
        { Dispatcher.UIThread.RunJobs(); await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render); }
    }
    private sealed class PickerTheme(string name) : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; } = new(name, 1, "picker-test", true,
            CuiAccessibilitySettings.Default, CuiAppearance.Dark);
        public event EventHandler? Changed { add { } remove { } }
    }
    [AvaloniaFact]
    public async Task Authored_first_time_context_card_saves_auto_policy_and_is_not_shown_again()
    {
        var path = Path.Combine(Path.GetTempPath(), $"desktop-context-policy-{Guid.NewGuid():N}.json");
        var token = Token;
        try
        {
            using var theme = new CuiThemePreferenceContext(new PickerTheme("Glow"));
            var routes = new Routes();
            var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(routes),
                HomeModelPickerCuiSurface.LoadDefault(),
                actor: new Haven.Application.AuthenticatedResourceActor("actor", "profile", null, null, "auth-1"),
                contextPolicyRepository: new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path)));
            var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
            NineToOne.Web.BrowserCanonicalIcons.Register(registry, Haven.Desktop.HavenUI.Backend.HavenPackagedSvgResolver.Resolve);
            using var loader = new CuiControlLoader(registry);
            loader.SetThemePreferenceContext(theme);
            loader.SetBindingContext(new HomeModelPickerConversationBindings(controller.Surface, () => true));
            loader.SetActionDispatcher(new PickerDispatcher(controller));
            var result = loader.TryLoad(controller.Surface.Document);
            Assert.DoesNotContain(result.Diagnostics, item => item.Severity == CuiDiagnosticSeverity.Error);
            var root = Assert.IsAssignableFrom<Control>(result.Root);
            var window = new Window { Width = 400, Height = 900, Content = new ScrollViewer { Content = root } };
            try
            {
                loader.WireBindings(root);
                await controller.OpenAsync("User", "chat", token);
                window.Show(); await PumpAsync(window);

                var auto = ButtonAt(root, "compact-model-context-auto");
                Assert.True(auto.IsVisible);
                Assert.Equal("Not chosen", Find<TextBlock>(root, "compact-model-context-effective").Text);

                auto.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
                Assert.Contains("128,000", Find<TextBlock>(root, "compact-model-context-effective").Text, StringComparison.Ordinal);

                ButtonAt(root, "compact-model-context-save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);

                Assert.False(Value<bool>(controller.Surface, "HasFirstTimeContextSetup"));
                if (!Value<bool>(controller.Surface, "CompactModelOpen"))
                {
                    ButtonAt(root, "compact-model-collection").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
                }
                ButtonAt(root, "compact-model-context").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await loader.WhenActionsIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), token); await PumpAsync(window);
                Assert.Contains("Context policy: 128,000 tokens (Auto).",
                    Find<TextBlock>(root, "compact-model-context-policy").Text, StringComparison.Ordinal);
            }
            finally { window.Close(); }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private sealed class PickerDispatcher(HomeModelPickerCuiController controller) : ICuiActionDispatcher
    {
        public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            if (command == "ShowModelSettings") { controller.Surface.SetSettingsOpen(true); return; }
            if (command == "ShowCompactPicker") { controller.Surface.SetSettingsOpen(false); return; }
            var request = command switch
            {
                "ToggleCompactSection" => new HomeModelPickerActionRequest(HomeModelPickerAction.ToggleCompactSection, FamilyKey: (string?)parameter),
                "SelectCompactRole" => new(HomeModelPickerAction.SelectCompactRole, Category: (string?)parameter),
                "ChooseCompactSpecialist" => new(HomeModelPickerAction.ChooseCompactSpecialist,
                    SpecialistSelection: Assert.IsType<HomeModelPickerSpecialistSelection>(parameter)),
                "SelectFirstTimeContextPolicy" => new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
                    ContextPolicy: (string?)parameter),
                "StepFirstTimeContextTokens" => new(HomeModelPickerAction.StepFirstTimeContextTokens,
                    StepDirection: int.Parse((string?)parameter ?? "", System.Globalization.CultureInfo.InvariantCulture)),
                "SaveFirstTimeContextPolicy" => new(HomeModelPickerAction.SaveFirstTimeContextPolicy),
                _ => throw new InvalidOperationException("Unexpected picker test action: " + command)
            };
            Assert.True((await controller.ExecuteAsync(request, cancellationToken)).Succeeded);
        }
    }
    private sealed class RecordingDispatcher : ICuiActionDispatcher
    {
        internal List<string> Commands { get; } = [];
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ConversationSource : IHomeModelPickerConversationSource
    {
        internal HomeModelPickerSpecialist Alpha { get; } = new(Guid.NewGuid(), "Alpha specialist", "First canonical test definition", "alpha-v1");
        internal HomeModelPickerSpecialist Beta { get; } = new(Guid.NewGuid(), "Beta specialist", "Second canonical test definition", "beta-v1");
        internal HomeModelPickerConversationSnapshot Snapshot;
        internal int Selections;
        internal TaskCompletionSource<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>>? Held;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ConversationSource() => Snapshot = new(Guid.NewGuid(), 7, "dulche-local:" + Model, null, null, null, false, [Alpha, Beta]);
        public Task<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>> ReadAsync(CancellationToken cancellationToken = default)
        {
            if (Held is not null) { Entered.TrySetResult(); return Held.Task; }
            return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerConversationSnapshot>(true, "Observed", "Current test Chat", Snapshot));
        }
        public Task<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>> SelectSpecialistAsync(
            HomeModelPickerSpecialistSelection selection, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Snapshot.ConversationId, selection.ConversationId);
            Assert.Equal(Snapshot.SelectedSpecialistId, selection.ExpectedSpecialistId);
            var selected = Snapshot.Specialists.SingleOrDefault(item => item.Id == selection.SpecialistId);
            Snapshot = Snapshot with { SelectedSpecialistId = selected?.Id, SelectedSpecialistName = selected?.Name,
                SelectedSpecialistVersion = selected?.Version };
            Selections++;
            return ReadAsync(cancellationToken);
        }
    }
    private sealed class Routes : IHomeModelPickerFeatureProvider
    {
        internal int Writes;
        private static HomeModelRouteContract Route => new("chat.active", 1, "User", "chat", null, null,
            [new("dulche-local", Model, null, true, 0)], JsonSerializer.SerializeToElement(new { }));
        public Task<HomeCoreOperationResult<HomeModelCataloguePage>> GetCatalogueAsync(string? query = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HomeCoreOperationResult<HomeModelCataloguePage>(true, "Ready", "Test provider metadata",
                new([new("dulche-local", Model, null, "ALORA verified model", "Dulche", true, new HashSet<string> { "Text", "Vision" },
                    524288, "unloaded", "local", null)], 0, 20, false, 1)));
        public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> GetSnapshotAsync(string scope, string category, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(true, "Ready", "Test route", new(1, scope, category, [Route])));
        public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> UpdateRouteAsync(HomeModelRouteEdit edit, CancellationToken cancellationToken = default)
        { Writes++; throw new InvalidOperationException("Participant choices cannot mutate a route."); }
        public Task<HomeCoreOperationResult<HomeModelRoutePreview>> PreviewResolutionAsync(HomeModelRoutePreviewRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
