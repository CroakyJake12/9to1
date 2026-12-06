using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Views.Pages.Games;

namespace Haven.Desktop.Tests;

/// <summary>Project Settings is a real destination over the saved project files.
/// These tests exercise the actual list, the actual saved literal and the
/// conflict-safe write, not a summary of a detached form.</summary>
public sealed class GamesProjectSettingsTests
{
    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "state.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }

    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-games-settings-" + Guid.NewGuid().ToString("N"));
        public string Project => Path.Combine(Root, "project");
        public string Config => Path.Combine(Project, "project.godot");
        public Paths Paths { get; }
        internal const string Configuration = """
            config_version=5

            ; Owner-authored comment that an edit must preserve.
            [application]

            config/name="Disposable Settings"
            run/main_scene="res://main.tscn"
            config/features=PackedStringArray("4.3", "GL Compatibility")

            [display]

            window/size/viewport_width=1280
            window/size/viewport_height=720

            [rendering]

            renderer/rendering_method="gl_compatibility"
            renderer/rendering_method.mobile="mobile"

            [physics]

            3d/physics_engine="Jolt Physics"

            [input]

            jump={
            "deadzone": 0.5,
            "events": [Object(InputEventKey,"physical_keycode":32,"pressed":false)
            ]
            }

            [editor_plugins]

            enabled=PackedStringArray("res://addons/sample/plugin.cfg")
            """;
        internal const string Presets = """
            [preset.0]

            name="Windows Desktop"
            platform="Windows Desktop"
            export_path="build/game.exe"

            [preset.0.options]

            binary_format/embed_pck=false

            [preset.1]

            name="Linux"
            platform="Linux"
            export_path="build/game.x86_64"
            """;

