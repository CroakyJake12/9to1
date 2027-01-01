using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Core;
using Haven.Desktop.Prefabs;
using Haven.Desktop.Views.Shell.TopRail;
using HavenOS.Apps.Assistants.Contracts;
using Kind = Haven.Desktop.Views.Shell.TopRail.AddMenu.AddMenuAction;

namespace Haven.Desktop.Views.Pages.Chat;

/// <summary>The composer owns search, draft edits and selection admission. The menu only
/// projects the current catalogues and dispatches back to those same owners.</summary>
internal sealed class ChatAttachmentMenu(ChatComposerCuiView composer, CuiThemePreferenceContext? theme,
    Action? openModel, Action<string> showStatus) : IDisposable, ICuiActionDispatcher
{
    private const double Line = 36;
    private enum Destination { Files, Item, Model, Permissions }
    private sealed record Row(string Group, string Title, string Hint, string Icon,
        Kind Kind, object? Item, Destination Target = Destination.Item);
    private readonly CuiViewModel _view = new();
    private readonly List<Row?> _rows = [];
    private readonly List<string> _headings = [];
    private CuiControlLoader? _loader;
    private ScrollViewer? _viewport;
    private CuiListSource.Window _window;
    private IReadOnlyList<AgentDefinition> _agents = [];
    private IReadOnlyList<CapabilityDefinition> _capabilities = [];
    private IReadOnlyList<PromptDefinition> _skills = [];
    private IReadOnlyList<ModeDefinition> _apps = [];
    private IReadOnlyList<AssistantDefinitionSnapshot> _assistants = [];
    private string _assistantHint = "";
    private string _query = "";
    private bool _mention, _disposed, _rendering;
    private long _revision;
    private int _selected = -1;
    private double _titleWidth = 184;

    internal ContentControl Host { get; } = new();
    internal Func<ModeDefinition, bool>? CanSuggestApp { get; set; }
    internal bool IsOpen { get; private set; }
    internal bool IsAssistantCatalogueOpen => IsOpen;
    internal long AssistantCatalogueRequestGeneration { get; private set; }
    internal Func<Kind, object?, Action<Func<bool>>, bool>? ExecuteComposerSelection { get; set; }
    internal event EventHandler<Kind>? AddActionSelected;
    internal event EventHandler<AddMenuSelection>? CatalogItemSelected;
    internal event EventHandler? AssistantCatalogueRequested;
    internal event EventHandler? Dismissed;

    private void Mount()
    {
        if (_loader != null) return;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry);
        var loader = new CuiControlLoader(registry);
        try
        {
            if (theme != null) loader.SetThemePreferenceContext(theme);
            loader.SetBindingContext(_view);
            loader.SetActionDispatcher(this);
            _view.Set("Items", Array.Empty<Dictionary<string, object?>>());
            _view.Set("Empty", false);
            var built = loader.TryLoad(ChatComposerCuiView.LoadComposerPopupDocument("UI/Chat/ChatAttachMenu.cui"));
            if (built.Root == null || built.Diagnostics.Any(d => d.Severity == CakeOS.Cui.Language.CuiDiagnosticSeverity.Error))
                throw new InvalidDataException("The compiled Attach panel could not open.");
            loader.WireBindings(built.Root);
            Host.Content = built.Root;
            _loader = loader;
        }
        catch { loader.Dispose(); throw; }
    }

    internal void SetCatalogue(IReadOnlyList<AgentDefinition> agents, IReadOnlyList<CapabilityDefinition> capabilities,
        IReadOnlyList<PromptDefinition> instructions, IReadOnlyList<ModeDefinition> apps)
    {
        _agents = agents.Where(a => a.IsEnabled).OrderBy(a => a.Name).ToArray();
        _capabilities = capabilities.Where(c => c.IsEnabled && c.IsAttachable).OrderBy(c => c.Name).ToArray();
        _skills = instructions.Where(i => i.IsEnabled).OrderBy(i => i.Name).ToArray();
        var existing = _capabilities.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _apps = apps.Where(a => a.IsEnabled && !existing.Contains(a.Name) &&
                !(a.Source == ModeSource.BuiltIn && a.Key.ToLowerInvariant() is "go" or "launcher" or "training"))
            .OrderBy(AppLabel).ToArray();
        if (IsOpen) Rebuild(false);
    }

    internal void SetAssistantCatalogue(IReadOnlyList<AssistantDefinitionSnapshot>? assistants, string? unavailableMessage)
    {
        if (!IsOpen || _disposed) return;
        _assistants = (assistants ?? []).Where(a => a.Kind == ConfiguredIdentityKind.Assistant)
            .OrderBy(a => a.Configuration.Name).ToArray();
        _assistantHint = assistants == null ? unavailableMessage ?? "Check setup" : "Browse or create";
        Rebuild(false);
    }

    internal void Show() => Open(false, "");
    internal void ShowMentionSearch(string query) => Open(true, query);
    internal bool MatchesMention(string query) => IsOpen && _mention && _query == query;
    internal void FilterCatalogue(string query) => Open(true, query);

    private void Open(bool mention, string query)
    {
        if (_disposed || composer.Source.IsSafetyLocked || !composer.Source.HasAdd) return;
        if (IsOpen && _mention == mention) { SetComposerAttachQuery(query); return; }
        Mount();
        IsOpen = true;
        _mention = mention;
        _query = query;
        _assistants = [];
        _assistantHint = "Browse or create";
        AssistantCatalogueRequestGeneration++;
        Rebuild(true);
        AssistantCatalogueRequested?.Invoke(this, EventArgs.Empty);
    }

    internal void Hide()
    {
        if (!IsOpen) return;
        IsOpen = false;
        AssistantCatalogueRequestGeneration++;
        _revision++;
        _rows.Clear();
        _headings.Clear();
        _assistants = [];
        _query = "";
        _selected = -1;
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    internal void SetComposerAttachQuery(string query)
    {
        if (!IsOpen || _query == query) return;
        _query = query;
        Rebuild(true);
    }

    internal static string AppLabel(ModeDefinition app) =>
        app.Source == ModeSource.BuiltIn ? app.Key.ToLowerInvariant() switch
        {
            "imagine" => "Frame", "plan" => "Planner", _ => app.Name
        } : app.Name;

    // Both the picker and the attached chip use the same vetted vector key.
    internal static string AppIcon(ModeDefinition app) => app.Key.ToLowerInvariant() switch
    {
        "automations" => "actions", "terminal" => "terminal", "tasks" => "tasks",
        "boards" => "boards", "write" => "document", "present" => "present", "data" => "table",
        "files" => "files", "canvas" => "pen", "studio" => "code", "spaces" => "manage-spaces",
        "assistants" => "assistant", "chat" => "chat", "study" => "book", "browse" => "globe",
        "build" or "dev" => "build", "games" => "gamepad", "settings" => "settings",
        "imagine" or "frame" => "image", "motion" => "file-video", "wave" => "wave",
        "plan" or "planner" => "calendar", "maps" => "compass", "mesh" => "devices-network",
        "cards" => "layers", "shelf" => "library", "forms" => "bulleted-list", "flow" => "link",
        "play" => "play", "train" => "train", "vision" => "video-camera", "translate" => "translate",
        "dashboard" => "dashboard", "mail" => "mail", _ => "apps"
    };

    private IEnumerable<Row> Catalogue()
    {
        yield return new("Files", "Choose files", "From this device", "paperclip", Kind.File, null, Destination.Files);
        var controls = !_mention && composer.Source.HasSettings;
        if (controls)
        {
            if (openModel != null)
                yield return new("Controls", "Model and effort", "Current session", "sparkles", Kind.AllowActions, null, Destination.Model);
            yield return new("Controls", "Permissions", "Review access", "shield-check", Kind.AllowActions, null, Destination.Permissions);
            foreach (var skill in _skills)
                if (PromptCatalog.ControlTitle(skill) is { } name)
                    yield return new("Controls", name, skill.Name switch
                    {
                        "Plan" => "No changes",
                        "Rigid" => "Stick to the brief",
                        "ExtendedValidation" => "Verify as you go",
                        "Production" => "Check release readiness",
                        _ => skill.Description
                    }, "plan", Kind.Instruction, skill);
        }
        foreach (var agent in _agents)
            yield return new("Specialists", agent.Name, agent.Description, "user-check", Kind.Agent, agent);
        foreach (var assistant in _assistants)
            yield return new("Assistants", assistant.Configuration.Name, "Open in Assistants", "assistant", Kind.Assistant, assistant);
        if (!_mention && AssistantCatalogueRequested is not null)
            yield return new("Assistants", "All assistants", _assistantHint, "assistant", Kind.Assistant,
                ChatAddMenuSurface.OpenAssistantsRequest.Instance);
        foreach (var capability in _capabilities)
        {
            var state = capability.Availability switch
            {
                CapabilityAvailability.Available => capability.Description,
                CapabilityAvailability.PermissionRequired => "Needs permission",
                CapabilityAvailability.DependencyRequired => "Needs setup",
                CapabilityAvailability.Restricted => "Restricted",
                _ => "Unavailable"
            };
            yield return new("Connectors", capability.Name, state, "plugin", Kind.Capability, capability);
        }
        foreach (var skill in _skills)
            if (PromptCatalog.IsSkill(skill))
                yield return new("Skills", PromptCatalog.DisplayName(skill), skill.Description, "skills", Kind.Instruction, skill);
        // Keep saved references and the permitted tool register intact.
        // Only fresh app selections depend on the profile's current opt-in.
        foreach (var app in _apps)
        {
            if (CanSuggestApp?.Invoke(app) == false) continue;
            yield return new("Apps", AppLabel(app),
                app is { Source: ModeSource.BuiltIn, Key: "games" } ? "Build and edit game scenes" : app.Description,
                AppIcon(app), Kind.App, app);
        }
    }

    private void Rebuild(bool reset)
    {
        var previous = !reset && _selected >= 0 ? _rows[_selected] : null;
        _selected = -1;
        _rows.Clear();
        _headings.Clear();
        _revision++;
        var query = _query.Trim();
        var candidates = Catalogue().Select(row => (row, score: Score(row, query))).Where(pair => pair.score >= 0);
        foreach (var group in candidates.GroupBy(pair => pair.row.Group)
            .OrderByDescending(items => items.Max(pair => pair.score)))
        {
            _rows.Add(null);
            _headings.Add(group.Key);
            foreach (var (row, _) in group.OrderByDescending(pair => pair.score))
            {
                if (previous != null && previous.Kind == row.Kind && previous.Target == row.Target &&
                    ReferenceEquals(previous.Item, row.Item)) _selected = _rows.Count;
                _rows.Add(row);
                _headings.Add("");
            }
        }
        // Typing may highlight the best match. A background refresh must not
        // transfer an earlier selection to a replacement with the same label.
        // The user can select again with the arrow keys or by editing the query.
        if (reset && query.Length != 0 && _selected < 0) _selected = _rows.FindIndex(row => row != null);
        if (reset && _viewport != null) _viewport.Offset = default;
        Render();
    }

    private static int Score(Row row, string query)
    {
        if (query.Length == 0) return 1;
        if (query.Length > 96) return -1;
        var hint = row.Hint.Length > 250 ? row.Hint[..250] : row.Hint;
        if (row.Item is PromptDefinition prompt && PromptCatalog.ControlTitle(prompt) != null &&
            string.Equals(prompt.Name, query, StringComparison.OrdinalIgnoreCase)) return 1100;
        var score = ChatAddMenuSurface.SearchScore(row.Title, row.Group + " " + hint, query);
        // Exclude a distant spelling match when it is only a short prefix.
        return score < 500 && (query.Length < 4 || query.Length > 28) ? -1 : score;
    }

    internal void OnLayout()
    {
        if (!IsOpen || _viewport != null) return;
        _viewport = Host.GetVisualDescendants().OfType<CuiContainerControl>()
            .FirstOrDefault(c => c.Name == "attach-scroll")?.Child as ScrollViewer;
        if (_viewport != null)
        {
            _viewport.ScrollChanged += ScrollChanged;
            Render();
        }
    }

    internal void UpdateAttachViewport(double width)
    {
        var next = Math.Max(52, Math.Min(194, width / CuiInterfaceScale.For(composer) * .48));
        if (Math.Abs(next - _titleWidth) < 1) return;
        _titleWidth = next;
        Render();
    }

    private void ScrollChanged(object? sender, ScrollChangedEventArgs args) => Render(true);

    private void Render(bool scrollOnly = false)
    {
        if (!IsOpen || _rendering) return;
        var window = CuiListSource.VisibleRows(_rows.Count, Line, _viewport?.Offset.Y ?? 0,
            _viewport?.Viewport.Height ?? 400, CuiInterfaceScale.For(composer));
        if (scrollOnly && window == _window) return;
        _window = window;
        _rendering = true;
        try
        {
            _view.Set("Empty", _rows.Count == 0);
            _view.Set("Leading", window.Leading);
            _view.Set("Trailing", window.Trailing);
            _view.Set("Items", Enumerable.Range(window.Start, window.Count).Select(Project).ToArray());
        }
        finally { _rendering = false; }
    }

    private Dictionary<string, object?> Project(int index)
    {
        var row = _rows[index];
        var selected = index == _selected;
        var resource = selected ? "CuiNavigationSelectionForegroundBrush" : "CuiTextSoftBrush";
        var hint = row?.Hint ?? "";
        var detail = string.IsNullOrWhiteSpace(hint) ? "" : " · " + hint;
        return new()
        {
            ["Key"] = $"{_revision}-{index}",
            ["Heading"] = row == null,
            ["Choice"] = row != null,
            ["Selected"] = selected,
            ["Title"] = row?.Title ?? _headings[index],
            ["TitleWidth"] = _titleWidth,
            ["Hint"] = hint,
            ["Ink"] = Host.Content is Control root && root.Resources.TryGetResource(resource, null, out var brush)
                && brush is IBrush ink ? ink : Brushes.Gray,
            ["Label"] = row?.Title + detail + (row?.Item is CapabilityDefinition capability
                ? " · " + capability.OwnerAppKey : ""),
            ["Icon"] = "icon:" + (row?.Icon ?? "plus"),
            ["Mark"] = row is { Target: Destination.Item, Kind: not Kind.Assistant } ? "icon:plus" : "icon:chevron-right"
        };
    }

    internal void MoveComposerAttachChoice(int direction)
    {
        if (!IsOpen || _rows.Count == 0) return;
        var next = _selected < 0 ? direction > 0 ? 0 : _rows.Count - 1 : _selected;
        if (_selected >= 0) next = (next + direction + _rows.Count) % _rows.Count;
        while (_rows[next] == null) next = (next + direction + _rows.Count) % _rows.Count;
        _selected = next;
        if (_viewport is { } viewport)
        {
            var step = Line * CuiInterfaceScale.For(composer);
            var top = _selected * step;
            if (top < viewport.Offset.Y || top + step > viewport.Offset.Y + viewport.Viewport.Height)
                viewport.Offset = new Vector(0, Math.Max(0, top - viewport.Viewport.Height / 2));
        }
        Render();
    }

    internal void ActivateComposerAttachChoice()
    {
        if (IsOpen && _selected >= 0 && _rows[_selected] is { } row) _ = ChooseAsync(row);
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command == "attach.choose" && IsOpen && parameter is string key)
        {
            if (key.StartsWith($"{_revision}-", StringComparison.Ordinal) &&
                int.TryParse(key.AsSpan(key.IndexOf('-') + 1), out var index) && (uint)index < (uint)_rows.Count &&
                _rows[index] is { } row) return ChooseAsync(row);
        }
        return ValueTask.CompletedTask;
    }

    private ValueTask ChooseAsync(Row row)
    {
        if (!IsOpen || _disposed || composer.Source.IsSafetyLocked || !composer.Source.HasAdd ||
            !_rows.Contains(row) || ExecuteComposerSelection == null) return ValueTask.CompletedTask;
        if (row.Item is ModeDefinition app && CanSuggestApp?.Invoke(app) == false)
        {
            Rebuild(true);
            showStatus("That app is no longer available. Your draft is unchanged.");
            return ValueTask.CompletedTask;
        }
        var permissions = false;
        ExecuteComposerSelection(row.Kind, row.Item, canPublish =>
        {
            Hide();
            if (_disposed || IsOpen || !canPublish()) return;
            if (row.Target == Destination.Files) AddActionSelected?.Invoke(this, Kind.File);
            else if (row.Target == Destination.Model) openModel?.Invoke();
            else if (row.Target == Destination.Permissions) permissions = true;
            else if (row.Item != null) CatalogItemSelected?.Invoke(this, new(row.Kind, row.Item));
        });
        return permissions && !_disposed ? OpenPermissionsAsync() : ValueTask.CompletedTask;
    }

    private async ValueTask OpenPermissionsAsync()
    {
        try { await composer.Bindings.DispatchAsync("composer.permissions", null); }
        catch (OperationCanceledException) when (_disposed) { }
        catch (InvalidOperationException) when (!_disposed)
        {
            showStatus("This conversation changed. Open permissions again.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Hide();
        _disposed = true;
        if (_viewport != null) _viewport.ScrollChanged -= ScrollChanged;
        Host.Content = null;
        _loader?.Dispose();
    }
}
