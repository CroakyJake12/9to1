using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Present;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Tests;

/// <summary>
/// Atlas editor composition for Present (Specification V8 s8.B.c.i-ii):
/// header identity, menu-row order, slide-rail heading/toggle, collapsible
/// Slide Notes, status/zoom row and the right-edge Properties inspector.
/// Panel and zoom toggles are view state only: they must preserve the active
/// slide and the actual object selection the page handed to the scene.
/// </summary>
public sealed class PresentAtlasCompositionTests
{
    [AvaloniaFact]
    public void Menu_row_starts_with_slide_rail_toggle_and_ends_with_help()
    {
        using var scene = NewWorkspaceScene(out var window);
        try
        {
            var menuButtons = scene.MenuBar.Children.OfType<HavenButton>().ToArray();
            Assert.Equal("Present.Menu.SlideRail", menuButtons.First().Name);
            Assert.Equal("Hide slide rail", menuButtons.First().Accessibility.AccessibleName);
            Assert.Equal("Present.Menu.Help", menuButtons.Last().Name);
            Assert.DoesNotContain(menuButtons, button => button.Name == "Present.Menu.Present");
            Assert.Contains(menuButtons, button => button.Name == "Present.Menu.File");
            Assert.Contains(menuButtons, button => button.Name == "Present.Menu.View");

            var appName = Assert.Single(scene.Root.DescendantsAndSelf().OfType<HavenText>(),
                text => text.Name == "Present.Header.AppName");
            Assert.Equal("Present", appName.Content);
            Assert.Same(scene.Header, scene.DeckTitleInput.Parent);
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public void Slide_rail_toggle_collapses_rail_widens_stage_and_preserves_selection()
    {
        using var scene = NewWorkspaceScene(out var window);
        try
        {
            var selectionChanges = 0;
            scene.CanvasSelectionRequested += _ => selectionChanges++;
            var document = sceneDocument;
            var elementId = document!.Slides[0].GetOrCreateBodyText().Id;
            scene.SetWorkspaceSelection(document, 0, [elementId]);
            window.UpdateLayout();
            var stageWidthBefore = scene.StageHost.Bounds.Width;
            Assert.True(scene.SlideRail.Bounds.Width > 0);

            Invoke(scene.SlideRailToggleButton);
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Collapsed, scene.SlideRail.GetValue(HavenProperties.Visibility));
            Assert.True(scene.StageHost.Bounds.Width > stageWidthBefore,
                $"Stage should widen when the rail closes ({stageWidthBefore} -> {scene.StageHost.Bounds.Width}).");
            Assert.Equal("Show slide rail", scene.SlideRailToggleButton.Accessibility.AccessibleName);

            Invoke(scene.SlideRailToggleButton);
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Visible, scene.SlideRail.GetValue(HavenProperties.Visibility));
            Assert.Equal(0, selectionChanges);
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public void Slide_rail_heading_plus_button_requests_a_new_slide()
    {
        using var scene = NewWorkspaceScene(out var window);
        try
        {
            var addRequests = 0;
            scene.AddSlideRequested += (_, _) => addRequests++;
            var plus = Assert.Single(scene.Root.DescendantsAndSelf().OfType<HavenButton>(),
                button => button.Name == "Present.SlideRail.New");
            Assert.Equal("New slide", plus.Accessibility.AccessibleName);
            Invoke(plus);
            Assert.Equal(1, addRequests);
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public void Notes_toggle_and_status_row_describe_the_actual_selection()
    {
        using var scene = NewWorkspaceScene(out var window);
        try
        {
            var selectionChanges = 0;
            scene.CanvasSelectionRequested += _ => selectionChanges++;
            var document = sceneDocument!;
            var elementId = document.Slides[0].GetOrCreateBodyText().Id;
            scene.SetWorkspaceSelection(document, 0, [elementId]);
            window.UpdateLayout();

            Assert.Equal("Slide Notes · Slide 1", scene.NotesHeadingText.Content);
            Assert.Contains("Slide 1 of 2", scene.PositionText.Content, StringComparison.Ordinal);
            Assert.Contains("Text selected", scene.PositionText.Content, StringComparison.Ordinal);
            Assert.Equal(HavenVisibility.Visible, scene.NotesPane.GetValue(HavenProperties.Visibility));
            Assert.True(scene.NotesInput.Bounds.Height >= 50,
                $"Notes input should be a multiline field, was {scene.NotesInput.Bounds.Height}px high.");

            Invoke(scene.NotesToggleButton);
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Collapsed, scene.NotesPane.GetValue(HavenProperties.Visibility));
            Assert.Equal("Show Slide Notes", scene.NotesToggleButton.Accessibility.AccessibleName);

            Invoke(scene.NotesToggleButton);
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Visible, scene.NotesPane.GetValue(HavenProperties.Visibility));
            Assert.Equal(0, selectionChanges);
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public void Zoom_controls_change_only_view_scale_and_reject_invalid_text()
    {
        using var scene = NewWorkspaceScene(out var window);
        try
        {
            var selectionChanges = 0;
            scene.CanvasSelectionRequested += _ => selectionChanges++;
            Assert.Equal(1d, scene.SlideCanvas.ViewScale);
            Assert.Equal("Fit", scene.ZoomPercentInput.Text);
            Assert.Equal("Fit to window", scene.ZoomFitButton.Accessibility.AccessibleName);

            Invoke(scene.ZoomOutButton);
            Assert.Equal(.8d, scene.SlideCanvas.ViewScale, 3);
            Assert.Equal("80%", scene.ZoomPercentInput.Text);
            // Slider.Value reads through the SliderChange animation layer
            // (the transition from-value); the intended scale is the
            // Explicit-layer value the scene syncs.
            Assert.Equal(.8d, scene.ZoomSlider.GetValue(Haven.UI.Components.Slider.ValueProperty, HavenValueSource.Explicit) is double sliderValue ? sliderValue : double.NaN, 3);

            Invoke(scene.ZoomInButton);
            Assert.Equal(1d, scene.SlideCanvas.ViewScale, 3);
            Assert.Equal("Fit", scene.ZoomPercentInput.Text);

            scene.ZoomPercentInput.Text = "50%";
            Assert.Equal(.5d, scene.SlideCanvas.ViewScale, 3);

            scene.ZoomPercentInput.Text = "banana";
            Assert.Equal(.5d, scene.SlideCanvas.ViewScale, 3);
            Assert.Equal("banana", scene.ZoomPercentInput.Text);
            Assert.Contains("zoom percentage", scene.StatusText.Content, StringComparison.OrdinalIgnoreCase);

            Invoke(scene.ZoomFitButton);
            Assert.Equal(1d, scene.SlideCanvas.ViewScale, 3);
            Assert.Equal("Fit", scene.ZoomPercentInput.Text);
            Assert.Equal(0, selectionChanges);
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public void Properties_inspector_opens_right_column_and_close_button_closes_it()
    {
        using var scene = NewWorkspaceScene(out var window);
        try
        {
            var selectionChanges = 0;
            scene.CanvasSelectionRequested += _ => selectionChanges++;
            window.UpdateLayout();
            var stageWidthBefore = scene.StageHost.Bounds.Width;
            Assert.Equal(HavenVisibility.Collapsed, scene.InspectorPane.GetValue(HavenProperties.Visibility));
            Assert.Equal("Properties", scene.PropertiesButton.Content);
            Assert.Equal("Actions", scene.AdvancedButton.Content);

            Invoke(scene.PropertiesButton);
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Visible, scene.InspectorPane.GetValue(HavenProperties.Visibility));
            Assert.True(scene.InspectorPane.Bounds.Width > 0,
                $"Inspector should occupy a right column, was {scene.InspectorPane.Bounds.Width}px wide.");
            Assert.True(scene.StageHost.Bounds.Width < stageWidthBefore,
                $"Stage should shrink when the inspector opens ({stageWidthBefore} -> {scene.StageHost.Bounds.Width}).");
            Assert.Equal("Close inspector", scene.InspectorCloseButton.Accessibility.AccessibleName);
            var grow = Assert.Single(scene.Root.DescendantsAndSelf().OfType<HavenButton>(),
                button => button.Name == "Present.Object.Grow");
            AssertVisibleChain(grow);

            Invoke(scene.InspectorCloseButton);
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Collapsed, scene.InspectorPane.GetValue(HavenProperties.Visibility));
            Assert.Equal(0, selectionChanges);
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public void View_and_help_menus_toggle_real_panels()
    {
        using var scene = NewWorkspaceScene(out var window);
        try
        {
            InvokeMenuItem(scene, "Present.Menu.View", "Properties");
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Visible, scene.InspectorPane.GetValue(HavenProperties.Visibility));

            InvokeMenuItem(scene, "Present.Menu.View", "Close Properties");
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Collapsed, scene.InspectorPane.GetValue(HavenProperties.Visibility));

            InvokeMenuItem(scene, "Present.Menu.Help", "Keyboard shortcuts");
            // Help opens its panel alongside the work (s8.B.c.i.6) instead of
            // replacing the status line with the shortcut text.
            Assert.Equal(HavenVisibility.Visible, scene.HelpPanel.GetValue(HavenProperties.Visibility));
            Assert.Contains(scene.HelpPanel.DescendantsAndSelf().OfType<HavenText>(),
                text => text.Content.Contains("Ctrl+Up/Down", StringComparison.Ordinal));
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public void Atlas_workspace_keeps_notes_and_status_controls_in_viewport_at_900px()
    {
        using var scene = NewWorkspaceScene(out var window, width: 900, height: 700);
        try
        {
            AssertVisibleChain(scene.NotesInput);
            AssertVisibleChain(scene.ZoomFitButton);
            Assert.Same(scene.EditorChrome, scene.ObjectToolbar.Parent);
            Assert.Equal(144d, scene.EditorChrome.Bounds.Height);
            Assert.Contains(scene.ObjectToolbar.Children.OfType<HavenButton>(), button => button.Name == "Present.Workspace.Undo");
            Assert.Contains(scene.ObjectToolbar.Children.OfType<HavenButton>(), button => button.Name == "Present.Workspace.Properties");
            Assert.True(scene.ZoomSlider.Bounds.Width > 0);
            Assert.True(scene.ZoomFitButton.Bounds.Right <= scene.Root.Bounds.Right + .01,
                $"Fit button should stay in the viewport at 900px (right={scene.ZoomFitButton.Bounds.Right}, root right={scene.Root.Bounds.Right}).");
            // Vertical fit at short heights depends on the real text/canvas
            // measure context; the headless leaf measure returns a 48px canvas
            // desired size and its 1fr stage measure expands to the full
            // viewport, so only presence is asserted here. The maintained
            // Windows viewport test covers vertical fit with real measures.
            Assert.True(scene.StatusBar.Bounds.Height > 0);
            Assert.True(scene.NotesPane.Bounds.Height > 0);
            Assert.True(scene.SlideCanvas.Bounds.Height > 0);
        }
        finally { Close(window); }
    }

    private PresentDocument? sceneDocument;

    private PresentHavenScene NewWorkspaceScene(out Window window, int width = 1438, int height = 875)
    {
        var scene = new PresentHavenScene();
        var document = PresentDocument.Create("Atlas composition deck");
        document.Slides.Add(PresentSlide.Create(1));
        document.Normalize();
        sceneDocument = document;
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        window = new Window { Width = width, Height = height, Content = host };
        window.Show();
        window.UpdateLayout();
        return scene;
    }

    private static void Close(Window window)
    {
        window.Content = null;
        window.Close();
    }

    private static void InvokeMenuItem(PresentHavenScene scene, string menuButtonName, string itemLabel)
    {
        var menu = Assert.Single(scene.Root.DescendantsAndSelf().OfType<HavenButton>(),
            button => button.Name == menuButtonName);
        Invoke(menu);
        var popup = Assert.Single(scene.Root.DescendantsAndSelf().OfType<PopupMenu>());
        var item = Assert.Single(popup.Card.DescendantsAndSelf().OfType<HavenButton>(),
            button => button.Content == itemLabel);
        Invoke(item);
    }

    private static void Invoke(HavenButton button)
    {
        var input = new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None);
        Assert.True(button.KeyDown(input), button.Name);
        Assert.True(button.KeyUp(input), button.Name);
    }

    private static void AssertVisibleChain(HavenElement element)
    {
        for (HavenElement? current = element; current is not null; current = current.Parent)
            Assert.Equal(HavenVisibility.Visible, current.GetValue(HavenProperties.Visibility));
    }
}
