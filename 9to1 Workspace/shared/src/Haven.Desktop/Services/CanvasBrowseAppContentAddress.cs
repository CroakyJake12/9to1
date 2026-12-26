using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>Presentation location only. A native URI never supplies Home, Files or execution authority.</summary>
internal sealed record CanvasBrowseAppContentAddress(Guid? Store = null, Guid? File = null)
{
    internal static CanvasBrowseAppContentAddress Parse(AppContentAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Namespace != AppContentNamespace.NativeApp || address.Authority != "canvas")
            throw new UnauthorizedAccessException("Select the registered native Canvas application.");
        var segments = address.ResourceSegments;
        if (segments.Count == 0) return new();
        if (segments.Count == 3 && segments[0] == "file" &&
            Guid.TryParseExact(segments[1], "D", out var store) && store != Guid.Empty &&
            Guid.TryParseExact(segments[2], "D", out var file) && file != Guid.Empty)
            return new(store, file);
        throw new NotSupportedException("Choose a drawing from Canvas or Files.");
    }

    internal static AppContentAddress ForFile(Guid store, Guid file)
    {
        if (store == Guid.Empty || file == Guid.Empty)
            throw new ArgumentException("An existing Canvas location requires a store and a file.");
        return AppContentAddress.Parse($"9to1://canvas/file/{store:D}/{file:D}");
    }
}
