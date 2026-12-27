using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Controls;
using Haven.Desktop.Events;
using Haven.Desktop.ViewModels;
using Haven.Desktop.HavenUI.Components;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>
/// Source-backed Home dashboard. The pinned shelf comes from the pin store;
/// every later row is derived from recent mode usage and conversation activity.
/// </summary>
public sealed partial class NewDashboardPage : UserControl, IActivatablePage, IDisposable
{
    private const string PageStateKey = "dashboard.pages.v1";
    private const string HomePageId = "home";
    private readonly HavenEventBus _bus;
    private readonly IModeRegistry _modes;
    private readonly IModeUsageRepository _usage;
    private readonly IPinRepository _pins;
    private readonly IConversationRepository _conversations;
    private readonly IVersionedSettingsStore _settings;
    private readonly DispatcherTimer _clock;
    private IReadOnlyList<ModeDefinition> _cachedModes = [];
    private IReadOnlyList<ModePin> _cachedPins = [];
    private IReadOnlyList<ModeUsage> _cachedUsage = [];
    private IReadOnlyList<Conversation> _cachedConversations = [];
    private List<DashboardPageProfile> _pages = [DefaultPage()];
    private string _selectedPageId = HomePageId;
    private bool _pageStateLoaded;
    private bool _disposed;
    private bool _dashboardActive;
    private long _activationGeneration;

    public NewDashboardPage(
        HavenEventBus bus,
        IModeRegistry modes,
        IModeUsageRepository usage,
        IPinRepository pins,
        IConversationRepository conversations,
        IVersionedSettingsStore settings)
        : this(bus, modes, usage, pins, conversations, settings, null) { }

