using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Present;
using HavenOS.Home.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Tests;

/// <summary>
/// Full-parity Present checks added for Specification V8 s8.B.c:
/// presenter surface is visible through its ancestor chain, playback
/// pause/snapshot semantics, slide-rail multi-selection, zoom above Fit,
/// Text statistics counts, and the precise Properties inspector.
/// </summary>
public sealed class PresentFullParityTests
{
    private sealed class StubTimeProvider : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static PresentDocument TwoSlideDeck()
    {
        var document = PresentDocument.Create("Parity deck");
        document.Slides[0].Title = "Opening";
        document.Slides[0].GetOrCreateBodyText().Text = "Hello brave world";
        document.Slides[0].SpeakerNotes = "Explain the evidence slowly";
        var second = PresentSlide.Create(1);
        second.Title = "Second slide";
        second.GetOrCreateBodyText().Text = "Follow up";
        second.SpeakerNotes = "Close";
        document.Slides.Add(second);
        document.Normalize();
        return document;
    }

    [Fact]
    public void Playback_pause_freezes_elapsed_and_resume_continues()
    {
        var time = new StubTimeProvider();
        var session = new PresentPlaybackSession(TwoSlideDeck(), time);
        time.Now = time.Now.AddMinutes(2);
        Assert.Equal(TimeSpan.FromMinutes(2), session.Elapsed);
        Assert.True(session.Pause());
        Assert.True(session.IsPaused);
        time.Now = time.Now.AddMinutes(10);
        Assert.Equal(TimeSpan.FromMinutes(2), session.Elapsed);
        Assert.True(session.Frame.IsPaused);
        Assert.True(session.Resume());
        time.Now = time.Now.AddMinutes(1);
        Assert.Equal(TimeSpan.FromMinutes(3), session.Elapsed);
    }

    [Fact]
    public void Playback_session_is_a_snapshot_not_the_live_document()
    {
        var document = TwoSlideDeck();
        var session = new PresentPlaybackSession(document);
        document.Slides[0].Title = "Mutated after start";
        document.Slides[0].SpeakerNotes = "Mutated notes";
        Assert.Equal("Opening", session.Frame.Slide.Title);
        Assert.Equal("Explain the evidence slowly", session.Frame.SpeakerNotes);
        Assert.False(ReferenceEquals(document, session.Document));
    }

