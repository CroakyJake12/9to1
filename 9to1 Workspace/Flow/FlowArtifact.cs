using System.Collections.ObjectModel;
using System.Text.Json;
using Haven.Core;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Flow;

/// <summary>
/// An owned, immutable native Flow snapshot. Its ordered content is the existing shared
/// productivity bundle, including opaque objects whose owner is not available here.
/// This value supplies neither Files identity/CAS nor read, write or rendering authority.
/// </summary>
public sealed class FlowArtifact
{
    public Guid ArtifactId { get; }
    public Guid RevisionId { get; }
    public string Title { get; }
    public HomeProductivityObjectBundle Content { get; }
    public IReadOnlyDictionary<string, JsonElement> Extensions { get; }
    public HomeProductivityArtifactRevision OwnerRevision => new(VersionId: RevisionId);

    public FlowArtifact(Guid artifactId, Guid revisionId, string title, HomeProductivityObjectBundle content,
        IReadOnlyDictionary<string, JsonElement>? extensions = null)
    {
        if (artifactId == Guid.Empty || revisionId == Guid.Empty)
            throw new ArgumentException("Flow requires explicit artifact and owner revision GUIDs.");
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(content);
        ArtifactId = artifactId;
        RevisionId = revisionId;
        Title = title;
        Content = Snapshot(content);
        Extensions = new ReadOnlyDictionary<string, JsonElement>((extensions ??
            new Dictionary<string, JsonElement>()).ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal));
    }

    /// <summary>Creates only an unsaved native value. The explicit empty run can be selected
    /// by the shared Notes-v2 editor without manufacturing identities during a later read.</summary>
    public static FlowArtifact CreateBlank(string title = "Untitled Flow")
    {
        var paragraph = HomeNotesSharedObjects.Project(new NotesBlock
        {
            Id = Guid.NewGuid(), Kind = NotesBlockKind.Paragraph, StyleId = string.Empty,
            PlainText = string.Empty,
            Runs = [new NotesTextRun { Id = Guid.NewGuid(), Text = string.Empty }]
        });
        var empty = JsonSerializer.SerializeToElement(new { });
        return new(Guid.NewGuid(), Guid.NewGuid(), title,
            new(1, [paragraph], [], [], empty, JsonSerializer.SerializeToElement(new { text = string.Empty })));
    }


    /// <summary>Inserts a new owned paragraph after the named object (or at
    /// the end when the anchor is missing). Pure transform: the session
    /// owner decides whether this becomes a reviewed commit or draft.</summary>
    public FlowArtifact WithInsertedParagraph(Guid? afterObjectId, string text)
    {
        var paragraph = HomeNotesSharedObjects.Project(new NotesBlock
        {
            Id = Guid.NewGuid(), Kind = NotesBlockKind.Paragraph, StyleId = string.Empty,
            PlainText = text ?? string.Empty,
            Runs = [new NotesTextRun { Id = Guid.NewGuid(), Text = text ?? string.Empty }]
        });
        var objects = Content.Objects.ToList();
        var index = afterObjectId is { } anchor ? objects.FindIndex(item => item.ObjectId == anchor) : -1;
        objects.Insert(index >= 0 ? index + 1 : objects.Count, paragraph);
        return WithObjects(objects);
    }

    public FlowArtifact WithCopiedBlocks(Guid? afterObjectId, IReadOnlyList<HomeProductivityObject> copies)
    {
        var objects = Content.Objects.ToList();
        var index = objects.FindIndex(item => item.ObjectId == afterObjectId);
        objects.InsertRange(index < 0 ? objects.Count : index + 1, copies);
        return WithObjects(objects);
    }

    public FlowArtifact WithMovedObject(Guid objectId, int destinationIndex)
    {
        var objects = Content.Objects.ToList();
        var from = objects.FindIndex(item => item.ObjectId == objectId);
        if (from < 0) throw new ArgumentException("Select an existing Flow object.", nameof(objectId));
        var to = Math.Clamp(destinationIndex, 0, objects.Count - 1);
        if (from == to) return this;
        var moved = objects[from];
        objects.RemoveAt(from);
        objects.Insert(to, moved);
        return WithObjects(objects);
    }

    /// <summary>Duplicates an owned object with a new object identity (and,
    /// for paragraphs, new run identities) right after the original.</summary>
    public FlowArtifact WithDuplicatedObject(Guid objectId)
    {
        var objects = Content.Objects.ToList();
        var index = objects.FindIndex(item => item.ObjectId == objectId);
        if (index < 0) throw new ArgumentException("Select an existing Flow object.", nameof(objectId));
        var source = objects[index];
        HomeProductivityObject duplicate;
        if (source.ObjectType == "text.paragraph" && source.SchemaVersion == 2)
        {
            var block = HomeNotesSharedObjects.Read(source);
            var copy = JsonSerializer.Deserialize<NotesBlock>(JsonSerializer.Serialize(block))
                ?? throw new InvalidDataException("The Flow paragraph could not be duplicated.");
            copy.Id = Guid.NewGuid();
            foreach (var run in copy.Runs) run.Id = Guid.NewGuid();
            duplicate = HomeNotesSharedObjects.Project(copy) with
            {
                Formatting = source.Formatting,
                Accessibility = source.Accessibility,
                Layout = source.Layout,
                Extensions = source.Extensions
            };
        }
        else
        {
            duplicate = source with { ObjectId = Guid.NewGuid() };
        }
        objects.Insert(index + 1, duplicate);
        return WithObjects(objects);
    }

    /// <summary>Inserts a host-supplied source section object (s8.B.e.ii.2):
    /// the object keeps its canonical identity/content; placement policy
    /// and layout are recorded separately via WithPlacementPolicy.</summary>
    public FlowArtifact WithInsertedObject(HomeProductivityObject sourceObject, Guid? afterObjectId)
    {
        ArgumentNullException.ThrowIfNull(sourceObject);
        var objects = Content.Objects.ToList();
        var index = afterObjectId is { } anchor ? objects.FindIndex(item => item.ObjectId == anchor) : -1;
        if (objects.Any(item => item.ObjectId == sourceObject.ObjectId))
            throw new ArgumentException("Choose a distinct source section.", nameof(sourceObject));
        objects.Insert(index >= 0 ? index + 1 : objects.Count, SnapshotObject(sourceObject));
        return WithObjects(objects);
    }

    /// <summary>Stamps Live/Pinned placement policy + width/spacing layout on
    /// one placement object (e.iii.1-3). Policy lives in the placement's own
    /// extensions so the canonical source object is never modified.</summary>
    public FlowArtifact WithPlacement(Guid objectId, bool live,
        string widthMode = "Standard", double? customWidth = null,
        double spaceBefore = 0, double spaceAfter = 0)
    {
        var objects = Content.Objects.ToList();
        var index = objects.FindIndex(item => item.ObjectId == objectId);
        if (index < 0) throw new ArgumentException("Select an existing Flow object.", nameof(objectId));
        var placement = JsonSerializer.SerializeToElement(new
        {
            policy = live ? "Live" : "Pinned",
            widthMode = string.IsNullOrWhiteSpace(widthMode) ? "Standard" : widthMode.Trim(),
            customWidth,
            spaceBefore = Math.Max(0, double.IsFinite(spaceBefore) ? spaceBefore : 0),
            spaceAfter = Math.Max(0, double.IsFinite(spaceAfter) ? spaceAfter : 0)
        });
        var extensions = new Dictionary<string, JsonElement>(
            objects[index].Extensions ?? new Dictionary<string, JsonElement>(), StringComparer.Ordinal)
        {
            ["flow.placement"] = placement
        };
        objects[index] = objects[index] with { Extensions = new ReadOnlyDictionary<string, JsonElement>(extensions) };
        return WithObjects(objects);
    }

    /// <summary>Replaces placed objects with fresh source content while
    /// preserving each placement's own policy/layout stamps (e.iii.7).</summary>
    public FlowArtifact WithReplacedObjects(IReadOnlyList<HomeProductivityObject> freshObjects)
    {
        ArgumentNullException.ThrowIfNull(freshObjects);
        var freshById = freshObjects.ToDictionary(item => item.ObjectId);
        var objects = Content.Objects.Select(current =>
        {
            if (!freshById.TryGetValue(current.ObjectId, out var fresh) ||
                PlacementPolicy(current.ObjectId) != "Live") return current;
            var extensions = new Dictionary<string, JsonElement>(
                fresh.Extensions ?? new Dictionary<string, JsonElement>(), StringComparer.Ordinal);
            if (current.Extensions is not null
                && current.Extensions.TryGetValue("flow.placement", out var placement))
                extensions["flow.placement"] = placement;
            RetainCaption(current, extensions);
            return fresh with
            {
                Layout = current.Layout,
                Extensions = new ReadOnlyDictionary<string, JsonElement>(extensions)
            };
        }).ToArray();
        return WithObjects(objects);
    }

    /// <summary>e.ii.5 Flow-owned caption text stored on the placement's own
    /// extensions; source-derived references inside captions stay citations,
    /// never an editable copy of the original.</summary>
    public FlowArtifact WithCaption(Guid objectId, string? caption)
    {
        var objects = Content.Objects.ToList();
        var index = objects.FindIndex(item => item.ObjectId == objectId);
        if (index < 0) throw new ArgumentException("Select an existing Flow object.", nameof(objectId));
        var extensions = new Dictionary<string, JsonElement>(
            objects[index].Extensions ?? new Dictionary<string, JsonElement>(), StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(caption)) extensions.Remove("flow.caption");
        else extensions["flow.caption"] = JsonSerializer.SerializeToElement(caption.Trim());
        objects[index] = objects[index] with
        {
            Extensions = new ReadOnlyDictionary<string, JsonElement>(extensions)
        };
        return WithObjects(objects);
    }

    public string? CaptionOf(Guid objectId)
    {
        var item = Content.Objects.FirstOrDefault(candidate => candidate.ObjectId == objectId);
        return item?.Extensions is not null
            && item.Extensions.TryGetValue("flow.caption", out var caption)
            && caption.ValueKind == JsonValueKind.String
            ? caption.GetString() : null;
    }

    /// <summary>e.iii.5 change-source: swaps the placement's source object at
    /// the same position, preserving its placement policy stamp.</summary>
    public FlowArtifact WithSourceReplacement(Guid objectId, HomeProductivityObject freshObject)
    {
        ArgumentNullException.ThrowIfNull(freshObject);
        var objects = Content.Objects.ToList();
        var index = objects.FindIndex(item => item.ObjectId == objectId);
        if (index < 0) throw new ArgumentException("Select an existing Flow object.", nameof(objectId));
        var current = objects[index];
        if (objects.Any(item => item.ObjectId != objectId && item.ObjectId == freshObject.ObjectId))
            throw new ArgumentException("Choose a distinct source section.", nameof(freshObject));
        var replacement = SnapshotObject(freshObject);
        if (current.Extensions is not null
            && current.Extensions.TryGetValue("flow.placement", out var placement))
        {
            var extensions = new Dictionary<string, JsonElement>(
                replacement.Extensions ?? new Dictionary<string, JsonElement>(), StringComparer.Ordinal)
            {
                ["flow.placement"] = placement
            };
            RetainCaption(current, extensions);
            replacement = replacement with { Extensions = new ReadOnlyDictionary<string, JsonElement>(extensions) };
        }
        objects[index] = replacement;
        return WithObjects(objects);
    }

    /// <summary>Readable HTML export (e.iv.4): paragraphs/headings/lists from
    /// the shared notes projection; other objects degrade to their type label
    /// with the source object retained in native export.</summary>
    public string ToHtml()
    {
        static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        var builder = new System.Text.StringBuilder();
        builder.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>")
            .Append(Escape(Title)).Append("</title></head><body><h1>").Append(Escape(Title)).Append("</h1>");
        foreach (var item in Content.Objects)
        {
            if (item.ObjectType == "text.paragraph" && item.SchemaVersion == 2)
            {
                var block = HomeNotesSharedObjects.Read(item);
                var tag = block.Kind == NotesBlockKind.Heading ? "h2" : "p";
                builder.Append('<').Append(tag).Append('>').Append(Escape(block.PlainText))
                    .Append("</").Append(tag).Append('>');
            }
            else if (item.ObjectType == "text.heading" && item.SchemaVersion == 1)
            {
                var block = HomeNotesSharedObjects.Read(item);
                builder.Append("<h2>").Append(Escape(block.PlainText)).Append("</h2>");
            }
            else
            {
                builder.Append("<p><em>").Append(Escape(item.ObjectType)).Append(" preserved in native Flow</em></p>");
            }
            if (CaptionOf(item.ObjectId) is { } caption)
                builder.Append("<p><small>").Append(Escape(caption)).Append("</small></p>");
        }
        return builder.Append("</body></html>").ToString();
    }

    private static void RetainCaption(HomeProductivityObject item, Dictionary<string, JsonElement> extensions)
    {
        if (item.Extensions?.TryGetValue("flow.caption", out var caption) == true)
            extensions["flow.caption"] = caption;
        else extensions.Remove("flow.caption");
    }

    public FlowArtifact WithRevisionPolicy(Guid objectId, bool live)
    {
        var item = Content.Objects.Single(value => value.ObjectId == objectId);
        var layout = item.Extensions!["flow.placement"];
        var updated = layout.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value);
        updated["policy"] = JsonSerializer.SerializeToElement(live ? "Live" : "Pinned");
        var extensions = new Dictionary<string, JsonElement>(item.Extensions!)
        {
            ["flow.placement"] = JsonSerializer.SerializeToElement(updated)
        };
        return WithObjects(Content.Objects.Select(value => value.ObjectId == objectId
            ? value with { Extensions = extensions } : value).ToArray());
    }

    public string? PlacementPolicy(Guid objectId)
    {
        var item = Content.Objects.FirstOrDefault(candidate => candidate.ObjectId == objectId);
        if (item?.Extensions is null || !item.Extensions.TryGetValue("flow.placement", out var placement)
            || placement.ValueKind != JsonValueKind.Object
            || !placement.TryGetProperty("policy", out var policy)) return null;
        return policy.GetString();
    }

    private FlowArtifact WithObjects(IReadOnlyList<HomeProductivityObject> objects) =>
        new(ArtifactId, Guid.NewGuid(), Title,
            Content with { Objects = Array.AsReadOnly(objects.ToArray()) }, Extensions);

    private static HomeProductivityObjectBundle Snapshot(HomeProductivityObjectBundle source)
    {
        if (source.Objects is null || source.Styles is null || source.AssetReferences is null)
            throw new InvalidDataException("The shared Flow collections must be explicit.");
        return source with
        {
            Objects = Array.AsReadOnly(source.Objects.Select(SnapshotObject).ToArray()),
            Styles = Array.AsReadOnly(source.Styles.Select(SnapshotStyle).ToArray()),
            AssetReferences = Array.AsReadOnly(source.AssetReferences.ToArray()),
            Accessibility = source.Accessibility.Clone(), PortableFallback = source.PortableFallback.Clone(),
            Extensions = SnapshotExtensions(source.Extensions)
        };
    }

    private static HomeProductivityObject SnapshotObject(HomeProductivityObject source)
    {
        if (source is null || source.AssetReferences is null)
            throw new InvalidDataException("A shared Flow object and its asset references must be explicit.");
        return source with
        {
            Content = source.Content.Clone(), Formatting = source.Formatting.Clone(),
            Accessibility = source.Accessibility.Clone(), Layout = source.Layout.Clone(),
            AssetReferences = Array.AsReadOnly(source.AssetReferences.ToArray()),
            Extensions = SnapshotExtensions(source.Extensions)
        };
    }

    private static HomeProductivityStyle SnapshotStyle(HomeProductivityStyle source)
    {
        if (source is null || source.BasedOnStyleIds is null)
            throw new InvalidDataException("A shared Flow style and its dependencies must be explicit.");
        return source with
        {
            Properties = source.Properties.Clone(), AppExtensions = source.AppExtensions?.Clone(),
            BasedOnStyleIds = Array.AsReadOnly(source.BasedOnStyleIds.ToArray())
        };
    }

    private static IDictionary<string, JsonElement>? SnapshotExtensions(IDictionary<string, JsonElement>? source) =>
        source is null ? null : new ReadOnlyDictionary<string, JsonElement>(
            source.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal));
}
