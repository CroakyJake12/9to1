using System.Text.Json;
using CakeOS.Apps.Boards.Contract;
using Xunit;

namespace CakeOS.Apps.Boards.Tests;

public sealed class HavenTabberCapacityTests
{
    [Fact]
    public void More_than_32_panes_preserve_selection_content_and_codec_identity()
    {
        var notes = HavenRichNotes.Create("Tabber capacity");
        var section = notes.Sections[0];
        var parent = section.Pages[0];
        var block = HavenTabberOps.Add(notes, parent.Id, null);
        for (var i = 1; i < 65; i++)
            HavenTabberOps.AddPane(notes, parent.Id, block.Id);
        var tabs = block.Tabber!;
        var pane = tabs.Panes[40];
        HavenTabberOps.Change(notes, parent.Id, block.Id, "rename", pane.Id, "Retained lesson");
        HavenTabberOps.Change(notes, parent.Id, block.Id, "select", pane.Id, null);
        var ownedPage = section.Pages.Single(item => item.Id == pane.PageId);
        HavenRichNotesOps.UpdateParagraphText(notes, ownedPage.Id, ownedPage.Blocks[0].Id, "Saved pane body");
        Assert.Equal(65, tabs.Panes.Count);
        Assert.Equal(65, tabs.Panes.Select(item => item.PageId).Distinct().Count());
        HavenRichNotesValidator.Validate(notes);
        var now = DateTimeOffset.UtcNow;
        var document = new HavenBoardDocument(HavenBoardDocument.FormatIdentity,
            HavenBoardDocument.CurrentSchemaVersion, Guid.NewGuid(), now, now, null, notes);
        var reopened = HavenBoardDocumentCodec.Deserialize(JsonSerializer.SerializeToUtf8Bytes(document,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))).RichNotes!;
        var reopenedSection = reopened.Sections[0];
        var reopenedTabs = reopenedSection.Pages.Single(item => item.Id == parent.Id)
            .Blocks.Single(item => item.Id == block.Id).Tabber!;
        Assert.Equal(tabs.Panes.ToArray(), reopenedTabs.Panes.ToArray());
        Assert.Equal(pane.Id, reopenedTabs.SelectedPaneId);
        var reopenedPage = reopenedSection.Pages.Single(item => item.Id == pane.PageId);
        Assert.Equal("Retained lesson", reopenedPage.Title);
        Assert.Equal("Saved pane body", reopenedPage.Blocks[0].PlainText);
        HavenTabberOps.Change(reopened, parent.Id, block.Id, "remove", pane.Id, null);
        Assert.Equal(64, reopenedTabs.Panes.Count);
        Assert.DoesNotContain(reopenedSection.Pages, item => item.Id == pane.PageId);
        Assert.Equal(reopenedTabs.Panes[40].Id, reopenedTabs.SelectedPaneId);
        HavenRichNotesValidator.Validate(reopened);
    }

    [Fact]
    public void Removing_count_cap_does_not_admit_duplicate_or_missing_panes()
    {
        var notes = HavenRichNotes.Create("Tabber integrity");
        var parent = notes.Sections[0].Pages[0];
        var block = HavenTabberOps.Add(notes, parent.Id, null);
        HavenTabberOps.AddPane(notes, parent.Id, block.Id);
        var tabs = block.Tabber!;
        var original = tabs.Panes[1];
        tabs.Panes[1] = tabs.Panes[0];
        Assert.Throws<InvalidDataException>(() => HavenTabberOps.Validate(notes));
        tabs.Panes[1] = original;
        var selected = tabs.SelectedPaneId;
        tabs.SelectedPaneId = "missing";
        Assert.Throws<InvalidDataException>(() => HavenTabberOps.Validate(notes));
        tabs.SelectedPaneId = selected;
        tabs.Panes.Clear();
        Assert.Throws<InvalidDataException>(() => HavenTabberOps.Validate(notes));
    }
}
