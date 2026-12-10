using System.Collections.Generic;
using CakeOS.Cui;
using HavenOS.Apps.Dev;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

/// <summary>The Build workbench already carries one Live Reload status line. This pass adds one
/// read-only presentation line beside it, bound to the single shared <c>CuiReloadPresentation</c>
/// view-model path. These checks read the ACTUAL embedded compiled V1 bundle, so the shipped
/// on-screen node — not a source draft — is what is asserted here.</summary>
public sealed class DeveloperWorkbenchReloadPresentationCuiTests
{
    [Fact]
    public void Live_Reload_presentation_is_one_bound_read_only_line_beside_the_retained_status()
    {
        var nodes = Descendants(DeveloperWorkbenchCuiDocument.Load().Components).ToArray();
        var presentation = Assert.Single(nodes, node => node.Name == "dev-live-reload-presentation");
        Assert.Equal("Text", presentation.Type);
        Assert.Contains(presentation.Properties, pair =>
            pair.Value is CuiBindingValue binding && binding.Path == "CuiReloadPresentation");
        Assert.Contains(presentation.Properties, pair =>
            pair.Key.Equals("accessible-name", StringComparison.OrdinalIgnoreCase) &&
            pair.Value is CuiLiteralValue literal && literal.Value.Length != 0);
        // A presentation is not a control: no action and no interactive/editable property is added.
        Assert.Empty(presentation.Actions);
        Assert.DoesNotContain(presentation.Properties.Keys, key =>
            key.Equals("Interactive", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("Value", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("Checked", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(presentation.Children);

        // The status and evidence remain adjacent, now inside the collapsed Details region.
        var section = Assert.Single(nodes, node => node.Name == "dev-static-preview-details");
        Assert.Contains(section.Properties.Values, value =>
            value is CuiBindingValue binding && binding.Path == "DraftPreviewShowDetails");
        var children = section.Children.ToArray();
        var statusIndex = Array.FindIndex(children, node => node.Name is null && node.Type == "Text" &&
            node.Properties.Values.Any(value => value is CuiBindingValue binding && binding.Path == "CuiLiveReloadStatus"));
        Assert.True(statusIndex >= 0, "The existing Live Reload status line is missing.");
        Assert.Equal(statusIndex + 1, Array.IndexOf(children, presentation));

        // Exactly one component binds the shared presentation path in the whole bundle.
        Assert.Single(nodes, node => node.Properties.Values.Any(value =>
            value is CuiBindingValue binding && binding.Path == "CuiReloadPresentation"));
    }

    [Fact]
    public void Live_Reload_presentation_adds_no_command_or_second_status_action()
    {
        var document = DeveloperWorkbenchCuiDocument.Load();
        Assert.DoesNotContain(document.Actions.Values, action => action.Name.Contains("reload-presentation", StringComparison.Ordinal));
        var nodes = Descendants(document.Components).ToArray();
        Assert.DoesNotContain(nodes.SelectMany(node => node.Actions.Values),
            action => action.Name.Contains("reload-presentation", StringComparison.Ordinal));
    }

    private static IEnumerable<CuiComponent> Descendants(IEnumerable<CuiComponent> components)
    {
        foreach (var component in components)
        {
            yield return component;
            foreach (var child in Descendants(component.Children)) yield return child;
            foreach (var child in Descendants(component.ElseChildren)) yield return child;
        }
    }
}
