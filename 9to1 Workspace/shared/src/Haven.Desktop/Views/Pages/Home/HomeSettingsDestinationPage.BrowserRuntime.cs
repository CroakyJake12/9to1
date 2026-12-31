using Avalonia.Controls;
using Avalonia.Platform.Storage;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private sealed record RuntimeReview(BrowseEngineKind Engine, string? Path, string Name);
    private RuntimeReview? _runtimeReview;

    private void PublishBrowserRuntimes(BrowseChrome browser)
    {
        _bindings.Set("CanAttachRuntime", browser.CanAttachBrowserRuntime);
        if (!browser.CanAttachBrowserRuntime) return;
        _bindings.Set("AttachedRuntimes", browser.AttachedBrowserRuntimes.Select(runtime => new Dictionary<string, object?>
        {
            ["Key"] = runtime.Engine.ToString(), ["Target"] = runtime, ["Name"] = runtime.Name
        }).ToArray());
        _bindings.Set("RuntimeReviewOpen", _runtimeReview != null);
        _bindings.Set("RuntimeListOpen", _runtimeReview == null);
        if (_runtimeReview is not { } review) return;
        _bindings.Set("RuntimeName", review.Name);
        _bindings.Set("RuntimePrompt", review.Path == null ? "Detach this package from your profile?" :
            $"Only verified Linux x64 engine packages are accepted. Use this package for future {EngineName(review.Engine)} tabs?");
        _bindings.Set("RuntimeAction", review.Path == null ? "Detach package" : "Verify and attach");
    }

    private async Task ChangeRuntimeAsync(string command, object? parameter, BrowseChrome browser,
        Func<bool> current, CancellationToken token)
    {
        if (!current() || !browser.CanAttachBrowserRuntime) return;
        if (command == "Browser.CancelRuntime") { _runtimeReview = null; return; }
        if (command == "Browser.ConfirmRuntime")
        {
            if (_runtimeReview is not { } accepted) return;
            if (accepted.Path is { } path)
                await browser.AttachBrowserRuntimeAsync(accepted.Engine, path, token, confirmed: true);
            else
                await browser.DetachBrowserRuntimeAsync(accepted.Engine, token);
            if (current() && ReferenceEquals(_runtimeReview, accepted)) _runtimeReview = null;
            return;
        }
        if (command == "Browser.DetachRuntime")
        {
            if (parameter is BrowseRuntimeInfo runtime && browser.AttachedBrowserRuntimes.Contains(runtime))
                _runtimeReview = new(runtime.Engine, null, runtime.Name);
            return;
        }
        if (command is not ("Browser.AttachChromium" or "Browser.AttachFirefox")) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } picker)
        { _browserNotice = "The file picker is unavailable."; return; }
        var engine = command == "Browser.AttachChromium" ? BrowseEngineKind.Chromium : BrowseEngineKind.Gecko;
        var files = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a " + EngineName(engine) + " package",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Browser engine") { Patterns = ["*.zip", "runtime-manifest.json"] }]
        });
        using var file = files.FirstOrDefault();
        if (file == null || !current() || !await IsAdmittedAsync(token) || !current()) return;
        if (file.TryGetLocalPath() is not { } local || file.Name.Any(char.IsControl))
        { _browserNotice = "Choose a local runtime manifest or ZIP package."; return; }
        _runtimeReview = new(engine, local, file.Name);
    }
}
