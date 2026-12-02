using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Apps.Boards.Contract;
using Haven.Core;
using Xunit;

namespace CakeOS.Apps.Boards.App.Tests;

[Collection(BoardSessionTestCollection.Name)]
public sealed class BoardsDatabaseAuthoringRetirementTests
{
    [Theory]
    [InlineData("database")]
    [InlineData("database-tabs")]
    [InlineData("database-timeline")]
    [InlineData("data-linked")]
    [InlineData(" Database ")]
    [InlineData(" DATA-LINKED ")]
    public Task Fresh_and_stale_insertion_commands_leave_content_revision_history_and_Data_untouched(string command) =>
        BoardsDatabaseInsertionTests.Run(async (adapter, vm, source) =>
        {
            var before = adapter.Snapshot; var version = adapter.DocumentVersion;
            foreach (var position in new[] { "toolbar", "above", "below", "replace" })
            {
                BoardsDatabaseInsertionTests.OnUi(() => position == "toolbar"
                    ? vm.InsertKindAsync(command, "anchor")
                    : vm.InsertKindRelativeToAsync(command, "anchor", position));
                Assert.Contains("authorised Data source picker", vm.Get("StatusText")?.ToString());
                Assert.Equal(before, adapter.Snapshot); Assert.Equal(version, adapter.DocumentVersion);
                Assert.False(adapter.HasUnsavedChanges); Assert.False(adapter.CanUndo);
                Assert.False(vm.HasPendingDatabaseLink);
                Assert.Equal(0, source.Creates); Assert.Equal(0, source.Opens);
            }
            await adapter.SaveAsync();
            Assert.Equal(before, adapter.Snapshot); Assert.Equal(version, adapter.DocumentVersion);
        });

