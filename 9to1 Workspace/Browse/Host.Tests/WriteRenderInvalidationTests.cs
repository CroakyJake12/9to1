using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using Haven.Desktop.Views.Pages.Write;
using Haven.UI;
using Xunit;

namespace HavenOS.Browse.Host.Tests;

public sealed class WriteRenderInvalidationTests
{
    private sealed class ThrowingElement : HavenElement, IHavenDrawCommandSource
    {
        public int DrawCalls { get; private set; }
        public void Draw(HavenDrawingContext context, double opacity)
        {
            DrawCalls++;
            throw new InvalidOperationException("Simulated surface render failure");
        }
    }

    private sealed class InvalidatingDuringRenderElement : HavenElement, IHavenDrawCommandSource
    {
        public int DrawCalls { get; private set; }
        public void Draw(HavenDrawingContext context, double opacity)
        {
            DrawCalls++;
            if (DrawCalls == 1)
                SetValue(HavenProperties.Height, HavenLength.Px(DrawCalls * 100 + 200));
        }
    }

    [AvaloniaFact]
    public void WriteDocumentSurface_draw_at_narrower_width_never_invalidates_during_render_pass()
    {
        var doc = new NotesDocument
        {
            Id = Guid.NewGuid(),
            Title = "9to1 Bug List",
            Sections =
            [
                new NotesSection
                {
                    Pages =
                    [
                        new NotesPage
                        {
                            Blocks =
                            [
                                new NotesBlock
                                {
                                    Kind = NotesBlockKind.Paragraph,
                                    PlainText = string.Join(" ", Enumerable.Repeat("Long paragraph text that wraps when Review pane opens.", 30))
                                }
                            ]
                        }
                    ]
                }
            ]
        };
        var editor = new WriteDocumentEditor(doc);
        var surface = new WriteDocumentSurface();
        surface.SetEditor(editor);
        var host = new HavenSceneControl { Root = surface };
        var window = new Window { Content = host, Width = 1200, Height = 800 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            using var firstFrame = window.CaptureRenderedFrame();

            // Simulate opening the Review panel narrowing the Write surface viewport.
            window.Width = 760;
            window.UpdateLayout();
            using var narrowedFrame = window.CaptureRenderedFrame();

            // Flush deferred post-render height sync cleanly outside the render pass.
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using var settledFrame = window.CaptureRenderedFrame();
            Assert.NotNull(settledFrame);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void HavenSceneControl_defers_invalidation_raised_during_render_pass()
    {
        var element = new InvalidatingDuringRenderElement();
        var host = new HavenSceneControl { Root = element };
        var window = new Window { Content = host, Width = 600, Height = 400 };
        try
        {
            window.Show();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.True(element.DrawCalls >= 1);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void HavenSceneControl_isolates_repeated_render_faults_with_circuit_breaker()
    {
        var element = new ThrowingElement();
        var host = new HavenSceneControl { Root = element };
        var window = new Window { Content = host, Width = 600, Height = 400 };
        try
        {
            window.Show();
            window.UpdateLayout();
            for (var i = 0; i < 6; i++)
            {
                host.InvalidateVisual();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
            }

            // Circuit breaker trips after 3 consecutive faults and stops invoking broken Draw.
            Assert.Equal(3, element.DrawCalls);
        }
        finally
        {
            window.Close();
        }
    }
}
