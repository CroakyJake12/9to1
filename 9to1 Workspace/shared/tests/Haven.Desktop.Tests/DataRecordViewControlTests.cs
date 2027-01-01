using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Data;
using HavenOS.Apps.Data.RecordsUI;

namespace Haven.Desktop.Tests;

public sealed class DataRecordViewControlTests
{
    private static async Task ClickVisibleAsync(DataRecordViewControl view, Window window, string label)
    {
        var button = Assert.Single(view.GetVisualDescendants().OfType<Button>(), candidate =>
            candidate.IsEffectivelyVisible && (AutomationProperties.GetName(candidate) == label ||
                Equals(candidate.Content, label)));
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync(view, window);
    }

    private static async Task SettleAsync(DataRecordViewControl view, Window window)
    {
        Dispatcher.UIThread.RunJobs();
        await view.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static TextBox NameInput(DataRecordViewControl view, string text) =>
        Assert.Single(view.GetVisualDescendants().OfType<TextBox>(), candidate =>
            candidate.IsEffectivelyVisible && AutomationProperties.GetName(candidate) == "Name" &&
            candidate.Text == text);

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Record_filter_from_apply_or_enter_is_saved_to_the_selected_view(bool enter)
    {
        using var paths = new ViewPaths();
        var repository = new Haven.Infrastructure.DataWorkbookRepository(paths);
        var factory = new Haven.Infrastructure.DataLocalRecordSessionFactory(repository, new ViewActors());
        await using var session = await factory.CreateAsync("profile-a", "Filter records");
        var book = session.Snapshot;
        var table = Assert.Single(book.Tables);
        var field = table.RelationalSchema!.Fields.Single(f => f.Name == "Name").FieldID;
        foreach (var text in new[] { "Orchid", "Rose" })
            await session.CreateRecordAsync(table.Id, new Dictionary<Guid, DataScalarRecordValue>
            { [field] = new(DataCellKind.Text, System.Text.Json.JsonSerializer.SerializeToElement(text)) });
        var tableView = book.RecordViews.Single(v => v.Kind == DataRecordViewKind.Table);
        var view = new DataRecordViewControl(session, tableView.ViewID);
        var window = new Window { Content = view, Width = 1100, Height = 750 };
        try
        {
            window.Show();
            await SettleAsync(view, window);
            await ClickVisibleAsync(view, window, "Filter and sort");
            var input = Assert.Single(view.GetVisualDescendants().OfType<TextBox>(),
                box => box.IsEffectivelyVisible && AutomationProperties.GetName(box) == "Filter value");
            Assert.True(input.Focus());
            input.Text = "rch";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, session.Project(tableView.ViewID).Rows.Count);
            if (enter)
            {
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await SettleAsync(view, window);
            }
            else await ClickVisibleAsync(view, window, "Apply");
            await using var reopened = await factory.OpenAsync("profile-a", book.Id);
            var saved = reopened.Snapshot.RecordViews.Single(v => v.ViewID == tableView.ViewID);
            Assert.Equal(new DataRecordFilter(field, DataRecordFilterOperator.Contains, "rch"), Assert.Single(saved.Filters));
            Assert.Single(reopened.Project(tableView.ViewID).Rows);
            Assert.Equal(2, reopened.Snapshot.Tables.Single().Records.Count);
            Assert.All(reopened.Snapshot.RecordViews.Where(v => v.ViewID != tableView.ViewID),
                other => Assert.Empty(other.Filters));
        }
        finally { await view.DisposeAsync(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Authored_view_tabs_render_the_same_saved_record_in_Table_Board_and_Calendar()
    {
        using var paths = new ViewPaths(); var actors = new ViewActors();
        var repository = new Haven.Infrastructure.DataWorkbookRepository(paths);
        var factory = new Haven.Infrastructure.DataLocalRecordSessionFactory(repository, actors);
        await using var session = await factory.CreateAsync("profile-a", "View fixture");
        var table = session.Snapshot.Tables.Single(); var name = table.RelationalSchema!.Fields.Single(f => f.Name == "Name").FieldID;
        await session.CreateRecordAsync(table.Id, new Dictionary<Guid, DataScalarRecordValue>
        { [name] = new(DataCellKind.Text, System.Text.Json.JsonSerializer.SerializeToElement("Retained record")) });
        var record = session.Snapshot.Tables.Single().Records.Single().RecordID;
        var view = new DataRecordViewControl(session);
        var window = new Avalonia.Controls.Window { Content = view, Width = 1100, Height = 700 };
        try
        {
            window.Show(); window.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            foreach (var definition in session.Snapshot.RecordViews)
            {
                var label = definition.Kind == DataRecordViewKind.Timeline ? "Calendar" : definition.Name;
                await ClickVisibleAsync(view, window, label);
                Assert.Equal(definition.ViewID, view.SelectedViewID);
                Assert.Equal(record, Assert.Single(session.Project(definition.ViewID).Rows).RecordID);
                await ClickVisibleAsync(view, window, "Open Retained record");
                Assert.False(NameInput(view, "Retained record").IsReadOnly);
                await ClickVisibleAsync(view, window, "Back");
            }
        }
        finally { await view.DisposeAsync(); window.Close(); }
    }
    [AvaloniaFact]
    public async Task Explicit_discard_restores_saved_values_without_mutating_records()
    {
        using var paths = new ViewPaths(); var actors = new ViewActors();
        var factory = new Haven.Infrastructure.DataLocalRecordSessionFactory(new Haven.Infrastructure.DataWorkbookRepository(paths), actors);
        await using var session = await factory.CreateAsync("profile-a", "Discard fixture");
        var table = session.Snapshot.Tables.Single();
        var field = table.RelationalSchema!.Fields.Single(value => value.Name == "Name").FieldID;
        await session.CreateRecordAsync(table.Id, new Dictionary<Guid, DataScalarRecordValue>
        { [field] = new(DataCellKind.Text, System.Text.Json.JsonSerializer.SerializeToElement("Saved value")) });
        var view = new DataRecordViewControl(session);
        var window = new Avalonia.Controls.Window { Content = view, Width = 1100, Height = 700 };
        try
        {
            window.Show(); window.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await ClickVisibleAsync(view, window, "Open Saved value");
            NameInput(view, "Saved value").Text = "Unsaved change";
            await SettleAsync(view, window);
            Assert.True(view.HasUnsavedDrafts);
            await ClickVisibleAsync(view, window, "Discard edits");
            await ClickVisibleAsync(view, window, "Open Saved value");
            Assert.Equal("Saved value", NameInput(view, "Saved value").Text);
            Assert.False(view.HasUnsavedDrafts);
            Assert.Equal("Saved value", DataTableIdentity.ReadCell(session.Snapshot, table.Id,
                session.Snapshot.Tables.Single().Records.Single().RecordID, field)!.Value);
        }
        finally { await view.DisposeAsync(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Save_reopens_the_exact_record_with_passive_values_for_read_only_access()
    {
        using var paths = new ViewPaths();
        var factory = new Haven.Infrastructure.DataLocalRecordSessionFactory(
            new Haven.Infrastructure.DataWorkbookRepository(paths), new ViewActors());
        await using var session = await factory.CreateAsync("profile-a", "Edit fields");
        var table = Assert.Single(session.Snapshot.Tables);
        var field = table.RelationalSchema!.Fields.Single(value => value.Name == "Name").FieldID;
        await session.CreateRecordAsync(table.Id, new Dictionary<Guid, DataScalarRecordValue>
        { [field] = new(DataCellKind.Text, System.Text.Json.JsonSerializer.SerializeToElement("Original")) });
        var record = Assert.Single(session.Snapshot.Tables.Single().Records).RecordID;
        var editor = new DataRecordViewControl(session);
        var window = new Window { Content = editor, Width = 1000, Height = 700 };
        try
        {
            window.Show();
            await SettleAsync(editor, window);
            await ClickVisibleAsync(editor, window, "Open Original");
            NameInput(editor, "Original").Text = "Changed";
            await SettleAsync(editor, window);
            Assert.True(editor.HasUnsavedDrafts);
            await ClickVisibleAsync(editor, window, "Save record");
            Assert.False(editor.HasUnsavedDrafts);
            Assert.Equal("Changed", DataTableIdentity.ReadCell(session.Snapshot, table.Id, record, field)!.Value);
        }
        finally { editor.DiscardDrafts(); await editor.DisposeAsync(); window.Close(); }

        await using var reopened = await factory.OpenAsync("profile-a", session.Snapshot.Id);
        Assert.Equal("Changed", DataTableIdentity.ReadCell(reopened.Snapshot, table.Id, record, field)!.Value);
        var before = reopened.Reference;
        var viewer = new DataRecordViewControl(reopened) { IsReadOnly = true };
        var reading = new Window { Content = viewer, Width = 720, Height = 640 };
        try
        {
            reading.Show();
            await SettleAsync(viewer, reading);
            await ClickVisibleAsync(viewer, reading, "Open Changed");
            Assert.Contains(viewer.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.IsEffectivelyVisible && AutomationProperties.GetName(text) == "Name" && text.Text == "Changed");
            Assert.DoesNotContain(viewer.GetVisualDescendants().OfType<TextBox>(), input => input.IsEffectivelyVisible);
            Assert.DoesNotContain(viewer.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && Equals(button.Content, "Save record"));
            await viewer.DispatchAsync("SaveRecord", null);
            Assert.Equal(before, reopened.Reference);
            Assert.False(viewer.HasUnsavedDrafts);
        }
        finally { await viewer.DisposeAsync(); reading.Close(); }
    }

    [AvaloniaFact]
    public async Task Native_record_headers_and_inputs_follow_their_own_theme_scope()
    {
        using var paths = new ViewPaths(); var actors = new ViewActors();
        var factory = new Haven.Infrastructure.DataLocalRecordSessionFactory(new Haven.Infrastructure.DataWorkbookRepository(paths), actors);
        await using var session = await factory.CreateAsync("profile-a", "Theme fixture");
        var table = session.Snapshot.Tables.Single();
        var field = table.RelationalSchema!.Fields.Single(value => value.Name == "Name").FieldID;
        await session.CreateRecordAsync(table.Id, new Dictionary<Guid, DataScalarRecordValue>
        { [field] = new(DataCellKind.Text, System.Text.Json.JsonSerializer.SerializeToElement("Theme record")) });
        foreach (var appearance in new[] { CakeOS.Cui.Themes.CuiAppearance.Dark, CakeOS.Cui.Themes.CuiAppearance.Bright })
        {
            using var theme = new CakeOS.Cui.Themes.CuiThemePreferenceContext(new ContrastThemeSource(appearance));
            var view = new DataRecordViewControl(session, theme: theme);
            var window = new Avalonia.Controls.Window { Content = view, Width = 1100, Height = 700 };
            try
            {
                window.Show(); window.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var header = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(), label =>
                    label.IsEffectivelyVisible && label.Text == "Name" && label.FontWeight == Avalonia.Media.FontWeight.SemiBold);
                var headerColour = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(header.Foreground).Color;
                await ClickVisibleAsync(view, window, "Open Theme record");
                var input = NameInput(view, "Theme record");
                var expected = CakeOS.Cui.Themes.CuiSurfacePaletteCatalog.For("data", appearance,
                    CakeOS.Cui.Themes.CuiTheme.Professional).Text;
                Assert.Equal(expected, headerColour);
                Assert.Equal(expected, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(input.Foreground).Color);
            }
            finally { await view.DisposeAsync(); window.Close(); }
        }
    }
    private sealed class ContrastThemeSource(CakeOS.Cui.Themes.CuiAppearance appearance) : CakeOS.Cui.Themes.ICuiThemePreferenceSource
    {
        public CakeOS.Cui.Themes.CuiThemePreferenceSnapshot Current { get; } = new("Professional", 1, "data-theme-fixture", false,
            CakeOS.Cui.Themes.CuiAccessibilitySettings.Default, appearance);
        public event EventHandler? Changed { add { } remove { } }
    }

    private sealed class ViewActors : IAuthenticatedResourceActorSource
    {
        public ValueTask<AuthenticatedResourceActor?> GetCurrentAsync(CancellationToken token) =>
            ValueTask.FromResult<AuthenticatedResourceActor?>(new("local:owner", "profile-a", null, null, "session"));
    }
    private sealed class ViewPaths : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "data-view-" + Guid.NewGuid().ToString("N"));
        public string DatabasePath => Path.Combine(DataDirectory, "db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy");
        public void Dispose() { if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, true); }
    }

    [AvaloniaFact]
    public async Task View_only_records_keep_tabs_available_but_do_not_admit_mutations()
    {
        using var paths = new ViewPaths(); var actors = new ViewActors();
        var factory = new Haven.Infrastructure.DataLocalRecordSessionFactory(new Haven.Infrastructure.DataWorkbookRepository(paths), actors);
        await using var session = await factory.CreateAsync("profile-a", "Read only");
        var view = new DataRecordViewControl(session) { IsReadOnly = true };
        var window = new Avalonia.Controls.Window { Content = view, Width = 1000, Height = 700 };
        try
        {
            window.Show(); window.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(view.IsEnabled);
            var timeline = session.Snapshot.RecordViews.Single(v => v.Kind == DataRecordViewKind.Timeline);
            view.SelectView(timeline.ViewID); Assert.Equal(timeline.ViewID, view.SelectedViewID);
            var before = session.Reference;
            await view.DispatchAsync("AddRecord", null);
            Assert.Equal(before, session.Reference);
            Assert.Empty(session.Snapshot.Tables.Single().Records);
        }
        finally { await view.DisposeAsync(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Terminal_failed_database_open_can_retry_with_original_diagnostic_retained()
    {
        await using var board = new CakeOS.Apps.Boards.App.InMemoryRichBoardSession();
        await board.OpenAsync("memory://retry-database");
        var model = new CakeOS.Apps.Boards.App.BoardsViewModel(board);
        var source = new FailingDatabaseSource();
        await using var blocks = new CakeOS.Apps.Boards.App.BoardsDatabaseBlocks(model, source);
        var reference = new CakeOS.Apps.Boards.Contract.HavenBoardDatabaseReference(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var block = new CakeOS.Apps.Boards.App.RichBoardBlock { Id = "database-retry", Kind = "database", Database = reference };
        board.Document.Sections[0].Pages[0].Blocks.Add(block);
        var mounted = blocks.Mount(block); var window = new Avalonia.Controls.Window { Content = mounted, Width = 700, Height = 500 };
        try
        {
            window.Show(); window.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await blocks.WhenIdleAsync();
            Assert.Equal(1, source.Calls);
            var retry = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(mounted).OfType<Avalonia.Controls.Button>()
                .Single(button => Equals(button.Content, "Retry opening database"));
            retry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await blocks.WhenIdleAsync(); Assert.Equal(2, source.Calls);
            Assert.Contains(blocks.OpenDiagnostics, error => error.ToString().Contains("first read", StringComparison.Ordinal));
        }
        finally { window.Close(); model.Dispose(); }
    }
    private sealed class FailingDatabaseSource : CakeOS.Apps.Boards.App.IBoardsDatabaseSource
    {
        internal int Calls;
        public Task<DataRecordSession> CreateDatabaseAsync(string title, CancellationToken token = default) => throw new NotSupportedException();
        public Task<DataRecordSession> OpenDatabaseAsync(Guid workbook, CancellationToken token = default)
        { Calls++; return Task.FromException<DataRecordSession>(new IOException(Calls == 1 ? "first read" : "second read")); }
    }

    [AvaloniaFact]
    public async Task Pending_created_database_link_vetoes_close_without_losing_the_reference()
    {
        await using var board = new CakeOS.Apps.Boards.App.InMemoryRichBoardSession();
        await board.OpenAsync("memory://pending-database-link");
        var model = new CakeOS.Apps.Boards.App.BoardsViewModel(board);
        var reference = new CakeOS.Apps.Boards.Contract.HavenBoardDatabaseReference(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var field = typeof(CakeOS.Apps.Boards.App.BoardsViewModel).GetField("_pendingDatabase", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        field.SetValue(model, reference);
        var task = (Task)typeof(CakeOS.Apps.Boards.App.BoardsViewModel).GetMethod("PrepareDatabaseCloseAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(model, [CancellationToken.None])!;
        await task;
        Assert.Null(task.GetType().GetProperty("Result")!.GetValue(task));
        Assert.Same(reference, field.GetValue(model));
        Assert.Contains("Link created database", model.Get("StatusText")?.ToString() ?? string.Empty, StringComparison.Ordinal);
        model.Dispose();
    }

    [Fact]
    public void Spreadsheet_undo_clone_preserves_record_field_and_schema_identities()
    {
        var workbook = DataRecordSession.NewRecordDatabase("Identity");
        var table = workbook.Tables.Single();
        var clone = (DataTableDefinition)typeof(DataPage).GetMethod("CloneTableDefinition",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.Invoke(null, [table])!;
        Assert.Equal(table.RecordIdentityVersion, clone.RecordIdentityVersion);
        Assert.Equal(table.Fields, clone.Fields);
        Assert.Equal(table.Records, clone.Records);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(table.RelationalSchema),
            System.Text.Json.JsonSerializer.Serialize(clone.RelationalSchema));
        Assert.NotSame(table.Fields, clone.Fields);
    }
}
