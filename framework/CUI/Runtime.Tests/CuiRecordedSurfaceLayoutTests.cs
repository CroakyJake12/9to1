using System.ComponentModel;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

/// <summary>
/// Pins the layout of the affected real Home Library and Spaces sidebar CUI branches. The tests
/// load branch fragments from the shipped documents, so their conditional roots, Repeat template,
/// bindings, and authored wrappers stay in sync with production markup.
/// </summary>
public sealed class CuiRecordedSurfaceLayoutTests
{
    [Fact]
    public async Task Home_library_labels_and_folder_name_field_flow_and_survive_live_branch_updates()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var document = ReadDocument("9T.W2.Home.cui");
            var library = document.Descendants("Container").Single(element => (string?)element.Attribute("id") == "library-page");
            var browse = Conditional(library, "{Binding IsLibraryBrowseMode}", element =>
                element.Descendants("Text").Any(text => (string?)text.Attribute("Text") == "Library"));
            var folder = Conditional(library, "{Binding IsBoardFolderSelection}");
            var markup = BranchHost(document, browse, folder);
            var state = new State();
            state.Set("IsLibraryBrowseMode", true);
            state.Set("IsBoardFolderSelection", false);
            state.Set("LibraryCount", "2 files");
            state.Set("LibraryRows", Array.Empty<object>());
            using var loader = new CuiControlLoader(IconRegistry());
            loader.SetBindingContext(state);
            var loaded = loader.LoadMarkup(markup, "actual-home-library-branches.cui");
            Assert.DoesNotContain(loaded.Diagnostics, diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error);
            var root = Assert.IsAssignableFrom<Control>(loaded.Root);
            loader.WireBindings(root);
            var window = new Window { Width = 720, Height = 520, Content = root };
            try
            {
                window.Show(); Pump(window);
                var title = Text(root, "Library");
                var count = Text(root, "2 files");
                AssertLibraryRow(window, root, title, count);
                Assert.DoesNotContain(root.GetVisualDescendants().OfType<TextBlock>(), item => item.Name == "board-destination-heading");

                state.NotifyAll(); Pump(window);
                Assert.Same(title, Text(root, "Library"));
                Assert.Same(count, Text(root, "2 files"));

                state.Set("IsLibraryBrowseMode", false);
                state.Set("IsBoardFolderSelection", true);
                state.NotifyAll(); Pump(window);
                var folderTitle = Assert.Single(root.GetVisualDescendants().OfType<TextBlock>(),
                    item => item.Name == "board-destination-heading" && item.Text == "New board");
                var folderDescription = Text(root, "Give your board a name and check where it will be saved.");
                var fieldLabel = Assert.Single(root.GetVisualDescendants().OfType<TextBlock>(),
                    item => item.Name == "board-name-label" && item.Text == "Board name");
                var name = Assert.Single(root.GetVisualDescendants().OfType<TextBox>());
                Assert.Equal("New board", name.Text);
                AssertBefore(window, folderTitle, folderDescription, "Folder instructions must follow their heading.");
                AssertBefore(window, folderDescription, fieldLabel, "The name label must follow the folder instructions.");
                AssertBefore(window, fieldLabel, name, "The name input must follow its label.");
                AssertBefore(window, name, Text(root, "Save in"), "The destination follows the new board name.");
                name.Text = "Design review";
                Assert.DoesNotContain(root.GetVisualDescendants().OfType<TextBlock>(), item => item.Text == "Library");

                state.NotifyAll(); Pump(window);
                Assert.Same(name, Assert.Single(root.GetVisualDescendants().OfType<TextBox>()));
                Assert.Equal("Design review", name.Text);
                state.Set("IsBoardFolderSelection", false);
                state.Set("IsLibraryBrowseMode", true);
                state.NotifyAll(); Pump(window);
                var returnedTitle = Text(root, "Library");
                AssertLibraryRow(window, root, returnedTitle, Text(root, "2 files"));
                Assert.Empty(root.GetVisualDescendants().OfType<TextBox>());
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Spaces_compact_recent_chat_sidebar_flows_multiple_keyed_rows_and_retains_identity()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var document = ReadDocument("9T.W2.SpacesHome.cui");
            var history = Conditional(document, "!{Binding spaces.isTasksSpace}");
            var markup = BranchHost(document, history);
            var state = new State();
            state.Set("spaces.isTasksSpace", false);
            state.Set("spaces.canSearchConversations", true);
            state.Set("spaces.hasConversations", true);
            state.Set("spaces.conversationHistoryHeading", "Recent chats");
            state.Set("spaces.conversationQuery", "");
            state.Set("spaces.conversationQueryActive", false);
            state.Set("spaces.historyRowHeight", 44d);
            state.Set("spaces.spaceOverflowOpen", false);
            state.Set("spaces.mayFindChats", true);
            state.Set("spaces.conversationHistoryNotice", "Showing the 20 most recent saved chats.");
            state.Set("spaces.conversations", new[]
            {
                Conversation("one", "First saved chat", "Updated 10:00"),
                Conversation("two", "Second saved chat", "Updated 09:00")
            });
            using var loader = new CuiControlLoader(IconRegistry());
            loader.SetBindingContext(state);
            var loaded = loader.LoadMarkup(markup, "actual-spaces-history-branch.cui");
            Assert.DoesNotContain(loaded.Diagnostics, diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error);
            var root = Assert.IsAssignableFrom<Control>(loaded.Root);
            loader.WireBindings(root);
            var window = new Window { Width = 520, Height = 760, Content = root };
            try
            {
                window.Show(); Pump(window);
                AssertHistoryRowsFlow(window, root);
                state.Set("spaces.spaceOverflowOpen", true);
                state.NotifyAll(); Pump(window);
                var query = Assert.Single(root.GetVisualDescendants().OfType<TextBox>(), field => field.IsEffectivelyVisible);
                Assert.Equal("space-history-query", query.Name);
                state.Set("spaces.spaceOverflowOpen", false);
                state.NotifyAll(); Pump(window);
                var firstRow = RowButton(root, "First saved chat");
                var secondRow = RowButton(root, "Second saved chat");

                state.NotifyAll(); Pump(window);
                Assert.DoesNotContain(root.GetVisualDescendants().OfType<TextBox>(), field => field.IsEffectivelyVisible);
                Assert.Same(firstRow, RowButton(root, "First saved chat"));
                Assert.Same(secondRow, RowButton(root, "Second saved chat"));

                state.Set("spaces.isTasksSpace", true);
                state.NotifyAll(); Pump(window);
                Assert.Empty(root.GetVisualDescendants().OfType<TextBox>());
                Assert.DoesNotContain(root.GetVisualDescendants().OfType<Button>(), button => button.Name == "open-space-conversation");

                state.Set("spaces.isTasksSpace", false);
                state.NotifyAll(); Pump(window);
                AssertHistoryRowsFlow(window, root);
                Assert.Equal(2, root.GetVisualDescendants().OfType<Button>().Count(button => button.Name == "open-space-conversation"));
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Spaces_permission_status_and_review_action_flow_as_distinct_controls()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var document = ReadDocument("9T.W2.SpacesHome.cui");
            var tiles = document.Descendants("Repeat").Single(element => (string?)element.Attribute("id") == "space-task-tiles");
            var markup = BranchHost(document, tiles);
            var state = new State();
            var row = new Dictionary<string, object?>
            {
                ["id"] = "first", ["title"] = "Review pending changes", ["permission"] = true,
                ["caption"] = "Permission requested", ["isCurrent"] = false, ["openLabel"] = "Review task",
                ["tooltip"] = "Review pending changes"
            };
            state.Set("spaces.taskRows", new[] { row });
            using var loader = new CuiControlLoader();
            loader.SetBindingContext(state);
            var loaded = loader.LoadMarkup(markup, "actual-spaces-permission-branch.cui");
            Assert.DoesNotContain(loaded.Diagnostics, diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error);
            var root = Assert.IsAssignableFrom<Control>(loaded.Root);
            loader.WireBindings(root);
            var window = new Window { Width = 520, Height = 240, Content = root };
            try
            {
                window.Show(); Pump(window);
                var status = Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => button.Name == "space-task-open");
                var review = Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => button.Name == "space-task-review");
                Assert.Contains(status.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == "Permission requested");
                Assert.Equal("Review request", review.Content);
                AssertBefore(window, status, review, "Permission review must follow its status action.");
                state.NotifyAll(); Pump(window);
                Assert.Same(status, Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => button.Name == "space-task-open"));
                Assert.Same(review, Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => button.Name == "space-task-review"));
                state.Set("spaces.taskRows", new[] { new Dictionary<string, object?>(row) { ["permission"] = false } });
                state.NotifyAll(); Pump(window);
                Assert.DoesNotContain(root.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == "space-task-review" && button.IsEffectivelyVisible);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    private static void AssertHistoryRowsFlow(Window window, Control root)
    {
        var heading = Text(root, "Recent chats");
        // Title search is visible only while its overflow section is open.
        Assert.DoesNotContain(root.GetVisualDescendants().OfType<TextBox>(), field => field.IsEffectivelyVisible);
        var divider = Assert.Single(root.GetVisualDescendants().OfType<CuiContainerControl>(), control => control.Name == "space-recent-chats-divider");
        var rows = root.GetVisualDescendants().OfType<Button>().Where(button => button.Name == "open-space-conversation").ToArray();
        Assert.Equal(2, rows.Length);
        AssertBefore(window, divider, heading, "The divider must precede the history heading.");
        AssertBefore(window, heading, rows[0], "Saved chats must follow the sidebar header.");
        AssertBefore(window, rows[0], rows[1], "Saved chat rows must have distinct vertical positions.");
        Assert.Same(rows[0], RowButton(root, "First saved chat"));
        Assert.Same(rows[1], RowButton(root, "Second saved chat"));
        Assert.DoesNotContain(root.GetVisualDescendants().OfType<TextBlock>(), text => text.Text is "Updated 10:00" or "Updated 09:00");
        Assert.Equal("First saved chat\nUpdated 10:00", ToolTip.GetTip(rows[0]));
        Assert.Equal("Second saved chat\nUpdated 09:00", ToolTip.GetTip(rows[1]));
    }

    private static Dictionary<string, object?> Conversation(string id, string title, string updated) => new()
    {
        ["id"] = id,
        ["title"] = title,
        ["updatedLabel"] = updated,
        ["tooltip"] = title + "\n" + updated,
        ["navigationRole"] = "Body",
        ["openLabel"] = "Open " + title,
        ["isCurrent"] = false
    };

    private static CuiControlRegistry IconRegistry()
    {
        var registry = new CuiControlRegistry();
        registry.RegisterImageSourceResolver((_, _) => new DrawingImage(new GeometryDrawing
            { Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)), Brush = Brushes.White }));
        return registry;
    }

    private static void AssertLibraryRow(Window window, Control root, TextBlock title, TextBlock count)
    {
        var refresh = Assert.Single(root.GetVisualDescendants().OfType<Button>(), control => control.Name == "library-refresh");
        var heading = Bounds(window, title);
        var total = Bounds(window, count);
        var button = Bounds(window, refresh);
        Assert.True(heading.Width > 0 && total.Width > 0 && button.Width > 0);
        Assert.True(heading.Right <= total.Left && total.Right <= button.Left);
        Assert.True(heading.Top < total.Bottom && total.Top < heading.Bottom);
    }

    private static XElement ReadDocument(string resourceName)
    {
        using var stream = typeof(CuiRecordedSurfaceLayoutTests).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException($"The shipped CUI resource '{resourceName}' is required.");
        return XElement.Load(stream);
    }

    private static XElement Conditional(XElement document, string condition, Func<XElement, bool>? predicate = null) => document.Descendants("If")
        .Single(element => string.Equals((string?)element.Attribute("Condition"), condition, StringComparison.Ordinal)
            && (predicate is null || predicate(element)));

    private static string BranchHost(XElement document, params XElement[] branches)
    {
        var root = new XElement("Cui");
        if (document.Element("Actions") is { } actions) root.Add(new XElement(actions));
        root.Add(new XElement("Theme", new XAttribute("Name", "user_preference"),
            new XElement("Page", new XElement("Container", new XAttribute("Type", "Vertical Stack"), new XAttribute("CellGap", "8"),
                branches.Select(branch => new XElement(branch))))));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    private static TextBlock Text(Control root, string value) =>
        Assert.Single(root.GetVisualDescendants().OfType<TextBlock>(), control => control.Text == value);

    private static Button RowButton(Control root, string title) =>
        Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => button.Name == "open-space-conversation"
            && button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == title));

    private static void AssertBefore(Window window, Control before, Control after, string message)
    {
        var first = Bounds(window, before);
        var second = Bounds(window, after);
        Assert.True(first.Width > 0 && first.Height > 0 && second.Width > 0 && second.Height > 0,
            $"{message} Both controls must have actual rendered bounds. First={first}, second={second}.");
        Assert.True(first.Bottom <= second.Top + .5,
            $"{message} First={first}, second={second}.");
    }

    private static Rect Bounds(Window window, Control control) => new(
        control.TranslatePoint(default, window) ?? throw new InvalidOperationException("Expected control to be attached to the headless window."),
        control.Bounds.Size);

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class State : ICuiWritableBindingContext, INotifyPropertyChanged
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool TryGetValue(string path, out object? value) => _values.TryGetValue(path, out value);

        public bool TrySetValue(string path, object? value)
        {
            if (!_values.ContainsKey(path)) return false;
            _values[path] = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(path));
            return true;
        }

        public void Set(string path, object? value) => _values[path] = value;

        public void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
