using System.Text.Json;
using CakeOS.Apps.Boards.Contract;
using Xunit;

namespace CakeOS.Apps.Boards.Tests;

public sealed class BoardsRevisionHistoryTests
{
    [Fact]
    public async Task Every_accepted_owner_edit_advances_revision_even_without_a_builtin_operation()
    {
        await using var session = Detached();
        var identity = session.Document.DocumentId;
        var pageId = session.Rich.Sections[0].Pages[0].Id;
        var initial = session.Rich.Version;

        await session.MutateAsync(rich => rich.Title = "Edited by host");
        Assert.True(session.Rich.Version > initial);
        var edited = session.Rich.Version;
        Assert.True(await session.MutateIfAsync(rich => rich.Version == edited,
            rich => { rich.Title = "Edited by agent"; rich.Version = 1; }));

        Assert.True(session.Rich.Version > edited);
        Assert.Equal(identity, session.Document.DocumentId);
        Assert.Equal(pageId, session.Rich.Sections[0].Pages[0].Id);
    }

    [Fact]
    public async Task Undo_and_redo_restore_content_as_new_durable_revisions_with_the_same_identity()
    {
        var directory = Path.Combine(Path.GetTempPath(), "boards-revisions-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var store = new JsonFileHavenBoardStore(directory);
            var path = Path.Combine(directory, "revision.9to1board");
            await using var session = await RichBoardSession.CreateNewAsync(store, "Before");
            await session.SaveAsAsync(path);
            var identity = session.Document.DocumentId;
            var initial = session.Rich.Version;
            await session.MutateAsync(rich => rich.Title = "After");
            var edited = session.Rich.Version;
            Assert.True(edited > initial);
            await session.SaveAsync();

            Assert.True(await session.UndoAsync());
            Assert.Equal("Before", session.Rich.Title);
            var undone = session.Rich.Version;
            Assert.True(undone > edited);
            await session.SaveAsync();
            var savedUndo = await store.LoadDocumentAtPathAsync(path);
            Assert.Equal(identity, savedUndo!.DocumentId);
            Assert.Equal(undone, savedUndo.RichNotes!.Version);
            Assert.Equal("Before", savedUndo.RichNotes.Title);

            Assert.True(await session.RedoAsync());
            Assert.Equal("After", session.Rich.Title);
            Assert.True(session.Rich.Version > undone);
            await session.SaveAsync();
            await using var reopened = await RichBoardSession.OpenAtPathAsync(store, path);
            Assert.Equal(identity, reopened.Document.DocumentId);
            Assert.Equal(session.Rich.Version, reopened.Rich.Version);
            Assert.Equal("After", reopened.Rich.Title);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task History_never_revives_a_previously_captured_revision_condition()
    {
        await using var session = Detached();
        var originalRevision = session.Rich.Version;
        await session.MutateAsync(rich => rich.Title = "After");
        var editedRevision = session.Rich.Version;

        Assert.True(await session.UndoAsync());
        var undoRevision = session.Rich.Version;
        var called = false;
        Assert.False(await session.MutateIfAsync(rich => rich.Version == originalRevision,
            rich => { called = true; rich.Title = "Stale original"; }));
        Assert.False(called);
        Assert.True(session.CanRedo);
        Assert.Equal(undoRevision, session.Rich.Version);

        Assert.True(await session.RedoAsync());
        Assert.False(await session.MutateIfAsync(rich => rich.Version == editedRevision,
            rich => { called = true; rich.Title = "Stale redo"; }));
        Assert.False(called);
        Assert.Equal("After", session.Rich.Title);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refused_mutation_preserves_the_exact_revision_content_and_history(bool conditional)
    {
        await using var session = Detached();
        await session.MutateAsync(rich => rich.Title = "Kept");
        var before = JsonSerializer.Serialize(session.Document);
        Action<HavenRichNotes> invalid = rich =>
        {
            rich.Title = "Must roll back";
            rich.Sections[0].Pages[0].Blocks[0].Kind = (HavenRichBlockKind)9999;
        };
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            if (conditional) await session.MutateIfAsync(_ => true, invalid);
            else await session.MutateAsync(invalid);
        });

        Assert.Equal(before, JsonSerializer.Serialize(session.Document));
        Assert.True(await session.UndoAsync());
        Assert.Equal("Before", session.Rich.Title);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task Competing_conditional_edits_cannot_both_apply_to_the_same_revision()
    {
        await using var session = Detached();
        var captured = session.Rich.Version;
        var results = await Task.WhenAll(
            session.MutateIfAsync(rich => rich.Version == captured, rich => rich.Title = "First"),
            session.MutateIfAsync(rich => rich.Version == captured, rich => rich.Title = "Second"));

        Assert.Single(results, applied => applied);
        Assert.True(session.Rich.Version > captured);
        Assert.True(await session.UndoAsync());
        Assert.Equal("Before", session.Rich.Title);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public async Task Exhausted_revision_space_refuses_edits_and_history_without_partial_changes()
    {
        var document = HavenBoardDocumentCodec.CreateNew("Before");
        document.RichNotes!.Version = long.MaxValue - 1;
        await using var session = RichBoardSession.OpenExternallyWritable(document, (_, _) => ValueTask.FromResult(true));
        await session.MutateAsync(rich => rich.Title = "Last revision");
        Assert.Equal(long.MaxValue, session.Rich.Version);
        var before = JsonSerializer.Serialize(session.Document);
        var called = false;

        await Assert.ThrowsAsync<OverflowException>(() => session.MutateAsync(_ => called = true));
        await Assert.ThrowsAsync<OverflowException>(() => session.MutateIfAsync(_ => true, _ => called = true));
        await Assert.ThrowsAsync<OverflowException>(() => session.UndoAsync());

        Assert.False(called);
        Assert.Equal(before, JsonSerializer.Serialize(session.Document));
        Assert.True(session.CanUndo);
        Assert.False(session.CanRedo);
        Assert.False(await session.MutateIfAsync(_ => false, _ => called = true));
    }

    private static RichBoardSession Detached() => RichBoardSession.OpenExternallyWritable(
        HavenBoardDocumentCodec.CreateNew("Before"), (_, _) => ValueTask.FromResult(true));
}