    [Fact]
    public Task Missing_Data_host_does_not_turn_a_retired_new_request_into_a_supported_creation_route() =>
        BoardsRelativeInsertionTests.Run(async (adapter, vm) =>
        {
            var before = adapter.Snapshot;
            foreach (var command in new[] { "database", "database-tabs", "database-timeline", "data-linked" })
            {
                BoardsDatabaseInsertionTests.OnUi(() => vm.InsertKindAsync(command, "anchor"));
                Assert.Contains("authorised Data source picker", vm.Get("StatusText")?.ToString());
                Assert.Equal(before, adapter.Snapshot); Assert.False(adapter.HasUnsavedChanges);
            }
            await adapter.SaveAsync(); Assert.False(adapter.CanUndo);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Retired_conversion_tags_do_not_silently_replace_a_heading_or_list_with_a_paragraph(bool list) =>
        BoardsDatabaseInsertionTests.Run(async (adapter, vm, source) =>
        {
            TestUiThread.Run(() => vm.FocusBlock(list ? "anchor:kept-item" : "anchor"));
            var before = adapter.Snapshot; var version = adapter.DocumentVersion;
            foreach (var command in new[] { "database", "database-tabs", "database-timeline", "data-linked", " DATABASE ", " DATA-LINKED ", "database-retry" })
            {
                BoardsDatabaseInsertionTests.OnUi(() => vm.ConvertSelectedKindAsync(command));
                Assert.Contains("authorised Data source picker", vm.Get("StatusText")?.ToString());
                Assert.Equal(before, adapter.Snapshot); Assert.Equal(version, adapter.DocumentVersion);
                Assert.False(adapter.HasUnsavedChanges); Assert.False(adapter.CanUndo);
                Assert.Equal(0, source.Creates); Assert.Equal(0, source.Opens);
            }
            await adapter.SaveAsync(); Assert.Equal(before, adapter.Snapshot);
        }, rich =>
        {
            var block = rich.Sections[0].Pages[0].Blocks.Single(item => item.Id == "anchor");
            block.Kind = list ? HavenRichBlockKind.BulletList : HavenRichBlockKind.Heading;
            block.StyleId = "heading-1";
            if (list) block.Items = [new HavenRichListItem { Id = "kept-item", Text = "Preserved list content", Bold = true }];
        });

    [Theory]
    [InlineData(DataRecordViewKind.Table)]
    [InlineData(DataRecordViewKind.Timeline)]
    public Task Retained_typed_creation_callback_fails_before_acquiring_a_Data_session(DataRecordViewKind kind) =>
        BoardsDatabaseInsertionTests.Run(async (adapter, vm, source) =>
        {
            var before = adapter.Snapshot;
            var failure = await Assert.ThrowsAsync<BoardsFailureException>(() => vm.DatabaseBlocks.CreateAsync(kind));
            Assert.Equal(BoardsFailureCode.UnsupportedBlockType, failure.Code);
            Assert.Equal("Boards.Database.Create", failure.Operation);
            Assert.Contains("authorised Data source picker", failure.Message);
            Assert.Equal(0, source.Creates); Assert.Equal(0, source.Opens);
            Assert.Equal(before, adapter.Snapshot); Assert.False(adapter.HasUnsavedChanges);
            Assert.False(vm.HasPendingDatabaseLink); Assert.False(adapter.CanUndo);
        });

    [Fact]
    public Task A_refused_new_request_keeps_a_retained_original_available_for_explicit_link_recovery() =>
        BoardsDatabaseInsertionTests.Run(async (adapter, vm, source) =>
        {
            var data = await source.SeedExistingAsync();
            TestUiThread.Run(() => BoardsDatabaseInsertionTests.RetainLegacyPending(vm, data));
            var before = adapter.Snapshot; var dataVersion = data.Snapshot.Version;
            foreach (var command in new[] { "database", "data-linked", "database-timeline" })
            {
                BoardsDatabaseInsertionTests.OnUi(() => vm.InsertKindAsync(command, "anchor"));
                BoardsDatabaseInsertionTests.OnUi(() => vm.InsertKindRelativeToAsync(command, "anchor", "replace"));
                Assert.True(vm.HasPendingDatabaseLink); Assert.Equal(before, adapter.Snapshot);
                Assert.Equal(dataVersion, data.Snapshot.Version); Assert.Equal(0, source.Creates);
            }
            BoardsDatabaseInsertionTests.OnUi(() => vm.InsertKindRelativeToAsync("database-retry", "anchor", "replace"));
            var recovered = Assert.Single(vm.PageBlocks, block => block.Kind == "database");
            Assert.Equal(data.Reference.WorkbookID, recovered.Database!.WorkbookID);
            Assert.False(vm.HasPendingDatabaseLink); Assert.Equal(0, source.Creates);
            Assert.True(await adapter.UndoAsync()); Assert.Equal(before, adapter.Snapshot);
        });

    [Theory]
    [InlineData("toolbar")]
    [InlineData("inline")]
    [InlineData("slash")]
    public Task Shared_catalogue_explains_Data_linked_unavailability_and_stale_clicks_have_no_side_effects(string route) =>
        BoardsDatabaseInsertionTests.Run((adapter, vm, source) =>
        {
            TestUiThread.Run(() =>
            {
                var host = new StackPanel();
                var blocks = new StackPanel();
                Button? trigger = null;
                if (route == "toolbar")
                {
                    trigger = Assert.IsType<Button>(ToolbarBuilder.CreateInsertButton(vm));
                    host.Children.Add(trigger);
                }
                BlockRenderer.Rebuild(blocks, vm, []); host.Children.Add(blocks);
                var window = new Window { Width = 1100, Height = 750, Content = host };
                try
                {
                    window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                    trigger ??= blocks.GetVisualDescendants().OfType<Button>().Single(button =>
                        ToolbarBuilder.InsertMenuFor(button)?.AnchorBlockId == "anchor");
                    var menu = Assert.IsType<InsertMenuContext>(ToolbarBuilder.InsertMenuFor(trigger));
                    var before = adapter.Snapshot; var version = adapter.DocumentVersion;
                    if (route == "slash")
                    {
                        var editor = blocks.GetVisualDescendants().OfType<TextBox>().Single(box =>
                            AutomationProperties.GetName(box) == "Paragraph editor" && box.Text == string.Empty);
                        editor.Focus(); window.KeyTextInput("/");
                        BoardsTabberLifetimeTests.Settle(window, () => menu.Popup.IsOpen);
                        Assert.Equal(string.Empty, vm.PageBlocks.Single(block => block.Id == "anchor").Text);
                    }
                    else Assert.True(menu.Open());
                    window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                    if (route != "toolbar")
                    {
                        var replace = BoardsCuiControlFinder.FindByAutomationId<Control>(menu.Popup.Child!, "InsertReplace")!;
                        replace.RaiseEvent(new RoutedEventArgs(replace is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));
                        BoardsTabberInsertionTests.Await(menu.WhenActionsIdleAsync());
                        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                        Assert.Equal("replace", menu.Placement);
                    }
                    var rows = menu.Popup.Child!.GetVisualDescendants().OfType<Button>().ToArray();
                    Assert.DoesNotContain(rows, button => AutomationProperties.GetName(button) is
                        "Insert New database" or "Insert Table view" or "Insert Timeline view");
                    var dataLinked = Assert.Single(rows, button => AutomationProperties.GetName(button) == "Insert Data-linked block");
                    Assert.False(dataLinked.IsEnabled);
                    Assert.Contains("authorised Data source picker", AutomationProperties.GetHelpText(dataLinked));
                    Assert.Contains("authorised Data source picker", ToolTip.GetTip(dataLinked)?.ToString());
                    // A retained control/callback must be safe even if someone raises
                    // its action directly instead of respecting its disabled state.
                    dataLinked.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    BoardsTabberInsertionTests.Await(menu.WhenActionsIdleAsync());
                    Assert.Equal(before, adapter.Snapshot); Assert.Equal(version, adapter.DocumentVersion);
                    Assert.False(adapter.HasUnsavedChanges); Assert.False(adapter.CanUndo);
                    Assert.Equal(0, source.Creates); Assert.Equal(0, source.Opens);
                    menu.Close();
                    Assert.True(menu.Open());
                    dataLinked.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    BoardsTabberInsertionTests.Await(menu.WhenActionsIdleAsync());
                    Assert.Equal(before, adapter.Snapshot); Assert.False(vm.HasPendingDatabaseLink);
                    Assert.Equal(0, source.Creates); Assert.Equal(0, source.Opens);
                    menu.Close();
                }
                finally { window.Close(); }
            });
            return Task.CompletedTask;
        }, rich => rich.Sections[0].Pages[0].Blocks.Single(block => block.Id == "anchor").PlainText = string.Empty);
}
