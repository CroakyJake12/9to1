using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Xunit;

namespace HavenOS.Apps.Canvas.NativeUI.Tests;

[Collection("Canvas native UI")]
public sealed class CanvasViewportRevisionTests
{
    [Fact]
    public async Task Render_refuses_revision_changed_during_final_readiness_check_and_can_refresh()
    {
        await using var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        await native.Dispatch<bool>(async () =>
        {
            var ct = CancellationToken.None;
            using var document = CanvasRnoteDocument.Create("Disposable viewport");
            var readiness = new HeldReadiness();
            var viewport = new CanvasNativeViewport(document, readiness);
            var window = new Window { Width = 900, Height = 600, Content = viewport };
            window.Show();
            try
            {
                Assert.True(await viewport.RefreshAsync(ct));
                window.UpdateLayout();
                var center = new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2);
                Assert.NotNull(viewport.ToDocumentPoint(center));
                readiness.HoldNextFinalCheck();
                var stale = viewport.RefreshAsync(ct);
                await readiness.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                Draw(document);
                readiness.Release.TrySetResult();
                Assert.False(await stale.WaitAsync(TimeSpan.FromSeconds(10), ct));
                Assert.Null(Assert.Single(viewport.GetVisualDescendants().OfType<Image>()).Source);
                Assert.Null(viewport.ToDocumentPoint(center));
                Assert.True(await viewport.RefreshAsync(ct));
                Assert.NotNull(viewport.ToDocumentPoint(center));
            }
            finally
            {
                readiness.Release.TrySetResult();
                await viewport.CloseAndDrainAsync();
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Input_cannot_map_coordinates_from_a_published_older_revision()
    {
        await using var native = HeadlessUnitTestSession.StartNew(typeof(CanvasInputTestApplication));
        await native.Dispatch<bool>(async () =>
        {
            var ct = CancellationToken.None;
            using var document = CanvasRnoteDocument.Create("Disposable viewport");
            var viewport = new CanvasNativeViewport(document, new HeldReadiness());
            var window = new Window { Width = 900, Height = 600, Content = viewport };
            window.Show();
            try
            {
                Assert.True(await viewport.RefreshAsync(ct));
                window.UpdateLayout();
                var center = new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2);
                Assert.NotNull(viewport.ToDocumentPoint(center));
                Draw(document);
                Assert.Null(viewport.ToDocumentPoint(center));
                Assert.True(await viewport.RefreshAsync(ct));
                Assert.NotNull(viewport.ToDocumentPoint(center));
            }
            finally
            {
                await viewport.CloseAndDrainAsync();
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    private static void Draw(CanvasRnoteDocument document)
        => document.DrawStroke([new(30, 30, 0.5), new(90, 90, 0.5)], document.Identity.RevisionId);

    private sealed class HeldReadiness : ICuiSceneReadiness
    {
        private int _checks;
        private int _holdAt = -1;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void HoldNextFinalCheck() => _holdAt = _checks + 2;
        public async ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken)
        {
            if (++_checks == _holdAt)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return new(CuiSceneAvailabilityState.Ready, "ready", "");
        }
    }
}
