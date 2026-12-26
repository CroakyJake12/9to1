using Haven.Core;

namespace Haven.Desktop.Services;

internal sealed record EditorDocumentLocation(AppContentAddress Address, string Title, bool Bookmarkable)
{
    internal static Guid? ReadTarget(AppContentAddress address, string app)
    {
        if (address.Namespace != AppContentNamespace.NativeApp || address.Authority != app)
            throw new UnauthorizedAccessException("This location belongs to a different app.");
        if (address.ResourceSegments.Count == 0) return null;
        if (address.ResourceSegments is ["document", var value] &&
            Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty) return id;
        throw new NotSupportedException("Choose a saved document from the library.");
    }

    internal static EditorDocumentLocation For(string app, string library, Guid? id, string? title)
    {
        var stored = id.HasValue && id.Value != Guid.Empty;
        var destination = stored ? $"9to1://{app}/document/{id:D}" : $"9to1://{app}";
        var label = string.IsNullOrWhiteSpace(title) ? library : title.ReplaceLineEndings(" ").Trim();
        return new(AppContentAddress.Parse(destination), label, stored || title is null);
    }
}
