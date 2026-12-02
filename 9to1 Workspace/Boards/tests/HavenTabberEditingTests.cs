using System.Text.Json;
using CakeOS.Apps.Boards.Contract;
using Xunit;

namespace CakeOS.Apps.Boards.Tests;

public sealed class HavenTabberEditingTests
{
    [Fact]
    public void Moves_preserve_page_identity_selection_and_roundtrip_order()
    {
        var notes = HavenRichNotes.Create("Reorder");
        var section = notes.Sections[0];
        var parent = section.Pages[0];
        var block = HavenTabberOps.Add(notes, parent.Id, null);
        HavenTabberOps.AddPane(notes, parent.Id, block.Id);
        HavenTabberOps.AddPane(notes, parent.Id, block.Id);
        var tabs = block.Tabber!;
        var first = tabs.Panes[0];
        var second = tabs.Panes[1];
        var third = tabs.Panes[2];
        HavenTabberOps.Change(notes, parent.Id, block.Id, "select", second.Id, null);
        var page = section.Pages.Single(p => p.Id == second.PageId);
        HavenRichNotesOps.UpdateParagraphText(notes, page.Id, page.Blocks[0].Id, "Original content");
        HavenTabberOps.Change(notes, parent.Id, block.Id, "move-left", second.Id, null);
        Assert.Equal(new[] {second, first, third}, tabs.Panes.ToArray());
        HavenTabberOps.Change(notes, parent.Id, block.Id, "move-left", second.Id, null);
        Assert.Equal(new[] {second, first, third}, tabs.Panes.ToArray());
        HavenTabberOps.Change(notes, parent.Id, block.Id, "move-right", third.Id, null);
        Assert.Equal(new[] {second, first, third}, tabs.Panes.ToArray());
        HavenTabberOps.Change(notes, parent.Id, block.Id, "move-right", first.Id, null);
        Assert.Equal(new[] {second, third, first}, tabs.Panes.ToArray());
        Assert.Equal(second.Id, tabs.SelectedPaneId);
        Assert.Same(page, section.Pages.Single(p => p.Id == second.PageId));
        var reopened = Roundtrip(notes);
        var reopenedTabs = reopened.Sections[0].Pages.Single(p => p.Id == parent.Id).Blocks.Single(b => b.Id == block.Id).Tabber!;
        Assert.Equal(tabs.Panes.ToArray(), reopenedTabs.Panes.ToArray());
        Assert.Equal(second.Id, reopenedTabs.SelectedPaneId);
        Assert.Equal("Original content", reopened.Sections[0].Pages.Single(p => p.Id == second.PageId).Blocks[0].PlainText);
    }

    [Fact]
    public void Duplicate_creates_independent_owned_content_and_keeps_original()
    {
        var notes = HavenRichNotes.Create("Duplicate");
        var section = notes.Sections[0];
        var parent = section.Pages[0];
        var block = HavenTabberOps.Add(notes, parent.Id, null);
        var original = block.Tabber!.Panes[0];
        HavenTabberOps.Change(notes, parent.Id, block.Id, "rename", original.Id, "Lesson");
        original = block.Tabber.Panes[0];
        var page = section.Pages.Single(p => p.Id == original.PageId);
        HavenRichNotesOps.UpdateParagraphText(notes, page.Id, page.Blocks[0].Id, "Source text");
        HavenTabberOps.AddPane(notes, parent.Id, block.Id);
        var last = block.Tabber.Panes[1];
        HavenTabberOps.Change(notes, parent.Id, block.Id, "duplicate", original.Id, null);
        var duplicate = block.Tabber.Panes[1];
        Assert.NotEqual(original.Id, duplicate.Id);
        Assert.NotEqual(original.PageId, duplicate.PageId);
        Assert.Equal(original.Title, duplicate.Title);
        Assert.Equal(new[] {original, duplicate, last}, block.Tabber.Panes.ToArray());
        Assert.Equal(duplicate.Id, block.Tabber.SelectedPaneId);
        var copy = section.Pages.Single(p => p.Id == duplicate.PageId);
        Assert.Equal(block.Id, copy.TabberOwnerBlockId);
        Assert.Equal(parent.Id, copy.ParentPageId);
        Assert.NotEqual(page.Blocks[0].Id, copy.Blocks[0].Id);
        Assert.Equal("Source text", copy.Blocks[0].PlainText);
        HavenRichNotesOps.UpdateParagraphText(notes, copy.Id, copy.Blocks[0].Id, "Edited duplicate");
        Assert.Equal("Source text", page.Blocks[0].PlainText);
        var reopened = Roundtrip(notes);
        var reopenedSection = reopened.Sections[0];
        Assert.Equal("Edited duplicate", reopenedSection.Pages.Single(p => p.Id == copy.Id).Blocks[0].PlainText);
        HavenTabberOps.Change(reopened, parent.Id, block.Id, "remove", duplicate.Id, null);
        Assert.DoesNotContain(reopenedSection.Pages, p => p.Id == copy.Id);
        Assert.Equal("Source text", reopenedSection.Pages.Single(p => p.Id == page.Id).Blocks[0].PlainText);
        HavenRichNotesValidator.Validate(reopened);
    }

    private static HavenRichNotes Roundtrip(HavenRichNotes notes)
    {
        HavenRichNotesValidator.Validate(notes);
        var now = DateTimeOffset.UtcNow;
        var doc = new HavenBoardDocument(HavenBoardDocument.FormatIdentity, HavenBoardDocument.CurrentSchemaVersion,
            Guid.NewGuid(), now, now, null, notes);
        return HavenBoardDocumentCodec.Deserialize(JsonSerializer.SerializeToUtf8Bytes(doc,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))).RichNotes!;
    }
}
