using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Revision snapshot and restore semantics (Specification V8 s8.B.b.v.5).
/// Inspecting a snapshot never touches the live document. Restoring applies
/// the snapshot's content as one new undoable revision on the same document
/// identity: history is appended to, never erased, and the acknowledged
/// repository version/recovery custody are retained exactly as undo does, so
/// the next repository save publishes the restored content as the next
/// version. Restoring a different document's content is refused.
/// </summary>
public sealed partial class WriteDocumentEditor
{
    /// <summary>Returns an independent deep snapshot of the current document state.</summary>
    public NotesDocument Snapshot() => Clone(Document);

    /// <summary>
    /// Restores document content from a snapshot of this same document.
    /// Returns false in View/Suggest mode (restore is an authored edit) or
    /// when the snapshot belongs to a different document. The restore itself
    /// is one undoable edit and appends a Restored revision record.
    /// </summary>
    public bool RestoreContentFrom(NotesDocument snapshot, string? author = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!AllowsDirectEdit || snapshot.Id != Document.Id) return false;
        var restored = Clone(snapshot);
        Mutate(() =>
        {
            Document.Title = restored.Title;
            Document.Language = restored.Language;
            Document.LayoutMode = restored.LayoutMode;
            Document.PageSetup = restored.PageSetup;
            Document.Sections = restored.Sections;
            Document.Styles = restored.Styles;
            Document.Fields = restored.Fields;
            Document.Bookmarks = restored.Bookmarks;
            Document.Citations = restored.Citations;
            Document.Comments = restored.Comments;
            Document.Suggestions = restored.Suggestions;
            Document.Footnotes = restored.Footnotes;
            Document.Revisions = restored.Revisions;
            Document.AiChanges = restored.AiChanges;
            Document.FlashcardReviews = restored.FlashcardReviews;
            Document.Collaboration = restored.Collaboration;
            Document.Metadata = restored.Metadata;
            Document.Revisions.Add(new NotesRevision
            {
                Kind = NotesRevisionKind.Restored,
                Summary = "Restored document revision",
                Author = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim()
            });
            if (SelectedBlockId is { } selected && Blocks().All(block => block.Id != selected))
                SelectedBlockId = Blocks().FirstOrDefault()?.Id;
            _documentAnchor = null;
        }, "Restored document revision");
        return true;
    }
}
