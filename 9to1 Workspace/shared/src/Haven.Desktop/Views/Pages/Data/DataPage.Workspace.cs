using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Data;

public sealed partial class DataPage
{
    private readonly Container _toolBody = new() { Name = "Data.Inspector.Body", Layout = HavenLayout.Vertical };
    private readonly HavenText _toolTitle = new() { Name = "Data.Inspector.Title" };
    private Container? _activeTool;

    // Bind the original controls once. A panel gets a scroll area of its own,
    // and never becomes another row below the spreadsheet.
    private void ArrangeWorkbookContent()
    {
        var editor = _route.Editor;
        var inspector = _route.ChartHost;
        inspector.Layout = HavenLayout.Grid;
        inspector.Rows = "Auto 1fr";
        inspector.Columns = "1fr";
        inspector.SetValue(HavenProperties.Background, "SurfaceRaised");
        inspector.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        inspector.SetValue(HavenProperties.Padding, HavenThickness.Parse("8px 12px 10px 12px"));
        inspector.SetValue(HavenProperties.Gap, HavenLength.Px(6));
        inspector.SetValue(HavenProperties.Responsive, true);
        var head = new Container { Name = "Data.Inspector.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto", Rows = "Auto" };
        _toolTitle.SetValue(HavenProperties.FontSize, 15d);
        _toolTitle.SetValue(HavenProperties.FontWeight, 750);
        _toolTitle.SetValue(HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        head.Add(_toolTitle);
        var close = new HavenButton { Name = "Data.Inspector.Close" };
        DocumentOmnibar.ConfigureCommand(close, "close", "Close panel");
        close.SetValue(HavenProperties.Column, 1);
        close.Invoked += (_, _) => CloseTool();
        head.Add(close);
        inspector.Add(head);
        _toolBody.SetValue(HavenProperties.Row, 1);
        _toolBody.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
        _toolBody.SetValue(HavenProperties.Responsive, true);
        inspector.Add(_toolBody);

        editor.Layout = HavenLayout.Grid;
        editor.Columns = "1fr";
        editor.Rows = "Auto Auto 1fr Auto";
        editor.SetValue(HavenProperties.Responsive, true);
        editor.SetValue(HavenProperties.Overflow, HavenOverflow.Clip);
        _route.GridHost.SetValue(HavenProperties.Responsive, true);
        _route.GridHost.SetValue(HavenProperties.MinHeight, HavenLength.Px(0));
        _route.GridWindowText.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed);
        foreach (var child in editor.Children.OfType<Container>().Append(_chartCard!).ToArray())
        {
            if (ReferenceEquals(child, SpreadsheetChrome.FormulaBar)) child.SetValue(HavenProperties.Row, 0);
            else if (ReferenceEquals(child, _formulaEditorCard))
            {
                child.SetValue(HavenProperties.Row, 1);
                child.SetValue(HavenProperties.MaxHeight, HavenLength.Percent(45));
                child.SetValue(HavenProperties.Overflow, HavenOverflow.Scroll);
            }
            else if (ReferenceEquals(child, _route.GridHost)) child.SetValue(HavenProperties.Row, 2);
            else if (ReferenceEquals(child, SpreadsheetChrome.SheetTabs)) child.SetValue(HavenProperties.Row, 3);
            else
            {
                child.Parent?.Remove(child);
                child.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px 2px"));
                child.SetValue(HavenProperties.Background, "Transparent");
                child.SetValue(HavenProperties.BorderWidth, HavenLength.Px(0));
                child.SetValue(HavenProperties.Width, HavenLength.Percent(100));
                child.SetValue(HavenProperties.Gap, HavenLength.Px(10));
                child.SetValue(HavenProperties.Overflow, HavenOverflow.Visible);
                if (child.Name == "Data.Sheet.Header") child.Layout = HavenLayout.Vertical;
                Show(child, false);
                _toolBody.Add(child);
            }
        }
        Show(inspector, false);
    }

