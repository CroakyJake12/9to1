namespace Haven.Core;

/// <summary>Per-tab navigation metadata for a previously admitted Files-backed writable Board.
/// Neither this hint nor its source address grants a read, write, profile or route capability.</summary>
public sealed record BoardPageRestoreHint(Guid TabId, Guid DocumentId, Guid RevisionId,
    string ProfileId, string SourceAddress, string PageId)
{
    /// <summary>Pure fail-closed metadata check. The actual Board factory still admits the
    /// exact file identity and selects only a valid navigable page of its own document.</summary>
    public bool Matches(Guid tabId, string profileId, AppContentAddress address)
    {
        if (TabId == Guid.Empty || TabId != tabId || DocumentId == Guid.Empty || RevisionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(ProfileId) || ProfileId.Length > 256 || ProfileId.Any(char.IsControl) ||
            !StringComparer.Ordinal.Equals(ProfileId, profileId) ||
            string.IsNullOrWhiteSpace(PageId) || PageId.Length > 128 || PageId.Any(char.IsControl) ||
            !StringComparer.Ordinal.Equals(SourceAddress, address.Value) ||
            address.Namespace != AppContentNamespace.NativeApp || address.Authority != "boards" ||
            address.ResourceSegments is not ["files-edit", var store, var folder, var file, var revision, var document])
            return false;
        return IsCanonicalId(store) && IsCanonicalId(folder) && IsCanonicalId(file) &&
            revision == RevisionId.ToString("D") && document == DocumentId.ToString("D");
    }

    private static bool IsCanonicalId(string text) => Guid.TryParseExact(text, "D", out var value) &&
        value != Guid.Empty && text == value.ToString("D");
}
