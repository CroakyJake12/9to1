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
    public const string UnsectionedSectionId = "unsectioned";
    public const string UnsectionedSectionName = "Unsectioned";

    public static FilesOrganisation CreateProject(string name, string? folderId) => new(
        Guid.NewGuid().ToString("D"), ProjectType, name, folderId,
        [new(UnsectionedSectionId, UnsectionedSectionName, 0)],
        []);

    public string? SectionNameForItem(string itemId) =>
        Entries.FirstOrDefault(entry => entry.ItemId == itemId) is { } entry
            ? Sections.FirstOrDefault(section => section.Id == entry.SectionId)?.Name ?? UnsectionedSectionName
            : UnsectionedSectionName;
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
