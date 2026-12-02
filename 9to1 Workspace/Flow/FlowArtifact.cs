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