    private void FitToolPanel()
    {
        if (_activeTool is null) return;
        var target = _activeTool == _route.QueryPanel || _activeTool == _route.DrawingsCard ? 680
            : _activeTool == _chartCard ? 404 : 360;
        var width = Math.Min(target, Math.Max(275, _editorWidth - 286));
        if (_editorWidth < 570) width = Math.Min(target, _editorWidth);
        _route.ChartHost.SetValue(HavenProperties.Width, HavenLength.Px(width));
        _route.ChartHost.SetValue(HavenProperties.LayoutParticipation,
            _editorWidth < 570 ? HavenLayoutParticipation.Overlay : HavenLayoutParticipation.Flow);
        _route.ChartHost.SetValue(HavenProperties.ZIndex, 10);
        _route.ChartHost.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.End);
    }

    private void ShowTool(Container tool, string name)
    {
        if (_activeTool is not null && _activeTool != tool) Show(_activeTool, false);
        _activeTool = tool;
        _toolTitle.Content = name;
        _toolBody.ScrollY = 0;
        FitToolPanel();
        Show(tool, true);
        Show(_route.ChartHost, true);
    }

    private void HideTool(Container? tool)
    {
        if (tool is null) return;
        Show(tool, false);
        if (_activeTool != tool) return;
        _activeTool = null;
        Show(_route.ChartHost, false);
    }

    private void CloseTool()
    {
        var closing = _activeTool;
        if (closing is null) return;
        if (closing == _aiReviewCard) CloseAiReview();
        else if (closing == _chartCard && _chartDraft is not null) CancelChartDraft();
        HideTool(closing);
    }

    private void ArrangeFilterControls()
    {
        var tools = _toolBody.Children.OfType<Container>().Single(item => item.Name == "Data.Grid.Toolbar");
        if (tools.Layout == HavenLayout.Vertical) return;
        var waiting = tools.Children.Where(control =>
            control.GetValue(HavenProperties.Visibility) != HavenVisibility.Collapsed).ToDictionary(item => item.Name!);
        if (!waiting.ContainsKey("Data.Grid.Freeze")) return;
        tools.Layout = HavenLayout.Vertical;
        tools.SetValue(HavenProperties.Gap, HavenLength.Px(12));
        foreach (var control in waiting.Values) tools.Remove(control);
        void Row(string label, params (string Id, string Icon, string Title)[] actions)
        {
            var stack = new Container { Name = "Data.SortFilter." + actions[0].Id, Layout = HavenLayout.Wrap };
            stack.SetValue(HavenProperties.Gap, HavenLength.Px(6));
            if (label != "")
            {
                var caption = new HavenText(label) { Level = TextLevel.Caption };
                caption.SetValue(HavenProperties.Foreground, "TextSecondary");
                tools.Add(caption);
            }
            foreach (var (id, icon, title) in actions)
            {
                if (!waiting.Remove("Data.Grid." + id, out var element)) continue;
                if (element is HavenButton command)
                {
                    var description = command.Accessibility.AccessibleName ?? title;
                    DocumentOmnibar.ConfigureCommand(command, icon, description, title,
                        id == "Filter.Apply" ? ButtonVariant.Primary : ButtonVariant.Ghost);
                }
                stack.Add(element);
            }
            tools.Add(stack);
        }
        Row("Sort", ("Sort.Ascending", "sort-asc", "A to Z"), ("Sort.Descending", "sort-desc", "Z to A"));
        Row("Table", ("Table.Create", "table", "Create table"), ("Table.Clear", "delete", "Remove table"));
        if (waiting.Remove("Data.Grid.Filter.Value", out var field))
        {
            field.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            field.SetValue(HavenProperties.Height, HavenLength.Px(36));
            tools.Add(field);
        }
        Row("", ("Filter.Apply", "filter", "Apply filter"), ("Filter.Clear", "filter-reset", "Clear"));
        Row("View", ("Freeze", "layout", "Freeze panes"), ("Unfreeze", "view-grid", "Unfreeze"));
        Row("", ("Zoom.Out", "minus", ""), ("Zoom.Reset", "", "100%"), ("Zoom.In", "plus", ""));
        foreach (var remaining in waiting.Values) tools.Add(remaining);
    }

    private void ToggleTool(string id, string name)
    {
        var target = _toolBody.Children.OfType<Container>().Single(child => child.Name == id);
        if (_activeTool == target) HideTool(target);
        else ShowTool(target, name);
    }

    private void OpenSavedCharts()
    {
        if (CurrentChart() is null || _chartCard is null)
        {
            _route.SetStatus("Select cells and choose Insert → Chart to add your first chart.");
            return;
        }
        ShowTool(_chartCard, "Charts");
        SyncChartUi();
    }
}
