namespace Haven.Core;

/// <summary>Forward-only product route aliases. Migration preserves resource segments
/// and grants no authority; the resulting owner must perform fresh admission.</summary>
public static class AppContentRouteMigration
{
    public static AppContentAddress Canonicalize(AppContentAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Namespace == AppContentNamespace.NativeApp && address.Authority == "frame" &&
            address.ResourceSegments.Count == 0) return AppContentAddress.Parse("9to1://imagine");
        if (address.Namespace == AppContentNamespace.NativeApp && address.Authority == "planner" &&
            address.ResourceSegments.Count == 0) return AppContentAddress.Parse("9to1://plan");
        if (address.Namespace != AppContentNamespace.NativeApp || address.Authority is not ("assistants" or "home"))
            return address;
        var suffix = address.ResourceSegments.Count == 0 ? string.Empty : "/" + string.Join("/", address.ResourceSegments);
        // The Home canvas belongs to Browse. The canonical destination still
        // passes through the registered route and current profile checks.
        return AppContentAddress.Parse((address.Authority == "home" ? "browse://home" : "9to1://spaces/assistants") + suffix);
    }
}
