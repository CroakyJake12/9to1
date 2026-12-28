using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Shell;

namespace Haven.Desktop;

public sealed partial class App
{
    // An opt-in, current-view receipt, not a second route registry. Never write route values,
    // title, control names, profile/record IDs, binding values, source text or filesystem paths.
    private async Task WriteRouteOwnerReceiptAsync(string outputDir, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        var id = Guid.NewGuid().ToString("N");
        var receipt = new Dictionary<string, object?>
        {
            ["schema"] = 1,
            ["captureId"] = id,
            ["timestamp"] = DateTimeOffset.UtcNow,
            ["platform"] = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" :
                OperatingSystem.IsAndroid() ? "Android" : OperatingSystem.IsMacOS() ? "macOS" : "Other",
            ["build"] = CodeIdentity(typeof(App)),
        };
#if !ANDROID
        receipt["entryProduct"] = OriginalInitialProduct ?? "haven";
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
        {
            try
            {
                if (window.DataContext is UnifiedWorkspaceHost unified && ReferenceEquals(unified, _actualUnifiedWorkspace))
                    receipt["mounted"] = unified.ObserveRouteOwnerReceipt(window);
                else if (window.DataContext is MainView shell)
                    receipt["mounted"] = ObserveLegacyRouteOwnerReceipt(window, shell);
                else receipt["mounted"] = new { status = "unknown", reason = "no-recognized-shell" };
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                receipt["mounted"] = new { status = "unknown", reason = error.GetType().Name };
            }
        }
        else receipt["mounted"] = new { status = "unknown", reason = "no-desktop-window" };
#else
        receipt["mounted"] = new { status = "unknown", reason = "desktop-receipt-only" };
#endif
        Directory.CreateDirectory(outputDir);
        var path = Path.Combine(outputDir, $"route-owner-receipt-{id}.json");
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }), token);
        token.ThrowIfCancellationRequested();
        File.Move(temporary, path, overwrite: false);
    }

    private static object CodeIdentity(Type type) => new
    {
        type = type.FullName,
        assembly = type.Assembly.FullName,
        moduleVersionId = type.Module.ModuleVersionId,
    };

