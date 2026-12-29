using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>One subtree held in section recovery metadata after deletion.</summary>
public sealed record WriteDeletedSectionEntry(List<NotesSection> Sections, int Index);

/// <summary>Counts describing authored content that a section deletion would move into recovery.</summary>
public sealed record WriteSectionDeletionPreview(
    Guid SectionId,
    string Title,
    int PageCount,
    int BlockCount,
    int WordCount,
    bool IsPopulated,
    bool CanDelete);

/// <summary>
/// Authored-section semantics (Specification V8 s8.B.b.ii.1-ii.3). Section
/// identity is stable across rename, move and reorder; moving preserves text,
/// objects, comments, citations and pending suggestions by identity because
/// none of those records are rewritten. Deleting a populated section moves
/// its subtree into document recovery metadata, from which it can be
/// restored with its original identity and position.
/// </summary>
public sealed partial class WriteDocumentEditor
{
    private const string DeletedSectionsMetadataKey = "write.deleted-sections.v1";
    private const int MaximumAuthoredSections = 500;


    /// <summary>Authored sections in document order.</summary>
    public IReadOnlyList<NotesSection> AuthoredSections => Document.Sections.ToArray();

    /// <summary>Direct children of a section, or top-level sections when null.</summary>
    public IReadOnlyList<NotesSection> ChildSections(Guid? parentSectionId) =>
        Document.Sections.Where(section => section.ParentId == parentSectionId).ToArray();

    /// <summary>True when <paramref name="candidateId"/> is the section itself or one of its descendants.</summary>
    public bool IsSectionOrDescendant(Guid candidateId, Guid sectionId)
    {
        var current = SectionById(candidateId);
        var guard = 0;
        while (current is not null && guard++ <= Document.Sections.Count)
        {
            if (current.Id == sectionId) return true;
            if (current.ParentId is not { } parentId) return false;
            current = SectionById(parentId);
        }
        return false;
    }

    /// <summary>
    /// Creates one authored section before, after or inside a target section
    /// and returns it. A null relative target appends a top-level section.
    /// Returns null for an empty name, a missing target, or the section limit.
    /// </summary>
    public NotesSection? CreateSection(string? name, WriteSectionPlacement placement = WriteSectionPlacement.After, Guid? relativeToSectionId = null)
    {
        if (!AllowsDirectEdit) return null;
        var title = name?.Trim();
        if (string.IsNullOrWhiteSpace(title) || Document.Sections.Count >= MaximumAuthoredSections) return null;
        Guid? parentId = null;
        var insertIndex = Document.Sections.Count;
        if (relativeToSectionId is { } targetId)
        {
            var target = SectionById(targetId);
            if (target is null) return null;
            var targetIndex = Document.Sections.IndexOf(target);
            switch (placement)
            {
                case WriteSectionPlacement.Before:
                    parentId = target.ParentId;
                    insertIndex = targetIndex;
                    break;
                case WriteSectionPlacement.After:
                    parentId = target.ParentId;
                    insertIndex = targetIndex + 1;
                    break;
                case WriteSectionPlacement.Inside:
                    parentId = target.Id;
                    insertIndex = targetIndex + 1;
                    break;
                default:
                    return null;
            }
        }
        var section = new NotesSection { Title = title, ParentId = parentId };
        Mutate(() => Document.Sections.Insert(Math.Clamp(insertIndex, 0, Document.Sections.Count), section), "Created section");
        return section;
    }

    /// <summary>Renames an authored section's structural label (s8.B.b.ii.2).</summary>
    public bool RenameAuthoredSection(Guid sectionId, string? name)
    {
        var title = name?.Trim();
        if (!AllowsDirectEdit || string.IsNullOrWhiteSpace(title)) return false;
        var section = SectionById(sectionId);
        if (section is null || section.Title == title) return false;
        Mutate(() => section.Title = title, "Renamed section");
        return true;
    }

    /// <summary>
    /// Renames a derived heading by editing the actual heading text, subject
    /// to the current editing mode (s8.B.b.ii.2). Returns false in View mode.
    /// </summary>
    public bool RenameDerivedHeading(Guid blockId, string? text)
    {
        if (Mode == WriteEditingMode.View) return false;
        var block = Blocks().FirstOrDefault(candidate => candidate.Id == blockId && candidate.Kind == NotesBlockKind.Heading);
        if (block is null) return false;
        var next = text ?? string.Empty;
        if (EditableText(block) == next) return false;
        if (Mode == WriteEditingMode.Suggest) return ProposeBlockTextCore(block, next);
        Mutate(() => ReplaceTextPreservingRuns(block, next), "Renamed heading");
        return true;
    }