        public Rig()
        {
            Directory.CreateDirectory(Project);
            Paths = new(Path.Combine(Root, "profile"));
            File.WriteAllText(Config, Configuration);
            File.WriteAllText(Path.Combine(Project, "export_presets.cfg"), Presets);
            File.WriteAllText(Path.Combine(Project, "forest.tscn"), "[gd_scene format=3]\n\n[node name=\"Forest\" type=\"Node3D\"]\n");
            File.WriteAllText(Path.Combine(Project, "main.tscn"), "[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node\"]\n");
        }
        public void SaveSettingsRoute()
        {
            var directory = Path.Combine(Paths.DataDirectory, "Games");
            Directory.CreateDirectory(directory);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test"))).ToLowerInvariant();
            File.WriteAllText(Path.Combine(directory, "workspace-" + hash + ".json"),
                "{\"Schema\":1,\"Executable\":\"" + Path.Combine(Root, "engine") + "\","
                + "\"Projects\":[{\"Root\":\"" + Project + "\",\"Name\":\"Disposable Settings\","
                + "\"Pinned\":false,\"Scene\":\"main.tscn\",\"Node\":\".\",\"View\":\"settings\"}],"
                + "\"SelectedRoot\":\"" + Project + "\",\"SelectedFile\":\"main.tscn\"}");
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class Mount : IDisposable
    {
        private readonly Window _window;
        public Mount(Control page, int width = 1180, int height = 900)
        { _window = new Window { Content = page, Width = width, Height = height }; _window.Show(); _window.UpdateLayout(); }
        public void Refresh() { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        public void Dispose() => _window.Close();
    }

    private static T Control<T>(GamesWorkspacePage page, string key) where T : Control
    {
        var matches = page.GetVisualDescendants().OfType<T>().Where(c => c.Name == "games-" + key).ToArray();
        return matches.Length == 1 ? matches[0]
            : throw new InvalidOperationException($"Expected one mounted {typeof(T).Name} named games-{key}; found {matches.Length}. "
                + "Materialized controls: " + string.Join(", ", page.GetVisualDescendants().OfType<Control>()
                    .Select(c => c.Name).Where(name => name is not null).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
    }

    private static object SelectSetting(GamesWorkspacePage page, string contains)
    {
        var list = Control<SelectingItemsControl>(page, "settings-keys");
        var row = list.Items.Cast<object>().Single(item =>
            item.ToString()!.Contains(contains, StringComparison.Ordinal));
        list.SelectedItem = row;
        return row;
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n');

    private static int[] ChangedLines(string before, string after)
    {
        var left = Lines(before); var right = Lines(after);
        Assert.Equal(left.Length, right.Length);
        return Enumerable.Range(0, left.Length).Where(index => left[index] != right[index]).ToArray();
    }

    [AvaloniaFact]
    public async Task A_saved_settings_route_is_valid_and_restores_the_settings_destination()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        rig.SaveSettingsRoute();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); mount.Refresh();

        Assert.Contains("Disposable Settings", Control<TextBlock>(page, "settings-summary").Text);
        Assert.True(Control<TextBlock>(page, "settings-summary").IsEffectivelyVisible,
            "The saved settings route must restore the Project Settings destination.");
    }

    [Fact]
    public void A_crlf_project_file_is_parsed_and_only_the_selected_value_is_replaced()
    {
        const string text = "config_version=5\r\n\r\n[application]\r\n\r\nconfig/name=\"Windows Project\"\r\n"
            + "run/main_scene=\"res://main.tscn\"\r\n\r\n[rendering]\r\nrenderer/rendering_method=\"gl_compatibility\"\r\n";
        var settings = GamesProjectSettingsDocument.Parse(text);
        Assert.Equal(3, settings.Count);
        var name = settings.Single(setting => setting.Key == "config/name");
        Assert.Equal("\"Windows Project\"", name.Value);
        var updated = GamesProjectSettingsDocument.Replace(text, name, "\"Renamed\"");
        Assert.Equal(text.Replace("\"Windows Project\"", "\"Renamed\""), updated);
        Assert.EndsWith("\r\n", updated);
    }

    [Fact]
    public void An_incomplete_engine_literal_is_refused_before_any_replacement()
    {
        const string text = "[input]\n\njump={\n\"deadzone\": 0.5,\n\"events\": []\n}\n";
        var setting = GamesProjectSettingsDocument.Parse(text).Single(entry => entry.Key == "jump");
        Assert.Equal("{\n\"deadzone\": 0.5,\n\"events\": []\n}", setting.Value);
        Assert.Throws<InvalidDataException>(() => GamesProjectSettingsDocument.DemandValue("{"));
        Assert.Throws<InvalidDataException>(() => GamesProjectSettingsDocument.DemandValue("\"open"));
        Assert.Throws<InvalidDataException>(() =>
            GamesProjectSettingsDocument.Replace(text, setting, "{\n\"deadzone\": 0.5"));
    }

    [AvaloniaFact]
    public async Task The_settings_destination_lists_every_saved_group_and_saves_only_the_selected_setting()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("settings"); mount.Refresh();

        // The real saved groups, values and counts are visible before any edit.
        var summary = Control<TextBlock>(page, "settings-summary").Text!;
        Assert.StartsWith("Disposable Settings · Main res://main.tscn", summary);
        Assert.Contains(" · 1280×720 · ", summary);
        Assert.Contains(" · gl_compatibility · ", summary);
        Assert.Contains(" · Jolt Physics · ", summary);
        Assert.Contains("1 input action", summary);
        Assert.Contains("0 dependencies", summary);
        Assert.Contains("1 plugin", summary);
        Assert.Contains("2 presets", summary);
        var list = Control<SelectingItemsControl>(page, "settings-keys");
        Assert.True(list.ItemCount >= 12, "Every real saved setting must be listed; got " + list.ItemCount + ".");

        // A saved renderer is edited through the engine's own choice, not a duplicate form.
        SelectSetting(page, "Label = renderer/rendering_method,"); mount.Refresh();
        Assert.Equal("rendering · renderer/rendering_method", Control<TextBlock>(page, "settings-key-title").Text);
        var choice = Control<ComboBox>(page, "settings-choice");
        Assert.True(choice.IsEffectivelyVisible, "The renderer choice must be visible.");
        Assert.Equal("Compatibility", choice.SelectedItem?.ToString());
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            box => box.Name == "games-settings-value");
        var before = File.ReadAllText(rig.Config);
        choice.SelectedItem = choice.Items.Cast<object>().Single(item => item.ToString() == "Forward+");
        await page.ActAsync("settings-apply"); mount.Refresh();
        var after = File.ReadAllText(rig.Config);
        Assert.Contains("renderer/rendering_method=\"forward_plus\"", after);
        Assert.Contains("renderer/rendering_method.mobile=\"mobile\"", after);
        Assert.Contains("; Owner-authored comment that an edit must preserve.", after);
        Assert.Single(ChangedLines(before, after));
        Assert.Contains("Saved renderer/rendering_method", Control<TextBlock>(page, "settings-status").Text);

        // A dense integer setting is typed directly.
        SelectSetting(page, "Label = window/size/viewport_width,"); mount.Refresh();
        var value = Control<TextBox>(page, "settings-value");
        Assert.True(value.IsEffectivelyVisible);
        Assert.Equal("1280", value.Text);
        before = File.ReadAllText(rig.Config);
        value.Text = "1920";
        await page.ActAsync("settings-apply"); mount.Refresh();
        after = File.ReadAllText(rig.Config);
        Assert.Contains("window/size/viewport_width=1920", after);
        Assert.Contains("window/size/viewport_height=720", after);
        Assert.Single(ChangedLines(before, after));

        // A real input action is editable as its saved engine literal. An invalid
        // literal is refused and the draft is retained instead of publishing.
        SelectSetting(page, "Label = jump,"); mount.Refresh();
        Assert.Equal("input · jump", Control<TextBlock>(page, "settings-key-title").Text);
        value = Control<TextBox>(page, "settings-value");
        Assert.Contains("\"deadzone\": 0.5", value.Text);
        before = File.ReadAllText(rig.Config);
        value.Text = "{";
        await page.ActAsync("settings-apply"); mount.Refresh();
        Assert.Equal("input · jump", Control<TextBlock>(page, "settings-key-title").Text);
        Assert.Contains("complete engine literal", Control<TextBlock>(page, "settings-status").Text);
        Assert.Equal(before, File.ReadAllText(rig.Config));
        Assert.Equal("{", value.Text);
        value.Text = """
            {
            "deadzone": 0.25,
            "events": [Object(InputEventKey,"physical_keycode":32,"pressed":false)
            ]
            }
            """;
        await page.ActAsync("settings-apply"); mount.Refresh();
        after = File.ReadAllText(rig.Config);
        Assert.Contains("\"deadzone\": 0.25", after);
        Assert.Contains("\"physical_keycode\":32", after);
        Assert.Contains("config/name=\"Disposable Settings\"", after);
        Assert.Contains("window/size/viewport_width=1920", after);
    }

    /// <summary>The Project Settings header reports the saved configuration in one
    /// line at the owner's laptop geometry. This measures the real rendered text
    /// layout of the mounted page, so a second painted line or an avoidable
    /// truncation fails here rather than only in a screenshot.</summary>
    [AvaloniaFact]
    public async Task The_settings_overview_stays_on_one_line_at_laptop_geometry()
    {
        foreach (var geometry in new[] { (Width: 1366, Height: 768), (Width: 1678, Height: 896) })
        {
            var token = TestContext.Current.CancellationToken;
            using var rig = new Rig();
            using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
            using var mount = new Mount(page, geometry.Width, geometry.Height);
            await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
            await page.ActAsync("settings"); mount.Refresh();

            var summary = Control<TextBlock>(page, "settings-summary");
            var typeface = new Typeface(summary.FontFamily, summary.FontStyle, summary.FontWeight);
            using var unwrapped = new TextLayout(summary.Text, typeface, summary.FontSize);
            var needed = unwrapped.WidthIncludingTrailingWhitespace;
            var available = summary.Bounds.Width;
            var lines = summary.TextLayout.TextLines.Count;
            var context = $"At {geometry.Width}×{geometry.Height}: \"{summary.Text}\" needs {needed:0} px "
                + $"in {available:0} px and paints {lines} line(s).";
            Assert.True(lines == 1, context);
            Assert.True(needed <= available + 0.5, "The saved-settings overview is avoidably truncated. " + context);

            // The same full text stays available from the header itself.
            Assert.Equal(summary.Text, ToolTip.GetTip(summary));

            // The header actions stay compact, visible and named at both geometries.
            foreach (var key in new[] { "settings-refresh", "open-project-config", "open-export-config" })
            {
                var button = Control<Button>(page, key);
                Assert.True(button.IsEffectivelyVisible, key + " is not visible at " + geometry.Width + "×" + geometry.Height + ".");
                Assert.True(button.Bounds.Width >= 24 && button.Bounds.Height >= 24,
                    key + " is clipped at " + geometry.Width + "×" + geometry.Height + ": " + button.Bounds);
                Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(button) as string),
                    key + " has no explanatory tooltip.");
                Assert.False(string.IsNullOrWhiteSpace(button.GetValue(Avalonia.Automation.AutomationProperties.NameProperty) as string),
                    key + " has no accessible name.");
            }
        }
    }

    [AvaloniaFact]
    public async Task Settings_edit_the_name_and_main_level_without_rewriting_unrelated_lines()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("settings"); mount.Refresh();

        SelectSetting(page, "Label = config/name,"); mount.Refresh();
        var value = Control<TextBox>(page, "settings-value");
        Assert.Equal("Disposable Settings", value.Text);
        var before = File.ReadAllText(rig.Config);
        value.Text = "Renamed Settings";
        await page.ActAsync("settings-apply"); mount.Refresh();
        var after = File.ReadAllText(rig.Config);
        Assert.Contains("config/name=\"Renamed Settings\"", after);
        Assert.Single(ChangedLines(before, after));
        Assert.Equal("Renamed Settings", Control<TextBlock>(page, "project").Text);

        // The startup scene is chosen from the project's actual scenes.
        mount.Refresh();
        SelectSetting(page, "Label = run/main_scene,"); mount.Refresh();
        var choice = Control<ComboBox>(page, "settings-choice");
        Assert.True(choice.IsEffectivelyVisible);
        Assert.Contains(choice.Items.Cast<object>(), item => item.ToString() == "forest.tscn");
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            box => box.Name == "games-settings-value");
        before = File.ReadAllText(rig.Config);
        choice.SelectedItem = choice.Items.Cast<object>().Single(item => item.ToString() == "forest.tscn");
        await page.ActAsync("settings-apply"); mount.Refresh();
        after = File.ReadAllText(rig.Config);
        Assert.Contains("run/main_scene=\"res://forest.tscn\"", after);
        Assert.Contains("config/name=\"Renamed Settings\"", after);
        Assert.Single(ChangedLines(before, after));
    }

    [AvaloniaFact]
    public async Task Settings_refuse_a_changed_disk_file_and_keep_the_engine_version()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("settings"); mount.Refresh();
        SelectSetting(page, "Label = window/size/viewport_height,"); mount.Refresh();

        var external = File.ReadAllText(rig.Config) + "; edited outside Games\n";
        File.WriteAllText(rig.Config, external);
        Control<TextBox>(page, "settings-value").Text = "900";
        await page.ActAsync("settings-apply"); mount.Refresh();

        Assert.Contains("changed on disk", Control<TextBlock>(page, "settings-status").Text);
        Assert.Equal(external, File.ReadAllText(rig.Config));
        Assert.Equal("900", Control<TextBox>(page, "settings-value").Text);
    }

    [AvaloniaFact]
    public async Task Export_presets_are_listed_from_the_real_file_and_open_their_source()
    {
        var token = TestContext.Current.CancellationToken;
        using var rig = new Rig();
        using var page = new GamesWorkspacePage(rig.Paths, "test", _ => Task.CompletedTask, token);
        using var mount = new Mount(page);
        await page.InitializeAsync(token); await page.OpenProjectAsync(rig.Project, token);
        await page.ActAsync("settings"); mount.Refresh();

        SelectSetting(page, "Label = Windows Desktop,"); mount.Refresh();
        Assert.Equal("Export · Windows Desktop", Control<TextBlock>(page, "settings-key-title").Text);
        Assert.Contains("build/game.exe", Control<TextBlock>(page, "settings-key-help").Text);
        Assert.Contains("export_presets.cfg", Control<TextBlock>(page, "settings-key-help").Text);
        Assert.True(Control<Button>(page, "settings-open-preset-source").IsEffectivelyVisible);
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
            button => button.Name == "games-settings-apply");
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBox>(),
            box => box.Name == "games-settings-value");
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<ComboBox>(),
            box => box.Name == "games-settings-choice");

        await page.ActAsync("settings-open-preset-source"); mount.Refresh();
        Assert.Equal("export_presets.cfg", Control<TextBlock>(page, "file-heading").Text);
        Assert.Equal(File.ReadAllText(Path.Combine(rig.Project, "export_presets.cfg")),
            Control<TextBox>(page, "source").Text);
    }
}