#if !ANDROID
    private static bool Mounted(Control control, Window window) => control.IsAttachedToVisualTree() &&
        control.IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(control), window);

    private static object ObserveLegacyRouteOwnerReceipt(Window window, MainView shell)
    {
        if (!Mounted(shell, window)) return new { shell = "MainView", status = "unknown", reason = "shell-not-mounted" };
        var page = shell.CurrentPage;
        Control[] matches = page is Control control && Mounted(control, window) ? new[] { control } :
            page is null ? [] : shell.GetVisualDescendants().OfType<Control>()
                .Where(item => Mounted(item, window) && ReferenceEquals(item.DataContext, page))
                .Where(item => !item.GetVisualAncestors().OfType<Control>().Any(parent => ReferenceEquals(parent.DataContext, page)))
                .Take(2).ToArray();
        if (matches.Length != 1) return new { shell = "MainView", edition = shell.Edition.ToString(),
            routeCategory = shell.CurrentSurface.ToString(), status = "unknown", reason = "no-unique-mounted-page" };
        return new { shell = "MainView", edition = shell.Edition.ToString(), routeCategory = shell.CurrentSurface.ToString(),
            status = "mounted", pageOwner = CodeIdentity(matches[0].GetType()), layout = ObserveLayouts(matches[0], window) };
    }

    internal sealed partial class UnifiedWorkspaceHost
    {
        internal object ObserveRouteOwnerReceipt(Window window)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (!IsCurrent || !Mounted(this, window) || _chrome is not { } chrome || _actor is not { } actor)
                return new { shell = "UnifiedWorkspaceHost", status = "unknown", reason = "host-not-current" };
            var tab = chrome.State.SelectedTab;
            if (tab.Privacy != BrowserTabPrivacy.Standard || tab.ProfileId != actor.ProfileId)
                return new { shell = "UnifiedWorkspaceHost", status = "unknown", reason = "nonstandard-or-stale-tab" };
            var session = chrome.ObserveOriginalAppContent(tab.Id);
            var registered = NativeAppContentRegistry.ObserveMountedOwner(session, tab.Id, tab.ProfileId);
            if (registered is null || !Mounted(registered.View, window))
                return new { shell = "UnifiedWorkspaceHost", routeCategory = tab.Address.Namespace.ToString(),
                    status = "unknown", reason = "no-current-mounted-registered-owner" };
            var layout = ObserveLayouts(registered.View, window);
            var sharedOverlay = _workWidget is { } work && Mounted(work, window)
                ? new { owner = CodeIdentity(work.GetType()), layout = ObserveLayouts(work, window) } : null;
            if (!IsCurrent || chrome.State.SelectedTabId != tab.Id || !ReferenceEquals(chrome.ObserveOriginalAppContent(tab.Id), session) ||
                NativeAppContentRegistry.ObserveMountedOwner(session, tab.Id, tab.ProfileId) is not { } current ||
                !ReferenceEquals(current.View, registered.View) || !Mounted(current.View, window))
                return new { shell = "UnifiedWorkspaceHost", status = "unknown", reason = "mount-changed" };
            return new { shell = "UnifiedWorkspaceHost", edition = "Unified", routeCategory = registered.RouteKind,
                appKey = registered.AppKey, factoryOwner = CodeIdentity(registered.Factory), sessionOwner = CodeIdentity(registered.Session),
                status = "mounted", pageOwner = CodeIdentity(registered.View.GetType()),
                directChildOwner = registered.View is ContentControl { Content: Control child } && Mounted(child, window) ? CodeIdentity(child.GetType()) : null,
                layout, sharedOverlay };
        }
    }

    private static object ObserveLayouts(Control root, Window window)
    {
        // Bounded traversal of the actual visible route subtree. We do not infer layout from
        // a filename, search source checkouts, reflect app state, or inspect rendered values.
        const int maxControls = 5000, maxOrigins = 64;
        var controls = root.GetVisualDescendants().OfType<Control>().Prepend(root).Take(maxControls + 1).ToArray();
        var origins = controls.Take(maxControls).Where(item => Mounted(item, window))
            .Select(CuiControlLoader.ObserveLoadedSource).OfType<CuiControlLoader.LoadedSourceOrigin>()
            .Distinct().Take(maxOrigins + 1).ToArray();
        var sources = new List<object>();
        long remainingResourceBytes = 16_000_000;
        foreach (var origin in origins.Take(maxOrigins))
        {
            object resource;
            try { resource = MatchEmbeddedLayout(origin, ref remainingResourceBytes); }
            catch (Exception error) when (error is not OutOfMemoryException)
            { resource = new { status = "unknown", reason = error.GetType().Name }; }
            sources.Add(new { dispatcher = origin.DispatcherType, resource });
        }
        return new { truncated = controls.Length > maxControls || origins.Length > maxOrigins,
            sources, status = origins.Length == 0 ? "no-observed-cui-origin" : "observed-cui-roots" };
    }

    private static object MatchEmbeddedLayout(CuiControlLoader.LoadedSourceOrigin origin, ref long remainingResourceBytes)
    {
        // Parser provenance uses the exact decoded text. Match it against a real loaded
        // first-party embedded resource, then report its raw bytes hash. No arbitrary
        // sourceName or unmatched hash (which might describe a user-authored layout) escapes.
        if (origin.Compiled is { } compiled && IsFirstPartyName(compiled.EmbeddedBundle.AssemblyName))
            return new { status = "admitted-compiled-embedded-document", compilerDeclaredSource = compiled.Source,
                compilerDeclaredSourceSha256 = compiled.DeclaredSourceSha256, embeddedBundle = compiled.EmbeddedBundle };
        if (origin.ParsedTextSha256 is not { } expected) return new { status = "unknown", reason = "no-embedded-provenance" };
        var file = Path.GetFileName(origin.SourceName);
        if (string.IsNullOrWhiteSpace(file) || !file.EndsWith(".cui", StringComparison.OrdinalIgnoreCase))
            return new { status = "unknown", reason = "no-cui-resource-name" };
        var matches = new List<object>();
        var candidates = 0;
        const int maxCandidates = 64, maxBytes = 8_000_000;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(IsFirstParty))
        {
            foreach (var name in assembly.GetManifestResourceNames().Where(name => name == file || name.EndsWith("." + file, StringComparison.Ordinal)))
            {
                if (++candidates > maxCandidates) return new { status = "unknown", reason = "resource-search-bounded" };
                using var stream = assembly.GetManifestResourceStream(name);
                if (stream is null || !stream.CanSeek || stream.Length > maxBytes) continue;
                if (stream.Length > remainingResourceBytes) return new { status = "unknown", reason = "resource-byte-budget" };
                remainingResourceBytes -= stream.Length;
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                bytes.Position = 0;
                using var reader = new StreamReader(bytes, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reader.ReadToEnd())));
                if (!string.Equals(fingerprint, expected, StringComparison.Ordinal)) continue;
                matches.Add(new { name, assembly = assembly.FullName, moduleVersionId = assembly.ManifestModule.ModuleVersionId,
                    sha256 = Convert.ToHexString(SHA256.HashData(bytes.ToArray())), size = bytes.Length });
            }
        }
        return matches.Count == 1 ? new { status = "matched-embedded-text", match = matches[0] } :
            new { status = "unknown", reason = matches.Count == 0 ? "no-exact-embedded-match" : "ambiguous-identical-embedded-resources" };

        static bool IsFirstParty(Assembly assembly)
        {
            if (assembly.IsDynamic) return false;
            return IsFirstPartyName(assembly.GetName().Name ?? "");
        }
    }

    private static bool IsFirstPartyName(string name) => name == "Haven" || name.StartsWith("Haven.", StringComparison.Ordinal) ||
        name.StartsWith("HavenOS.", StringComparison.Ordinal) || name.StartsWith("CakeOS.", StringComparison.Ordinal) ||
        name.StartsWith("NineToOne.", StringComparison.Ordinal);
#endif
}
