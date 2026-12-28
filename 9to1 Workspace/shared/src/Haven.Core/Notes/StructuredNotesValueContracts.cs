namespace Haven.Core;

/// <summary>
/// Identity and text facet common to the original Notes and rich Boards models.
/// Identity types and all other persisted fields remain owned by each model.
/// These contracts add no serialized data or storage authority.
/// </summary>
public interface IStructuredNotesText<TIdentity>
{
    TIdentity Id { get; }
    string Text { get; set; }
}

public interface IStructuredNotesListItem<TIdentity> : IStructuredNotesText<TIdentity>
{
    bool Checked { get; set; }
    int Level { get; set; }
}

public interface IStructuredNotesTableCell<TIdentity> : IStructuredNotesText<TIdentity>
{
}

public interface IStructuredNotesTableRow<TCell>
{
    List<TCell> Cells { get; }
}
