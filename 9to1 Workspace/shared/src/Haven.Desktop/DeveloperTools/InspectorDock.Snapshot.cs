#if !ANDROID
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.CUI.DevTools;
using HavenOS.Apps.Browse;
using NineToOne.V10.Information;

namespace Haven.Desktop.DeveloperTools;

internal sealed partial class InspectorDock
{
    private readonly Dictionary<string, string> _sourceLocations = new(StringComparer.Ordinal);
    private static string Limit(string? text, int length = 240)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return new string(text.Take(length).Where(c => !char.IsControl(c)).ToArray());
    }
    private static string Box(Rect rect) => FormattableString.Invariant(
        $"{rect.Width:0.#} × {rect.Height:0.#}   at   {rect.X:0.#}, {rect.Y:0.#}");

    private async Task CaptureAsync(CancellationToken token, Point? hit = null, string? reveal = null)
    {
        if (_target is not { } target) return;
        var generation = _generation;
        if (!Current(generation)) { Unavailable(); return; }
        if (_loader == null) { Update(); Mount(); }
        var watch = Stopwatch.StartNew();
        var selector = Picked?.Selector;
        var old = _web;
        var previousSelection = Picked?.Id;
        _native = null;
        _web = null;
        _nodes.Clear(); _nativeById.Clear(); _bounds.Clear(); _tags.Clear(); _sourceLocations.Clear();
        _selected.Clear(); _guide.Clear();
        _message = ""; _captured = "";
        _partial = false;
        if (target.IsWeb)
        {
            if (target.Browser == null)
            {
                Message("This browser build does not expose an HTML snapshot.");
                return;
            }
            var captured = await target.Browser.CaptureAsync(new(ExpectedOrigin: target.Scope,
                MaxNodes: BrowseInspectorLimits.MaximumNodes, MaxDepth: BrowseInspectorLimits.MaximumDepth)
            {
                HitPoint = hit is { } point ? new(point.X, point.Y) : null,
                RevealNodeId = reveal ?? (old == null ? null : previousSelection)
            }, token);
            if (!Current(generation)) return;
            if (captured is not { Status: BrowseInspectorStatus.Ok, Snapshot: { } page } ||
                !SameOrigin(page.Origin, target.Scope))
            {
                Message("The browser could not capture this page. Refresh after it finishes loading.");
                return;
            }
            if (old != null && old.DocumentId != page.DocumentId ||
                _changes.Any(change => change.Web?.DocumentId != page.DocumentId))
            {
                _log.Clear(); _changes.Clear(); _closedBranches.Clear();
                ResetPaintSelection();
                selector = null;
            }
            _web = page;
            _partial = page.Truncated;
            foreach (var node in page.Nodes.Take(BrowseInspectorLimits.MaximumNodes))
            {
                if (_bounds.ContainsKey(node.NodeId) || node.StableSelector.Length > 1024) { _partial = true; continue; }
                var bounds = BrowserBounds(node);
                _bounds.Add(node.NodeId, bounds);
                var attributes = new Dictionary<string, string>(node.SafeAttributes, StringComparer.OrdinalIgnoreCase);
                if (node.DomId != null) attributes["id"] = node.DomId;
                var name = node.DomId != null ? "#" + node.DomId : Limit(node.Label);
                _nodes.Add(new(node.NodeId, node.ParentNodeId, node.Depth, node.TagName,
                    name, node.StableSelector, page.SanitizedUrl, Box(bounds), attributes, node.Styles.Computed));
                _tags[node.NodeId] = "<" + Limit(node.TagName, 60) + ">";
            }
            foreach (var reference in page.Sources.Take(BrowseInspectorLimits.MaximumSources))
            {
                var key = Limit(reference.SanitizedUrl, 640);
                if (key.Length > 0) _sourceLocations.TryAdd(key, reference.Kind + " · " + key);
            }
        }
        else
        {
            // Layout edits, panel docking and resizing can all move the same
            // node. Sample the new geometry before reporting the next bounds.
            _window.UpdateLayout();
            if (!Current(generation)) return;
            _native = CuiSurfaceTree.Capture(target.Root, InspectorTarget.Allowed);
            _partial = _native.Partial;
            foreach (var node in _native.Nodes)
            {
                var id = node.Id.Value;
                _nativeById.Add(id, node);
                _bounds.Add(id, node.Bounds);
                var attributes = new Dictionary<string, string> { ["type"] = node.Kind };
                if (node.Name.Length > 0) attributes["id"] = node.Name;
                if (node.Declaration is { } declared)
                {
                    if (declared.Bindings.Count > 0) attributes["bindings"] = string.Join(", ", declared.Bindings);
                    if (declared.Actions.Count > 0) attributes["events"] = string.Join(", ", declared.Actions);
                    var file = Path.GetFileName(declared.Span.SourceName);
                    if (!string.IsNullOrWhiteSpace(file)) _sourceLocations.TryAdd(file, file);
                }
                _nodes.Add(new(id, node.Parent?.Value, node.Depth, node.Kind, node.Name,
                    node.Selector, node.Location, Box(node.Bounds), attributes, CuiSurfaceTree.VisualProperties(node)));
                _tags[id] = "<" + node.Kind + ">";
            }
        }
        if (!_sourceLocations.ContainsKey(_sourceKey)) _sourceKey = _sourceLocations.Keys.FirstOrDefault() ?? "";
        _closedBranches.IntersectWith(_nodes.Select(n => n.Id));
        _captured = $"Page snapshot · {DateTime.Now:HH:mm:ss} · {watch.ElapsedMilliseconds} ms" + (_partial ? " · Partial" : "");
        Select(_nodes.FirstOrDefault(n => n.Selector == selector)?.Id ??
            _nodes.FirstOrDefault(n => n.Styles.Count > 0 && n.Location.Length > 0)?.Id ?? _nodes.FirstOrDefault()?.Id, false);
    }

    private static bool SameOrigin(string value, string scope) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" &&
        url.UserInfo.Length == 0 && string.Equals(url.GetLeftPart(UriPartial.Authority), scope, StringComparison.OrdinalIgnoreCase);

    private Rect BrowserBounds(BrowseInspectorNode node)
    {
        if (_web is not { ViewportWidth: > 0, ViewportHeight: > 0 } page || _target == null ||
            !node.IsVisible || node.ViewportRectangles.FirstOrDefault() is not { } r ||
            !double.IsFinite(r.X + r.Y + r.Width + r.Height)) return default;
        var w = _target.Root.Bounds.Width / page.ViewportWidth;
        var h = _target.Root.Bounds.Height / page.ViewportHeight;
        return new Rect(r.X * w, r.Y * h, r.Width * w, r.Height * h).Intersect(new Rect(_target.Root.Bounds.Size));
    }

    private BrowseInspectorNode? WebNode(string? id) => _web?.Nodes.FirstOrDefault(n => n.NodeId == id);
    private IReadOnlyDictionary<string, string> Rules(HavenInspectorElement row)
    {
        if (_web is null) return row.Styles;
        var node = WebNode(row.Id);
        var rows = row.Styles.Where(x => PaintValues.WebProperty(x.Key))
            .ToDictionary(q => q.Key, q => q.Value, StringComparer.OrdinalIgnoreCase);
        if (node != null)
        {
            foreach (var kv in node.Styles.Inline.Where(kv => PaintValues.WebProperty(kv.Key))) rows[kv.Key] = kv.Value;
            if (node.SafeText is { Length: > 0 } text && !node.SafeTextTruncated) rows["text"] = text;
        }
        foreach (var key in rows.Keys.ToArray()) rows[key] = PaintValues.WebValue(key, rows[key]);
        return rows;
    }

    private void Select(string? id, bool highlight)
    {
        _selected.Clear();
        _markup.Text = "";
        if (id == null || _nodes.FirstOrDefault(r => r.Id == id) is not { } row) return;
        _selected.Add(id);
        var parent = row.Parent;
        for (var i = 0; i < 100 && parent != null; i++)
        {
            _closedBranches.Remove(parent);
            parent = _nodes.FirstOrDefault(r => r.Id == parent)?.Parent;
        }
        var rules = Rules(row);
        var property = _property.Text;
        SelectRule(property != null && rules.ContainsKey(property) ? property :
            rules.Keys.FirstOrDefault(k => k is "Padding" or "padding" or "Background" or "color") ?? rules.Keys.FirstOrDefault());
        if (_detail == "Markup") LoadMarkup();
        if (highlight) Highlight([id]);
    }

    private void SelectRule(string? property)
    {
        if (Picked is not { } node) return;
        _property.Text = property ?? "";
        _value.Text = property == null ? "" : Rules(node).GetValueOrDefault(property) ?? "";
    }

    private HavenInspectorElement[] VisibleNodes()
    {
        var query = _filter?.Text?.Trim() ?? "";
        var matching = new HashSet<string>();
        var byId = _nodes.ToDictionary(r => r.Id);
        if (query.Length > 0)
        {
            foreach (var row in _nodes.Where(r => HavenInspectorService.Matches(r, query) || Preview(r).Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                var node = row;
                while (matching.Add(node.Id) && node.Parent != null && byId.TryGetValue(node.Parent, out var parent))
                    node = parent;
            }
            return _nodes.Where(r => matching.Contains(r.Id)).ToArray();
        }
        var hidden = new HashSet<string>();
        foreach (var node in _nodes)
            if (node.Parent is { } p && (_closedBranches.Contains(p) || hidden.Contains(p))) hidden.Add(node.Id);
        return _nodes.Where(r => !hidden.Contains(r.Id)).ToArray();
    }

    private IBrush Ink(string key, IBrush fallback) => _root?.TryFindResource(key, out var value) == true &&
        value is IBrush brush ? brush : fallback;

    private ScrollViewer? _treeViewport;
    private const double LineHeight = 29;
    private CuiListSource.Window _windowRows;
    private bool _movingTree;

    private void TreeScroll(object? sender, ScrollChangedEventArgs args)
    {
        if (!Visible || _tab != "Inspector" || _movingTree || _treeViewport == null || _closing) return;
        PublishTree(scrollOnly: true);
    }

    private void PublishTree(bool scrollOnly = false)
    {
        if (_treeViewport == null && _root != null)
        {
            _treeViewport = _root.GetVisualDescendants().OfType<CuiContainerControl>()
                .FirstOrDefault(c => c.Name == "inspect-tree")?.Child as ScrollViewer;
            if (_treeViewport != null) _treeViewport.ScrollChanged += TreeScroll;
        }
        var rows = VisibleNodes();
        var interval = CuiListSource.VisibleRows(rows.Length, LineHeight, _treeViewport?.Offset.Y ?? 0,
            _treeViewport?.Viewport.Height ?? 0, CuiInterfaceScale.For(_root ?? _dock));
        if (scrollOnly && interval == _windowRows) return;
        _windowRows = interval;
        _view.Set("TreeBefore", interval.Leading);
        _view.Set("TreeAfter", interval.Trailing);
        var parents = _nodes.Select(n => n.Parent).Where(id => id != null).ToHashSet();
        var ink = Ink("CuiTextBrush", Brushes.Gray);
        var soft = Ink("CuiTextSoftBrush", ink);
        var accent = Ink("CuiAccentPrimaryBrush", ink);
        var on = Ink("CuiAccentPrimaryForegroundBrush", soft);
        _view.Set("NodeCount", _partial ? $"{rows.Length}+" : rows.Length.ToString(CultureInfo.CurrentCulture));
        _view.Set("TreeEmpty", rows.Length == 0);
        _view.Set("TreeEmptyText", _nodes.Count == 0 ? "No inspectable elements in this snapshot." : "No matching elements.");
        _view.Set("Nodes", rows.Skip(interval.Start).Take(interval.Count).Select(n =>
        {
            var selected = _selected.Contains(n.Id);
            var collapsed = _closedBranches.Contains(n.Id) && string.IsNullOrWhiteSpace(_filter?.Text);
            return new Dictionary<string, object?>
            {
                ["Id"] = n.Id, ["Tag"] = _tags[n.Id], ["Name"] = Preview(n), ["Title"] = n.Selector + " " + Preview(n),
                ["Parent"] = parents.Contains(n.Id), ["Indent"] = new Thickness(Math.Min(14, n.Depth) * 11, 0, 0, 0),
                ["Chevron"] = collapsed ? "icon:chevron-right" : "icon:chevron-down",
                ["Disclosure"] = (collapsed ? "Expand " : "Collapse ") + n.Selector,
                ["RowBrush"] = selected ? accent : Brushes.Transparent,
                ["Ink"] = selected ? on : ink, ["Muted"] = selected ? on : soft
            };
        }).ToArray());
    }

    private void OnTreeKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || _tab != "Inspector" || args.KeyModifiers != KeyModifiers.None ||
            args.Key is not (Key.Left or Key.Right or Key.Up or Key.Down) || !Current(_generation) ||
            args.Source is not Control origin || !origin.GetVisualAncestors().Any(p => p is Control { Name: "inspect-tree" })) return;
        var rows = VisibleNodes();
        if (rows.Length == 0) return;
        args.Handled = true;
        var index = Math.Max(0, Array.FindIndex(rows, n => n.Id == Picked?.Id));
        var node = rows[index];
        var child = _nodes.FirstOrDefault(n => n.Parent == node.Id);
        if (args.Key is Key.Up or Key.Down)
            Select(rows[Math.Clamp(index + (args.Key == Key.Up ? -1 : 1), 0, rows.Length - 1)].Id, true);
        else if (args.Key == Key.Left)
        {
            if (child == null || !_closedBranches.Add(node.Id)) Select(node.Parent ?? node.Id, true);
        }
        else if (!_closedBranches.Remove(node.Id) && child != null) Select(child.Id, true);
        Update();
        RevealSelected(true);
    }

    private void RevealSelected(bool focus)
    {
        var current = Picked?.Id;
        if (current == null) return;
        var generation = _generation;
        Dispatcher.UIThread.Post(() =>
        {
            if (!Visible || !Current(generation) || Picked?.Id != current || _root is not { } panel) return;
            var index = Array.FindIndex(VisibleNodes(), node => node.Id == current);
            if (index < 0) return;
            if (_treeViewport is { } scroll && (index < _windowRows.Start || index >= _windowRows.Start + _windowRows.Count))
            {
                _movingTree = true;
                try
                {
                    scroll.Offset = new Vector(0, Math.Max(0, index * LineHeight * CuiInterfaceScale.For(panel) - scroll.Viewport.Height / 2));
                    PublishTree();
                    if (!ReferenceEquals(panel, _root)) return;
                    panel.UpdateLayout();
                }
                finally { _movingTree = false; }
            }
            var button = panel.GetVisualDescendants().OfType<Button>()
                .Where(node => node.Name == "inspect-node").ElementAtOrDefault(index - _windowRows.Start);
            if (focus) button?.Focus();
            button?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void ExecuteQuery()
    {
        var query = _query.Text?.Trim() ?? "";
        var answer = HavenInspectorService.Query(_nodes, query, Picked?.Id);
        _log.Add($"› {query}\n{answer.Text}");
        if (_log.Count > 40) _log.RemoveAt(0);
        _query.Text = "";
        if (answer.First != null)
        {
            _filter.Text = "";
            _tab = "Inspector";
            Select(answer.First, true);
            RevealSelected(true);
        }
        else _tab = "Console";
        Message(answer.Text.Split('\n')[0]);
    }

    private static string Pairs(IEnumerable<KeyValuePair<string, string>> values) =>
        string.Join("\n", values.Select(kv => $"{kv.Key}    {Limit(kv.Value, 720)}"));

    private string DetailText(HavenInspectorElement? row)
    {
        if (row == null) return "";
        if (_detail == "Computed") return Pairs(row.Styles);
        if (_detail == "Bindings")
        {
            if (SelectedNative?.Declaration is not { } declaration) return "No authored bindings for this node.";
            return declaration.Bindings.Count == 0 ? "No bound properties." : string.Join("\n", declaration.Bindings);
        }
        if (_detail == "Layout")
        {
            var box = WebNode(row.Id)?.BoxModel;
            return "Viewport   " + row.Bounds + "\n" + (box == null
                ? Pairs(row.Styles.Where(kv => kv.Key is "Padding" or "Margin" or "BorderWidth" or "CellGap" or "Spacing"))
                : FormattableString.Invariant($"Content   {box.ContentBox.Width:0.#} × {box.ContentBox.Height:0.#}\nScroll   {box.ScrollWidth} × {box.ScrollHeight}")) +
                "\n\n" + Pairs(row.Attributes);
        }
        return "";
    }

    private string SourceView()
    {
        if (_sourceKey.Length == 0) return "The current page has no published source map.";
        if (_web != null) return _sourceLocations.GetValueOrDefault(_sourceKey) ?? "";
        return string.Join("\n", _nodes.Where(r => r.Location.StartsWith(_sourceKey + ":", StringComparison.Ordinal))
            .Select(n => n.Location + "   " + n.Selector));
    }

    private void Update()
    {
        var row = Picked;
        var native = _target?.IsWeb != true;
        _view.Set("IsWeb", !native);
        _view.Set("CanDraft", _target is { Privacy: Haven.Core.BrowserTabPrivacy.Standard });
        _view.Set("IsNative", native);
        _view.Set("Kind", native ? "9UI inspector" : "HTML inspector");
        _view.Set("Address", _target?.Caption ?? "");
        PublishPlacement();
        _view.Set("Status", _message.Length == 0 ? _captured : _message);
        _view.Set("Selection", row?.Selector ?? "Select an element");
        _view.Set("SelectionInfo", row == null ? "" : string.IsNullOrEmpty(row.Location)
            ? row.Bounds : row.Bounds + "  ·  " + row.Location);
        foreach (var tab in new[] { "Inspector", "Console", "Network", "Paint", "Changes", "Sources" }) _view.Set("Tab" + tab, _tab == tab);
        foreach (var detail in new[] { "Rules", "Computed", "Layout", "Bindings", "Markup" }) _view.Set("Detail" + detail, _detail == detail);
        _view.Set("Inspecting", _tab == "Inspector");
        _view.Set("Annotating", Annotating); _view.Set("NotAnnotating", !Annotating);
        _view.Set("Picking", _picking && !Annotating);
        _view.Set("ShowDetails", !Annotating && _detail is not ("Rules" or "Markup"));
        _view.Set("ShowMarkup", !Annotating && _detail == "Markup");
        _view.Set("MarkupTitle", native ? "9UI" : "HTML");
        _view.Set("MarkupHint", native
            ? "Edit literal text or add visual attributes. Bindings and actions stay with the original."
            : "Edit visible text and inline styles. Changes are local to this page.");
        _view.Set("ShowRules", !Annotating && _detail == "Rules");
        _view.Set("CanEdit", Editable);
        _view.Set("RuleHint", !Editable ? "Select an authored element to edit styles." :
            native ? "Select a rule to edit its value on this page." : "Apply a CSS property or edit plain leaf text.");
        _view.Set("Details", DetailText(row));
        _view.Set("Rules", row == null || !Editable ? [] : Rules(row).Select(kv =>
            new Dictionary<string, object?> { ["Name"] = kv.Key, ["Value"] = Limit(kv.Value, 220), ["Label"] = kv.Key + " " + Limit(kv.Value) }).ToArray());
        _view.Set("Log", _log.Count == 0 ? HavenInspectorService.QueryHint : string.Join("\n\n", _log.AsEnumerable().Reverse().Take(16)));
        _view.Set("Sources", _sourceLocations.Select(kv => new Dictionary<string, object?>
            { ["Key"] = kv.Key, ["Name"] = kv.Value, ["Active"] = kv.Key == _sourceKey }).ToArray());
        _view.Set("SourceView", SourceView());
        _view.Set("Timings", _web is { } page ? $"{page.Resources.TotalEntries} resources" +
            (page.Timing.DomContentLoadedMs is { } dom ? $"   ·   DOM ready {dom:0} ms" : "") +
            (page.Timing.LoadEventMs is { } load ? $"   ·   Load {load:0} ms" : "") : "");
        _view.Set("Resources", _web == null ? "" : string.Join("\n", _web.Resources.Entries.Select(item =>
            $"{item.Kind,-14} {item.DurationMs,7:0.#} ms    {item.TransferSizeBytes,8} B    {Limit(item.SanitizedUrl, 460)}")));
        SyncNetwork();
        PublishTree();
        PublishEdits();
        PublishAnnotation();
        if (!_closing) _loader?.RefreshBindings();
    }
}
#endif