    private NewDashboardPage(HavenEventBus bus, IModeRegistry modes, IModeUsageRepository usage,
        IPinRepository pins, IConversationRepository conversations, IVersionedSettingsStore settings,
        CuiThemePreferenceContext? interfaceTheme)
    {
        _homeWork = new(StopHomeWorkAsync, DetachHomeWorkAsync);
        _bus = bus;
        _modes = modes;
        _usage = usage;
        _pins = pins;
        _conversations = conversations;
        _settings = settings;
        InitializeComponent();
        _widgetCanvas = new(interfaceTheme);
        LoadDashboardCui(interfaceTheme);

        _clock = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, async (_, _) =>
        {
            RefreshClock();
            if (_dashboardActive && !_disposed && _widgetDashboard is not null)
                await RunHomeEventAsync(RefreshWidgetSurfaceAsync);
        });
        EditPinnedButton.Click += (_, _) => { if (!_homeWork.IsRetiring) ManageAppsRequested?.Invoke(this, EventArgs.Empty); };
        EditWithHavenButton.Click += (_, _) => { if (!_homeWork.IsRetiring) EditWithHavenRequested?.Invoke(this, EventArgs.Empty); };
        DiscoverModelsButton.Click += (_, _) => { if (!_homeWork.IsRetiring) DiscoverRequested?.Invoke(this, EventArgs.Empty); };
        AddPageButton.Click += (_, _) => ShowPageEditor(null);
        ConfigurePageButton.Click += (_, _) => ShowPageEditor(SelectedPage);
        _widgetArrangeButton!.Click += (_, _) => SetCustomizing(!_widgetCustomizing);
        Register("Dashboard.Pinned.Edit", EditPinnedButton);
        Register("Dashboard.EditWithHaven", EditWithHavenButton);
        Register("Dashboard.Pages.Add", AddPageButton);
        Register("Dashboard.Pages.Configure", ConfigurePageButton);
        RefreshClock();
    }

    public event EventHandler<ModeDefinition>? ModeRequested;
    public event EventHandler<Conversation>? ConversationRequested;
    public event EventHandler? ManageAppsRequested;
    public event EventHandler? EditWithHavenRequested;
    public event EventHandler? DiscoverRequested;

    public Task ActivateAsync(CancellationToken cancellationToken) => RunHomeWorkAsync(ActivateCoreAsync, cancellationToken);

    private async Task ActivateCoreAsync(CancellationToken cancellationToken)
    {
        if (_disposed) return;
        var generation = ++_activationGeneration;
        _dashboardActive = true;
        _clock.Start();
        await EnsurePageStateLoadedAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || !_dashboardActive || generation != _activationGeneration) return;
        if (_widgetDashboard is not null)
        {
            await RefreshWidgetSurfaceAsync(cancellationToken);
            return;
        }
        await RefreshAsync(generation, cancellationToken);
    }

    public void Deactivate()
    {
        _dashboardActive = false;
        _activationGeneration++;
        _clock.Stop();
        _widgetRefreshCancellation?.Cancel();
        _dashboardAssistantCancellation?.Cancel();
        _modelRefreshCancellation?.Cancel();
        _modelBrowser?.Deactivate();
        _modelSnapshot = null;
        _dashboardBindings.Set("ShowModelSuggestions", false);
        _dashboardBindings.Set("HasDeviceDetails", false);
        _dashboardBindings.Set("FindModelLabel", "Find suggestions");
        PublishRecommendedModelRows();
        _briefingLibraryPage?.Deactivate();
        _dashboardBindings.Set("IsReviewingModel", false);
        _dashboardBindings.Set("BrowsingSuggestions", true);
    }

    private async Task RefreshAsync(long generation, CancellationToken cancellationToken)
    {
        var modesTask = AwaitHomeSourceAsync(_modes.GetModesAsync(cancellationToken));
        var pinsTask = AwaitHomeSourceAsync(_pins.GetPinsAsync(cancellationToken));
        var usageTask = AwaitHomeSourceAsync(_usage.GetRecentUsageAsync(90, cancellationToken));
        var conversationsTask = AwaitHomeSourceAsync(_conversations.GetRecentAsync(null, 120, cancellationToken));
        await Task.WhenAll(modesTask, pinsTask, usageTask, conversationsTask);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || !_dashboardActive || generation != _activationGeneration) return;

        _cachedModes = (await modesTask).Where(mode => mode.IsEnabled).ToArray();
        _cachedPins = await pinsTask;
        _cachedUsage = await usageTask;
        _cachedConversations = (await conversationsTask).Where(item => !item.IsArchived).ToArray();
        RenderPage();
    }

    private void RenderPage()
    {
        if (_disposed || _homeWork.IsRetiring) return;
        if (_widgetDashboard is not null)
        {
            RenderWidgetPage();
            return;
        }
        RebuildPageTabs();
        var page = SelectedPage;
        var modeById = _cachedModes.ToDictionary(mode => mode.Id);
        var visibleModeIds = page.IncludeAllPinned
            ? _cachedPins.OrderBy(pin => pin.SortOrder).Select(pin => pin.ModeId).ToHashSet()
            : page.ModeIds.ToHashSet();

        PinnedPanel.Children.Clear();
        foreach (var modeId in page.IncludeAllPinned
                     ? _cachedPins.OrderBy(pin => pin.SortOrder).Select(pin => pin.ModeId)
                     : page.ModeIds)
        {
            if (modeById.TryGetValue(modeId, out var mode))
                PinnedPanel.Children.Add(BuildModeCard(mode, page.IncludeAllPinned ? "Pinned app" : $"On {page.Title}"));
        }
        SetDashboardValue(PinnedEmptyText, "IsVisible", PinnedPanel.Children.Count == 0);
        SetDashboardValue(PinnedEmptyText, "Text", page.IncludeAllPinned
            ? "Pin apps from the App launcher to keep them here."
            : "Use Edit page to choose the Apps shown on this dashboard page.");

        var usageByMode = _cachedUsage
            .GroupBy(item => item.ModeId)
            .ToDictionary(group => group.Key, group => group.Sum(item =>
                item.TurnCount * 4d + item.CompletionCount * 6d + Math.Min(item.TotalDuration.TotalMinutes, 240d) / 4d));
        var recentByBaseMode = _cachedConversations
            .GroupBy(item => item.Mode)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.UpdatedAt).ToArray());

        var ranked = _cachedModes
            .Where(mode => page.IncludeAllPinned || visibleModeIds.Contains(mode.Id))
            .Select(mode => new
            {
                Mode = mode,
                Score = usageByMode.GetValueOrDefault(mode.Id)
                        + (ShowsBaseModeHistory(mode)
                            ? recentByBaseMode.GetValueOrDefault(mode.BaseMode, []).Length * 3d
                            : 0d)
            })
            .Where(item => item.Score > 0 || visibleModeIds.Contains(item.Mode.Id))
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Mode.Name, StringComparer.OrdinalIgnoreCase)
            .Take(page.IncludeAllPinned ? 4 : 8)
            .ToArray();

        DynamicRowsPanel.Children.Clear();
        foreach (var item in ranked)
        {
            var row = new StackPanel { Spacing = 12 };
            row.Children.Add(new TextBlock
            {
                Text = $"Continue with {item.Mode.Name}",
                FontSize = 16,
                FontWeight = FontWeight.ExtraBold
            });

            var cards = new WrapPanel { Orientation = Orientation.Horizontal, ItemWidth = 220, ItemHeight = 148 };
            cards.Children.Add(BuildModeCard(item.Mode, $"{Math.Round(item.Score):0} recent activity points"));
            if (ShowsBaseModeHistory(item.Mode))
            {
                foreach (var conversation in recentByBaseMode.GetValueOrDefault(item.Mode.BaseMode, []).Take(4))
                    cards.Children.Add(BuildConversationCard(conversation, item.Mode));
            }
            row.Children.Add(cards);
            DynamicRowsPanel.Children.Add(row);
        }

        if (ranked.Length == 0)
        {
            DynamicRowsPanel.Children.Add(new TextBlock
            {
                Text = page.IncludeAllPinned
                    ? "Your personalised rows will appear as you use Haven."
                    : "Choose Apps for this page to build a focused dashboard.",
                Classes = { "muted" },
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 28)
            });
        }

    }

    private DashboardPageProfile SelectedPage =>
        _pages.FirstOrDefault(page => page.Id.Equals(_selectedPageId, StringComparison.OrdinalIgnoreCase))
        ?? _pages[0];

    private static DashboardPageProfile DefaultPage() =>
        new(HomePageId, "Home", [], IncludeAllPinned: true, Order: 0);

    private async Task EnsurePageStateLoadedAsync(CancellationToken cancellationToken)
    {
        if (_pageStateLoaded) return;
        var stored = await AwaitHomeSourceAsync(_settings.GetAsync<DashboardPageState>(PageStateKey, cancellationToken));
        if (stored is { Version: 1, Pages.Count: > 0 })
        {
            var valid = stored.Pages
                .Where(page => !string.IsNullOrWhiteSpace(page.Id)
                               && !string.IsNullOrWhiteSpace(page.Title)
                               && page.Title.Trim().Length <= 60)
                .GroupBy(page => page.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last() with
                {
                    Title = group.Last().Title.Trim(),
                    ModeIds = group.Last().ModeIds.Distinct().ToList()
                })
                .OrderBy(page => page.Order)
                .ToList();
            if (valid.Count > 0) _pages = valid;
            if (_pages.All(page => !page.Id.Equals(HomePageId, StringComparison.OrdinalIgnoreCase)))
                _pages.Insert(0, DefaultPage());
            _selectedPageId = _pages.Any(page => page.Id.Equals(stored.SelectedPageId, StringComparison.OrdinalIgnoreCase))
                ? stored.SelectedPageId
                : _pages[0].Id;
        }
        _pageStateLoaded = true;
    }

    private Task SavePageStateAsync(CancellationToken cancellationToken) => RunHomeSaveAsync(() => SavePageStateCoreAsync(cancellationToken));

    private Task SavePageStateCoreAsync(CancellationToken cancellationToken)
    {
        var normalized = _pages.Select((page, index) => page with
        {
            Title = page.Title.Trim(),
            ModeIds = page.ModeIds.Distinct().ToList(),
            Order = index
        }).ToList();
        _pages = normalized;
        return _settings.SetAsync(PageStateKey,
            new DashboardPageState(1, _selectedPageId, normalized), cancellationToken);
    }

    private void RebuildPageTabs()
    {
        if (_disposed || _homeWork.IsRetiring) return;
        PageTabsPanel.Children.Clear();
        foreach (var page in _pages.OrderBy(page => page.Order))
        {
            var selected = page.Id.Equals(_selectedPageId, StringComparison.OrdinalIgnoreCase);
            var button = new HavenTabButton
            {
                Content = page.Title,
                IsSelected = selected,
                MinWidth = 82,
                Height = 38
            };
            button.Click += async (_, _) => await RunHomeEventAsync(async _ =>
            {
                if (_disposed || page.Id.Equals(_selectedPageId, StringComparison.OrdinalIgnoreCase)) return;
                _selectedPageId = page.Id;
                await SavePageStateAsync(CancellationToken.None);
                RenderPage();
            });
            PageTabsPanel.Children.Add(button);
        }
        SetDashboardValue(ConfigurePageButton, "IsEnabled", _pages.Count > 0);
        _dashboardBindings.Set("ShowPageTabs", _pages.Count > 1 || _widgetCustomizing);
    }

    private void ShowPageEditor(DashboardPageProfile? existing)
    {
        if (_widgetDashboard is not null)
        {
            ShowWidgetPageEditor(existing);
            return;
        }
        var isNew = existing is null;
        var source = existing ?? new DashboardPageProfile(
            Guid.NewGuid().ToString("N"), "New page", [], IncludeAllPinned: false, _pages.Count);
        var selectedModes = source.ModeIds.ToHashSet();
        var titleBox = new HavenTextInput
        {
            Text = source.Title,
            PlaceholderText = "Page name",
            MaxLength = 60
        };
        var includePinned = new HavenCheckBox
        {
            Content = "Follow my globally pinned Apps",
            IsChecked = source.IncludeAllPinned,
            Margin = new Thickness(2, 4)
        };
        var choices = new StackPanel { Spacing = 3 };
        foreach (var mode in _cachedModes.OrderBy(mode => mode.Name, StringComparer.OrdinalIgnoreCase))
        {
            var option = new HavenCheckBox
            {
                Content = mode.Name,
                IsChecked = selectedModes.Contains(mode.Id),
                IsEnabled = includePinned.IsChecked != true,
                Margin = new Thickness(3, 2),
                Tag = mode.Id
            };
            option.IsCheckedChanged += (_, _) =>
            {
                if (option.Tag is not Guid modeId) return;
                if (option.IsChecked == true) selectedModes.Add(modeId);
                else selectedModes.Remove(modeId);
            };
            choices.Children.Add(option);
        }
        includePinned.IsCheckedChanged += (_, _) =>
        {
            foreach (var option in choices.Children.OfType<CheckBox>())
                option.IsEnabled = includePinned.IsChecked != true;
        };

        var save = new HavenPrimaryButton
        {
            Content = isNew ? "Create page" : "Save page",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0)
        };
        var remove = new HavenNegativeButton
        {
            Content = "Delete page",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsVisible = !isNew && !source.Id.Equals(HomePageId, StringComparison.OrdinalIgnoreCase)
        };
        var editor = new StackPanel
        {
            Width = 430,
            Spacing = 8,
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock
                {
                    Text = isNew ? "Create dashboard page" : "Edit dashboard page",
                    FontSize = 21,
                    FontWeight = FontWeight.ExtraBold
                },
                new TextBlock
                {
                    Text = "Give this page a purpose, then choose the Apps it should keep close.",
                    Classes = { "muted" },
                    TextWrapping = TextWrapping.Wrap
                },
                titleBox,
                includePinned,
                new TextBlock { Text = "Apps on this page", FontWeight = FontWeight.ExtraBold, Margin = new Thickness(2, 7, 2, 0) },
                new ScrollViewer
                {
                    MaxHeight = 235,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    Content = choices
                },
                save,
                remove
            }
        };
        var flyout = new HavenDropdown
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new HavenDropdownCard
            {
                CornerRadius = new CornerRadius(22),
                Child = editor
            }
        };
        save.Click += async (_, _) => await RunHomeEventAsync(async _ =>
        {
            var title = titleBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(title))
            {
                titleBox.Focus();
                return;
            }
            var updated = source with
            {
                Title = title,
                IncludeAllPinned = includePinned.IsChecked == true,
                ModeIds = selectedModes.ToList()
            };
            if (isNew) _pages.Add(updated);
            else _pages[_pages.FindIndex(page => page.Id.Equals(source.Id, StringComparison.OrdinalIgnoreCase))] = updated;
            _selectedPageId = updated.Id;
            await SavePageStateAsync(CancellationToken.None);
            RenderPage();
            flyout.Hide();
        });
        var deleteArmed = false;
        remove.Click += async (_, _) => await RunHomeEventAsync(async _ =>
        {
            if (!deleteArmed)
            {
                deleteArmed = true;
                remove.Content = "Confirm delete";
                return;
            }
            _pages.RemoveAll(page => page.Id.Equals(source.Id, StringComparison.OrdinalIgnoreCase));
            _selectedPageId = _pages[0].Id;
            await SavePageStateAsync(CancellationToken.None);
            RenderPage();
            flyout.Hide();
        });
        ShowHomeEditor(flyout, isNew ? AddPageButton : ConfigurePageButton);
        titleBox.SelectAll();
        titleBox.Focus();
    }

    private static bool ShowsBaseModeHistory(ModeDefinition mode) =>
        mode.Key.Equals(mode.BaseMode switch
        {
            HavenMode.Chat => "chat",
            HavenMode.Study => "study",
            HavenMode.Tasks => "tasks",
            HavenMode.Studio => "studio",
            _ => string.Empty
        }, StringComparison.OrdinalIgnoreCase);

    private DashboardCard BuildModeCard(ModeDefinition mode, string detail)
    {
        var card = new DashboardCard
        {
            IconKey = mode.IconKey,
            TitleText = mode.Name,
            DetailText = detail
        };
        card.Click += (_, _) =>
        {
            _bus.Fire($"Dashboard.Mode.{mode.Key}.Click");
            ModeRequested?.Invoke(this, mode);
        };
        return card;
    }

    private DashboardCard BuildConversationCard(Conversation conversation, ModeDefinition mode)
    {
        var detail = conversation.UpdatedAt.ToLocalTime().ToString("ddd d MMM, HH:mm");
        var card = new DashboardCard
        {
            IconKey = "chat",
            TitleText = conversation.Title,
            DetailText = detail
        };
        card.Click += (_, _) =>
        {
            _bus.Fire("Dashboard.Conversation.Click");
            ConversationRequested?.Invoke(this, conversation);
        };
        ToolTip.SetTip(card, $"Open in {mode.Name}");
        return card;
    }

    private void RefreshClock()
    {
        if (_disposed || _homeWork.IsRetiring) return;
        var now = DateTimeOffset.Now;
        SetDashboardValue(WelcomeText, "Text", now.Hour < 12 ? "Good morning" : now.Hour < 18 ? "Good afternoon" : "Good evening");
        var date = $"{now:h:mmtt} · {now:dddd d MMMM}";
        SetDashboardValue(DateText, "Text", date);
        if (_homeBriefingEnabled) _dashboardBindings.Set("BriefingTodayDate", date);
    }

    private void Register(string name, Control control)
    {
        _bus.RegisterElement(name, control);
        _bus.WirePointerEvents(name, control);
    }

    private static IBrush ResourceBrush(string key, Color fallback) =>
        Avalonia.Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : new SolidColorBrush(fallback);

    public void Dispose() => _homeWork.RequestRetirement();
}
