#if !ANDROID
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Browser;
using Haven.Core;
using Haven.CUI.DevTools;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;
using Haven.Desktop.Views.Pages.Settings;
using Haven.SharedHeader;
using HavenOS.Apps.Browse;
using NineToOne.V10.Information;

namespace Haven.Desktop.DeveloperTools;

internal sealed record InspectorTarget(Guid Tab, string Profile, BrowserTabPrivacy Privacy,
    AppContentAddress Address, BrowseEngineKind Engine, Control Root, object Owner,
    IBrowseDocumentInspector? Browser, string Scope, string Caption)
{
    internal long? DocumentGeneration { get; } = Browser?.CommittedInspectorGeneration;
    internal bool IsWeb => Address.IsWeb;
    internal bool Same(InspectorTarget? other) => other != null && Tab == other.Tab &&
        Profile == other.Profile && Privacy == other.Privacy && Address.Value == other.Address.Value && Scope == other.Scope &&
        DocumentGeneration == other.DocumentGeneration && Engine == other.Engine &&
        ReferenceEquals(Owner, other.Owner) && ReferenceEquals(Root, other.Root) && ReferenceEquals(Browser, other.Browser);

    internal static bool Allowed(Control element)
    {
        if (element.Name == "BrowseSettingsPage" || element is TopLevel or HomeSettingsDestinationPage or SettingsHavenPage or
            TextBox { PasswordChar: not '\0' } or MenuItem) return false;
        var name = element.GetType().Name;
        return !name.Contains("PermissionReview", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("Approval", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("SettingsPage", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("InspectorDock", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>One content inspector per host. Every interaction re-resolves the
/// active tab and the original owning view. Nothing can address the frame itself.</summary>
internal sealed partial class InspectorDock : ICuiActionDispatcher, ICuiActionAvailability
{
    private readonly Window _window;
    private readonly CuiContainerControl _dock;
    private readonly CuiContainerControl _overlay;
    private readonly CuiThemePreferenceContext _theme;
    private readonly Func<InspectorTarget?> _locate;
    private readonly Func<InspectorTarget, bool> _retains;
    // Keep only a user's pending edits on their original tab. A snapshot,
    // query log or inspected data tree is never borrowed by another target.
    private sealed record TabEdits(InspectorTarget Target, InspectorChange[] Changes, string? Preset);
    private readonly Dictionary<Guid, TabEdits> _tabEdits = [];
    private readonly Func<CancellationToken, Task<bool>> _authorise;
    private readonly HavenLayoutPreferences<PaintLibrary> _library;
    private readonly Func<InspectorTarget, string, CancellationToken, Task<string>> _draft;
    private readonly Action _frameChanged;
    private readonly Action<string> _notify;
    private readonly DesktopOriginalWorkLifetime _work;
    private readonly InspectionGuide _guide = new();
    private readonly CuiViewModel _view = new();
    // References to the canonical Input controls produced by HavenInspector.cui.
    private TextBox _filter = null!, _query = null!, _property = null!, _markup = null!,
        _value = null!, _presetName = null!, _note = null!;
    private CuiControlLoader? _loader;
    private Control? _root;
    private InspectorTarget? _target;
    private BrowseInspectorSnapshot? _web;
    private CuiSurfaceTree? _native;
    private readonly List<HavenInspectorElement> _nodes = [];
    private readonly Dictionary<string, Rect> _bounds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _tags = new(StringComparer.Ordinal);
    private readonly HashSet<string> _closedBranches = [];
    private readonly List<string> _selected = [];
    private readonly List<string> _log = [];
    private readonly List<InspectorChange> _changes = [];
    private string _tab = "Inspector", _detail = "Rules", _message = "", _sourceKey = "";
    private string _captured = "";
    private bool _partial, _refreshing, _pending, _closing, _libraryRead;
    private bool _picking;
    private long _generation;
    private int _operationCount;

    internal bool Annotating { get; private set; }
    internal bool Area { get; private set; }
    internal bool ContainsSource(object? value) => value is Visual node &&
        (ReferenceEquals(node, _dock) || node.GetVisualAncestors().Contains(_dock));
    private HavenInspectorElement? Picked => _nodes.FirstOrDefault(r => r.Id == _selected.FirstOrDefault());
    private bool Editable => _target != null && Picked != null && (_web != null || SelectedNative is { Declaration: not null });
    private CuiSurfaceNode? SelectedNative => _native?.Nodes.FirstOrDefault(n => n.Id.Value == _selected.FirstOrDefault());

    internal InspectorDock(Window window, CuiContainerControl dock, CuiContainerControl overlay, CuiThemePreferenceContext theme,
        Func<InspectorTarget?> locate, Func<InspectorTarget, bool> retains, Func<CancellationToken, Task<bool>> authorise,
        HavenLayoutPreferences<PaintLibrary> library, Func<InspectorTarget, string, CancellationToken, Task<string>> draft,
        Action frameChanged, Action<string> notify)
    {
        _window = window; _dock = dock; _overlay = overlay; _theme = theme;
        _locate = locate; _retains = retains; _authorise = authorise; _library = library;
        _frameChanged = frameChanged; _notify = notify; _draft = draft;
        _work = new(() => Task.CompletedTask, CleanUpAsync);
        _window.SizeChanged += WindowResized;
        _overlay.AddChild(_guide);
        BindPointers();
    }

    private void BindInputs(Control root)
    {
        // Closed panes remain in the authored tree, even though 9UI removes
        // their cells from the active visual layout.
        static IEnumerable<TextBox> Inputs(Control control)
        {
            if (control is TextBox input) { yield return input; yield break; }
            IEnumerable<Control> children = control switch
            {
                CuiContainerControl container => container.AuthoredChildren,
                Panel panel => panel.Children,
                Decorator { Child: Control child } => [child],
                ContentControl { Content: Control child } => [child],
                _ => []
            };
            foreach (var nested in children.SelectMany(Inputs)) yield return nested;
        }
        var fields = Inputs(root).ToArray();
        TextBox Field(string id, int length)
        {
            var input = fields.Single(field => field.Name == "inspect-" + id);
            input.MaxLength = length;
            input.IsUndoEnabled = false;
            return input;
        }
        _filter = Field("filter", 128);
        _query = Field("query", 256);
        _property = Field("property", 48);
        _value = Field("value", 2000);
        _markup = Field("markup", 16000);
        _note = Field("note", 4000);
        _presetName = Field("name", 56);
        _presetName.TextChanged += (_, _) =>
        {
            if (!_overwrite) return;
            _overwrite = false;
            _view.Set("SaveTitle", _imported == null ? "Save preset" : "Import and apply");
        };
        _filter.TextChanged += (_, _) =>
        {
            if (!Visible || _refreshing || _closing) return;
            if (_treeViewport != null) _treeViewport.Offset = default;
            PublishTree();
        };
        _query.KeyDown += (_, args) => Enter(args, "inspect.query");
        _value.KeyDown += (_, args) => Enter(args, "inspect.apply");
    }

    private void Enter(KeyEventArgs args, string command)
    {
        if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None) return;
        args.Handled = true;
        Observe(DispatchAsync(command, null).AsTask());
    }

    private void WindowResized(object? sender, SizeChangedEventArgs args)
    {
        if (!Visible || _closing || args.NewSize == args.PreviousSize) return;
        if (Docked) _frameChanged();
        _guide.Clear();
    }

    private void Mount()
    {
        if (_loader != null) return;
        var loader = new CuiControlLoader(HomeAppsCuiDocument.CreateControlRegistry());
        try
        {
            loader.SetThemePreferenceContext(_theme);
            loader.SetBindingContext(_view);
            loader.SetActionDispatcher(this);
            var built = loader.TryLoad(HavenSharedHeaderDocuments.LoadInspector());
            if (built.Root is null || built.Diagnostics.Any(d => d.Severity == CakeOS.Cui.Language.CuiDiagnosticSeverity.Error))
                throw new InvalidDataException("The inspector document could not open.");
            BindInputs(built.Root);
            _root = built.Root;
            _root.AddHandler(InputElement.KeyDownEvent, OnTreeKey, RoutingStrategies.Tunnel);
            _root.SizeChanged += PanelResized;
            loader.WireBindings(_root);
            _dock.AddChild(_root);
            _loader = loader;
        }
        catch { loader.Dispose(); throw; }
    }

    private static async void Observe(Task operation)
    {
        try { await operation; }
        catch (OperationCanceledException) { }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Inspector operation ended: {0}", error.GetType().Name); }
    }

    internal Task OpenAsync(InspectorTarget target, bool pick, Point? point, CancellationToken token)
    {
        if (_closing || !target.Same(_locate())) return Task.CompletedTask;
        if (_target?.Same(target) != true) ClearTarget();
        _target = target;
        var generation = _generation;
        return RunAsync(async ct =>
        {
            if (!await _authorise(ct) || !Current(generation)) { Unavailable(); return; }
            RecoverEdits(target);
            var wasVisible = Visible;
            if (!wasVisible && _target?.IsWeb == true && _detail == "Bindings") _detail = "Rules";
            // Resolve the element against the original viewport. Docking can
            // change the page height and move everything under a context click.
            string? pointedNode = null, pointedDocument = null;
            if (point is { } at && target.IsWeb)
            {
                await CaptureAsync(ct, at);
                if (!Current(generation)) return;
                pointedDocument = _web?.DocumentId;
                pointedNode = _web?.HitNodeId;
            }
            _tab = "Inspector";
            _message = "Reading the active page…";
            Update();
            Mount();
            _layout = _layout.Show(DevToolsPanel.Elements);
            if (!wasVisible) OpenBrowserDefaults(target, pick || point != null);
            _frameChanged();
            await Dispatcher.UIThread.InvokeAsync(() => _window.UpdateLayout(), DispatcherPriority.Loaded);
            if (!Current(generation)) return;
            if (!wasVisible || point != null || _nodes.Count == 0) await CaptureAsync(ct, reveal: pointedNode);
            if (!Current(generation)) return;
            if (point != null && target.IsWeb)
            {
                _filter.Text = "";
                if (pointedNode != null && _web != null && _web.DocumentId == pointedDocument && WebNode(pointedNode) != null)
                {
                    Select(pointedNode, true);
                    RevealSelected(false);
                }
                else Message("The page changed under this selection. Use the picker to select it again.");
            }
            else if (point is { } ratio)
                PickAt(new Point(ratio.X * target.Root.Bounds.Width, ratio.Y * target.Root.Bounds.Height), true);
            if (pick) StartPicking(false, false);
            Update();
            if (!pick && _tab == "Inspector") _filter.Focus();
            else if (!pick && _tab == "Console") _query.Focus();
        }, token);
    }

    private bool Current(long generation) => !_closing && generation == _generation && _target?.Same(_locate()) == true;

    private Task RunAsync(Func<CancellationToken, Task> body, CancellationToken caller = default)
    {
        if (_closing || _work.IsRetiring) return Task.CompletedTask;
        return _work.RunAsync(async original =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
            ++_operationCount;
            try { await body(lifetime.Token); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceWarning("Inspector: {0}", error.GetType().Name);
                if (_closing) return;
                if (_floating is { IsVisible: false }) CancelPicking();
                if (error is UnauthorizedAccessException) Unavailable();
                else if (Visible) Message("Couldn’t finish. Refresh this snapshot and try again.");
                else _notify("Developer tools couldn’t open this page.");
            }
            finally
            {
                --_operationCount;
                if (!_closing && _pending && _operationCount == 0) PageChanged();
            }
        });
    }

    private void Unavailable()
    {
        ForgetClosedTabs(all: true);
        ClearTarget();
        _notify("This page or profile changed. Reopen Developer tools to inspect the current page.");
    }

    internal void Hide()
    {
        if (!Visible) return;
        CloseBrowserDefaults(preserve: false);
        _layout = _layout.Close();
        RestoreDock();
        CancelPicking();
        _guide.Clear();
        _frameChanged();
        if (_target is { } current && current.Same(_locate())) current.Root.Focus();
    }

    private void RecoverEdits(InspectorTarget target)
    {
        if (!_tabEdits.Remove(target.Tab, out var saved)) return;
        if (!target.Same(saved.Target) || !_retains(target))
        {
            ReleaseNativePaint(saved.Changes);
            return;
        }
        _changes.AddRange(saved.Changes);
        _applied = saved.Preset;
    }

    private void ForgetClosedTabs(bool all)
    {
        foreach (var (id, edits) in _tabEdits.ToArray())
        {
            if (!all && _retains(edits.Target)) continue;
            _tabEdits.Remove(id);
            ReleaseNativePaint(edits.Changes);
        }
    }

    private void ClearTarget(bool preserveEdits = false)
    {
        _generation++;
        CloseBrowserDefaults(preserve: preserveEdits);
        _layout = _layout.Close();
        RestoreDock();
        CancelPicking();
        _guide.Clear();
        if (preserveEdits && _changes.Count > 0 && _target is { } origin && _retains(origin))
            _tabEdits[origin.Tab] = new(origin, _changes.ToArray(), _applied);
        else ReleaseNativePaint(_changes);
        _target = null; _native = null; _web = null; _sourceKey = "";
        _detail = "Rules"; _partial = false;
        _buildSelection = null;
        _bounds.Clear(); _nativeById.Clear(); _sourceLocations.Clear(); _nodes.Clear(); _tags.Clear(); _selected.Clear(); _closedBranches.Clear();
        _changes.Clear(); _log.Clear(); _captured = _message = "";
        _refreshing = true;
        try
        {
            if (_loader != null)
                foreach (var field in new[] { _query, _filter, _note, _property, _value, _markup, _presetName }) field.Text = "";
            ResetPaintSelection();
            Update();
            _frameChanged();
        }
        finally { _refreshing = false; }
    }

    internal void PageChanged()
    {
        if (_closing) return;
        if (_tabEdits.Count > 0) ForgetClosedTabs(all: false);
        if (_target != null && !_target.Same(_locate())) ClearTarget(preserveEdits: true);
        if (_pending && _operationCount > 0) return;
        if (_libraryRead && (_library.Current?.Value.Items.Length ?? 0) == 0)
        { _pending = false; return; }
        _pending = true;
        if (_operationCount > 0 || _scheduled != null) return;
        _scheduled = Dispatcher.UIThread.InvokeAsync(() =>
        {
            _scheduled = null;
            if (!_pending || _closing) return;
            _pending = false;
            if (!_libraryRead || _library.Current?.Value.Items.Length > 0) Observe(TryRestorePaintAsync());
        }, DispatcherPriority.Background);
    }
    private DispatcherOperation? _scheduled;

    public bool? IsActionAvailable(string command) => !_closing && Visible && command.StartsWith("inspect.", StringComparison.Ordinal);
    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (!Visible || _closing) return ValueTask.CompletedTask;
        if (command == "inspect.close") { Hide(); return ValueTask.CompletedTask; }
        if (_operationCount > 0) { Message("Wait for the current change to finish."); return ValueTask.CompletedTask; }
        var generation = _generation;
        return new(RunAsync(async token =>
        {
            if (!Current(generation) || !await _authorise(token) || !Current(generation)) { Unavailable(); return; }
            if (!Visible) return;
            _message = "";
            if (command.StartsWith("inspect.tab.", StringComparison.Ordinal))
                SwitchTab(command[12..]);
            else if (command.StartsWith("inspect.detail.", StringComparison.Ordinal))
            { _detail = command[15..]; if (_detail == "Markup") LoadMarkup(); }
            else switch (command)
            {
                case "inspect.network.pause" when _networkLifetime != null:
                    _networkPaused = !_networkPaused;
                    break;
                case "inspect.network.errors" when _networkLifetime != null:
                    _networkFailures = !_networkFailures;
                    break;
                case "inspect.network.clear" when _networkLifetime != null:
                    _priorNetworkRows = [];
                    _networkCleared = _networkRows.LastOrDefault()?.Sequence ?? 0;
                    break;
                case "inspect.position": OpenPositionMenu(); return;
                case "inspect.left" or "inspect.right" or "inspect.bottom" or "inspect.popOut" or "inspect.grow":
                    await MovePanelAsync(command, generation, token);
                    break;
                case "inspect.capture": await CaptureAsync(token); break;
                case "inspect.pick" or "inspect.annotate":
                    var annotate = command == "inspect.annotate";
                    if (annotate ? Annotating : _picking) CancelPicking();
                    else
                    {
                        if (_target?.IsWeb == true) await CaptureAsync(token);
                        if (Visible && Current(generation)) StartPicking(annotate, false);
                    }
                    break;
                case "inspect.node": Select(parameter as string, true); break;
                case "inspect.expand": if (parameter is string id && !_closedBranches.Add(id)) _closedBranches.Remove(id); break;
                case "inspect.source": _sourceKey = parameter as string ?? ""; break;
                case "inspect.rule": SelectRule(parameter as string); break;
                case "inspect.apply": await ChangeAsync(token); break;
                case "inspect.applyMarkup": await ApplyMarkupAsync(token); break;
                case "inspect.resetMarkup": LoadMarkup(); break;
                case "inspect.addProperty":
                    _property.Text = ""; _value.Text = ""; _property.Focus();
                    Message(_target?.IsWeb == true ? "Enter a CSS name such as padding or border-radius." :
                        "Enter a 9UI property such as Margin, Padding or FontSize.");
                    break;
                case "inspect.undo": await UndoAsync(false, token); break;
                case "inspect.reset": await UndoAsync(true, token); break;
                case "inspect.clear": _log.Clear(); break;
                case "inspect.query": ExecuteQuery(); break;
                case "inspect.applyToBuild": await StageInBuildAsync(token); break;
                case "inspect.submitNote": await SubmitBuildNoteAsync(token); break;
                case "inspect.copyNote": await CopyAsync(AnnotationText()); break;
                case "inspect.draftChanges":
                case "inspect.draftNote":
                    var text = command == "inspect.draftChanges" ? ChangesText() : AnnotationText();
                    if (string.IsNullOrWhiteSpace(text) || _target is not { Privacy: BrowserTabPrivacy.Standard } original)
                    { Message("Choose an element and describe your change."); break; }
                    var receipt = await _draft(original, text, token);
                    if (Current(generation)) Message(receipt);
                    break;
                default: await PaintActionAsync(command, parameter as string, token); break;
            }
            if (Current(generation) && Visible) Update();
        }, cancellationToken));
    }

    private void SwitchTab(string name)
    {
        if (name is not ("Inspector" or "Console" or "Sources" or "Network" or "Paint" or "Changes")) return;
        if (name != "Inspector") CancelPicking();
        _tab = name;
        if (_tab == "Console") _query.Focus();
    }

    private void Message(string text)
    {
        _message = text;
        _view.Set("Status", text);
    }

    internal Task FinishAsync()
    {
        if (_closing) return _work.OriginalClose ?? Task.CompletedTask;
        _closing = true;
        _scheduled?.Abort();
        _window.SizeChanged -= WindowResized;
        if (_treeViewport != null) _treeViewport.ScrollChanged -= TreeScroll;
        UnbindPointers();
        return _work.CloseAndDrainAsync();
    }

    private Task CleanUpAsync() => Dispatcher.UIThread.InvokeAsync<Task>(async () =>
    {
        ForgetClosedTabs(all: true);
        ClearTarget();
        if (_root != null)
        {
            _root.SizeChanged -= PanelResized;
            _root.RemoveHandler(InputElement.KeyDownEvent, OnTreeKey);
            _dock.RemoveChild(_root);
        }
        _overlay.RemoveChild(_guide);
        if (_loader != null)
        {
            _loader.Dispose();
            await _loader.WhenActionsIdleAsync();
        }
    }).GetTask().Unwrap();
}
#endif
