using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HavenOS.Apps.Sites.Application;
using HavenOS.Apps.Sites.Domain;
using HavenOS.Apps.Sites.Runtime;

namespace HavenOS.Apps.Sites.NativeUI;

public sealed partial class SitesNativeAuthoringSurface
{
    private bool _narrow;
    private bool _actualSize;
    private bool _discardBlock;
    private bool AddingBlock => SelectedPage is not null && _selected is null && _unavailableTextTarget is null;
    private bool NewBlockPending => AddingBlock && _text.Length != 0;
    private double _canvasSpace = 720;
    private bool HasWidthPreview => _responsiveBreakpoint is not null &&
        SiteResponsiveLayout.IsMaximumWidth(_maximumWidth.Trim());
    private long _view;
    private int _destination = -1;
    private SiteRoute? DraftRoute => Project is { } project && SelectedPage is { } page
        ? SiteNativeAuthoringSession.DraftRoute(project, page) : null;

    private int Position => Project is { } project && SelectedPage is { } page && Component is { } component &&
        SiteNativeAuthoringSession.CanReorder(project, page, component)
        ? Array.IndexOf(page.RootComponentIds.ToArray(), component.ComponentId) : -1;

    public bool TrySetValue(string path, object? value)
    {
        if (!Editing || value is not string text) return false;
        switch (path)
        {
            case "Name" when text.Length <= 120: _name = text; break;
            case "Path" when text.Length <= 256: _path = text; break;
            case "Route" when text.Length <= 256 && DraftRoute is not null: _route = text; break;
            case "WidthDraft" when text.Length <= 32 && CanEditResponsiveWidth: _maximumWidth = text; break;
            case "ContentDraft" when text.Length <= 65536:
                if (_text == text) return true;
                _discardBlock = false;
                _text = text;
                CaptureTextDraft();
                break;
            default:
                if (path is not ("Name" or "Path" or "Route" or "WidthDraft" or "ContentDraft")) return false;
                _status = "Check the length of the entered value.";
                PublishNativeChange(Changed);
                return false;
        }
        PublishNativeChange(Changed);
        return true;
    }

