using Haven.Desktop.Views.Pages.Automations;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Tests;

public sealed class AutomationsAtlasPresentationTests
{
    [Fact]
    public void Editor_keeps_real_operation_status_and_graph_controls_in_visible_layer()
    {
        using var scene = new AutomationsHavenScene();
        scene.ShowEditor(null);
        scene.SetStatus("The graph schedule is invalid.", true);

        var status = Assert.Single(scene.EditorLayer.DescendantsAndSelf().OfType<Text>(),
            element => element.Name == "Automations.Editor.Status");
        Assert.Equal("The graph schedule is invalid.", status.Content);
        Assert.Equal(scene.StatusText.Content, status.Content);
        Assert.Contains(scene.EditorLayer.DescendantsAndSelf(),
            element => element.Name == "Automations.Editor.Save");
        Assert.Contains(scene.EditorLayer.DescendantsAndSelf(),
            element => element.Name == "Automations.Editor.Test");
        Assert.Contains(scene.EditorLayer.DescendantsAndSelf(),
            element => element.Name == "Automations.Editor.AiInstruction");
        Assert.Contains(scene.EditorLayer.DescendantsAndSelf(),
            element => element.Name == "Automations.Editor.AiBar");
    }

    [Fact]
    public void Library_navigation_and_search_remain_in_dashboard_and_picker_keeps_close_action()
    {
        using var scene = new AutomationsHavenScene();
        Assert.Contains(scene.DashboardLayer.DescendantsAndSelf(),
            element => element.Name == "Automations.Dashboard.Rail");
        Assert.Contains(scene.DashboardLayer.DescendantsAndSelf(),
            element => element.Name == "Automations.Dashboard.Content");
        Assert.Contains(scene.DashboardLayer.DescendantsAndSelf(),
            element => element.Name == "Automations.Search");
        Assert.Contains(scene.NodePickerLayer.DescendantsAndSelf(),
            element => element.Name == "Automations.NodePicker.Close");
    }
}
