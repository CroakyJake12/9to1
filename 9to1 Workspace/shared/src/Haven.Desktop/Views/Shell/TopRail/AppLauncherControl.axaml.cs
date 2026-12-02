using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Haven.Core;
using Haven.Desktop.Controls;
using Haven.Desktop.HavenUI.Tokens;
using Haven.Desktop.Views.Shell;
using Haven.UI;
using System.Text.Json;

namespace Haven.Desktop.Views.Shell.TopRail;

/// <summary>
/// New Haven's app launcher popup. Defined in AXAML for consistency.
/// </summary>
public sealed partial class AppLauncherControl : UserControl
{
    private IReadOnlyList<ModeDefinition> _apps = [];
    private IReadOnlySet<Guid> _pinnedIds = new HashSet<Guid>();
    private Action<ModeDefinition, bool>? _launch;
    private Action? _manage;
    private bool _openInNewTab;
    private readonly AppLauncherFinalScene _havenScene;
    private readonly Haven.Desktop.HavenUI.Backend.HavenSceneControl _havenHost;

    public AppLauncherControl()
    {
        InitializeComponent();
        _havenScene = new AppLauncherFinalScene();
        _havenHost = new Haven.Desktop.HavenUI.Backend.HavenSceneControl { Root = _havenScene.Root };
        _havenHost.SizeChanged += (_, e) => _havenScene.SetAvailableSize(e.NewSize.Width, e.NewSize.Height);
        _havenHost.LayoutUpdated += (_, _) => _havenScene.RestoreScrollAnchor();
        _havenHost.AddHandler(InputElement.KeyDownEvent, OnLauncherKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        Content = _havenHost;
        _havenScene.AppRequested += app => _launch?.Invoke(app, _openInNewTab);
        _havenScene.ManageRequested += () => _manage?.Invoke();
    }

    public void Configure(
        IReadOnlyList<ModeDefinition> apps,
        IReadOnlySet<Guid> pinnedIds,
        bool openInNewTab,
        Action<ModeDefinition, bool> launch,
        Action manage)
    {
        _apps = apps;
        _pinnedIds = pinnedIds;
        _openInNewTab = openInNewTab;
        _launch = launch;
        _manage = manage;
        _havenScene.Configure(apps, pinnedIds);
    }

    public bool FocusSearch() => _havenHost.FocusElement(_havenScene.Search);

    internal void ConstrainToWorkspace(Size availableSize)
    {
        if (!double.IsFinite(availableSize.Width) || !double.IsFinite(availableSize.Height)
            || availableSize.Width <= 0 || availableSize.Height <= 0)
            return;
        MaxWidth = Math.Min(560, availableSize.Width);
        MaxHeight = Math.Min(620, availableSize.Height);
        _havenScene.SetAvailableSize(MaxWidth, MaxHeight);
    }

    internal AppLauncherFinalScene HavenScene => _havenScene;
    internal Haven.Desktop.HavenUI.Backend.HavenSceneControl SceneHost => _havenHost;
    internal event EventHandler? EscapeRequested;

    private void OnLauncherKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && EscapeRequested is { } dismiss)
        {
            dismiss(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }
        // The shared router has already handled Tab and editing keys. Keep its
        // caret/selection behaviour and only add menu navigation for this body.
        if (e.Key == Key.Tab)
        {
            _havenScene.EnsureFocusedItemVisible();
            return;
        }
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        var buttons = _havenScene.AppButtons.Where(button => !button.State.HasFlag(HavenElementState.Disabled)).ToArray();
        var focused = _havenScene.Root.DescendantsAndSelf()
            .FirstOrDefault(element => element.State.HasFlag(HavenElementState.Focused));
        HavenElement? target = null;
        if (ReferenceEquals(focused, _havenScene.Search))
        {
            target = e.Key switch
            {
                Key.Down => buttons.FirstOrDefault() ?? (HavenElement)_havenScene.ManageButton,
                Key.Up => buttons.LastOrDefault() ?? (HavenElement)_havenScene.ManageButton,
                _ => null
            };
        }
        else if (ReferenceEquals(focused, _havenScene.ManageButton))
        {
            target = e.Key switch
            {
                Key.Up or Key.Left or Key.End => buttons.LastOrDefault() ?? (HavenElement)_havenScene.Search,
                Key.Home => buttons.FirstOrDefault() ?? (HavenElement)_havenScene.Search,
                Key.Down or Key.Right => _havenScene.Search,
                _ => null
            };
        }
        else if (focused is Haven.UI.Components.Button selected && Array.IndexOf(buttons, selected) is var index && index >= 0)
        {
            target = e.Key switch
            {
                Key.Home => buttons[0],
                Key.End => buttons[^1],
                Key.Left => index > 0 ? buttons[index - 1] : _havenScene.Search,
                Key.Right => index < buttons.Length - 1 ? buttons[index + 1] : _havenScene.ManageButton,
                Key.Up => NearestRow(buttons, selected, -1) ?? (HavenElement)_havenScene.Search,
                Key.Down => NearestRow(buttons, selected, 1) ?? (HavenElement)_havenScene.ManageButton,
                _ => null
            };
        }
        if (target is null || !_havenHost.FocusElement(target)) return;
        _havenScene.EnsureVisible(target);
        e.Handled = true;
    }