    private bool TryCanvasValue(string path, out object? value)
    {
        value = path switch
        {
            "AddingBlock" => AddingBlock,
            "NewBlockPending" => Editing && NewBlockPending,
            "DiscardBlockLabel" => _discardBlock ? "Confirm discard" : "Discard text",
            "CanStartBlock" => IsActionAvailable("9to1.Sites.NewBlock"),
            "HasTextNotice" => DescribeTextDraft().Length > 0,
            "HasTextConflict" => SavedTextForReview().Length > 0,
            "HasComponentSource" => DescribeComponentSource().Length > 0,
            "InvalidWidth" => _maximumWidth.Length > 0 && !HasWidthPreview,
            "HasDrafts" => _textDrafts.Count > 0,
            "DraftCount" => $"Unsaved text ({_textDrafts.Count})",
            "ShowDrafts" => _showDrafts && _textDrafts.Count > 0,
            "Drafts" => _textDrafts.Select(item => new Dictionary<string, object?>
            {
                ["Key"] = item.Value.Key,
                ["Label"] = item.Value.Text.Length > 100 ? item.Value.Text[..100] + "…" :
                    item.Value.Text.Length == 0 ? "Empty text" : item.Value.Text,
                ["Discard"] = ReferenceEquals(_discardConfirmation, item.Value) ? "Confirm discard" : "Discard"
            }).ToArray(),
            "Name" => _name, "Path" => _path, "Route" => _route, "WidthDraft" => _maximumWidth,
            "ContentDraft" => _text, "Markup" => _html, "HasMarkup" => _html.Length != 0,
            "Columns" => _narrow ? "1fr" : "220 1fr 264",
            "Rows" => _narrow ? "1fr 2fr 1fr" : "1fr",
            "CanvasColumn" => _narrow ? 0 : 1, "CanvasRow" => _narrow ? 1 : 0,
            "InspectorColumn" => _narrow ? 0 : 2, "InspectorRow" => _narrow ? 2 : 0,
            "Projects" => _page?.Projects.Select((item, i) => Row(i, item.Name, ReferenceEquals(item, Project))).ToArray() ?? [],
            "Pages" => Project?.Pages.Select((item, i) => Row(i, item.Name, ReferenceEquals(item, SelectedPage))).ToArray() ?? [],
            "Outline" => _outline.Select((item, i) => Row(i, item.Label, ReferenceEquals(item, _selected), item.Depth)).ToArray(),
            "Canvas" => _outline.Select(CanvasRow).ToArray(),
            "ShowPages" => Project is not null, "ShowCanvas" => SelectedPage is not null,
            "ShowEmpty" => SelectedPage is null || _outline.Count == 0,
            "Empty" => Project is null ? "Choose or create a project." : SelectedPage is null
                ? "Choose or create a page." : "Enter some text and add the first heading or paragraph.",
            "ShowRoute" => DraftRoute is not null,
            "Addresses" => Project is { } current ? string.Join("\n",
                current.Routes.Where(item => item.PageId == SelectedPage?.PageId)
                    .Select(item => item.Pattern + (item.IsPublished ? " · Published" : " · Draft"))
                    .Concat(current.Redirects.Select(item => $"{item.SourcePath} → {item.Destination} ({item.StatusCode})"))) : "",
            "CanRoute" => IsActionAvailable("9to1.Sites.Route"),
            "CanMoveUp" => IsActionAvailable("9to1.Sites.MoveUp"),
            "CanMoveDown" => IsActionAvailable("9to1.Sites.MoveDown"),
            "ActualSize" => _actualSize,
            "ViewportLabel" => $"{DeviceWidth:0} px" + (_actualSize ? "" : " · Fit"),
            "WidthHint" => _maximumWidth.Length == 0 || HasWidthPreview ? "" : "Use px, em, rem, %, vw, 0 or none.",
            "Desktop" => _responsiveBreakpoint is null, "Tablet" => _responsiveBreakpoint == "tablet",
            "Mobile" => _responsiveBreakpoint == "mobile", "Viewport" => Viewport,
            _ => null
        };
        return value is not null;
    }

    private double Viewport => _actualSize ? DeviceWidth :
        Math.Min(DeviceWidth, Math.Max(220, DeviceWidth * Math.Min(1, _canvasSpace / 1440)));
    private double DeviceWidth => _responsiveBreakpoint is { } device && Project is { } project
        ? project.DesignSystem.Breakpoints[device] : 1440;

    private Dictionary<string, object?> Row(int index, string label, bool selected, int depth = 0) => new()
    {
        ["Key"] = $"{_view}:{index}", ["Label"] = label, ["Selected"] = selected,
        ["Enabled"] = Editing, ["Indent"] = $"{Math.Min(depth, 8) * 12} 0 0 0",
        ["Anchor"] = $"site-row-{_view}:{index}"
    };

    private Dictionary<string, object?> CanvasRow(SitesComponentOutlineRow item, int index)
    {
        var row = Row(index, item.Label, ReferenceEquals(item, _selected), item.Depth);
        row["Size"] = item.Component?.ComponentType == "heading" ? 26 : 15;
        row["Width"] = Viewport;
        if (item.Component is not { } component || Project is not { } project || SelectedPage is not { } page)
            return row;
        if (component.ComponentType is "heading" or "text")
        {
            var key = new TextDraftKey(project.SiteId, project.ProjectId, page.PageId, component.ComponentId);
            row["Label"] = _textDrafts.TryGetValue(key, out var draft) ? draft.Text : Text(component);
        }
        if (component.Layout.Properties.ContainsKey("max-width") || component.Layout.BreakpointOverrides.Count != 0)
        {
            var styles = SiteResponsiveLayout.ResolveStyles(project.DesignSystem, component.Layout, _responsiveBreakpoint);
            if (styles.TryGetValue("max-width", out var width)) row["Width"] = CanvasWidth(width.Value.ToString());
        }
        if (ReferenceEquals(item, _selected) && HasWidthPreview) row["Width"] = CanvasWidth(_maximumWidth.Trim());
        return row;
    }