    [Fact]
    public void Editor_precise_geometry_validates_and_is_undoable()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var element = editor.SelectedSlide.Elements.First();
        editor.SelectElements([element.Id]);
        var originalX = element.X;
        Assert.False(editor.SetSelectionGeometry(width: 0));
        Assert.False(editor.SetSelectionGeometry(width: -1));
        Assert.True(editor.SetSelectionGeometry(x: .25, width: .5, rotationDegrees: 30));
        Assert.Equal(.25, element.X);
        Assert.Equal(.5, element.Width);
        Assert.Equal(30, element.RotationDegrees);
        Assert.True(editor.Undo());
        // Undo restores the snapshot document, so re-find the element by id.
        Assert.Equal(originalX, editor.SelectedSlide.Elements.Single(item => item.Id == element.Id).X);
    }

    [Fact]
    public void Slide_rail_shift_extends_multi_selection()
    {
        var document = TwoSlideDeck();
        document.Slides.Add(PresentSlide.Create(2));
        document.Normalize();
        var navigator = new PresentThumbnailNavigator();
        navigator.SetDocument(document, 0);
        IReadOnlyList<int>? changed = null;
        navigator.SlidesSelectionChanged += indices => changed = indices;
        Assert.True(navigator.KeyDown(new HavenKeyInput(HavenKey.Down, HavenKeyModifiers.Shift)));
        Assert.Equal([0, 1], navigator.SelectedIndices);
        Assert.Equal([0, 1], changed);
        Assert.True(navigator.KeyDown(new HavenKeyInput(HavenKey.Down, HavenKeyModifiers.Shift)));
        Assert.Equal([0, 1, 2], navigator.SelectedIndices);
    }

    [AvaloniaFact]
    public void Presenter_surface_is_visible_through_its_ancestor_chain()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            var session = new PresentPlaybackSession(document);
            scene.SetPresenterFrame(document, session.Frame);
            window.UpdateLayout();
            host.InvalidateMeasure();
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Visible, scene.PresenterHost.GetValue(HavenProperties.Visibility));
            for (HavenElement? current = scene.PresenterCanvas; current is not null; current = current.Parent)
                Assert.Equal(HavenVisibility.Visible, current.GetValue(HavenProperties.Visibility));
            // Intended private-presenter layout (s8.B.c.vi.2): audience canvas
            // on the left, Next slide preview in the right column, transport
            // and header inside the host. Bounds must not collapse or overlap.
            Assert.True(scene.PresenterCanvas.Bounds.Width > 300,
                $"PresenterCanvas width {scene.PresenterCanvas.Bounds.Width} (host {scene.PresenterHost.Bounds.Width}x{scene.PresenterHost.Bounds.Height})");
            Assert.True(scene.PresenterNextCanvas.Bounds.Left >= scene.PresenterCanvas.Bounds.Right - .01,
                $"NextCanvas left {scene.PresenterNextCanvas.Bounds.Left} < canvas right {scene.PresenterCanvas.Bounds.Right} (next {scene.PresenterNextCanvas.Bounds.Width}x{scene.PresenterNextCanvas.Bounds.Height})");
            Assert.True(scene.PresenterNextCanvas.Bounds.Width > 100,
                $"NextCanvas width {scene.PresenterNextCanvas.Bounds.Width}");
            Assert.True(scene.PresenterExitButton.Bounds.Right <= scene.PresenterHost.Bounds.Right + .01,
                $"Exit button right {scene.PresenterExitButton.Bounds.Right} outside host right {scene.PresenterHost.Bounds.Right}");
            Assert.True(scene.PresenterAdvanceButton.Bounds.Bottom <= scene.PresenterHost.Bounds.Bottom + .01,
                $"Advance button bottom {scene.PresenterAdvanceButton.Bounds.Bottom} outside host bottom {scene.PresenterHost.Bounds.Bottom} (advance {scene.PresenterAdvanceButton.Bounds})");
            Assert.True(scene.PresenterNotes.Bounds.Bottom <= scene.PresenterHost.Bounds.Bottom + .01,
                $"Notes bottom {scene.PresenterNotes.Bounds.Bottom} outside host bottom {scene.PresenterHost.Bounds.Bottom}");
            Assert.True(scene.PresenterStatus.Bounds.Bottom <= scene.PresenterHost.Bounds.Bottom + .01,
                $"Status bottom {scene.PresenterStatus.Bounds.Bottom} outside host bottom {scene.PresenterHost.Bounds.Bottom}");
            Assert.True(scene.PresenterNextCanvas.Bounds.Left >= scene.PresenterCanvas.Bounds.Right - .01,
                $"NextCanvas left {scene.PresenterNextCanvas.Bounds.Left} < canvas right {scene.PresenterCanvas.Bounds.Right} (next {scene.PresenterNextCanvas.Bounds.Width}x{scene.PresenterNextCanvas.Bounds.Height})");
            Assert.True(scene.PresenterNextCanvas.Bounds.Width > 100,
                $"NextCanvas width {scene.PresenterNextCanvas.Bounds.Width}");
            Assert.True(scene.PresenterExitButton.Bounds.Right <= scene.PresenterHost.Bounds.Right + .01,
                $"Exit button right {scene.PresenterExitButton.Bounds.Right} outside host right {scene.PresenterHost.Bounds.Right}");
            // Every transport action (incl. Clear ink / Save ink to slide)
            // stays inside the audience column instead of scroll-clipping.
            foreach (var transport in scene.PresenterHost.DescendantsAndSelf().OfType<HavenButton>()
                         .Where(button => button.Name?.StartsWith("Present.Playback.", StringComparison.Ordinal) == true
                             && button.Name != "Present.Playback.Exit"))
            {
                Assert.True(transport.Bounds.Right <= scene.PresenterCanvas.Bounds.Right + .01,
                    $"{transport.Name} right {transport.Bounds.Right} outside audience column right {scene.PresenterCanvas.Bounds.Right} ({transport.Bounds})");
                Assert.True(transport.Bounds.Bottom <= scene.PresenterHost.Bounds.Bottom + .01,
                    $"{transport.Name} bottom {transport.Bounds.Bottom} outside host bottom {scene.PresenterHost.Bounds.Bottom}");
            }
            Assert.True(scene.PresenterAdvanceButton.Bounds.Bottom <= scene.PresenterHost.Bounds.Bottom + .01,
                $"Advance button bottom {scene.PresenterAdvanceButton.Bounds.Bottom} outside host bottom {scene.PresenterHost.Bounds.Bottom}");
            Assert.Equal("1 / 2", scene.PresenterCounterButton.Content);
            Assert.Contains("Slide 1 of 2", scene.PresenterStatus.Content, StringComparison.Ordinal);
            Assert.Equal("Explain the evidence slowly", scene.PresenterNotes.Content);
            Assert.Equal("Pause", scene.PresenterPauseButton.Content);
            // Pointer and Live ink are mutually exclusive transient modes.
            Invoke(scene.PresenterPointerButton);
            Assert.True(scene.PresenterPointerActive);
            Assert.False(scene.PresenterInkActive);
            Invoke(scene.PresenterInkButton);
            Assert.False(scene.PresenterPointerActive);
            Assert.True(scene.PresenterInkActive);
            scene.SetPresenterVisible(false);
            Assert.Equal(HavenVisibility.Visible, scene.EditorChrome.GetValue(HavenProperties.Visibility));
            Assert.Equal(HavenVisibility.Visible, scene.SlideCanvas.GetValue(HavenProperties.Visibility));

            // Escape on the presenter surface ends the presentation
            // (s8.B.c.vi) instead of falling through to editor selection.
            var exitRequested = false;
            scene.PlaybackExitRequested += (_, _) => exitRequested = true;
            Assert.True(scene.PresenterCanvas.KeyDown(HavenKey.Escape, new HavenInputModifiers()));
            Assert.True(exitRequested);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Export_panel_stays_inside_the_host_with_a_long_compatibility_report()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            scene.SetExportPanelVisible(true);
            // A multi-warning report (table/chart/layout classes) previously
            // grew the overlay panel past the viewport bottom, leaving the
            // Export… action unreachable.
            scene.SetExportCompatibilityText(
                "Compatibility warnings for .pptx (export continues):\n" +
                string.Join("\n", Enumerable.Range(1, 40).Select(i => $"• Warning number {i}: an object class is represented by explanatory text and is not preserved.")));
            window.UpdateLayout();
            host.InvalidateMeasure();
            window.UpdateLayout();
            Assert.True(scene.ExportPanel.Bounds.Height > 0,
                $"ExportPanel height {scene.ExportPanel.Bounds.Height}");
            Assert.True(scene.ExportPanel.Bounds.Bottom <= 900.01,
                $"ExportPanel bottom {scene.ExportPanel.Bounds.Bottom} outside 900px host (panel height {scene.ExportPanel.Bounds.Height})");
            Assert.Contains(scene.ExportPanel.DescendantsAndSelf().OfType<HavenButton>(),
                button => button.Name == "Present.Export.Run");
            var body = scene.ExportPanel.DescendantsAndSelf().OfType<Haven.UI.Components.Container>()
                .Single(container => container.Name == "Present.Export.Body");
            Assert.Equal(HavenOverflow.Scroll, body.GetValue(HavenProperties.Overflow));
            Assert.Equal(HavenOverflow.Clip, scene.ExportPanel.GetValue(HavenProperties.Overflow));
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Structured_editor_controls_fit_inside_the_pane_for_a_table()
    {
        var scene = new PresentHavenScene();
        var document = PresentDocument.Create("Structured pane deck");
        var editor = new PresentEditor(document);
        var table = editor.AddTable(document.Slides[0].Id, 3, 3);
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        scene.SetWorkspaceSelection(document, 0, [table.Id]);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            host.InvalidateMeasure();
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Visible, scene.StructuredEditor.GetValue(HavenProperties.Visibility));
            Assert.True(scene.TableDataInput.Bounds.Height >= 100,
                $"TableDataInput height {scene.TableDataInput.Bounds.Height} (editor {scene.StructuredEditor.Bounds.Width}x{scene.StructuredEditor.Bounds.Height})");
            Assert.True(scene.TableDataInput.Bounds.Right <= scene.StructuredEditor.Bounds.Right + .01,
                $"TableDataInput right {scene.TableDataInput.Bounds.Right} outside editor right {scene.StructuredEditor.Bounds.Right}");
            var applySize = scene.StructuredEditor.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Name == "Present.Table.ApplySize");
            Assert.True(applySize.Bounds.Width > 0 && applySize.Bounds.Right <= scene.StructuredEditor.Bounds.Right + .01,
                $"Apply size button bounds {applySize.Bounds} outside editor right {scene.StructuredEditor.Bounds.Right}");
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Advanced_panel_toolbar_rows_fit_inside_the_pane()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            scene.AdvancedPanel.SetValue(HavenProperties.Visibility, HavenVisibility.Visible);
            window.UpdateLayout();
            host.InvalidateMeasure();
            window.UpdateLayout();
            foreach (var name in new[] { "Present.Design.Background.Dark", "Present.Transition.StopPreview", "Present.Design.Size.Keep" })
            {
                var button = scene.AdvancedPanel.DescendantsAndSelf().OfType<HavenButton>()
                    .Single(candidate => candidate.Name == name);
                Assert.True(button.Bounds.Width > 0 && button.Bounds.Right <= scene.AdvancedPanel.Bounds.Right + .01,
                    $"{name} bounds {button.Bounds} outside AdvancedPanel right {scene.AdvancedPanel.Bounds.Right} (panel {scene.AdvancedPanel.Bounds.Width}px)");
            }
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Variants_compare_defaults_to_a_valid_source_branch()
    {
        var scene = new PresentHavenScene();
        var document = PresentDocument.Create("Variants deck");
        var editor = new PresentEditor(document);
        editor.CreateVariant("Alt branch");
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            scene.SetVariantsVisible(true);
            window.UpdateLayout();
            var source = scene.VariantsPanel.DescendantsAndSelf().OfType<Select>()
                .Single(select => select.Name == "Present.Variants.Source");
            var target = scene.VariantsPanel.DescendantsAndSelf().OfType<Select>()
                .Single(select => select.Name == "Present.Variants.Target");
            Assert.True(source.SelectedIndex >= 0,
                $"Source branch stays unselected (index {source.SelectedIndex}); Compare can never run.");
            Assert.NotEqual(target.SelectedIndex, source.SelectedIndex);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Variants_duplicate_uses_active_branch_without_prior_row_selection()
    {
        var scene = new PresentHavenScene();
        var document = PresentDocument.Create("Variants deck");
        var editor = new PresentEditor(document);
        editor.CreateVariant("Alt branch");
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            scene.SetVariantsVisible(true);
            window.UpdateLayout();
            Guid? duplicatedId = null;
            scene.VariantDuplicateRequested += id => duplicatedId = id;
            var duplicate = scene.VariantsPanel.DescendantsAndSelf().OfType<HavenButton>()
                .Single(button => button.Name == "Present.Variants.Duplicate");
            var router = new HavenInputRouter(scene.Root);
            var point = new HavenPoint(duplicate.Bounds.X + duplicate.Bounds.Width / 2,
                duplicate.Bounds.Y + duplicate.Bounds.Height / 2);
            router.PointerPressed(point);
            Assert.True(router.PointerReleased(point));
            Assert.Equal(document.ActiveVariantId, duplicatedId);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Variants_panel_stays_inside_the_host_with_a_long_diff_list()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            scene.SetVariantsVisible(true);
            scene.SetVariantComparison(new PresentVariantComparison("Main", "Alt", "Main",
                Enumerable.Range(1, 40).Select(i => new PresentVariantDiff(
                    Guid.NewGuid(), $"Slide {i}", PresentVariantDiffKind.Modified, ["content changed"], false)).ToArray()));
            window.UpdateLayout();
            host.InvalidateMeasure();
            window.UpdateLayout();
            Assert.True(scene.VariantsPanel.Bounds.Bottom <= 900.01,
                $"VariantsPanel bottom {scene.VariantsPanel.Bounds.Bottom} outside 900px host (panel height {scene.VariantsPanel.Bounds.Height})");
            Assert.Equal(HavenOverflow.Scroll, scene.VariantsPanel.GetValue(HavenProperties.Overflow));
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Editor_object_toolbar_buttons_do_not_overlap()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            var buttons = scene.ObjectToolbar.DescendantsAndSelf().OfType<HavenButton>()
                .Where(button => button.Bounds.Width > 0).ToList();
            Assert.True(buttons.Count >= 7, $"Expected calm abstracted workspace toolbar buttons, got {buttons.Count}");
            Assert.True(scene.InspectorPane.DescendantsAndSelf().OfType<HavenButton>().Count(button => button.Name?.StartsWith("Present.Object.", StringComparison.Ordinal) == true) >= 15,
                "Expected object actions to remain accessible inside Properties inspector.");
            for (var i = 0; i + 1 < buttons.Count; i++)
            {
                var a = buttons[i];
                var b = buttons[i + 1];
                Assert.True(b.Bounds.Left >= a.Bounds.Right - .01,
                    $"{a.Name} ({a.Bounds.Left:F0}-{a.Bounds.Right:F0}) overlaps {b.Name} ({b.Bounds.Left:F0}-{b.Bounds.Right:F0})");
            }
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Zoom_above_fit_uses_percentage_scale()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            scene.ZoomPercentInput.Text = "150%";
            Assert.Equal(1.5d, scene.SlideCanvas.ViewScale, 3);
            Assert.Equal("150%", scene.ZoomPercentInput.Text);
            scene.ZoomPercentInput.Text = "900%";
            Assert.Equal(1.5d, scene.SlideCanvas.ViewScale, 3);
            Assert.Equal("900%", scene.ZoomPercentInput.Text);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Text_statistics_counts_slide_text_and_notes_scope()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            scene.SetStatisticsVisible(true);
            Assert.Equal(HavenVisibility.Visible, scene.StatisticsPanel.GetValue(HavenProperties.Visibility));
            // Default scope is All slides: titles + body texts of both slides.
            Assert.Contains("Scope: All slides", scene.StatisticsText.Content, StringComparison.Ordinal);
            Assert.Contains("Words:", scene.StatisticsText.Content, StringComparison.Ordinal);
            Assert.Contains("Speaking estimate", scene.StatisticsText.Content, StringComparison.Ordinal);
            Assert.Contains("No notes in this scope", scene.StatisticsText.Content, StringComparison.Ordinal);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Precise_inspector_shows_selected_geometry_in_inches()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            var element = document.Slides[0].GetOrCreateBodyText();
            scene.SetWorkspaceSelection(document, 0, [element.Id]);
            window.UpdateLayout();
            var expectedWidth = (element.Width * document.SlideSize.WidthInches).ToString("0.###");
            Assert.Equal(expectedWidth, scene.PreciseWidthInput.Text);
            double? capturedWidth = null;
            scene.PreciseGeometryRequested += (_, _, width, _, _) => capturedWidth = width;
            scene.PreciseWidthInput.Text = "2";
            // Setting the text invalidates the input, which commits the field.
            Assert.Equal(2d, capturedWidth);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }


    [Fact]
    public void Editor_element_visibility_lock_and_zero_transition_are_undoable_state()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var slide = editor.SelectedSlide;
        var element = slide.Elements.First();
        Assert.True(editor.SetElementVisible(slide.Id, element.Id, false));
        Assert.False(element.Visible);
        Assert.True(editor.SetElementLocked(slide.Id, element.Id, true));
        Assert.True(element.Locked);
        Assert.True(editor.SetSlideTransition(slide.Id, PresentTransitionKind.Fade, 0));
        Assert.Equal(0, editor.Document.Slides[0].Transition.DurationSeconds, 3);
        Assert.True(editor.Undo());
        Assert.Equal(PresentTransitionKind.None, editor.Document.Slides[0].Transition.Kind);
    }

    [Fact]
    public void Canvas_arrow_keys_nudge_selection_and_shift_moves_ten_units()
    {
        var document = TwoSlideDeck();
        var slide = document.Slides[0];
        var element = slide.GetOrCreateBodyText();
        var canvas = new PresentSlideCanvas();
        canvas.SetSlide(document, slide, [element.Id]);
        (double X, double Y)? move = null;
        canvas.MoveSelectionRequested += (dx, dy, bypassSnap) => move = (dx, dy);
        Assert.True(canvas.KeyDown(HavenKey.Left, new HavenInputModifiers()));
        Assert.Equal((-0.01d, 0d), move);
        Assert.True(canvas.KeyDown(HavenKey.Down, new HavenInputModifiers(Shift: true)));
        Assert.Equal((0d, 0.1d), move);
    }

    [Fact]
    public void Editor_shape_at_inserts_editable_preset_at_captured_bounds()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var before = editor.SelectedSlide.Elements.Count;
        var shape = editor.AddShapeAt(editor.SelectedSlide.Id, "diamond", .4, .3, .2, .15);
        Assert.Equal(before + 1, editor.SelectedSlide.Elements.Count);
        Assert.Equal("diamond", shape.ShapeType);
        Assert.Equal(.4, shape.X, 3);
        Assert.Equal(.2, shape.Width, 3);
        Assert.NotNull(shape.VectorShape);
    }


    [AvaloniaFact]
    public void Image_element_renders_asset_image_when_source_resolves()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        editor.AddImage(document.Slides[0].Id, "asset-diagram", "Diagram");
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        scene.SetPhase2Document(document, 0, [], true, true);
        scene.SlideCanvas.AssetImageSource = (_, element) =>
            element.AssetId == "asset-diagram" ? "asset://diagram.png" : null;
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            var commands = new HavenSceneRenderer().Render(scene.Root);
            Assert.Contains(commands, command => command is HavenImageCommand);
            // Unresolved media keeps a labelled placeholder with its alt text.
            scene.SlideCanvas.AssetImageSource = null;
            editor.AddMedia(document.Slides[0].Id, "asset-clip", "video/mp4", "Demo clip");
            scene.SetWorkspaceSelection(document, 0, []);
            window.UpdateLayout();
            var texts = new HavenSceneRenderer().Render(scene.Root).OfType<HavenTextCommand>()
                .Select(command => command.Layout.Text).ToArray();
            Assert.Contains("Demo clip", texts);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }


    [Fact]
    public void Masters_inherit_background_and_cascade_placeholders_keeping_overrides()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var master = Assert.Single(document.Masters);
        var inheritingSlide = document.Slides[0];
        var overrideSlide = document.Slides[1];
        editor.SetSlideBackgroundColor(overrideSlide.Id, "#123456");

        Assert.True(editor.SetMasterBackground(master.Id, "#FFF7ED"));
        var effective = editor.EffectiveSlideBackground(inheritingSlide.Id);
        Assert.True(effective.FromMaster);
        Assert.Equal("#FFF7ED", effective.Color);
        // Explicit slide background is an override and stays untouched.
        Assert.False(editor.EffectiveSlideBackground(overrideSlide.Id).FromMaster);
        Assert.Contains(inheritingSlide.Id, editor.InheritingSlides(master.Id));
        Assert.DoesNotContain(overrideSlide.Id, editor.InheritingSlides(master.Id));

        var bodyRole = master.Placeholders.First(placeholder => placeholder.Role == PresentElementRoles.Body).Role;
        var layout = document.Layouts.First(item => item.MasterId == master.Id);
        var overriddenLayout = document.Layouts.Skip(1).FirstOrDefault(item =>
            item.MasterId == master.Id && item.Placeholders.Any(p => p.Role == bodyRole));
        if (overriddenLayout is not null)
            Assert.True(editor.SetLayoutPlaceholderGeometry(overriddenLayout.Id, bodyRole, .2, .2, .5, .4));
        var updated = editor.SetMasterPlaceholderGeometry(master.Id, bodyRole, .1, .3, .8, .5);
        Assert.True(updated >= 1);
        var layoutBody = layout.Placeholders.First(item => item.Role == bodyRole);
        Assert.Equal(.1, layoutBody.X, 3);
        if (overriddenLayout is not null)
        {
            var overriddenBody = overriddenLayout.Placeholders.First(item => item.Role == bodyRole);
            Assert.False(overriddenBody.InheritsFromMaster);
            Assert.Equal(.2, overriddenBody.X, 3);
        }

        // Masters survive a serialization round-trip with stable identity.
        var json = System.Text.Json.JsonSerializer.Serialize(document, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var restored = System.Text.Json.JsonSerializer.Deserialize<PresentDocument>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal(master.Id, Assert.Single(restored.Masters).Id);
        Assert.Equal("#FFF7ED", restored.Masters[0].BackgroundColor);
    }


    [Fact]
    public void Actions_graph_builds_transition_region_validates_and_previews_with_one_navigation()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var first = document.Slides[0];
        editor.SetSlideTransition(first.Id, PresentTransitionKind.Fade, .5, PresentEasingKind.EaseOut, PresentMotionDirection.None);
        var changed = editor.BuildTransitionActions();
        Assert.True(changed >= 2);
        Assert.Equal(changed, editor.BuildTransitionActions() == 0 ? changed : -1);
        var owned = document.Actions.Nodes.Where(node => node.OwnerSlideId == first.Id).ToArray();
        Assert.Equal(2, owned.Length);
        Assert.Contains(owned, node => node.Kind == PresentActionNodeKind.Crossfade && Math.Abs(node.DurationSeconds - .5) < .001);
        Assert.DoesNotContain(editor.ValidateActions(), diagnostic => diagnostic.IsError);

        // Transition edits keep the owned Crossfade node in sync.
        editor.SetSlideTransition(first.Id, PresentTransitionKind.Push, .9, PresentEasingKind.Linear, PresentMotionDirection.Left);
        var crossfade = document.Actions.Nodes.Single(node => node.Kind == PresentActionNodeKind.Crossfade && node.OwnerSlideId == first.Id);
        Assert.Equal(.9, crossfade.DurationSeconds, 3);
        Assert.Equal(PresentEasingKind.Linear, crossfade.Easing);

        var preview = PresentActionsPreview.Run(document.Actions, document);
        Assert.Equal(1, preview.NavigationAdvances);
        Assert.False(preview.BudgetExceeded);
        Assert.Contains(preview.Entries, entry => entry.Kind == PresentActionNodeKind.Crossfade);
    }

    [Fact]
    public void Actions_graph_rejects_incompatible_connections_and_flags_unbounded_cycles()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var entry = editor.AddActionNode(PresentActionNodeKind.SlideEntry, "Entry");
        var wait = editor.AddActionNode(PresentActionNodeKind.Wait, "Wait");
        var media = editor.AddActionNode(PresentActionNodeKind.MediaStart, "Media");
        Assert.True(editor.ConnectActions(entry.Id, wait.Id));
        Assert.True(editor.ConnectActions(wait.Id, media.Id));
        // MediaStart completion cannot feed SlideEntry (no inputs there).
        Assert.False(editor.ConnectActions(media.Id, entry.Id));
        Assert.Contains(editor.ValidateActions(), diagnostic => diagnostic.Code == "MissingInput" && diagnostic.NodeId == media.Id);

        var a = editor.AddActionNode(PresentActionNodeKind.Sequence, "A");
        var b = editor.AddActionNode(PresentActionNodeKind.Sequence, "B");
        Assert.True(editor.ConnectActions(a.Id, b.Id));
        Assert.True(editor.ConnectActions(b.Id, a.Id));
        Assert.Contains(editor.ValidateActions(), diagnostic => diagnostic.Code == "UnboundedCycle" && diagnostic.IsError);
    }

    [Fact]
    public void Actions_preview_suppresses_duplicate_navigation_and_respects_wait_budget()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var entry = editor.AddActionNode(PresentActionNodeKind.SlideEntry, "Entry");
        var nav1 = editor.AddActionNode(PresentActionNodeKind.NavigationRequest, "Nav 1");
        var nav2 = editor.AddActionNode(PresentActionNodeKind.NavigationRequest, "Nav 2");
        var wait = editor.AddActionNode(PresentActionNodeKind.Wait, "Long wait");
        editor.SetActionNodeDuration(wait.Id, 10);
        Assert.True(editor.ConnectActions(entry.Id, nav1.Id));
        Assert.True(editor.ConnectActions(entry.Id, nav2.Id));
        Assert.True(editor.ConnectActions(nav1.Id, wait.Id));
        var preview = PresentActionsPreview.Run(document.Actions, document, maxSteps: 100, maxSeconds: 5);
        Assert.Equal(1, preview.NavigationAdvances);
        Assert.Contains(preview.Entries, entry2 => entry2.Outcome == "SuppressedDuplicate");
        Assert.True(preview.BudgetExceeded);
        // Preview never mutates the authored graph or document.
        Assert.Equal(4, document.Actions.Nodes.Count);
    }


    [Fact]
    public void Variants_create_switch_compare_and_merge_without_losing_active_work()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var mainId = editor.ActiveVariant.Id;
        Assert.Equal("Main", editor.ActiveVariant.Name);

        var branch = editor.CreateVariant("Short version");
        Assert.NotEqual(mainId, branch.Id);
        Assert.Equal(2, branch.Slides.Count);

        // Edit the branch, switch back, and confirm main work is intact.
        Assert.True(editor.SwitchVariant(branch.Id));
        var second = editor.Document.Slides[1];
        editor.SetSlideTitle(second.Id, "Branch second");
        editor.SetSpeakerNotes(second.Id, "Branch notes");
        Assert.True(editor.SwitchVariant(mainId));
        Assert.Equal("Second slide", editor.Document.Slides[1].Title);

        var comparison = editor.CompareVariants(branch.Id, mainId);
        var diff = Assert.Single(comparison.Diffs);
        Assert.Equal(PresentVariantDiffKind.Modified, diff.Kind);
        Assert.False(diff.IsConflict);
        Assert.Contains("Title changed", diff.Changes);

        var versionBeforeMerge = editor.Document.Version;
        Assert.True(editor.ApplyMerge(branch.Id, mainId, [diff.SlideId]));
        // The repository owns the version increment at save time; a merge must
        // not bump it or the next save fails its revision check.
        Assert.Equal(versionBeforeMerge, editor.Document.Version);
        Assert.Equal("Branch second", editor.Document.Slides[1].Title);
        Assert.Equal("Branch notes", editor.Document.Slides[1].SpeakerNotes);
    }

    [Fact]
    public void Variants_conflicting_merge_requires_explicit_resolution()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var mainId = editor.ActiveVariant.Id;
        var branch = editor.CreateVariant("Conflict branch");
        Assert.True(editor.SwitchVariant(branch.Id));
        editor.SetSlideTitle(editor.Document.Slides[0].Id, "Branch title");
        Assert.True(editor.SwitchVariant(mainId));
        editor.SetSlideTitle(editor.Document.Slides[0].Id, "Main title");

        var comparison = editor.CompareVariants(branch.Id, mainId);
        var conflict = Assert.Single(comparison.Diffs, diff => diff.IsConflict);
        // No resolution -> refused, target untouched.
        Assert.False(editor.ApplyMerge(branch.Id, mainId, [conflict.SlideId]));
        Assert.Equal("Main title", editor.Document.Slides[0].Title);
        // Explicit KeepTarget -> commits without overwriting.
        Assert.True(editor.ApplyMerge(branch.Id, mainId, [conflict.SlideId],
            new Dictionary<Guid, PresentMergeResolution> { [conflict.SlideId] = PresentMergeResolution.KeepTarget }));
        Assert.Equal("Main title", editor.Document.Slides[0].Title);
        // Explicit TakeSource -> source wins.
        Assert.True(editor.ApplyMerge(branch.Id, mainId, [conflict.SlideId],
            new Dictionary<Guid, PresentMergeResolution> { [conflict.SlideId] = PresentMergeResolution.TakeSource }));
        Assert.Equal("Branch title", editor.Document.Slides[0].Title);
    }

    [Fact]
    public void Variants_archive_rules_and_roundtrip()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var mainId = editor.ActiveVariant.Id;
        Assert.False(editor.ArchiveVariant(mainId));
        var branch = editor.CreateVariant("To archive");
        Assert.True(editor.ArchiveVariant(branch.Id));
        Assert.False(editor.SwitchVariant(branch.Id));
        var json = System.Text.Json.JsonSerializer.Serialize(document, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var restored = System.Text.Json.JsonSerializer.Deserialize<PresentDocument>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal(2, restored.Variants.Count);
        Assert.Equal(mainId, restored.ActiveVariantId);
        Assert.True(restored.Variants.Single(variant => variant.Id == branch.Id).Archived);
    }


    [Fact]
    public void Chart_data_source_link_and_pinned_refresh_are_undoable()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var chart = editor.AddChart(editor.SelectedSlide.Id);
        editor.SelectElements([chart.Id]);
        Assert.True(editor.SetChartSource(chartSlideId(editor, chart), chart.Id,
            "workbook-1", "Workbook", "Sheet1", "A1:B3", PresentChartRevisionPolicy.Live, 7));
        var linked = chart.ReadChart();
        Assert.True(linked.HasDataSource);
        Assert.Equal(PresentChartRevisionPolicy.Live, linked.RevisionPolicy);
        Assert.Equal(7, linked.SourceRevision);
        Assert.True(editor.ApplyChartSourceData(chartSlideId(editor, chart), chart.Id,
            ["Q1", "Q2"], [new PresentChartSeries { Name = "Sales", Values = [10, 20] }], 8));
        var refreshed = editor.SelectedSlide.Elements.Single(element => element.Id == chart.Id).ReadChart();
        Assert.Equal(8, refreshed.SourceRevision);
        Assert.Equal("Q2", refreshed.Categories[1]);
        Assert.True(editor.Undo());
        Assert.Equal(7, editor.SelectedSlide.Elements.Single(element => element.Id == chart.Id).ReadChart().SourceRevision);

        static Guid chartSlideId(PresentEditor editor, PresentElement chart) =>
            editor.Document.Slides.Single(slide => slide.Elements.Any(element => element.Id == chart.Id)).Id;
    }


    private sealed class FakeExportRepository(params PresentDocument[] documents) : IPresentRepository
    {
        private readonly List<PresentDocument> _documents = [.. documents];
        public Task<IReadOnlyList<PresentDocumentSummary>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PresentDocumentSummary>>(
                _documents.Select(value => new PresentDocumentSummary(value.Id, value.Title, value.UpdatedAt, value.Version, value.Slides.Count, false)).ToArray());
        public Task<PresentDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken) =>
            Task.FromResult(_documents.FirstOrDefault(value => value.Id == documentId));
        public Task<PresentSaveResult> SaveAsync(PresentDocument document, string reason, CancellationToken cancellationToken)
        {
            var index = _documents.FindIndex(value => value.Id == document.Id);
            if (index < 0) _documents.Add(document); else _documents[index] = document;
            document.Version++;
            return Task.FromResult(new PresentSaveResult(document.Id, document.Version, DateTimeOffset.UtcNow, "current.json", "previous.json"));
        }
        public Task DeleteAsync(Guid documentId, CancellationToken cancellationToken)
        {
            _documents.RemoveAll(value => value.Id == documentId);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingPresentExporter : IPresentExportService
    {
        public PresentDocument? LastExported { get; private set; }
        public IReadOnlyList<string> ExportExtensions { get; } = [".9to1p"];
        public Task<string> ExportAsync(PresentDocument document, string destinationPath, CancellationToken cancellationToken)
        {
            LastExported = document;
            return Task.FromResult(destinationPath);
        }
    }

    [AvaloniaFact]
    public async Task Export_scope_and_notes_policy_apply_to_snapshot_only()
    {
        var document = TwoSlideDeck();
        var exporter = new CapturingPresentExporter();
        using var page = new PresentPage(new Haven.Desktop.Events.HavenEventBus(),
            new FakeExportRepository(document), exporter);
        await page.InitializeAsync();
        var window = new Window { Width = 1400, Height = 900, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            var firstSlideId = document.Slides[0].Id;
            Assert.True(await page.ExportToPathAsync(
                Path.Combine(Path.GetTempPath(), "present-scope-" + Guid.NewGuid().ToString("N") + ".9to1p"),
                default, [firstSlideId], includeNotes: false));
            Assert.NotNull(exporter.LastExported);
            Assert.Single(exporter.LastExported!.Slides);
            Assert.Equal(firstSlideId, exporter.LastExported.Slides[0].Id);
            Assert.Equal(string.Empty, exporter.LastExported.Slides[0].SpeakerNotes);
            // The live document is untouched: both slides and notes remain.
            Assert.Equal(2, page.Document!.Slides.Count);
            Assert.Equal("Explain the evidence slowly", page.Document.Slides[0].SpeakerNotes);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }


    [AvaloniaFact]
    public async Task Present_page_renders_local_image_asset_without_manual_source_wiring()
    {
        var imagePath = Path.Combine(Path.GetTempPath(), $"present-image-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(imagePath, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8Xw8AAwMCAO+ip1sAAAAASUVORK5CYII="));
        try
        {
            var document = TwoSlideDeck();
            new PresentEditor(document).AddImage(document.Slides[0].Id, imagePath, "Probe");
            using var page = new PresentPage(new Haven.Desktop.Events.HavenEventBus(),
                new FakeExportRepository(document), new CapturingPresentExporter());
            await page.InitializeAsync();
            var window = new Window { Width = 1400, Height = 900, Content = page };
            try
            {
                window.Show();
                window.UpdateLayout();
                var commands = new HavenSceneRenderer().Render(page.SceneRoot);
                Assert.Contains(commands, command => command is HavenImageCommand);
            }
            finally
            {
                window.Content = null;
                window.Close();
            }
        }
        finally { File.Delete(imagePath); }
    }

    [Fact]
    public void Custom_slide_size_scales_or_keeps_object_inches()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var element = editor.SelectedSlide.Elements.First();
        var oldWidth = document.SlideSize.WidthInches;
        var oldElementWidth = element.Width;
        Assert.True(editor.SetSlideSizeCustom(20, document.SlideSize.HeightInches, scaleContent: true));
        Assert.Equal(PresentSlideSizePreset.Custom, document.SlideSize.Preset);
        Assert.Equal(20, document.SlideSize.WidthInches, 3);
        Assert.Equal(oldElementWidth, editor.SelectedSlide.Elements.First().Width, 6);

        var kept = TwoSlideDeck();
        var keptEditor = new PresentEditor(kept);
        var keptElement = keptEditor.SelectedSlide.Elements.First();
        var keptFraction = keptElement.Width;
        Assert.True(keptEditor.SetSlideSizeCustom(20, kept.SlideSize.HeightInches, scaleContent: false));
        Assert.Equal(keptFraction * oldWidth / 20, keptEditor.SelectedSlide.Elements.First().Width, 6);
        Assert.False(keptEditor.SetSlideSizeCustom(0, 7.5, scaleContent: true));
    }

    [Fact]
    public void Personal_view_metadata_persists_without_undo_history()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        Assert.False(editor.CanUndo);
        editor.SetPersonalViewValue("view.rail", "0");
        editor.SetPersonalViewValue("view.zoom", "1.5");
        Assert.False(editor.CanUndo);
        var json = System.Text.Json.JsonSerializer.Serialize(document,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var restored = System.Text.Json.JsonSerializer.Deserialize<PresentDocument>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var restoredEditor = new PresentEditor(restored);
        Assert.Equal("0", restoredEditor.GetPersonalViewValue("view.rail"));
        Assert.Equal("1.5", restoredEditor.GetPersonalViewValue("view.zoom"));
    }

    [Fact]
    public void Canvas_group_enter_breadcrumb_and_escape_exit()
    {
        var document = TwoSlideDeck();
        var slide = document.Slides[0];
        var child = slide.GetOrCreateBodyText();
        child.Text = "Grouped child";
        var second = new PresentElement
        {
            Kind = PresentElementKind.Text, Text = "Second", X = .1, Y = .6, Width = .5, Height = .2
        };
        slide.Elements.Add(second);
        var group = PresentElement.CreateGroup([child, second]);
        slide.Elements.Add(group);
        document.Normalize();
        var canvas = new PresentSlideCanvas();
        canvas.SetSlide(document, slide, [group.Id]);
        string? breadcrumb = null;
        canvas.GroupEnteredChanged += text => breadcrumb = text;
        Assert.True(canvas.KeyDown(HavenKey.Enter, new HavenInputModifiers()));
        Assert.Equal(group.Id, canvas.EnteredGroupId);
        Assert.Contains("Group", breadcrumb!, StringComparison.Ordinal);
        Assert.True(canvas.KeyDown(HavenKey.Escape, new HavenInputModifiers()));
        Assert.Null(canvas.EnteredGroupId);
        Assert.Equal("Slide", breadcrumb);
    }


    [Fact]
    public void Editor_connector_endpoints_follow_targets_and_survive_target_deletion()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var slide = editor.SelectedSlide;
        var first = editor.AddText(slide.Id, "Left");
        var second = editor.AddText(slide.Id, "Right");
        editor.SelectElements([second.Id]);
        editor.MoveSelection(.2, 0);
        var connector = editor.AddConnector(slide.Id, first.Id, second.Id);
        Assert.Equal(PresentElementKind.Connector, connector.Kind);
        Assert.Equal(first.Id, connector.ConnectorFromId);
        Assert.Equal(second.Id, connector.ConnectorToId);
        // Deleting a target leaves the connector unresolved, not retargeted.
        editor.SelectElements([second.Id]);
        Assert.True(editor.RemoveSelectedElements());
        var surviving = editor.SelectedSlide.Elements.Single(element => element.Id == connector.Id);
        Assert.Equal(second.Id, surviving.ConnectorToId);
        Assert.True(surviving.ConnectorToX > 0);
    }


    [Fact]
    public void Editor_autofit_toggle_is_undoable_state()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var element = editor.SelectedSlide.Elements.First();
        Assert.True(editor.SetAutoFit(editor.SelectedSlide.Id, element.Id, true));
        Assert.True(element.AutoFit);
        Assert.True(editor.Undo());
        Assert.False(editor.SelectedSlide.Elements.Single(item => item.Id == element.Id).AutoFit);
    }

    [AvaloniaFact]
    public void Canvas_draws_overflow_badge_for_clipped_text()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        var slide = document.Slides[0];
        var body = slide.GetOrCreateBodyText();
        body.Text = string.Join(" ", Enumerable.Repeat("overflow words here", 30));
        body.Height = .06;
        document.Normalize();
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        scene.SetPhase2Document(document, 0, [], true, true);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            var texts = new HavenSceneRenderer().Render(scene.Root).OfType<HavenTextCommand>()
                .Select(command => command.Layout.Text).ToArray();
            Assert.Contains("!", texts);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }


    [AvaloniaFact]
    public async Task Presenter_live_ink_saves_strokes_to_slide_as_editable_shapes()
    {
        var document = TwoSlideDeck();
        var exporter = new CapturingPresentExporter();
        using var page = new PresentPage(new Haven.Desktop.Events.HavenEventBus(),
            new FakeExportRepository(document), exporter);
        await page.InitializeAsync();
        var window = new Window { Width = 1400, Height = 900, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            Invoke(page.Route.PresentButton);
            window.UpdateLayout();
            Assert.Equal(HavenVisibility.Visible,
                page.Route.PresenterHost.GetValue(HavenProperties.Visibility));
            Invoke(page.Route.PresenterInkButton);
            Assert.True(page.Route.PresenterInkActive);
            var canvas = page.Route.PresenterCanvas;
            var paper = canvas.PaperBounds;
            Assert.True(paper.Width >= 1 && paper.Height >= .5, $"Paper {paper.Width}x{paper.Height}");
            HavenPointerInput Point(double fx, double fy) =>
                new(new HavenPoint(paper.X + paper.Width * fx, paper.Y + paper.Height * fy),
                    new HavenPoint(paper.X + paper.Width * fx, paper.Y + paper.Height * fy), HavenPointerKind.Mouse);
            Assert.True(canvas.PointerPressed(Point(.35, .4)));
            Assert.True(canvas.PointerMoved(Point(.5, .5)));
            Assert.True(canvas.PointerMoved(Point(.65, .45)));
            Assert.True(canvas.PointerReleased(Point(.65, .45)));
            var slideId = document.Slides[0].Id;
            Assert.Single(canvas.SessionInkFor(slideId));
            var before = document.Slides[0].Elements.Count(element => element.Kind == PresentElementKind.Shape);
            var saveInk = Assert.Single(page.SceneRoot.DescendantsAndSelf().OfType<HavenButton>(),
                button => button.Name == "Present.Playback.SaveInk");
            Invoke(saveInk);
            var shapes = document.Slides[0].Elements.Where(element => element.Kind == PresentElementKind.Shape).ToArray();
            Assert.Equal(before + 1, shapes.Length);
            Assert.NotNull(shapes[^1].VectorShape);
            Assert.Empty(canvas.SessionInkFor(slideId));
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }


    [AvaloniaFact]
    public async Task Narrow_window_moves_rail_and_inspector_to_stage_overlays_and_back()
    {
        var document = TwoSlideDeck();
        using var page = new PresentPage(new Haven.Desktop.Events.HavenEventBus(),
            new FakeExportRepository(document), new CapturingPresentExporter());
        await page.InitializeAsync();
        var window = new Window { Width = 1400, Height = 900, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Same(page.Route.WorkspaceHost, page.Route.SlideRail.Parent);

            window.Width = 600;
            window.UpdateLayout();
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => window.UpdateLayout(), Avalonia.Threading.DispatcherPriority.Background);
            Assert.Same(page.Route.CanvasOverlay, page.Route.SlideRail.Parent);
            Assert.Same(page.Route.CanvasOverlay, page.Route.InspectorPane.Parent);

            window.Width = 1400;
            window.UpdateLayout();
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => window.UpdateLayout(), Avalonia.Threading.DispatcherPriority.Background);
            Assert.Same(page.Route.WorkspaceHost, page.Route.SlideRail.Parent);
            Assert.Same(page.Route.WorkspaceHost, page.Route.InspectorPane.Parent);
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }


    [Fact]
    public void Text_range_style_splits_and_merges_runs()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var element = editor.SelectedSlide.GetOrCreateBodyText();
        element.Text = "Hello brave world";
        editor.SelectElements([element.Id]);
        var bold = new PresentTextStyle { Bold = true, FontSizePoints = element.TextStyle.FontSizePoints };
        Assert.True(editor.SetTextRangeStyle(editor.SelectedSlide.Id, element.Id, 6, 5, bold));
        var runs = editor.SelectedSlide.Elements.Single(item => item.Id == element.Id).TextRuns;
        Assert.Equal(3, runs.Count);
        Assert.Equal("Hello ", runs[0].Text);
        Assert.Equal("brave", runs[1].Text);
        Assert.True(runs[1].Style.Bold);
        Assert.False(runs[0].Style.Bold);
        Assert.Equal("Hello brave world", string.Concat(runs.Select(run => run.Text)));
        // Clearing the bold range merges back to one run.
        var plain = new PresentTextStyle { FontSizePoints = element.TextStyle.FontSizePoints };
        Assert.True(editor.SetTextRangeStyle(editor.SelectedSlide.Id, element.Id, 6, 5, plain));
        Assert.Single(editor.SelectedSlide.Elements.Single(item => item.Id == element.Id).TextRuns);
        Assert.True(editor.ClearTextRangeStyles(editor.SelectedSlide.Id, element.Id));
        Assert.Empty(editor.SelectedSlide.Elements.Single(item => item.Id == element.Id).TextRuns);
    }

    [AvaloniaFact]
    public void Canvas_renders_multiple_runs_for_range_styled_text()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        var element = document.Slides[0].GetOrCreateBodyText();
        element.Text = "Hello brave world";
        var editor = new PresentEditor(document);
        editor.SetTextRangeStyle(document.Slides[0].Id, element.Id, 6, 5,
            new PresentTextStyle { Bold = true, FontSizePoints = element.TextStyle.FontSizePoints });
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        scene.SetPhase2Document(document, 0, [], true, true);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            var commands = new HavenSceneRenderer().Render(scene.Root).OfType<HavenTextCommand>().ToArray();
            Assert.Contains(commands, command => command.Layout.Paragraph is not null
                && command.Layout.Paragraph.Runs.Count == 3
                && command.Layout.Paragraph.Runs.Any(run => run.FontWeight == 700));
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }


    [Fact]
    public void Equation_bridge_inserts_shared_object_and_clone_remints_identity()
    {
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var block = new NotesBlock
        {
            Id = Guid.NewGuid(), Kind = NotesBlockKind.Equation, StyleId = string.Empty,
            PlainText = "x^2 + y^2 = z^2",
            Equation = new NotesEquationData { Source = "x^2 + y^2 = z^2", AccessibleAlternative = "x squared plus y squared" }
        };
        var bundle = System.Text.Json.JsonSerializer.SerializeToElement(HomeEquationObjectHandler.Project(block));
        var bridge = new PresentHomeEquationBridge();
        var support = bridge.GetSupport(bundle);
        Assert.True(support.Compatible && support.CanRender);
        var result = editor.TryInsertSharedObject(editor.SelectedSlide.Id, bundle, bridge);
        Assert.True(result.Inserted, result.Message);
        var element = editor.SelectedSlide.Elements.Single(item => item.Id == result.ElementId);
        Assert.Equal(PresentElementKind.SharedObject, element.Kind);
        var clone = bridge.CloneForPaste(element.SharedProductivityBundle!.Value);
        Assert.NotEqual(element.Id, clone.ObjectId);
        Assert.True(editor.Undo());
        Assert.DoesNotContain(editor.SelectedSlide.Elements, item => item.Id == result.ElementId);
    }

    [AvaloniaFact]
    public void Canvas_shows_equation_source_when_no_renderer_image()
    {
        var scene = new PresentHavenScene();
        var document = TwoSlideDeck();
        var editor = new PresentEditor(document);
        var block = new NotesBlock
        {
            Id = Guid.NewGuid(), Kind = NotesBlockKind.Equation, StyleId = string.Empty,
            PlainText = "E = mc^2",
            Equation = new NotesEquationData { Source = "E = mc^2" }
        };
        var bundle = System.Text.Json.JsonSerializer.SerializeToElement(HomeEquationObjectHandler.Project(block));
        var result = editor.TryInsertSharedObject(document.Slides[0].Id, bundle, new PresentHomeEquationBridge());
        Assert.True(result.Inserted, result.Message);
        scene.SetDocument(document, 0, 1, 0);
        scene.SetWorkspaceDocument(document, 0);
        scene.SetPhase2Document(document, 0, [], true, true);
        var host = new HavenSceneControl { Root = scene.Root };
        var window = new Window { Width = 1400, Height = 900, Content = host };
        window.Show();
        try
        {
            window.UpdateLayout();
            var texts = new HavenSceneRenderer().Render(scene.Root).OfType<HavenTextCommand>()
                .Select(command => command.Layout.Text).ToArray();
            Assert.Contains(texts, text => text.Contains("E = mc^2", StringComparison.Ordinal));
        }
        finally
        {
            window.Content = null;
            window.Close();
        }
    }

    private static void Invoke(HavenButton button)
    {
        var input = new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None);
        Assert.True(button.KeyDown(input), button.Name);
        Assert.True(button.KeyUp(input), button.Name);
    }
}
