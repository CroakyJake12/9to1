namespace HavenOS.Files;

/// <summary>One named grouping inside an organisation (Project sections first).</summary>
public sealed record FilesOrganisationSection(string Id, string Name, int Order, bool Collapsed = false);

/// <summary>One appearance: a reference to a canonical item placed in a section.
/// Removing an entry removes only the appearance, never the original item.</summary>
public sealed record FilesOrganisationEntry(string Id, string ItemId, string SectionId, int Order);

/// <summary>A Files organisation: a typed grouping over canonical items by stable identity.
/// The backing folder (when FolderId is set) is an ordinary provider folder; the organisation
/// record adds sections/entries metadata without becoming a second source of truth for items.</summary>
public sealed record FilesOrganisation(
    string Id,
    string Type,
    string Name,
    string? FolderId,
    List<FilesOrganisationSection> Sections,
    List<FilesOrganisationEntry> Entries)
{
    public const string ProjectType = "Project";
    public const string TreeType = "Tree";
    public const string SmartType = "Smart";
    public const string TimelineType = "Timeline";
    public const string PipelineType = "Pipeline";
    public const string CatalogueType = "Catalogue";
    public const string StashType = "Stash";
    public const string MatrixType = "Matrix";
    public const string SheetType = "Sheet";

    /// <summary>Organisation types backed by a provider folder plus this metadata record
    /// (Folder itself is the provider folder; it has no record).</summary>
    public static readonly IReadOnlyList<string> RecordTypes =
    [
        ProjectType, TreeType, SmartType, TimelineType, PipelineType,
        CatalogueType, StashType, MatrixType, SheetType
    ];

    /// <summary>Bounded key=value;key=value specialised defaults (date source, opening
    /// policy, rule mode, catalogue fields, axes). Additive: records written before this
    /// property existed deserialize with the empty default.</summary>
    public string Settings { get; init; } = "";

    public string Setting(string key) =>
        Settings.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(parts => parts.Length == 2 && parts[0] == key)
            .Select(parts => parts[1]).FirstOrDefault() ?? "";

    /// <summary>Create an organisation of a known type over a committed backing folder,
    /// with the Specification's default specialised metadata for that type.</summary>
    public static FilesOrganisation CreateOrganisation(string type, string name, string? folderId) => type switch
    {
        ProjectType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new(UnsectionedSectionId, UnsectionedSectionName, 0)], []),
        TreeType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new("root", "Root", 0)], []),
        SmartType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new(UnsectionedSectionId, UnsectionedSectionName, 0)], []) { Settings = "mode=All;query=" },
        TimelineType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new(UnsectionedSectionId, UnsectionedSectionName, 0)], []) { Settings = "dateSource=Created" },
        PipelineType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new("stage-1", "Stage 1", 0)], []),
        CatalogueType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new(UnsectionedSectionId, UnsectionedSectionName, 0)], []) { Settings = "fields=Name,Type,Modified" },
        StashType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new(UnsectionedSectionId, UnsectionedSectionName, 0)], []) { Settings = "position=0" },
        MatrixType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new("row-1", "Row 1", 0)], []) { Settings = "columns=Column 1" },
        SheetType => new(Guid.NewGuid().ToString("D"), type, name, folderId,
            [new(UnsectionedSectionId, UnsectionedSectionName, 0)], []) { Settings = "openingPolicy=Pop-up" },
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown Files organisation type.")
    };
    public const string UnsectionedSectionId = "unsectioned";
    public const string UnsectionedSectionName = "Unsectioned";

    public static FilesOrganisation CreateProject(string name, string? folderId) =>
        CreateOrganisation(ProjectType, name, folderId);

    // Record equality must compare Sections/Entries by sequence: the synthesized
    // memberwise equality uses List reference equality, so two loads of the same
    // persisted organisation would otherwise compare unequal.
    public bool Equals(FilesOrganisation? other) =>
        other is not null && EqualityContract == other.EqualityContract && Id == other.Id
        && Type == other.Type && Name == other.Name && FolderId == other.FolderId
        && Settings == other.Settings && Sections.SequenceEqual(other.Sections)
        && Entries.SequenceEqual(other.Entries);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id); hash.Add(Type); hash.Add(Name); hash.Add(FolderId); hash.Add(Settings);
        foreach (var section in Sections) hash.Add(section);
        foreach (var entry in Entries) hash.Add(entry);
        return hash.ToHashCode();
    }

    public string SectionNameForItem(string itemId) =>
        Entries.FirstOrDefault(entry => entry.ItemId == itemId) is { } entry
            ? Sections.FirstOrDefault(section => section.Id == entry.SectionId)?.Name ?? UnsectionedSectionName
            // No appearance entry yet: the item sits in the first section/stage/row.
            : Sections.OrderBy(section => section.Order).FirstOrDefault()?.Name ?? UnsectionedSectionName;
}

public sealed class FilesOrganisationState
{
    public List<FilesOrganisation> Organisations { get; init; } = [];
}

/// <summary>Manages organisation metadata for one Files workspace (organisations.json beside drive.json).</summary>
public sealed class FilesOrganisationStore
{
    private readonly VersionedJsonStateStore<FilesOrganisationState> _store;

    public FilesOrganisationStore(string path) =>
        _store = new VersionedJsonStateStore<FilesOrganisationState>(path, 1, static () => new FilesOrganisationState());

    public async Task<IReadOnlyList<FilesOrganisation>> ListAsync(CancellationToken cancellationToken = default) =>
        (await _store.ReadAsync(cancellationToken).ConfigureAwait(false)).Organisations;

    public async Task<FilesOrganisation?> GetByFolderAsync(string folderId, CancellationToken cancellationToken = default)
    {
        var state = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
        return state.Organisations.FirstOrDefault(org => org.FolderId == folderId);
    }

    public async Task<FilesOrganisation> AddAsync(FilesOrganisation organisation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organisation);
        await _store.UpdateAsync(state => new FilesOrganisationState
        {
            Organisations = [.. state.Organisations.Where(existing => existing.Id != organisation.Id), organisation]
        }, cancellationToken).ConfigureAwait(false);
        return organisation;
    }

    public async Task<FilesOrganisation?> UpdateAsync(FilesOrganisation organisation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organisation);
        FilesOrganisation? updated = null;
        await _store.UpdateAsync(state =>
        {
            if (!state.Organisations.Any(existing => existing.Id == organisation.Id)) return state;
            updated = organisation;
            return new FilesOrganisationState
            {
                Organisations = state.Organisations.Select(existing => existing.Id == organisation.Id ? organisation : existing).ToList()
            };
        }, cancellationToken).ConfigureAwait(false);
        return updated;
    }
}