    /// <summary>
    /// Moves a section before, after or inside another section. The section
    /// keeps its identity, pages, objects, comments and suggestions; invalid
    /// cycles and stale destinations leave the hierarchy intact.
    /// </summary>
    public bool MoveSection(Guid sectionId, WriteSectionPlacement placement, Guid targetSectionId)
    {
        if (!AllowsDirectEdit) return false;
        var section = SectionById(sectionId);
        var target = SectionById(targetSectionId);
        if (section is null || target is null || section.Id == target.Id) return false;
        if (!Enum.IsDefined(placement)) return false;
        if (IsSectionOrDescendant(target.Id, section.Id)) return false;
        var newParentId = placement == WriteSectionPlacement.Inside ? target.Id : target.ParentId;
        Mutate(() =>
        {
            Document.Sections.Remove(section);
            var index = Document.Sections.IndexOf(target);
            var insertAt = placement == WriteSectionPlacement.Before ? index : index + 1;
            if (insertAt < 0) insertAt = Document.Sections.Count;
            Document.Sections.Insert(Math.Clamp(insertAt, 0, Document.Sections.Count), section);
            section.ParentId = newParentId;
        }, "Moved section");
        return true;
    }

    /// <summary>
    /// Duplicates a section subtree with new owned identities (section, page,
    /// block, run and cell ids) inserted after the original. Comments and
    /// suggestions anchored to the original are not copied onto the duplicate,
    /// and external references remain references.
    /// </summary>
    public NotesSection? DuplicateSection(Guid sectionId)
    {
        if (!AllowsDirectEdit) return null;
        // IsSectionOrDescendant(section, root) is true exactly for the subtree.
        var source = Document.Sections.Where(section => IsSectionOrDescendant(section.Id, sectionId)).ToArray();
        if (source.Length == 0 || Document.Sections.Count + source.Length > MaximumAuthoredSections) return null;
        var clones = source.Select(CloneSectionWithNewIdentities).ToArray();
        var idRemap = new Dictionary<Guid, Guid>();
        for (var index = 0; index < source.Length; index++) idRemap[source[index].Id] = clones[index].Id;
        foreach (var clone in clones)
        {
            if (clone.ParentId is { } parentId && idRemap.TryGetValue(parentId, out var mapped))
                clone.ParentId = mapped;
        }
        var rootIndex = Document.Sections.IndexOf(source[0]);
        var subtreeEnd = rootIndex + source.Length;
        Mutate(() =>
        {
            for (var index = clones.Length - 1; index >= 0; index--)
                Document.Sections.Insert(subtreeEnd, clones[index]);
        }, "Duplicated section");
        return clones[0];
    }

