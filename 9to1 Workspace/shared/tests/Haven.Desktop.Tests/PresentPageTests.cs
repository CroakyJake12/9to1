using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.VisualTree;
using Haven.Infrastructure;
using System.IO.Compression;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.Views.Pages.Present;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Tests;

public sealed class PresentPageTests
{
    [AvaloniaFact]
    public void Present_scene_uses_haven_inputs_and_reports_preserved_rich_content()
    {
        using var scene = new PresentHavenScene();
        var document = PresentDocument.Create("Coursework deck");
        document.Slides[0].Title = "Evidence";
        document.Slides[0].GetOrCreateBodyText().Text = "Main point";
        document.Slides[0].Elements.Add(new PresentElement
        {
            Kind = PresentElementKind.GenUi, Order = 1, AlternativeText = "Interactive chart", GenUiMarkup = "<Chart />"
        });

        scene.SetDocument(document, 0, 1, 0);

        Assert.Equal("Coursework deck", scene.DeckTitleInput.Text);
        Assert.Equal("Evidence", scene.SlideTitleInput.Text);
        Assert.Equal("Main point", scene.BodyInput.Text);
        Assert.Equal("2 objects on this slide", scene.RichContentText.Content);
        Assert.Contains(document.Slides[0].Elements, item => item.Kind == PresentElementKind.GenUi &&
            item.GenUiMarkup == "<Chart />" && item.AlternativeText == "Interactive chart");
        Assert.Equal(HavenAccessibleRole.Input, scene.DeckTitleInput.Accessibility.Role);
        Assert.Equal(HavenAccessibleRole.Input, scene.SlideTitleInput.Accessibility.Role);
        Assert.Equal(HavenAccessibleRole.Input, scene.BodyInput.Accessibility.Role);
        Assert.DoesNotContain(scene.Root.DescendantsAndSelf(), element => element is Video or Web);
    }

