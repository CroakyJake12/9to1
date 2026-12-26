using Avalonia.Controls;
using Avalonia.Media;
using NineToOne.Web;

namespace HavenOS.Files.NativeUI;

/// <summary>Files uses the platform icon catalogue. Legacy keys resolve to
/// the same paths as Haven and keep the current button foreground.</summary>
internal static class FilesNativeNavigationIcons
{
    internal static IImage? Resolve(string source, Control target)
    {
        var key = source switch
        {
            "files:back" => "arrow-left",
            "files:forward" => "arrow-right",
            "files:up" => "arrow-up",
            "files:refresh" => "refresh",
            "files:folder-outline" => "folder",
            "files:close" => "close",
            _ when source.StartsWith("icon:", StringComparison.Ordinal) => source[5..],
            _ => null
        };
        return key is null ? null : BrowserCanonicalIcons.ResolveCatalogIcon(key, target);
    }
}