    private double CanvasWidth(string width)
    {
        // Approximate authored CSS units on the editing artboard. The generated HTML remains authoritative.
        foreach (var (suffix, factor) in new[] { ("px", Viewport / DeviceWidth), ("rem", 16 * Viewport / DeviceWidth), ("em", 16 * Viewport / DeviceWidth), ("%", Viewport / 100), ("vw", Viewport / 100) })
            if (width.EndsWith(suffix, StringComparison.Ordinal) &&
                double.TryParse(width[..^suffix.Length], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var units))
                return Math.Clamp(units * factor, 1, Viewport);
        return width == "0" ? 1 : Viewport;
    }

    private int Resolve(string key)
    {
        var parts = key.Split(':');
        return parts.Length == 2 && long.TryParse(parts[0], out var view) && view == _view &&
            int.TryParse(parts[1], out var index) ? index : -1;
    }

    private void SelectRow(string action, string key)
    {
        var index = Resolve(key);
        if (index < 0 || !Editing) return;
        if (NewBlockPending)
        {
            _status = "Add or discard your new text first.";
            Changed();
            return;
        }
        if (action == "9to1.Sites.SelectProject" && _page?.Projects.ElementAtOrDefault(index) is { } project)
        {
            Project = project;
            SelectedPage = project.Pages.FirstOrDefault();
        }
        else if (action == "9to1.Sites.SelectPage" && Project?.Pages.ElementAtOrDefault(index) is { } page)
            SelectedPage = page;
        else if (action == "9to1.Sites.SelectComponent" && _outline.ElementAtOrDefault(index) is { } row)
        {
            _selected = row;
            SyncComponentText();
            var device = _responsiveBreakpoint;
            ClearResponsive();
            if (row.Component is { } component && SelectedPage is { } selected && Project is { } current)
            {
                try { ShowResponsiveObservation(SiteResponsiveLayout.Inspect(current, selected.PageId, component.ComponentId, device)); }
                catch (Exception error) when (error is SiteOperationException or InvalidOperationException or ArgumentException)
                { _status = "This page has a broken component reference. Review the outline before editing."; }
            }
            Changed();
            return;
        }
        else return;
        RebuildOutline();
        ClearPreview();
        Changed();
    }

    private void BindOutlineDrag()
    {
        (IPointer Pointer, string Source, Point Start)? drag = null;
        string? Hit(Point point)
        {
            if (this.InputHitTest(point) is not Visual visual) return null;
            const string prefix = "site-row-";
            foreach (var control in visual.GetSelfAndVisualAncestors().OfType<Control>())
                if (AutomationProperties.GetAutomationId(control) is { } id && id.StartsWith(prefix, StringComparison.Ordinal))
                    return id[prefix.Length..];
            return null;
        }
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            drag = null;
            if (Editing && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && Hit(e.GetPosition(this)) is { } key)
                drag = (e.Pointer, key, e.GetPosition(this));
        }, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, async (_, e) =>
        {
            var start = drag;
            drag = null;
            if (!Editing || SelectedPage is not { } page || start is not { } held || held.Pointer != e.Pointer ||
                Math.Abs(held.Start.Y - e.GetPosition(this).Y) < 6 || Hit(e.GetPosition(this)) is not { } key ||
                _outline.ElementAtOrDefault(Resolve(key)) is not { Depth: 0, Component: { } target } ||
                _outline.ElementAtOrDefault(Resolve(held.Source)) is not { Depth: 0, Component: { } source } ||
                target == source) return;
            PublishNativeChange(() => SelectRow("9to1.Sites.SelectComponent", held.Source));
            _destination = Array.IndexOf(page.RootComponentIds.ToArray(), target.ComponentId);
            if (IsActionAvailable("9to1.Sites.Move") != true) return;
            try { await DispatchAsync("9to1.Sites.Move", null); }
            catch (Exception error)
            {
                // The task owner retains the failure. Show the outcome while the view is still current.
                if (Alive()) PublishNativeChange(() => { _status = error.Message; Changed(); });
            }
            finally { _destination = -1; }
        }, RoutingStrategies.Tunnel, true);
    }
}