    [AvaloniaFact]
    public async Task Present_page_edits_slide_actions_saves_and_exports_real_state()
    {
        var document = PresentDocument.Create("Initial deck");
        var preserved = new PresentElement { Kind = PresentElementKind.GenUi, Order = 1, AlternativeText = "Chart", GenUiMarkup = "<Chart />" };
        document.Slides[0].Elements.Add(preserved);
        var repository = new FakePresentRepository(document);
        var exporter = new FakePresentExporter();
        using var page = new PresentPage(new HavenEventBus(), repository, exporter);
        await page.InitializeAsync();
        var window = new Window { Width = 1200, Height = 850, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            var router = new HavenInputRouter(page.SceneRoot);
            Assert.Same(page.SceneRoot, page.SceneHost.Root);
            Assert.True(page.SceneHost.Children.Count > 0);

            page.Route.DeckTitleInput.Text = "Results deck";
            page.Route.SlideTitleInput.Text = "Opening result";
            page.Route.BodyInput.Text = "Key finding";
            page.Route.NotesInput.Text = "Explain the evidence";
            Assert.True(page.IsDirty);
            Assert.Equal("Key finding", page.Document!.Slides[0].GetOrCreateBodyText().Text);

            ActivateKey(page.Route.AddSlideButton);
            Assert.Equal(2, page.Document.Slides.Count);
            Assert.Equal("Slide 2", page.Route.SlideTitleInput.Text);
            page.Route.SlideTitleInput.Text = "Temporary second slide";
            ActivateKey(page.Route.DeleteSlideButton);
            Assert.Single(page.Document.Slides);
            Assert.Same(preserved, page.Document.Slides[0].Elements[1]);

            Assert.True(await page.SaveAsync("Focused test"));
            Assert.False(page.IsDirty);
            Assert.Equal(1, repository.SaveCalls);
            Assert.Equal("Results deck", repository.LastSaved?.Title);
            Assert.Equal("Opening result", repository.LastSaved?.Slides[0].Title);
            Assert.Equal("Explain the evidence", repository.LastSaved?.Slides[0].SpeakerNotes);

            var folder = Directory.CreateTempSubdirectory("present-export-");
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(75));
                var destination = Path.Combine(folder.FullName, "reviewed.pptx");
                var export = page.ExportToPathAsync(destination, deadline.Token);
                if (OfficeLayoutSession.Supported)
                    await ConfirmPptxReviewAsync(window, export, destination, deadline.Token);
                Assert.True(await export.WaitAsync(deadline.Token), page.Route.StatusText.Content);
                Assert.NotSame(page.Document, exporter.LastDocument);
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(page.Document),
                    System.Text.Json.JsonSerializer.Serialize(exporter.LastDocument));
                using var archive = ZipFile.OpenRead(destination);
                using var reader = new StreamReader(archive.GetEntry("ppt/slides/slide1.xml")!.Open());
                Assert.Contains("Key finding", await reader.ReadToEndAsync(deadline.Token));
            }
            finally { folder.Delete(true); }
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Present_canvas_renders_native_cubic_shape_and_drag_is_undoable()
    {
        var document = PresentDocument.Create("Canvas deck");
        var repository = new FakePresentRepository(document);
        using var page = new PresentPage(new HavenEventBus(), repository, new FakePresentExporter());
        await page.InitializeAsync();
        var window = new Window { Width = 1200, Height = 900, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            var router = new HavenInputRouter(page.SceneRoot);
            page.Route.SetInspectorVisible(true);
            window.UpdateLayout();
            var addShape = page.SceneRoot.DescendantsAndSelf().First(element => element.Name == "Present.Object.AddShape");
            Click(router, addShape);
            page.Route.SetInspectorVisible(false);
            window.UpdateLayout();

            var shape = Assert.Single(page.Editor!.SelectedElements);
            Assert.Equal(PresentElementKind.Shape, shape.Kind);
            Assert.Equal("custom-vector", shape.ShapeType);
            Assert.NotNull(shape.VectorShape);

            var commands = new HavenSceneRenderer().Render(page.SceneRoot);
            var geometry = commands.OfType<Haven.Desktop.Views.Pages.Work.WorkVectorCommand>().Last(command =>
                command.Shape.Paths.SelectMany(path => path.Subpaths).SelectMany(path => path.Nodes)
                    .Any(node => node.IncomingSegment == DocumentVectorSegmentKind.Cubic &&
                        node.Control1 is not null && node.Control2 is not null));
            var beforeX = shape.X;
            var shapeId = shape.Id;
            // Drawing commands inside the paper transform use document pixels.
            // The input router takes coordinates in the mounted scene.
            var canvas = page.Route.SlideCanvas;
            HavenPoint ToScene(double x, double y)
            {
                var paper = canvas.PaperBounds;
                return new(canvas.Bounds.X + paper.X + x * paper.Width / (document.SlideSize.WidthInches * 96),
                    canvas.Bounds.Y + paper.Y + y * paper.Height / (document.SlideSize.HeightInches * 96));
            }
            var start = ToScene(geometry.Rect.X + geometry.Rect.Width / 2, geometry.Rect.Y + geometry.Rect.Height / 2);
            var end = new HavenPoint(start.X + 32, start.Y + 18);

            Assert.Same(canvas, router.HitTest(start));
            router.PointerPressed(start);
            router.PointerMoved(end);
            Assert.True(router.PointerReleased(end));
            var moved = page.Editor.Document.Slides[0].Elements.Single(element => element.Id == shapeId);
            Assert.True(moved.X > beforeX);

            Assert.True(page.Editor.Undo());
            var restored = page.Editor.Document.Slides[0].Elements.Single(element => element.Id == shapeId);
            Assert.Equal(beforeX, restored.X, 8);

            window.UpdateLayout();
            var editPoints = page.SceneRoot.DescendantsAndSelf().Single(element => element.Name == "Present.Context.Shape.EditPoints");
            Click(router, editPoints);
            window.UpdateLayout();
            Assert.Equal(shapeId, canvas.VectorPointEditingElementId);
            var restoredVector = restored.VectorShape!;
            var nodeBefore = restoredVector.Paths[0].Subpaths[0].Nodes[0];
            var handleCommands = new HavenSceneRenderer().Render(page.SceneRoot)
                .OfType<HavenEllipseCommand>()
                .Where(command => Math.Abs(command.Rect.Width - 8) < .001 && Math.Abs(command.Rect.Height - 8) < .001)
                .ToArray();
            Assert.NotEmpty(handleCommands);
            var nodeHandle = handleCommands[0];
            var nodeStart = ToScene(nodeHandle.Rect.X + 4, nodeHandle.Rect.Y + 4);
            Assert.Same(canvas, router.HitTest(nodeStart));
            var nodeEnd = new HavenPoint(nodeStart.X + 18, nodeStart.Y + 12);
            router.PointerPressed(nodeStart);
            router.PointerMoved(nodeEnd);
            Assert.True(router.PointerReleased(nodeEnd));

            var nodeMoved = page.Editor.Document.Slides[0].Elements.Single(element => element.Id == shapeId)
                .VectorShape!.Paths[0].Subpaths[0].Nodes[0];
            Assert.NotEqual(nodeBefore.X, nodeMoved.X);
            Assert.True(page.Editor.Undo());
            var nodeRestored = page.Editor.Document.Slides[0].Elements.Single(element => element.Id == shapeId)
                .VectorShape!.Paths[0].Subpaths[0].Nodes[0];
            Assert.Equal(nodeBefore.X, nodeRestored.X, 8);
            Assert.Equal(nodeBefore.Y, nodeRestored.Y, 8);
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Present_page_creates_first_deck_and_saves_dirty_state_on_detach()
    {
        var repository = new FakePresentRepository();
        using var page = new PresentPage(new HavenEventBus(), repository, new FakePresentExporter());
        await page.InitializeAsync();
        Assert.NotNull(page.Document);
        Assert.Equal(1, repository.SaveCalls);
        var window = new Window { Width = 1000, Height = 760, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            page.Route.DeckTitleInput.Text = "Persist before leaving";
            page.Route.BodyInput.Text = "Saved content";
            Assert.True(page.IsDirty);
            window.Content = null; await Task.Yield();
            Assert.False(page.IsDirty);
            Assert.Equal(2, repository.SaveCalls);
            Assert.Equal("Persist before leaving", repository.LastSaved?.Title);
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Present_page_keeps_dirty_state_when_save_fails()
    {
        var document = PresentDocument.Create("Failure test");
        var repository = new FakePresentRepository(document) { FailSaves = true };
        using var page = new PresentPage(new HavenEventBus(), repository, new FakePresentExporter());
        await page.InitializeAsync();
        page.Route.DeckTitleInput.Text = "Unsaved edit";

        var saved = await page.SaveAsync("Expected failure");

        Assert.False(saved); Assert.True(page.IsDirty);
        Assert.Equal("Unsaved edit", page.Document?.Title);
        Assert.Contains("Couldn’t save", page.Route.StatusText.Content, StringComparison.Ordinal);
        Assert.Equal(0, repository.SaveCalls);
    }

    [AvaloniaFact]
    public async Task Present_thumbnail_navigator_stays_retained_and_scrolls_a_50_slide_deck()
    {
        var document = PresentDocument.Create("Stress deck");
        for (var index = 1; index < 50; index++)
        {
            var slide = PresentSlide.Create(index);
            slide.Title = $"Slide {index + 1}";
            slide.GetOrCreateBodyText().Text = $"Body {index + 1}";
            document.Slides.Add(slide);
        }
        document.Normalize();

        using var page = new PresentPage(new HavenEventBus(), new FakePresentRepository(document), new FakePresentExporter());
        await page.InitializeAsync();
        var window = new Window { Width = 1400, Height = 900, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            var navigator = page.Route.SlideNavigator;
            Assert.Equal(50, navigator.SlideCount);
            Assert.Empty(navigator.Children);
            Assert.True(navigator.Bounds.Height > 200);

            var before = navigator.ScrollOffset;
            // The backend converts native wheel units to logical pixels before this API.
            Assert.True(navigator.PointerWheel(new HavenPoint(navigator.Bounds.Width / 2, navigator.Bounds.Height / 2), 0, 192));
            Assert.True(navigator.ScrollOffset > before);
            Assert.Empty(navigator.Children);
        }
        finally { window.Content = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Present_thumbnail_click_and_drag_reorder_are_direct_and_undoable()
    {
        var document = PresentDocument.Create("Reorder deck");
        for (var index = 1; index < 6; index++)
        {
            var slide = PresentSlide.Create(index);
            slide.Title = $"Slide {index + 1}";
            document.Slides.Add(slide);
        }
        document.Normalize();
        var originalFirstId = document.Slides[0].Id;
        var secondId = document.Slides[1].Id;

        using var page = new PresentPage(new HavenEventBus(), new FakePresentRepository(document), new FakePresentExporter());
        await page.InitializeAsync();
        var window = new Window { Width = 1400, Height = 900, Content = page };
        try
        {
            window.Show(); window.UpdateLayout();
            var navigator = page.Route.SlideNavigator;
            var itemWidth = Math.Max(40, navigator.Bounds.Width - 20);
            var stride = itemWidth * 9d / 16d + 22 + 12;

            var second = new HavenPoint(navigator.Bounds.Width / 2, 8 + stride + 20);
            Assert.True(navigator.PointerPressed(new HavenPointerInput(second, second, HavenPointerKind.Mouse)));
            Assert.True(navigator.PointerReleased(new HavenPointerInput(second, second, HavenPointerKind.Mouse)));
            Assert.Equal(secondId, page.Editor!.Selection.SlideId);

            var start = new HavenPoint(navigator.Bounds.Width / 2, 28);
            var end = new HavenPoint(navigator.Bounds.Width / 2, 8 + stride * 3 + 20);
            Assert.True(navigator.PointerPressed(new HavenPointerInput(start, start, HavenPointerKind.Mouse)));
            Assert.True(navigator.PointerMoved(new HavenPointerInput(end, end, HavenPointerKind.Mouse)));
            Assert.True(navigator.PointerReleased(new HavenPointerInput(end, end, HavenPointerKind.Mouse)));

            Assert.Equal(originalFirstId, page.Document!.Slides[3].Id);
            Assert.True(page.Editor.CanUndo);
            Assert.True(page.Editor.Undo());
            Assert.Equal(originalFirstId, page.Document!.Slides[0].Id);
        }
        finally { window.Content = null; window.Close(); }
    }

    private static void ActivateKey(Haven.UI.Components.Button button)
    {
        Assert.True(button.KeyDown(new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None)));
        Assert.True(button.KeyUp(new HavenKeyInput(HavenKey.Enter, HavenKeyModifiers.None)));
    }

    private static void Click(HavenInputRouter router, HavenElement element)
    {
        var point = new HavenPoint(
            element.Bounds.X + element.Bounds.Width / 2,
            element.Bounds.Y + element.Bounds.Height / 2);
        var hit = router.HitTest(point);
        Assert.True(ReferenceEquals(element, hit), $"Expected pointer hit {element.Name}, but hit {hit?.Name ?? "<none>"}. Target bounds: {element.Bounds}. Parent {element.Parent?.Name} bounds: {element.Parent?.Bounds}. Hit bounds: {hit?.Bounds}.");
        router.PointerPressed(point);
        Assert.True(router.PointerReleased(point));
    }

    private sealed class FakePresentRepository(params PresentDocument[] documents) : IPresentRepository
    {
        private readonly List<PresentDocument> _documents = [.. documents];
        public int SaveCalls { get; private set; }
        public PresentDocument? LastSaved { get; private set; }
        public bool FailSaves { get; set; }

        public Task<IReadOnlyList<PresentDocumentSummary>> ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<PresentDocumentSummary> result = _documents
                .OrderByDescending(x => x.UpdatedAt)
                .Select(x => new PresentDocumentSummary(x.Id, x.Title, x.UpdatedAt, x.Version, x.Slides.Count, x.Recovery.RecoveredFromBackup))
                .ToArray();
            return Task.FromResult(result);
        }
        public Task<PresentDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_documents.FirstOrDefault(x => x.Id == documentId));
        }
        public Task<PresentSaveResult> SaveAsync(PresentDocument document, string reason, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailSaves) throw new IOException("Synthetic save failure");
            SaveCalls++; document.Normalize(); document.Version++; LastSaved = document;
            var index = _documents.FindIndex(x => x.Id == document.Id);
            if (index < 0) _documents.Add(document); else _documents[index] = document;
            var root = Path.Combine(Path.GetTempPath(), "present-fake");
            return Task.FromResult(new PresentSaveResult(document.Id, document.Version, DateTimeOffset.UtcNow, Path.Combine(root, "current.json"), Path.Combine(root, "previous.json")));
        }
        public Task DeleteAsync(Guid documentId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); _documents.RemoveAll(x => x.Id == documentId); return Task.CompletedTask;
        }
    }

    // Follow the same review and commit boundary as the desktop user. A failure
    // cannot strand the test in an unanswered retry or overwrite a prior export.
    internal static async Task ConfirmPptxReviewAsync(Window owner, Task<bool> export, string destination, CancellationToken token)
    {
        Assert.True(OfficeLayoutSession.Available, "Stage the verified Office package and fonts for desktop tests.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        while (!export.IsCompleted)
        {
            owner.UpdateLayout();
            var review = owner.OwnedWindows.SingleOrDefault(window => window.Title == "Export from Present");
            if (review is not null)
            {
                review.UpdateLayout();
                var buttons = review.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                    .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled).ToArray();
                Assert.False(File.Exists(destination));
                if (buttons.Any(button => AutomationProperties.GetName(button) == "Retry file review"))
                {
                    var error = string.Join(" ", TranscriptControls.Text(review));
                    review.Close();
                    Assert.Fail("Office could not render the presentation. " + error);
                }
                if (buttons.SingleOrDefault(button => AutomationProperties.GetName(button) == "Export PPTX") is { } accept)
                {
                    Assert.Contains(review.GetVisualDescendants().OfType<Avalonia.Controls.Image>(),
                        image => image.IsEffectivelyVisible && image.Source is not null);
                    TranscriptControls.Press(accept);
                    return;
                }
            }
            await Task.Delay(20, deadline.Token);
        }
        Assert.Fail("Export finished without reviewing the presentation.");
    }

    private sealed class FakePresentExporter : IPresentExportService
    {
        public IReadOnlyList<string> ExportExtensions { get; } = [".pptx"];
        public string? LastPath { get; private set; }
        public PresentDocument? LastDocument { get; private set; }
        public Task<string> ExportAsync(PresentDocument document, string destinationPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastDocument = document;
            LastPath = destinationPath;
            return new PresentPptxExportService().ExportAsync(document, destinationPath, cancellationToken);
        }
    }
}
