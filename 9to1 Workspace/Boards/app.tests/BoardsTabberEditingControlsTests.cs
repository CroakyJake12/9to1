using System.Runtime.ExceptionServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Apps.Boards.Contract;
using Xunit;

namespace CakeOS.Apps.Boards.App.Tests;

// This is the retained rich Boards presentation and its actual local document owner.
// It does not qualify the default Home/Files Boards route or supply a Home grant.
[Collection(BoardSessionTestCollection.Name)]
public sealed class BoardsTabberEditingControlsTests
{
    [Theory]
    [InlineData("Move tab left", 0)]
    [InlineData("Move tab right", 2)]
    public Task Native_move_keeps_pane_identity_and_commits_pending_name_in_one_undo(
        string action, int destination) => Run(async rig =>
    {
        var original = await rig.CurrentAsync();
        var before = rig.Snapshot;
        var panes = rig.Tabs.Panes.ToArray();
        var selected = panes[1];
        var order = panes.Select(pane => pane.Id).ToList();
        order.RemoveAt(1); order.Insert(destination, selected.Id);
        const string caption = "Renamed by the same move";

        rig.TypeName(caption);
        Assert.Equal(before, rig.Snapshot);
        await rig.ClickActionAsync(action, () => rig.TabsOnUi().Panes.Select(pane => pane.Id).SequenceEqual(order));
        var changed = await rig.CurrentAsync();
        var tabs = rig.Tabber(changed);
        Assert.Equal(order, tabs.Panes.Select(pane => pane.Id));
        Assert.Equal(selected.Id, tabs.SelectedPaneId);
        Assert.Equal(caption, tabs.Panes.Single(pane => pane.Id == selected.Id).Title);
        AssertRetainedChildren(rig, original, changed, selected.Id, caption);

        var after = rig.Snapshot;
        await rig.UndoAsync();
        Assert.Equal(before, rig.Snapshot);
        Assert.False(rig.CanUndo);
        await rig.RedoAsync();
        Assert.Equal(after, rig.Snapshot);

        await rig.SaveAsync();
        var reopened = await rig.ReopenAsync();
        Assert.Equal(rig.DocumentId, reopened.DocumentId);
        Assert.Equal(order, rig.Tabber(reopened).Panes.Select(pane => pane.Id));
        Assert.Equal(selected.Id, rig.Tabber(reopened).SelectedPaneId);
        AssertRetainedChildren(rig, original, reopened, selected.Id, caption);
    });