    private static Haven.UI.Components.Button? NearestRow(
        IEnumerable<Haven.UI.Components.Button> buttons, Haven.UI.Components.Button selected, int direction) =>
        buttons.Where(button => (button.Bounds.Y - selected.Bounds.Y) * direction > .5)
            .OrderBy(button => Math.Abs(button.Bounds.Y - selected.Bounds.Y))
            .ThenBy(button => Math.Abs(button.Bounds.X + button.Bounds.Width / 2 - selected.Bounds.X - selected.Bounds.Width / 2))
            .FirstOrDefault();

    private void Rebuild()
    {
        SectionsPanel.Children.Clear();
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        var filtered = _apps
            .Where(item => item.IsEnabled)
            .Where(item => string.IsNullOrWhiteSpace(query)
                           || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                           || item.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        AddSection("General", filtered.Where(item => CategoryFor(item) == "General").ToArray());
        AddSection("Productivity", filtered.Where(item => CategoryFor(item) == "Productivity").ToArray());
        AddSection("Media & creativity", filtered.Where(item => CategoryFor(item) == "Media & creativity").ToArray());
        AddSection("More", filtered.Where(item => CategoryFor(item) == "More").ToArray());
    }

    private void AddSection(string title, IReadOnlyList<ModeDefinition> items)
    {
        if (items.Count == 0) return;
        SectionsPanel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeight.ExtraBold,
            FontSize = 12,
            Margin = new Thickness(4, 7, 4, 2)
        });

        // 3-column grid layout
        var columns = 3;
        var rows = (int)Math.Ceiling((double)items.Count / columns);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", rows))),
            ColumnSpacing = 8,
            RowSpacing = 8
        };

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var tile = BuildAppButton(item, () => _launch?.Invoke(item, _openInNewTab));
            Grid.SetColumn(tile, i % columns);
            Grid.SetRow(tile, i / columns);
            grid.Children.Add(tile);
        }

        SectionsPanel.Children.Add(grid);
    }

    private static Control BuildAppButton(ModeDefinition item, Action launch)
    {
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 11 };
        var surface = HavenAppRoutePolicy.Resolve(item).Surface;
        var icon = new HavenIcon
        {
            IconKey = item.IconKey,
            Width = 21,
            Height = 21,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(new HavenPill
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(0),
            Child = icon
        });
        var text = new TextBlock
        {
            Text = item.Name,
            FontWeight = FontWeight.ExtraBold,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        var button = new HavenButton
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Height = 56,
            Margin = new Thickness(2, 0, 2, 8),
            Padding = new Thickness(12, 8),
            Background = ResourceBrush("HavenCardSurfaceBrush", Colors.Transparent),
            BorderBrush = ResourceBrush("HavenBorderSubtleBrush", Colors.Transparent),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Content = content
        };
        button.Classes.Add("sidebar");
        button.Click += (_, _) => launch();
        return new HavenAccentScope
        {
            AccentSurface = surface,
            Content = button
        };
    }

    private void AddInlineAction(string label, string iconKey, Action action)
    {
        var button = new HavenButton
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(13, 9),
            CornerRadius = new CornerRadius(14),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children =
                {
                    new HavenIcon { IconKey = iconKey, Width = 17, Height = 17 },
                    new TextBlock { Text = label, FontWeight = FontWeight.ExtraBold }
                }
            }
        };
        button.Classes.Add("sidebar");
        button.Click += (_, _) => action();
        SectionsPanel.Children.Add(button);
    }

    internal static string CategoryFor(ModeDefinition item)
    {
        try
        {
            var tags = JsonSerializer.Deserialize<string[]>(item.TagsJson) ?? [];
            if (tags.Any(tag => tag.Equals("general", StringComparison.OrdinalIgnoreCase))) return "General";
            if (tags.Any(tag => tag.Equals("media", StringComparison.OrdinalIgnoreCase)
                                || tag.Equals("creative", StringComparison.OrdinalIgnoreCase))) return "Media & creativity";
            if (tags.Any(tag => tag.Equals("productivity", StringComparison.OrdinalIgnoreCase))) return "Productivity";
        }
        catch (JsonException)
        {
            // User Apps with invalid legacy tags remain launchable in More until migration repairs their metadata.
        }

        var key = item.Key.Trim().ToLowerInvariant();
        if (key is "chat" or "dashboard" or "go" or "launcher") return "General";
        if (key is "imagine" or "present" or "vision" or "play") return "Media & creativity";
        if (key is "data" or "plan" or "study" or "tasks" or "translate" or "studio") return "Productivity";
        return "More";
    }

    private static IBrush ResourceBrush(string key, Color fallback) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : new SolidColorBrush(fallback);
}
