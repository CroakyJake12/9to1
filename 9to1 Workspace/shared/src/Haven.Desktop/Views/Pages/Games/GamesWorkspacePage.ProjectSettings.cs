using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Application.Games;
using Haven.Infrastructure.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private enum SettingsEditorKind { Raw, Name, Integer, MainScene, Renderer, Physics }

    private sealed record SettingsOption(string Label, string Literal)
    { public override string ToString() => Label; }

    private sealed record GamesExportPreset(string Name, string Platform, string ExportPath)
    { internal string Label => Name.Length > 0 ? Name : "Unnamed preset"; }

    private sealed record SettingsRow(string Section, string Label, string Preview,
        GamesProjectSetting? Setting, GamesExportPreset? Preset)
    {
        internal string Identity => Setting is null ? "export|" + Label : Section + "|" + Label;
    }

    private static readonly SettingsOption[] RendererOptions =
    [
        new("Forward+", "\"forward_plus\""),
        new("Mobile", "\"mobile\""),
        new("Compatibility", "\"gl_compatibility\"")
    ];

    private GodotSourceSnapshot? _settingsConfig;
    private IReadOnlyList<GamesProjectSetting> _settings = [];
    private IReadOnlyList<GamesExportPreset> _settingsPresets = [];
    private IReadOnlyList<SettingsRow> _settingsRows = [];
    private SettingsRow? _settingsSelection;
    private string _settingsQuery = "";
    private bool _presentingSettings;

    private void MountSettingsControls()
    {
        foreach (var key in "settings-key-title settings-key-help settings-value-hint settings-status settings-empty"
            .Split(' ')) Mount(key, new TextBlock());
        Mount("settings-filter", new TextBox());
        Mount("settings-value", new TextBox());
        var choice = new ComboBox();
        Mount("settings-choice", choice);
        Mount("settings-keys", CreateSettingsList());
        foreach (var key in new[] { "settings-apply", "settings-revert", "settings-open-preset-source" })
        {
            var button = new Button(); Mount(key, button);
            button.Click += async (_, _) => await ActAsync(key);
        }
    }

    private ListBox CreateSettingsList()
    {
        return new ListBox
        {
            Name = "games-settings-keys",
            ItemTemplate = new FuncDataTemplate<SettingsRow>((row, _) =>
            {
                var name = new TextBlock
                {
                    Text = row?.Label ?? "", FontSize = 11.5, FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var detail = new TextBlock
                {
                    Text = row is null ? "" : row.Section + (row.Preview.Length > 0 ? " · " + row.Preview : ""),
                    FontSize = 9.5, Opacity = .66, TextTrimming = TextTrimming.CharacterEllipsis
                };
                var stack = new StackPanel { Spacing = 1, Children = { name, detail } };
                var item = new Border { Padding = new Thickness(5, 3), Child = stack };
                ToolTip.SetTip(item, row is null ? "" : row.Section + " · " + row.Label + "\n" + row.Preview);
                return item;
            })
        };
    }

    private void InitializeSettings()
    {
        Input("settings-filter").TextChanged += (_, _) =>
        { _settingsQuery = Input("settings-filter").Text ?? ""; PresentSettings(); };
        var list = Select("settings-keys");
        list.SelectionChanged += (_, _) =>
        {
            if (_presentingSettings) return;
            SelectSettingsRow(list.SelectedItem as SettingsRow);
        };
        var choice = Select("settings-choice");
        choice.SelectionChanged += (_, _) =>
        {
            if (_presentingSettings) return;
            var option = choice.SelectedItem as SettingsOption;
            Label("settings-value-hint", option is null ? "" : "Saves " + option.Literal + " to project.godot.");
        };
    }

    /// <summary>Reads the real saved project configuration. Editable values are the
    /// engine literals in project.godot; export presets are listed from
    /// export_presets.cfg and opened in their canonical source.</summary>
    private async Task RefreshSettingsAsync(CancellationToken token)
    {
        var project = _project;
        if (project is null)
        {
            _settingsConfig = null; _settings = []; _settingsPresets = []; _settingsSelection = null;
            _settingsSummary = "Open a project to read its saved input, rendering, physics, dependency and export settings.";
            PresentSettings(); return;
        }
        try
        {
            var config = await _workspace.ReadAsync(project.Root, "project.godot", token);
            var parsed = GamesProjectSettingsDocument.Parse(config.Text);
            IReadOnlyList<GamesExportPreset> presets = [];
            if (project.Files.Any(x => x.RelativePath == "export_presets.cfg"))
            {
                var export = await _workspace.ReadAsync(project.Root, "export_presets.cfg", token);
                presets = ParseExportPresets(export.Text);
            }
            if (_project?.Root != project.Root) return;
            _settingsConfig = config; _settings = parsed; _settingsPresets = presets;
            PresentSettings();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or EncoderFallbackException or ArgumentException)
        {
            _settingsConfig = null; _settings = []; _settingsPresets = []; _settingsSelection = null;
            _settingsSummary = "The saved project settings could not be read: " + e.Message;
            PresentSettings();
        }
    }

    private void PresentSettings()
    {
        var project = _project;
        var query = _settingsQuery.Trim();
        var rows = new List<SettingsRow>();
        if (project is not null)
        {
            foreach (var setting in _settings)
            {
                if (query.Length > 0 && !Matches(setting, query)) continue;
                rows.Add(new SettingsRow(setting.SectionName, setting.Key, setting.Preview, setting, null));
            }
            foreach (var preset in _settingsPresets)
            {
                if (query.Length > 0 && !(preset.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || preset.Platform.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || preset.ExportPath.Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
                rows.Add(new SettingsRow("Export", preset.Label, preset.Platform, null, preset));
            }
        }
        _settingsRows = rows;
        var list = Select("settings-keys");
        var previous = _settingsSelection?.Identity;
        _presentingSettings = true;
        try
        {
            list.ItemsSource = rows;
            var selected = previous is null ? null
                : rows.FirstOrDefault(row => string.Equals(row.Identity, previous, StringComparison.Ordinal));
            selected ??= rows.Count > 0 ? rows[0] : null;
            list.SelectedItem = selected;
            _settingsSelection = selected;
        }
        finally { _presentingSettings = false; }
        _bindings.Set("Games.SettingsEmpty", rows.Count == 0);
        var summary = project is null
            ? "Open a project to read its saved input, rendering, physics, dependency and export settings."
            : SummarizeSettings(project);
        _settingsSummary = summary;
        Label("settings-summary", summary);
        ToolTip.SetTip(_controls["settings-summary"], summary);
        PresentSettingsEditor();

        static bool Matches(GamesProjectSetting setting, string query) =>
            setting.Key.Contains(query, StringComparison.OrdinalIgnoreCase)
            || setting.SectionName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || setting.Value.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private string SummarizeSettings(GodotProjectSnapshot project)
    {
        string? Value(string key) => _settings.FirstOrDefault(setting =>
            string.Equals(setting.Key, key, StringComparison.Ordinal))?.Value;
        string? Quoted(string key)
        {
            var value = Value(key);
            return value is null ? null : GamesProjectSettingsDocument.Unquote(value);
        }
        var name = Quoted("config/name") ?? project.Name;
        var main = Quoted("run/main_scene") ?? project.MainScene ?? "not declared";
        var width = Value("window/size/viewport_width"); var height = Value("window/size/viewport_height");
        var window = width is not null && height is not null ? width + "×" + height : "not declared";
        var renderer = Quoted("renderer/rendering_method") ?? "not declared";
        var physics = Quoted("3d/physics_engine") ?? Quoted("2d/physics_engine") ?? "not declared";
        var input = _settings.Count(setting => setting.IsInputAction);
        var dependencies = project.Files.Count(file =>
            file.RelativePath.EndsWith(".gdextension", StringComparison.OrdinalIgnoreCase));
        var plugins = CountPlugins(_settings.FirstOrDefault(setting =>
            setting.Section.Equals("[editor_plugins]", StringComparison.Ordinal)
            && string.Equals(setting.Key, "enabled", StringComparison.Ordinal))?.Value);
        // One line at the owner's laptop width: the saved identity, the level the
        // engine starts, the saved window size and the actual engine choices, then
        // the counts. Values that name their own category (a viewport size, a
        // renderer method, a physics engine) stay unlabelled so the line fits
        // without truncation, and the header keeps the full text as its tooltip.
        return name + " · Main " + main + " · " + window
            + " · " + renderer + " · " + physics
            + " · " + input + (input == 1 ? " input action" : " input actions")
            + " · " + dependencies + (dependencies == 1 ? " dependency" : " dependencies")
            + " · " + plugins + (plugins == 1 ? " plugin" : " plugins")
            + " · " + _settingsPresets.Count + (_settingsPresets.Count == 1 ? " preset" : " presets");
    }

    private static int CountPlugins(string? literal)
    {
        if (string.IsNullOrWhiteSpace(literal)) return 0;
        var count = 0;
        foreach (var item in literal.Split('"'))
            if (item.Contains("plugin.cfg", StringComparison.OrdinalIgnoreCase)) count++;
        return count;
    }

    private static IReadOnlyList<GamesExportPreset> ParseExportPresets(string text)
    {
        var presets = new List<GamesExportPreset>();
        string? name = null, platform = null, path = null;
        var active = false;
        void Commit()
        {
            if (active) presets.Add(new(name ?? "", platform ?? "Unknown platform", path ?? ""));
            name = null; platform = null; path = null;
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[')
            {
                Commit();
                active = line.StartsWith("[preset.", StringComparison.Ordinal) && line.EndsWith(']')
                    && int.TryParse(line[8..^1], NumberStyles.None, CultureInfo.InvariantCulture, out _);
                continue;
            }
            if (!active) continue;
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            var key = line[..equals].Trim(); var value = line[(equals + 1)..].Trim();
            switch (key)
            {
                case "name": name = GamesProjectSettingsDocument.Unquote(value); break;
                case "platform": platform = GamesProjectSettingsDocument.Unquote(value); break;
                case "export_path": path = GamesProjectSettingsDocument.Unquote(value); break;
            }
        }
        Commit();
        return presets;
    }

    private void SelectSettingsRow(SettingsRow? row)
    {
        if (!string.Equals(_settingsSelection?.Identity, row?.Identity, StringComparison.Ordinal))
            Label("settings-status", "");
        _settingsSelection = row;
        if (!ReferenceEquals(Select("settings-keys").SelectedItem, row))
            Select("settings-keys").SelectedItem = row;
        PresentSettingsEditor();
    }

    private void PresentSettingsEditor()
    {
        var row = _settingsSelection;
        var text = Input("settings-value");
        var choice = Select("settings-choice");
        _bindings.Set("Games.SettingTextEditor", false);
        _bindings.Set("Games.SettingChoiceEditor", false);
        _bindings.Set("Games.SettingEditable", false);
        _bindings.Set("Games.SettingPreset", false);
        if (row is null)
        {
            Label("settings-key-title", "Select a saved setting");
            Label("settings-key-help", "Settings saved by the game engine appear here. Games edits the real project.godot value and keeps every other setting, comment and engine format intact.");
            Label("settings-value-hint", "");
            text.Text = ""; choice.ItemsSource = Array.Empty<SettingsOption>();
            return;
        }
        if (row.Preset is { } preset)
        {
            Label("settings-key-title", "Export · " + preset.Label);
            Label("settings-key-help", "Export preset for " + preset.Platform + ". Export path · "
                + (preset.ExportPath.Length > 0 ? preset.ExportPath : "not set")
                + ". export_presets.cfg is written by the game engine; open the preset source to change it.");
            Label("settings-value-hint", "");
            text.Text = ""; choice.ItemsSource = Array.Empty<SettingsOption>();
            _bindings.Set("Games.SettingPreset", true);
            return;
        }
        var setting = row.Setting!;
        var kind = SettingsKindOf(setting);
        Label("settings-key-title", setting.SectionName + " · " + setting.Key);
        Label("settings-key-help", DescribeSetting(setting));
        _bindings.Set("Games.SettingEditable", true);
        _bindings.Set("Games.SettingTextEditor", kind is SettingsEditorKind.Name
            or SettingsEditorKind.Integer or SettingsEditorKind.Raw);
        _bindings.Set("Games.SettingChoiceEditor", kind is SettingsEditorKind.MainScene
            or SettingsEditorKind.Renderer or SettingsEditorKind.Physics);
        if (kind is SettingsEditorKind.Name or SettingsEditorKind.Integer or SettingsEditorKind.Raw)
        {
            text.Text = kind switch
            {
                SettingsEditorKind.Name => GamesProjectSettingsDocument.Unquote(setting.Value),
                SettingsEditorKind.Integer => setting.Value,
                _ => setting.Value
            };
            Label("settings-value-hint", kind switch
            {
                SettingsEditorKind.Name => "Saves as a quoted project name. The 9to1 manifest identity is unchanged.",
                SettingsEditorKind.Integer => "Saves as a whole number of pixels.",
                _ => "Saves this exact engine literal. The rest of project.godot is preserved."
            });
            return;
        }
        SettingsOption[] options = kind switch
        {
            SettingsEditorKind.MainScene => _project is null ? [] : _project.Files
                .Where(file => file.RelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                .Select(file => new SettingsOption(file.RelativePath, "\"res://" + file.RelativePath + "\""))
                .ToArray(),
            SettingsEditorKind.Renderer => RendererOptions,
            SettingsEditorKind.Physics => PhysicsOptions(setting.Key),
            _ => []
        };
        var current = options.FirstOrDefault(option =>
            string.Equals(option.Literal, setting.Value, StringComparison.Ordinal));
        if (current is null)
            options = [new SettingsOption("Saved value · " + setting.FirstLine, setting.Value), .. options];
        _presentingSettings = true;
        try
        {
            choice.ItemsSource = options;
            choice.SelectedItem = current ?? (options.Length > 0 ? options[0] : null);
        }
        finally { _presentingSettings = false; }
        Label("settings-value-hint", kind == SettingsEditorKind.MainScene
            ? "Chooses the level the game engine starts. Only scenes saved in this project are listed."
            : "Chooses the value the game engine loads. It is saved as the quoted engine literal shown.");
    }

    private static SettingsEditorKind SettingsKindOf(GamesProjectSetting setting)
    {
        var quoted = GamesProjectSettingsDocument.IsQuoted(setting.Value);
        return setting.Key switch
        {
            "config/name" when quoted => SettingsEditorKind.Name,
            "run/main_scene" when quoted => SettingsEditorKind.MainScene,
            "window/size/viewport_width" or "window/size/viewport_height"
                when int.TryParse(setting.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _) =>
                SettingsEditorKind.Integer,
            "renderer/rendering_method" or "renderer/rendering_method.mobile" when quoted =>
                SettingsEditorKind.Renderer,
            var key when key.EndsWith("/physics_engine", StringComparison.Ordinal) && quoted =>
                SettingsEditorKind.Physics,
            _ => SettingsEditorKind.Raw
        };
    }

    private static string DescribeSetting(GamesProjectSetting setting)
    {
        if (setting.IsInputAction)
            return "Input action saved in project.godot with its deadzone and events. The literal below is the "
                + "engine format for this action; keep it balanced when changing an event.";
        return setting.Key switch
        {
            "config/name" => "Project name shown by the game engine and 9to1. Other settings stay unchanged.",
            "run/main_scene" => "Level the game engine starts. The Scene destination can also set the main level.",
            "window/size/viewport_width" => "Initial viewport width in pixels saved by the game engine.",
            "window/size/viewport_height" => "Initial viewport height in pixels saved by the game engine.",
            "renderer/rendering_method" => "Rendering method for the game engine. Forward+ needs a modern GPU; Compatibility targets older hardware.",
            "renderer/rendering_method.mobile" => "Rendering method used when exporting for mobile.",
            "config/features" => "Engine version and feature tags written by the game engine. Review before editing.",
            var key when key == "enabled" && setting.Section.Equals("[editor_plugins]", StringComparison.Ordinal) =>
                "Editor plugins enabled for this project, saved as engine plugin paths.",
            var key when key.EndsWith("/physics_engine", StringComparison.Ordinal) =>
                "Physics engine used by this project. The game engine validates the choice when it opens the project.",
            _ => "Saved engine setting read from project.godot. Only the selected value is replaced."
        };
    }

    private static SettingsOption[] PhysicsOptions(string key)
    {
        if (key.StartsWith("2d/", StringComparison.Ordinal))
            return [new("Default", "\"DEFAULT\""), new("Godot Physics 2D", "\"GodotPhysics2D\"")];
        return
        [
            new("Default", "\"DEFAULT\""),
            new("Godot Physics", "\"GodotPhysics3D\""),
            new("Jolt Physics", "\"Jolt Physics\"")
        ];
    }

    /// <summary>Saves exactly one selected setting through the existing project
    /// writer. The saved snapshot is the expected revision, so an external change
    /// is refused with the draft retained. The rest of project.godot, including
    /// comments, order and unrelated values, is preserved.</summary>
    private async Task ApplySettingAsync(CancellationToken token)
    {
        if (_project is not { } project || _settingsConfig is not { } config
            || _settingsSelection?.Setting is not { } setting)
            throw new InvalidOperationException("Select a saved project setting before saving it.");
        try
        {
            var kind = SettingsKindOf(setting);
            var literal = kind switch
            {
                SettingsEditorKind.Name => GamesProjectSettingsDocument.Quote(Input("settings-value").Text ?? ""),
                SettingsEditorKind.Integer => SaveInteger(Input("settings-value").Text),
                SettingsEditorKind.MainScene or SettingsEditorKind.Renderer or SettingsEditorKind.Physics =>
                    (Select("settings-choice").SelectedItem as SettingsOption)?.Literal
                    ?? throw new InvalidDataException("Choose the setting value before saving it."),
                _ => Input("settings-value").Text ?? ""
            };
            GamesProjectSettingsDocument.DemandValue(literal);
            var updated = GamesProjectSettingsDocument.Replace(config.Text, setting, literal);
            if (string.Equals(updated, config.Text, StringComparison.Ordinal))
            {
                Label("settings-status", "This setting already has that value. No file was written.");
                return;
            }
            var saved = await _workspace.SaveAsync(project.Root, config, updated, token);
            _settingsConfig = saved;
            _settings = GamesProjectSettingsDocument.Parse(saved.Text);
            _settingsSelection = null;
            if (setting.Key is "config/name" or "run/main_scene")
            {
                var refreshed = await _workspace.OpenAsync(project.Root, token);
                if (_project?.Root == project.Root)
                {
                    _project = refreshed;
                    Label("project", refreshed.Name);
                    PresentProjects(refreshed.Root);
                    PresentFiles(); PresentContentsFolders();
                    PresentBrowsing(); PresentAuthoring();
                }
            }
            _settingsSummary = SummarizeSettings(project);
            PresentSettings();
            // Restore the saved setting by identity so the editor shows the new saved value.
            var identity = setting.SectionName + "|" + setting.Key;
            var restored = _settingsRows.FirstOrDefault(row =>
                string.Equals(row.Identity, identity, StringComparison.Ordinal));
            if (restored is not null) SelectSettingsRow(restored);
            Label("settings-status", "Saved " + setting.Key + " in project.godot. Other settings, comments and the engine format were preserved.");
        }
        // The chosen value is invalid or the saved file changed on disk. Report the
        // exact reason beside the editor and retain the draft field; do not publish.
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or EncoderFallbackException)
        { Label("settings-status", e.Message); }
    }

    private static string SaveInteger(string? text)
    {
        if (!int.TryParse((text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number is < 1 or > 65536)
            throw new InvalidDataException("Enter a whole number of pixels from 1 to 65536.");
        return number.ToString(CultureInfo.InvariantCulture);
    }
}