    [Fact]
    public Task Native_duplicate_owns_fresh_independent_content_and_the_pending_name_is_one_undo() => Run(async rig =>
    {
        var original = await rig.CurrentAsync();
        var before = rig.Snapshot;
        var source = rig.Tabs.Panes[1];
        var oldPaneIds = rig.Tabs.Panes.Select(pane => pane.Id).ToArray();
        var oldPageIds = original.RichNotes!.Sections.Single().Pages.Select(page => page.Id).ToArray();
        const string caption = "Copied with its pending title";
        rig.TypeName(caption);
        Assert.Equal(before, rig.Snapshot);
        await rig.ClickActionAsync("Duplicate tab", () => rig.TabsOnUi().Panes.Count == 4);

        var duplicated = await rig.CurrentAsync();
        var tabs = rig.Tabber(duplicated);
        var copy = Assert.Single(tabs.Panes, pane => !oldPaneIds.Contains(pane.Id));
        Assert.Equal(new[] { oldPaneIds[0], source.Id, copy.Id, oldPaneIds[2] }, tabs.Panes.Select(pane => pane.Id));
        Assert.Equal(copy.Id, tabs.SelectedPaneId);
        Assert.Equal(caption, copy.Title);
        Assert.Equal(caption, tabs.Panes.Single(pane => pane.Id == source.Id).Title);
        Assert.DoesNotContain(copy.PageId, oldPageIds);
        AssertRetainedChildren(rig, original, duplicated, source.Id, caption);
        var originalPage = rig.Page(duplicated, source.PageId);
        var copyPage = rig.Page(duplicated, copy.PageId);
        Assert.NotEmpty(originalPage.Blocks[0].Runs);
        Assert.All(originalPage.Blocks[0].Runs, run =>
        {
            Assert.True(run.Bold); Assert.True(run.Italic); Assert.Equal("#FF325476", run.Foreground);
        });
        Assert.Equal(rig.ParentPageId, copyPage.ParentPageId);
        Assert.Equal(rig.TabberId, copyPage.TabberOwnerBlockId);
        Assert.Equal(HavenRichPageTypes.Native, copyPage.PageType);
        Assert.Equal(originalPage.Blocks.Count, copyPage.Blocks.Count);
        Assert.All(copyPage.Blocks, block => Assert.DoesNotContain(block.Id, originalPage.Blocks.Select(item => item.Id)));
        var normalizedCopy = JsonSerializer.Deserialize<HavenRichPage>(JsonSerializer.Serialize(copyPage))!;
        normalizedCopy.Id = originalPage.Id;
        for (var index = 0; index < normalizedCopy.Blocks.Count; index++)
            normalizedCopy.Blocks[index].Id = originalPage.Blocks[index].Id;
        Assert.Equal(JsonSerializer.Serialize(originalPage), JsonSerializer.Serialize(normalizedCopy));

        var after = rig.Snapshot;
        await rig.UndoAsync();
        Assert.Equal(before, rig.Snapshot);
        Assert.False(rig.CanUndo);
        await rig.RedoAsync();
        Assert.Equal(after, rig.Snapshot);
        await rig.DrainAsync();

        const string independentText = "Only the duplicated pane changes";
        rig.TypeVisibleParagraph(Rig.SeedText(1), independentText);
        await rig.SaveAsync();
        var reopened = await rig.ReopenAsync();
        Assert.Equal(rig.DocumentId, reopened.DocumentId);
        Assert.Equal(copy.Id, rig.Tabber(reopened).SelectedPaneId);
        Assert.Equal(copy.PageId, rig.Tabber(reopened).Panes.Single(pane => pane.Id == copy.Id).PageId);
        Assert.Equal(JsonSerializer.Serialize(originalPage), JsonSerializer.Serialize(rig.Page(reopened, source.PageId)));
        var editedCopy = rig.Page(reopened, copy.PageId);
        Assert.Equal(copyPage.Blocks.Select(block => block.Id), editedCopy.Blocks.Select(block => block.Id));
        Assert.Equal(independentText, Assert.Single(editedCopy.Blocks).PlainText);
        Assert.Equal(originalPage.Blocks[0].StyleId, editedCopy.Blocks[0].StyleId);
        Assert.Equal(independentText, string.Concat(editedCopy.Blocks[0].Runs.Select(run => run.Text)));
        Assert.Equal(4, rig.Tabber(reopened).Panes.Count);
    });

    [Fact]
    public Task Boundary_and_view_mode_controls_refuse_native_clicks_without_changing_history() => Run(async rig =>
    {
        var before = rig.Snapshot;
        var firstId = rig.Tabs.Panes[0].Id;
        var last = rig.Tabs.Panes[^1];
        rig.ClickDisabled("Move tab left");
        Assert.True(rig.Enabled("Move tab right"));
        Assert.True(rig.Enabled("Duplicate tab"));
        Assert.Equal(before, rig.Snapshot);
        Assert.False(rig.CanUndo);

        await rig.OnUiAsync(() => rig.ViewModel.DispatchAsync("ToggleEditView", null).AsTask());
        await rig.DrainAsync();
        rig.OnUi(() => Assert.False(rig.ViewModel.IsEditMode));
        foreach (var action in ActionNames) rig.ClickDisabled(action);
        await rig.ClickActionAsync("Open tab " + last.Title,
            () => rig.NameOnUi().Text == last.Title);
        foreach (var action in ActionNames) rig.ClickDisabled(action);
        Assert.Equal(firstId, rig.Tabs.SelectedPaneId);
        Assert.Equal(before, rig.Snapshot);
        Assert.False(rig.CanUndo);

        await rig.OnUiAsync(() => rig.ViewModel.DispatchAsync("ToggleEditView", null).AsTask());
        await rig.DrainAsync();
        Assert.False(rig.Enabled("Move tab left"));
        Assert.True(rig.Enabled("Move tab right"));
        Assert.True(rig.Enabled("Duplicate tab"));
        await rig.SaveAsync();
        Assert.Equal(before, rig.Snapshot);
        Assert.Equal(firstId, rig.Tabber(await rig.ReopenAsync()).SelectedPaneId);
    }, selectedIndex: 0);