    /// <summary>Describes what deleting a section would move into recovery, before anything changes.</summary>
    public WriteSectionDeletionPreview? PreviewSectionDeletion(Guid sectionId)
    {
        var subtree = Document.Sections.Where(section => IsSectionOrDescendant(section.Id, sectionId)).ToArray();
        if (subtree.Length == 0) return null;
        var blocks = subtree.SelectMany(section => section.Pages).SelectMany(page => page.Blocks).ToArray();
        var words = blocks.Sum(block => EditableText(block).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
        return new WriteSectionDeletionPreview(
            sectionId,
            subtree[0].Title,
            subtree.Sum(section => section.Pages.Count),
            blocks.Length,
            words,
            blocks.Any(block => !string.IsNullOrWhiteSpace(EditableText(block))),
            AllowsDirectEdit && Document.Sections.Count > subtree.Length);
    }

    /// <summary>
    /// Moves a section subtree into document recovery. Refuses when it is the
    /// last remaining content: a document always keeps at least one section.
    /// </summary>
    public bool DeleteSection(Guid sectionId)
    {
        if (!AllowsDirectEdit) return false;
        var subtree = Document.Sections.Where(section => IsSectionOrDescendant(section.Id, sectionId)).ToArray();
        if (subtree.Length == 0 || Document.Sections.Count <= subtree.Length) return false;
        var index = Document.Sections.IndexOf(subtree[0]);
        Mutate(() =>
        {
            foreach (var section in subtree) Document.Sections.Remove(section);
            var trash = ReadDeletedSections();
            trash.Add(new WriteDeletedSectionEntry(subtree.ToList(), index));
            writeDeletedSections(trash);
            if (SelectedBlockId is { } selected
                && subtree.SelectMany(section => section.Pages).SelectMany(page => page.Blocks).Any(block => block.Id == selected))
                SelectedBlockId = Blocks().FirstOrDefault()?.Id;
        }, "Deleted section");
        return true;
    }

    /// <summary>Identities currently held in section recovery, in deletion order.</summary>
    public IReadOnlyList<Guid> RecoverableSectionIds =>
        ReadDeletedSections().SelectMany(entry => entry.Sections.Select(section => section.Id)).ToArray();

    /// <summary>Root section of each subtree currently held in recovery, in deletion order (for Restore offers).</summary>
    public IReadOnlyList<NotesSection> RecoverableSections =>
        ReadDeletedSections().Where(entry => entry.Sections.Count > 0).Select(entry => entry.Sections[0]).ToArray();

    /// <summary>
    /// Restores a deleted section subtree with its original identities at its
    /// original position (clamped to the current end). Returns false when the
    /// identity is not in recovery or the section limit would be exceeded.
    /// </summary>
    public bool RestoreDeletedSection(Guid sectionId)
    {
        if (!AllowsDirectEdit) return false;
        var trash = ReadDeletedSections();
        var entry = trash.FirstOrDefault(candidate => candidate.Sections.Any(section => section.Id == sectionId));
        if (entry is null || Document.Sections.Count + entry.Sections.Count > MaximumAuthoredSections) return false;
        Mutate(() =>
        {
            trash.Remove(entry);
            writeDeletedSections(trash);
            var insertAt = Math.Clamp(entry.Index, 0, Document.Sections.Count);
            for (var index = 0; index < entry.Sections.Count; index++)
                Document.Sections.Insert(insertAt + index, entry.Sections[index]);
        }, "Restored section");
        return true;
    }

    /// <summary>Section containing the current selection (or the first section), for header/footer and scope UI.</summary>
    public NotesSection? SelectedSection =>
        Document.Sections.FirstOrDefault(section => SelectedBlockId is { } selected
            && section.Pages.Any(page => page.Blocks.Any(block => block.Id == selected)))
        ?? Document.Sections.FirstOrDefault();

    /// <summary>Sets the selected section's header or footer text as one undoable edit (s8.B.b.ii.9).</summary>
    public bool SetSectionHeaderFooter(bool header, string? text)
    {
        if (!AllowsDirectEdit) return false;
        var section = SelectedSection;
        if (section is null) return false;
        var next = text ?? string.Empty;
        if (header ? section.Header == next : section.Footer == next) return false;
        Mutate(() =>
        {
            if (header) section.Header = next; else section.Footer = next;
        }, header ? "Changed section header" : "Changed section footer");
        return true;
    }

    private NotesSection? SectionById(Guid sectionId) =>
        Document.Sections.FirstOrDefault(section => section.Id == sectionId);

    private NotesSection CloneSectionWithNewIdentities(NotesSection source)
    {
        var clone = JsonSerializer.Deserialize<NotesSection>(
            JsonSerializer.Serialize(source, JsonOptions), JsonOptions)
            ?? throw new InvalidDataException("Section could not be cloned.");
        clone.Id = Guid.NewGuid();
        foreach (var page in clone.Pages)
        {
            page.Id = Guid.NewGuid();
            foreach (var block in page.Blocks)
            {
                block.Id = Guid.NewGuid();
                foreach (var run in block.Runs) run.Id = Guid.NewGuid();
                if (block.Table is not null)
                    foreach (var cell in block.Table.Rows.SelectMany(row => row.Cells)) cell.Id = Guid.NewGuid();
                if (block.List is not null)
                    foreach (var item in block.List.Items) item.Id = Guid.NewGuid();
            }
            foreach (var canvasObject in page.CanvasObjects) canvasObject.Id = Guid.NewGuid();
        }
        return clone;
    }

    private List<WriteDeletedSectionEntry> ReadDeletedSections()
    {
        if (Document.Metadata is null
            || !Document.Metadata.TryGetValue(DeletedSectionsMetadataKey, out var json)
            || string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<WriteDeletedSectionEntry>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void writeDeletedSections(List<WriteDeletedSectionEntry> trash)
    {
        Document.Metadata ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (trash.Count == 0) Document.Metadata.Remove(DeletedSectionsMetadataKey);
        else Document.Metadata[DeletedSectionsMetadataKey] = JsonSerializer.Serialize(trash, JsonOptions);
    }
}