    [Fact]
    public Task Actual_read_only_presentation_never_enables_new_authoring_controls_or_changes_the_source() => Run(async rig =>
    {
        var before = rig.Snapshot;
        var source = await rig.ReadBytesAsync();
        rig.OnUi(() =>
        {
            Assert.False(rig.ViewModel.CanEdit);
            Assert.False(rig.ViewModel.IsEditMode);
            Assert.True(rig.NameOnUi().IsReadOnly);
        });
        foreach (var action in ActionNames) rig.ClickDisabled(action);
        var first = rig.Tabs.Panes[0];
        await rig.ClickActionAsync("Open tab " + first.Title, () => rig.NameOnUi().Text == first.Title);
        foreach (var action in ActionNames) rig.ClickDisabled(action);
        Assert.Equal(before, rig.Snapshot);
        Assert.False(rig.CanUndo);
        var current = await rig.CurrentAsync();
        Assert.Equal(rig.Tabs.SelectedPaneId, rig.Tabber(current).SelectedPaneId);
        Assert.Equal(source, await rig.ReadBytesAsync());
        await rig.ClosePresentationAsync();
        Assert.Equal(source, await rig.ReadBytesAsync());
    }, readOnly: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Retained_controls_stay_inert_after_selection_or_removal_is_undone(bool removeOwner) => Run(async rig =>
    {
        var before = rig.Snapshot;
        var retained = rig.CaptureActionGroup();
        var originalPane = rig.Tabs.Panes[1];
        if (removeOwner)
            await rig.OnUiAsync(() => rig.ViewModel.ReplaceBlockWithKindAsync("paragraph", rig.TabberId));
        else
        {
            var first = rig.Tabs.Panes[0];
            await rig.ClickActionAsync("Open tab " + first.Title, () => rig.TabsOnUi().SelectedPaneId == first.Id);
        }
        await rig.UndoAsync();
        Assert.Equal(before, rig.Snapshot);
        Assert.False(rig.CanUndo);
        await rig.DrainAsync();
        rig.OnUi(() =>
        {
            rig.SettleOnUi(() => rig.NameOnUi().Text == originalPane.Title);
            Assert.NotSame(retained.Buttons[0], rig.ActionOnUi(ActionNames[0]));
        });

        // Rehost these exact retired controls only to deliver real native pointer input.
        // No event is fabricated and no control/lifetime is renewed by the fixture.
        var staleWindow = rig.Rehost(retained.Group);
        foreach (var button in retained.Buttons) rig.ClickRetained(staleWindow, button);
        await rig.SaveAsync();
        Assert.Equal(before, rig.Snapshot);
        Assert.False(rig.CanUndo);
        var reopened = await rig.ReopenAsync();
        Assert.Equal(originalPane.Id, rig.Tabber(reopened).SelectedPaneId);
        Assert.Equal(3, rig.Tabber(reopened).Panes.Count);
        Assert.Equal(originalPane.PageId, rig.Tabber(reopened).Panes[1].PageId);
    });

    [Fact]
    public Task Closed_presentation_cannot_author_through_retained_enabled_buttons() => Run(async rig =>
    {
        var retained = rig.CaptureActionGroup();
        await rig.SaveAsync();
        await rig.ClosePresentationAsync();
        var before = rig.Snapshot;
        var version = rig.OnUi(() => rig.Adapter.DocumentVersion);
        var bytes = await rig.ReadBytesAsync();
        rig.OnUi(() => Assert.False(rig.ViewModel.CanEdit));
        var staleWindow = rig.Rehost(retained.Group);
        foreach (var button in retained.Buttons) rig.ClickRetained(staleWindow, button);
        Assert.Equal(before, rig.Snapshot);
        Assert.Equal(version, rig.OnUi(() => rig.Adapter.DocumentVersion));
        Assert.Equal(bytes, await rig.ReadBytesAsync());
        Assert.True(rig.PresentationClose!.IsCompletedSuccessfully);
        Assert.All(rig.OriginalTasks, task => Assert.True(task.IsCompletedSuccessfully));
    });

    private static readonly string[] ActionNames = ["Move tab left", "Move tab right", "Duplicate tab"];

    private static void AssertRetainedChildren(Rig rig, HavenBoardDocument before, HavenBoardDocument after,
        string renamedPaneId, string caption)
    {
        var retained = rig.Tabber(before).Panes;
        var actual = rig.Tabber(after).Panes;
        Assert.Equal(rig.DocumentId, after.DocumentId);
        foreach (var pane in retained)
        {
            var current = Assert.Single(actual, item => item.Id == pane.Id);
            Assert.Equal(pane.PageId, current.PageId);
            Assert.Equal(pane.Id == renamedPaneId ? caption : pane.Title, current.Title);
            var priorPage = rig.Page(before, pane.PageId);
            var currentPage = rig.Page(after, pane.PageId);
            Assert.Equal(priorPage.ParentPageId, currentPage.ParentPageId);
            Assert.Equal(priorPage.TabberOwnerBlockId, currentPage.TabberOwnerBlockId);
            Assert.Equal(current.Title, currentPage.Title);
            Assert.Equal(JsonSerializer.Serialize(priorPage.Blocks), JsonSerializer.Serialize(currentPage.Blocks));
        }
        Assert.Equal(JsonSerializer.Serialize(rig.Page(before, rig.ParentPageId).Blocks.Where(block => block.Id != rig.TabberId)),
            JsonSerializer.Serialize(rig.Page(after, rig.ParentPageId).Blocks.Where(block => block.Id != rig.TabberId)));
    }

    private static async Task Run(Func<Rig, Task> body, bool readOnly = false, int selectedIndex = 1)
    {
        var rig = new Rig();
        ExceptionDispatchInfo? original = null;
        try
        {
            await rig.InitializeAsync(readOnly, selectedIndex);
            await body(rig);
        }
        catch (Exception error) { original = ExceptionDispatchInfo.Capture(error); }
        Exception? cleanup = null;
        try { await rig.DisposeAsync(); }
        catch (Exception error) { cleanup = error; }
        if (original is not null && cleanup is not null)
            throw new AggregateException("The Tabber scenario and its actual cleanup both failed.", original.SourceException, cleanup);
        original?.Throw();
        if (cleanup is not null) ExceptionDispatchInfo.Capture(cleanup).Throw();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "boards-tabber-actions-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _lifetime = new(TimeSpan.FromSeconds(60));
        private readonly object _tasksGate = new();
        private readonly List<Task> _tasks = [];
        private readonly List<Window> _windows = [];
        private readonly List<ContractSessionAdapter> _borrowed = [];
        private BoardsLocalDocuments? _documents;
        private BoardsWritablePresentation? _writable;
        private BoardsReadOnlyPresentation? _readOnly;
        private Window? _window;
        private Task? _close;
        private Task? _dispose;

        public CancellationToken Token => _lifetime.Token;
        public Guid DocumentId { get; private set; }
        public string ParentPageId { get; private set; } = "";
        public string TabberId { get; private set; } = "";
        public BoardsViewModel ViewModel => _writable?.ViewModel ?? _readOnly!.ViewModel;
        public ContractSessionAdapter Adapter => Assert.IsType<ContractSessionAdapter>(ViewModel.Session);
        public Task? PresentationClose => _close;
        public IReadOnlyList<Task> OriginalTasks { get { lock (_tasksGate) return _tasks.ToArray(); } }
        public string Snapshot => OnUi(() => Adapter.Snapshot);
        public bool CanUndo => OnUi(() => Adapter.CanUndo);
        public HavenTabber Tabs => OnUi(() => JsonSerializer.Deserialize<HavenTabber>(JsonSerializer.Serialize(TabsOnUi()))!);
        public static string SeedText(int index) => "Retained pane content " + index;
        private Control Content => _writable?.Content ?? _readOnly!.Content;

        private T Keep<T>(T task) where T : Task
        {
            lock (_tasksGate) _tasks.Add(task);
            return task;
        }

        public async Task InitializeAsync(bool readOnly, int selectedIndex)
        {
            Directory.CreateDirectory(_root);
            _documents = new BoardsLocalDocuments("tabber-native-controls", _root);
            DocumentId = await Keep(_documents.CreateAsync(token: Token));
            var seed = await Keep(_documents.OpenAsync(DocumentId, Token));
            _borrowed.Add(seed);
            ParentPageId = seed.Document.Sections[0].Pages[0].Id;
            OnUi(() =>
            {
                seed.Document.Sections[0].Pages[0].Blocks[0].Text = "Parent content is retained";
            });
            TabberId = await Keep(seed.AddTabberAsync(ParentPageId, seed.Document.Sections[0].Pages[0].Blocks[0].Id, Token));
            await Keep(seed.ChangeTabberAsync(ParentPageId, TabberId, "add", token: Token));
            await Keep(seed.ChangeTabberAsync(ParentPageId, TabberId, "add", token: Token));
            var panes = seed.Document.Sections[0].Pages[0].Blocks.Single(block => block.Id == TabberId).Tabber!.Panes.ToArray();
            for (var index = 0; index < panes.Length; index++)
                await Keep(seed.ChangeTabberAsync(ParentPageId, TabberId, "rename", panes[index].Id,
                    new[] { "First", "Middle", "Last" }[index], Token));
            OnUi(() =>
            {
                for (var index = 0; index < panes.Length; index++)
                {
                    var block = seed.Document.Sections[0].Pages.Single(page => page.Id == panes[index].PageId).Blocks.Single();
                    block.Text = SeedText(index); block.Bold = index == 1; block.Italic = index == 1;
                    block.Foreground = index == 1 ? "#FF325476" : "";
                }
            });
            await Keep(seed.ChangeTabberAsync(ParentPageId, TabberId, "select", panes[selectedIndex].Id, token: Token));
            await Keep(seed.SaveAsync(Token).AsTask());
            await Keep(seed.DisposeAsync().AsTask());
            _borrowed.Remove(seed);

            if (readOnly)
            {
                var bytes = await ReadBytesAsync();
                var opening = OnUi(() => Keep(BoardsReadOnlyPresentation.OpenReadOnlyDocumentAsync(bytes, Token)));
                try { await JoinOnUiAsync(opening); }
                finally { if (opening.IsCompletedSuccessfully) _readOnly = opening.Result; }
            }
            else
            {
                var opening = OnUi(() => Keep(BoardsWritablePresentation.OpenLocalDocumentAsync(_documents!, DocumentId,
                    (_, _) => Task.FromException(new InvalidOperationException("This fixture has no cross-board navigation request.")),
                    token: Token)));
                try { await JoinOnUiAsync(opening); }
                finally { if (opening.IsCompletedSuccessfully) _writable = opening.Result; }
            }
            OnUi(() =>
            {
                _window = new Window { Width = 1440, Height = 1000, Content = Content };
                _windows.Add(_window);
                _window.Show();
                _window.UpdateLayout();
            });
            await OnUiAsync(() => _writable?.WaitUntilReadyAsync(Token) ?? _readOnly!.WaitUntilReadyAsync(Token));
            await DrainAsync();
            OnUi(() => SettleOnUi(() => NameOnUi().Text == new[] { "First", "Middle", "Last" }[selectedIndex]));
            Assert.False(CanUndo);
        }

        public void OnUi(Action action) => TestUiThread.Run(action);
        public T OnUi<T>(Func<T> action) => TestUiThread.Run(action);
        public async Task OnUiAsync(Func<Task> action)
        {
            var actual = OnUi(() => Keep(action()));
            await JoinOnUiAsync(actual);
        }
        public async Task<T> OnUiAsync<T>(Func<Task<T>> action)
        {
            var actual = OnUi(() => Keep(action()));
            await JoinOnUiAsync(actual);
            return await actual;
        }
        private static async Task JoinOnUiAsync(Task actual)
        {
            // The shared test dispatcher must keep running until the actual task settles.
            // No cancellable wrapper or Task<Task> is substituted for that receipt.
            TestUiThread.Run(() =>
            {
                while (!actual.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
                Dispatcher.UIThread.RunJobs();
            });
            await actual;
        }

        public HavenTabber TabsOnUi() => Adapter.Document.Sections[0].Pages.Single(page => page.Id == ParentPageId)
            .Blocks.Single(block => block.Id == TabberId).Tabber!;
        public HavenTabber Tabber(HavenBoardDocument document) => Page(document, ParentPageId).Blocks.Single(block => block.Id == TabberId).Tabber!;
        public HavenRichPage Page(HavenBoardDocument document, string id) => document.RichNotes!.Sections.Single().Pages.Single(page => page.Id == id);
        public Button ActionOnUi(string name) => Assert.Single(_window!.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == name);
        public TextBox NameOnUi()
        {
            try
            {
                return Assert.Single(_window!.GetVisualDescendants().OfType<TextBox>(),
                    box => box.IsEffectivelyVisible && AutomationProperties.GetName(box) == "Tab name");
            }
            catch (Xunit.Sdk.XunitException assertion)
            {
                string diagnostic;
                try
                {
                    var window = _window ?? throw new InvalidOperationException("The diagnostic Tabber window is unavailable.");
                    var boxes = window.GetVisualDescendants().OfType<TextBox>().ToArray();
                    var buttons = window.GetVisualDescendants().OfType<Button>().ToArray();
                    diagnostic = "The unchanged tab-name cardinality assertion failed. " +
                        $"Visible text boxes={boxes.Count(box => box.IsEffectivelyVisible)}; all text boxes={boxes.Length}; " +
                        $"visible buttons={buttons.Count(button => button.IsEffectivelyVisible)}; all buttons={buttons.Length}; " +
                        $"page={ViewModel.SelectedPageId}; edit={ViewModel.IsEditMode}; version={Adapter.DocumentVersion}.\n" +
                        "Window: " + DescribeVisual(window, window) + "\nText boxes:\n" +
                        string.Join("\n", boxes.Take(16).Select(box => DescribeVisual(box, window))) +
                        "\nButtons:\n" + string.Join("\n", buttons.Take(24).Select(button => DescribeVisual(button, window)));
                }
                catch (Exception diagnosticFailure)
                {
                    throw new AggregateException("The unchanged tab-name assertion and its diagnostic observation both failed.",
                        assertion, diagnosticFailure);
                }
                throw new InvalidOperationException(diagnostic, assertion);
            }
        }
        public bool Enabled(string name) => OnUi(() => ActionOnUi(name).IsEffectivelyEnabled);
        public void SettleOnUi(Func<bool> ready) => BoardsTabberLifetimeTests.Settle(_window!, ready);

        public void TypeName(string text) => OnUi(() =>
        {
            var box = NameOnUi();
            Click(_window!, box, enabled: true);
            Assert.True(box.IsFocused);
            box.SelectAll();
            _window!.KeyTextInput(text);
            Assert.Equal(text, box.Text);
        });

        public void TypeVisibleParagraph(string previous, string text) => OnUi(() =>
        {
            TextBox? editor = null;
            SettleOnUi(() => (editor = _window!.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(box =>
                box.IsEffectivelyVisible && AutomationProperties.GetName(box) == "Paragraph editor" && box.Text == previous)) is not null);
            Click(_window!, editor!, enabled: true);
            Assert.True(editor!.IsFocused);
            editor.SelectAll();
            _window!.KeyTextInput(text);
            SettleOnUi(() => Adapter.Document.Sections[0].Pages.Single(page => page.Id == TabsOnUi().Panes
                .Single(pane => pane.Id == TabsOnUi().SelectedPaneId).PageId).Blocks.Single().Text == text);
        });

        public async Task ClickActionAsync(string name, Func<bool> completed)
        {
            OnUi(() =>
            {
                Click(_window!, ActionOnUi(name), enabled: true);
                SettleOnUi(completed);
            });
            await DrainAsync();
        }
        public void ClickDisabled(string name) => OnUi(() => Click(_window!, ActionOnUi(name), enabled: false));
        public void ClickRetained(Window window, Button button) => OnUi(() => Click(window, button, enabled: true));

        private static void Click(Window window, Control control, bool enabled)
        {
            control.BringIntoView(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.True(control.IsEffectivelyVisible);
            Assert.Equal(enabled, control.IsEffectivelyEnabled);
            Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0);
            var translated = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
            Assert.NotNull(translated);
            var point = translated!.Value;
            Assert.True(new Rect(window.ClientSize).Contains(point));
            // The real native helper renders pending work before and after this move.
            // Validate the hit scene it prepared before sending the actual press/release.
            window.MouseMove(point);
            if (enabled)
            {
                var hit = window.InputHitTest(point) as Visual;
                var hitsExpectedControl = ReferenceEquals(hit, control) || hit?.GetVisualAncestors().Contains(control) == true;
                var diagnostic = "The native pointer must actually hit this enabled control before its effect is asserted.";
                var diagnosticFailures = new List<Exception>();
                if (!hitsExpectedControl)
                {
                    try { diagnostic += "\n" + DescribeHit(window, control, point, hit); }
                    catch (Exception error)
                    {
                        diagnosticFailures.Add(error);
                        diagnostic += "\nThe initial diagnostic hit description also failed: " + error;
                    }
                    try
                    {
                        // Observe one supported frame at the same point, but keep the
                        // original failed predicate below. This diagnoses scene timing;
                        // it must not turn this failed gesture into a passing gesture.
                        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                        Dispatcher.UIThread.RunJobs();
                        var afterFrame = window.InputHitTest(point) as Visual;
                        diagnostic += "\nAfter one diagnostic render tick; same point; expected target=" +
                            (ReferenceEquals(afterFrame, control) || afterFrame?.GetVisualAncestors().Contains(control) == true) +
                            "; original failure is retained.\n" + DescribeHit(window, control, point, afterFrame);
                    }
                    catch (Exception error)
                    {
                        diagnosticFailures.Add(error);
                        diagnostic += "\nThe diagnostic render observation also failed: " + error;
                    }
                    try { diagnostic += "\nCapture: " + CaptureHitFailure(window, control); }
                    catch (Exception error)
                    {
                        diagnosticFailures.Add(error);
                        diagnostic += "\nThe optional diagnostic capture also failed: " + error;
                    }
                }
                try { Assert.True(hitsExpectedControl, diagnostic); }
                catch (Xunit.Sdk.XunitException assertion) when (diagnosticFailures.Count != 0)
                {
                    throw new AggregateException("The unchanged native hit assertion and its diagnostic observation both failed.",
                        new[] { assertion }.Cast<Exception>().Concat(diagnosticFailures));
                }
            }
            // A disabled control can be excluded from hit testing; its visible position is
            // still clicked, separately from the active-control preconditions above.
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        }

        private static string DescribeHit(Window window, Control intended, Point point, Visual? actual) =>
            $"Point={point}; window client={window.ClientSize}; window bounds={window.Bounds}.\n" +
            "Intended: " + DescribeVisual(intended, window) + "\nIntended ancestors:\n" +
            string.Join("\n", intended.GetVisualAncestors().Take(24).Select(visual => DescribeVisual(visual, window))) +
            "\nActual hit: " + (actual is null ? "null" : DescribeVisual(actual, window)) + "\nActual hit ancestors:\n" +
            (actual is null ? "none" : string.Join("\n", actual.GetVisualAncestors().Take(24).Select(visual => DescribeVisual(visual, window)))) +
            "\nVisuals at the same point:\n" +
            string.Join("\n", window.GetVisualsAt(point).Take(16).Select(visual => DescribeVisual(visual, window)));

        private static string DescribeVisual(Visual visual, Window window)
        {
            var start = visual.TranslatePoint(default, window);
            var end = visual.TranslatePoint(new Point(visual.Bounds.Width, visual.Bounds.Height), window);
            var description = $"{visual.GetType().FullName}; bounds={visual.Bounds}; in-window={start}..{end}; " +
                $"visible={visual.IsVisible}; effectively-visible={visual.IsEffectivelyVisible}; opacity={visual.Opacity}; " +
                $"clip-to-bounds={visual.ClipToBounds}; clip={visual.Clip}; " +
                $"render-transform={visual.RenderTransform}; transform-origin={visual.RenderTransformOrigin}";
            if (visual is InputElement input)
                description += $"; hit-test-visible={input.IsHitTestVisible}; enabled={input.IsEnabled}; effectively-enabled={input.IsEffectivelyEnabled}";
            if (visual is Control control)
            {
                description += $"; name={JsonSerializer.Serialize(control.Name)}; automation={JsonSerializer.Serialize(AutomationProperties.GetName(control))}; " +
                    $"measure-valid={control.IsMeasureValid}; arrange-valid={control.IsArrangeValid}; desired={control.DesiredSize}";
                if (control is Button button) description += "; content=" + JsonSerializer.Serialize(button.Content?.ToString());
                if (control is TextBox text) description += "; text=" + JsonSerializer.Serialize(text.Text);
            }
            return description;
        }

        private static int _captureSequence;
        private static string CaptureHitFailure(Window window, Control intended)
        {
            if (Environment.GetEnvironmentVariable("NINETOONE_TABBER_ACTIONS_CAPTURE_DIR") is not { Length: > 0 } directory)
                return "not requested (NINETOONE_TABBER_ACTIONS_CAPTURE_DIR is unset)";
            var root = Path.GetFullPath(directory);
            Directory.CreateDirectory(root);
            var label = new string((AutomationProperties.GetName(intended) ?? intended.GetType().Name)
                .Where(char.IsLetterOrDigit).Take(64).ToArray());
            var path = Path.Combine(root, $"tabber-hit-{Interlocked.Increment(ref _captureSequence):D3}-{label}.png");
            // Render the observed layout only. Do not resize, re-measure, move a pointer,
            // change clipping or force the intended control to accept the failed hit.
            var size = new PixelSize(checked((int)Math.Ceiling(window.ClientSize.Width)),
                checked((int)Math.Ceiling(window.ClientSize.Height)));
            using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
            bitmap.Render(window);
            bitmap.Save(path);
            return path;
        }

        public (StackPanel Group, Button[] Buttons) CaptureActionGroup() => OnUi(() =>
        {
            var buttons = ActionNames.Select(ActionOnUi).ToArray();
            Assert.All(buttons, button => Assert.True(button.IsEffectivelyEnabled));
            var group = Assert.IsType<StackPanel>(buttons[0].Parent);
            Assert.All(buttons, button => Assert.Same(group, button.Parent));
            return (group, buttons);
        });

        public Window Rehost(StackPanel group) => OnUi(() =>
        {
            if (group.Parent is Panel old) old.Children.Remove(group);
            Assert.Null(group.Parent);
            var window = new Window { Width = 1100, Height = 180, Content = group };
            _windows.Add(window);
            window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            return window;
        });

        public async Task UndoAsync()
        {
            OnUi(() => Assert.True(Adapter.CanUndo));
            await OnUiAsync(() => ViewModel.DispatchAsync("Undo", null, Token).AsTask());
            await DrainAsync();
            OnUi(() => Assert.True(Adapter.CanRedo));
        }
        public async Task RedoAsync()
        {
            OnUi(() => Assert.True(Adapter.CanRedo));
            await OnUiAsync(() => ViewModel.DispatchAsync("Redo", null, Token).AsTask());
            await DrainAsync();
            OnUi(() => Assert.True(Adapter.CanUndo));
        }

        public Task DrainAsync() => OnUiAsync(() => _writable?.DrainRenderingAsync() ?? _readOnly!.DrainRenderingAsync());
        public Task<HavenBoardDocument> CurrentAsync() => OnUiAsync(() =>
            _writable?.GetCurrentDocumentAsync(Token) ?? _readOnly!.GetCurrentDocumentAsync(Token));
        public async Task SaveAsync()
        {
            Assert.NotNull(_writable);
            await OnUiAsync(() => _writable!.SaveAsync(Token).AsTask());
            await DrainAsync();
            Assert.False(OnUi(() => _writable!.HasUnsavedChanges));
        }
        public Task<byte[]> ReadBytesAsync() => Keep(File.ReadAllBytesAsync(_documents!.PathFor(DocumentId), Token));
        public async Task<HavenBoardDocument> ReopenAsync()
        {
            var owner = await Keep(_documents!.OpenAsync(DocumentId, Token));
            _borrowed.Add(owner);
            var document = await Keep(owner.GetDetachedContractDocumentAsync(Token));
            await Keep(owner.DisposeAsync().AsTask());
            _borrowed.Remove(owner);
            return document;
        }
        public async Task ClosePresentationAsync()
        {
            if (_close is null)
            {
                _close = OnUi(() => Keep(_writable?.DisposeAsync().AsTask() ?? _readOnly!.DisposeAsync().AsTask()));
            }
            await JoinOnUiAsync(_close);
        }

        public ValueTask DisposeAsync() => new(_dispose ??= DisposeCoreAsync());
        private async Task DisposeCoreAsync()
        {
            var errors = new List<Exception>();
            void Retain(Exception error)
            {
                if (!errors.Any(existing => ReferenceEquals(existing, error))) errors.Add(error);
            }
            try
            {
                if (_writable is not null || _readOnly is not null) await ClosePresentationAsync();
            }
            catch (Exception error) { Retain(error); }
            foreach (var owner in _borrowed.ToArray())
            {
                try { await JoinOnUiAsync(Keep(owner.DisposeAsync().AsTask())); }
                catch (Exception error) { Retain(error); }
            }
            foreach (var window in _windows.AsEnumerable().Reverse())
            {
                try { OnUi(window.Close); }
                catch (Exception error) { Retain(error); }
            }
            foreach (var task in OriginalTasks)
            {
                try { await JoinOnUiAsync(task); }
                catch (Exception error)
                {
                    if (task.Exception is { } fault)
                        foreach (var cause in fault.InnerExceptions) Retain(cause);
                    else Retain(error);
                }
            }
            try { _documents?.Dispose(); }
            catch (Exception error) { Retain(error); }
            try { _lifetime.Dispose(); }
            catch (Exception error) { Retain(error); }
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (Exception error) { Retain(error); }
            if (errors.Count != 0) throw new AggregateException("The actual Tabber owners did not close successfully.", errors);
        }
    }
}
