using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Browser;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal Func<BrowseChrome?>? BrowserOwner { get; init; }
    private string _siteFilter = "", _siteDomain = "", _browserNotice = "";
    private bool _browserSaving;
    private BrowseExtensionInfo? _extensionReview;
    private bool _reviewRemoval;
    private long _browserVisit;

    private void RefreshBrowserHost()
    {
        if (!IsAlive || !_active) return;
        if (!SettingsTabSelected)
        {
            // The owner retains inactive tabs. A review must never follow a
            // different selected tab or authorise a delayed file-picker result.
            ++_browserVisit;
            _extensionReview = null;
            _runtimeReview = null;
            return;
        }
        // Restored settings can mount before the browser owner has published
        // its first snapshot. Also pick up changes made from a site's menu.
        PublishDirectory();
        PublishBrowserPreferences();
    }

    private void ResetBrowserReview()
    {
        ++_browserVisit;
        EndWebsiteEdit();
        _runtimeReview = null;
        _extensionReview = null;
        _siteFilter = _siteDomain = _browserNotice = "";
    }

    private void RegisterBrowserPreferences()
    {
        RegisterWebsiteInputs();
        BindOption("BrowserRecordsHistory", "Browser.History");
        BindOption("BrowserRestoresTabs", "Browser.Restore");
        BindOption("BrowserSystemDpi", "Browser.SystemDpi");
        BindOption("BrowserDoNotTrack", "Browser.DoNotTrack");
        BindOption("BrowserThirdParty", "Browser.ThirdParty");
        BindOption("PreserveNetworkLog", "Browser.Preserve");
        BindOption("DisableInspectorCache", "Browser.Cache");
        void BindOption(string key, string command)
        {
            _bindings.Set(key, false);
            _bindings.OnInput(key, input =>
            {
                if (input is bool desired && _bindings.Get(key) is bool current && current != desired)
                    RequestBrowserChange(command, desired);
            });
        }

        _bindings.Set("BrowserSiteFilter", "");
        _bindings.Set("BrowserDomain", "");
        _bindings.OnInput("BrowserSiteFilter", value =>
        {
            if (value is not string filter || _siteFilter == filter) return;
            _siteFilter = filter;
            PublishBrowserPreferences();
        });
        _bindings.OnInput("BrowserDomain", value =>
        {
            if (value is not string domain || _siteDomain == domain) return;
            _siteDomain = domain;
            _bindings.Set("BrowserDomain", domain);
            _bindings.Set("BrowserCanAdd", domain.Trim().Length > 0);
        });
    }

    private bool CanEditBrowser(string command)
    {
        if (!_active || !IsAlive || !SettingsTabSelected || _unavailable || _browserSaving || BrowserOwner?.Invoke() is not { } browser) return false;
        return command switch
        {
            "Browser.Elements" or "Browser.Console" or "Browser.Network" or "Browser.Right" or
                "Browser.Bottom" or "Browser.Detached" or "Browser.Preserve" =>
                _category == "developer-tools" && browser.EngineAvailable,
            "Browser.Restore" => _category == "window-startup",
            "Browser.History" => _category == "haven-bookmarks",
            "Browser.SystemDpi" => _category == "browser-engines" && SupportsLinuxBrowser(browser),
            "Browser.DoNotTrack" => _category == "site-permissions" && SupportsLinuxBrowser(browser),
            "Browser.ThirdParty" => _category == "site-permissions" && OperatingSystem.IsLinux() &&
                browser.QueryEngineCapability(BrowseEngineKind.Chromium),
            "Browser.Cache" => _category == "developer-tools" && SupportsLinuxBrowser(browser),
            "Browser.AttachChromium" or "Browser.AttachFirefox" or "Browser.DetachRuntime" or
                "Browser.ConfirmRuntime" or "Browser.CancelRuntime" => _category == "browser-engines" && browser.CanAttachBrowserRuntime,
            "Browser.DefaultFirefox" or "Browser.DefaultChromium" or "Browser.SiteFirefox" or
                "Browser.SiteChromium" or "Browser.RemoveSite" => _category == "browser-engines",
            "Browser.NewRule" or "Browser.EditRule" or "Browser.DeleteRule" or
            "Browser.RuleBlock" or "Browser.RuleRedirect" or "Browser.RuleLimit" or
            "Browser.SaveRule" or "Browser.CancelRule" or
            "Browser.Allow" or "Browser.Block" or "Browser.Ask" => _category == "site-permissions",
            "Browser.ImportFirefox" or "Browser.ImportChromium" or "Browser.Review" or
                "Browser.Disable" or "Browser.Remove" or "Browser.Confirm" or "Browser.Cancel" =>
                _category == "extensions" && browser.CanManageBrowserExtensions,
            _ => false
        };
    }

    private void PublishBrowserPreferences()
    {
        var browser = BrowserOwner?.Invoke();
        var history = _category == "haven-bookmarks" && browser != null;
        var startup = _category == "window-startup" && browser != null;
        _bindings.Set("BrowserHistoryVisible", history);
        _bindings.Set("BrowserStartupVisible", startup);
        var inspector = _category == "developer-tools" && browser?.EngineAvailable == true;
        _bindings.Set("InspectorVisible", inspector);
        var engines = _category == "browser-engines" && browser != null;
        var permissions = _category == "site-permissions" && browser != null;
        var packages = _category == "extensions" && browser?.CanManageBrowserExtensions == true;
        _bindings.Set("BrowserEnginesVisible", engines);
        _bindings.Set("BrowserPermissionsVisible", permissions);
        _bindings.Set("BrowserPackagesVisible", packages);
        _bindings.Set("BrowserPanelVisible", engines || permissions || packages || inspector || history || startup);
        if (browser == null || !(engines || permissions || packages || inspector || history || startup)) return;
        _bindings.Set("BrowserReady", !_browserSaving && !_unavailable);
        _bindings.Set("BrowserNotice", _browserSaving ? "Updating…" : _browserNotice);
        _bindings.Set("BrowserHasNotice", _browserSaving || _browserNotice.Length > 0);
        if (history) _bindings.Set("BrowserRecordsHistory", browser.HistoryRecordingEnabled);
        if (startup) _bindings.Set("BrowserRestoresTabs", browser.TabRestoreEnabled);
        if (history || startup) return;
        _bindings.Set("BrowserFirefox", browser.QueryEngineCapability(BrowseEngineKind.Gecko));
        _bindings.Set("BrowserChromium", browser.QueryEngineCapability(BrowseEngineKind.Chromium));
        if (engines || permissions)
        {
            var rendering = browser.BrowserRendering;
            _bindings.Set("BrowserRenderingVisible", SupportsLinuxBrowser(browser));
            _bindings.Set("BrowserSystemDpi", rendering.ForceSystemDpi);
            _bindings.Set("BrowserDoNotTrack", rendering.DoNotTrack);
            _bindings.Set("BrowserThirdParty", rendering.BlockThirdPartyCookiesInChromium);
        }
        if (inspector)
        {
            var preferences = browser.DeveloperToolsPreferences;
            foreach (var panel in new[] { "Elements", "Console", "Network" })
                _bindings.Set("Inspector" + panel, preferences.DefaultPanel == panel);
            foreach (var dock in new[] { "Right", "Bottom", "Detached" })
                _bindings.Set("Inspector" + dock, preferences.DockPosition == dock);
            _bindings.Set("PreserveNetworkLog", preferences.PreserveNetworkLog);
            _bindings.Set("DisableInspectorCache", preferences.DisableCache);
            _bindings.Set("InspectorCacheVisible", SupportsLinuxBrowser(browser));
        }
        if (engines)
        {
            PublishBrowserRuntimes(browser);
            _bindings.Set("BrowserDomain", _siteDomain);
            _bindings.Set("BrowserCanAdd", _siteDomain.Trim().Length > 0);
            _bindings.Set("BrowserDefaultFirefox", browser.ChosenDefault == BrowseEngineKind.Gecko);
            _bindings.Set("BrowserDefaultChromium", browser.ChosenDefault == BrowseEngineKind.Chromium);
            _bindings.Set("BrowserEngineRows", browser.SiteEngineRules.OrderBy(pair => pair.Key)
                .Select(pair => new Dictionary<string, object?>
                {
                    ["Key"] = pair.Key, ["Target"] = pair,
                    ["Chromium"] = pair.Value == BrowseEngineKind.Chromium,
                    ["Firefox"] = pair.Value == BrowseEngineKind.Gecko
                }).ToArray());
        }
        if (permissions)
        {
            PublishWebsiteRules(browser);
            _bindings.Set("BrowserSiteFilter", _siteFilter);
            var rows = browser.SitePermissions.Where(item => item.Origin.Contains(_siteFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.Origin).ThenBy(item => item.Kind)
                .Select(item => new Dictionary<string, object?>
                {
                    ["Key"] = item.Origin + "/" + item.Kind, ["Target"] = item,
                    ["Name"] = item.Origin, ["Permission"] = PermissionLabel(item.Kind),
                    ["Supported"] = browser.CanSetSitePermission(item.Kind),
                    ["StoredOnly"] = !browser.CanSetSitePermission(item.Kind),
                    ["Existing"] = item.Decision == BrowserSitePermissionDecision.Allow ? "Previously allowed" : "Previously blocked",
                    ["Allowed"] = item.Decision == BrowserSitePermissionDecision.Allow,
                    ["Blocked"] = item.Decision == BrowserSitePermissionDecision.Deny
                }).ToArray();
            _bindings.Set("BrowserPermissionRows", rows);
            _bindings.Set("BrowserNoRules", rows.Length == 0);
        }
        if (!packages) return;
        _bindings.Set("BrowserPackagesDisabled", !browser.BrowserExtensionsEnabled);
        var extensions = browser.BrowserExtensions;
        _bindings.Set("BrowserPackageRows", extensions.Select(item => new Dictionary<string, object?>
        {
            ["Key"] = item.Id.ToString("D"), ["Target"] = item, ["Name"] = item.Name,
            ["Detail"] = $"{EngineName(item.Engine)} · {item.Version} · {(item.Enabled ? "On" : "Off")}",
            ["Enabled"] = item.Enabled, ["CanEnable"] = browser.BrowserExtensionsEnabled && !item.Enabled && browser.QueryEngineCapability(item.Engine),
            ["Sites"] = string.Join(Environment.NewLine, item.Matches)
        }).ToArray());
        _bindings.Set("BrowserNoPackages", extensions.Count == 0);
        _bindings.Set("BrowserReviewVisible", _extensionReview != null);
        _bindings.Set("BrowserShowPackages", _extensionReview == null);
        _bindings.Set("BrowserReviewTitle", (_reviewRemoval ? "Remove " : "Enable ") + _extensionReview?.Name + "?");
        _bindings.Set("BrowserReviewSites", _extensionReview == null ? "" : string.Join(Environment.NewLine, _extensionReview.Matches));
        _bindings.Set("BrowserReviewNotice", _reviewRemoval ? "This removes the package from your profile." :
            "This extension can read and change these sites, including sensitive data. Enable only if you trust its source.");
        _bindings.Set("BrowserReviewAction", _reviewRemoval ? "Remove extension" : "Enable extension");
    }

    private static bool SupportsLinuxBrowser(BrowseChrome browser) => OperatingSystem.IsLinux() &&
        (browser.QueryEngineCapability(BrowseEngineKind.Chromium) || browser.QueryEngineCapability(BrowseEngineKind.Gecko));

    private void RequestBrowserChange(string command, bool desired)
    {
        if (!CanEditBrowser(command)) return;
        var action = DispatchAsync(command, desired).AsTask();
        _settingsInputWrite = _settingsInputWrite.IsCompleted ? action : Task.WhenAll(_settingsInputWrite, action);
        ObserveNotification(action);
    }

    private static string PermissionLabel(BrowserSitePermissionKind kind) => kind switch
    {
        BrowserSitePermissionKind.Geolocation => "Location",
        BrowserSitePermissionKind.WindowManagement => "Pop-ups",
        BrowserSitePermissionKind.ClipboardRead => "Read clipboard",
        BrowserSitePermissionKind.MultipleAutomaticDownloads => "Automatic downloads",
        BrowserSitePermissionKind.FileReadWrite => "File access",
        BrowserSitePermissionKind.LocalFonts => "Local fonts",
        BrowserSitePermissionKind.MidiSystemExclusiveMessages => "MIDI device messages",
        _ => kind.ToString()
    };

    private static string EngineName(BrowseEngineKind engine) => engine == BrowseEngineKind.Gecko ? "Firefox" : "Chromium";

    private async Task ChangeBrowserAsync(string command, object? parameter, CancellationToken caller)
    {
        if (BrowserOwner?.Invoke() is not { } browser || !CanEditBrowser(command)) return;
        var visit = _browserVisit;
        var domain = _siteDomain.Trim();
        bool Current() => IsAlive && _active && SettingsTabSelected && !_unavailable && visit == _browserVisit &&
            ReferenceEquals(BrowserOwner?.Invoke(), browser);
        _browserSaving = true;
        _browserNotice = "";
        try
        {
            PublishBrowserPreferences();
            await RunAuthorizedAsync(async token =>
            {
                if (!Current()) return;
                var engine = command.EndsWith("Firefox", StringComparison.Ordinal) ? BrowseEngineKind.Gecko : BrowseEngineKind.Chromium;
                switch (command)
                {
                    case "Browser.History":
                        if (parameter is bool record) await browser.SetHistoryRecordingAsync(record, token);
                        break;
                    case "Browser.Restore":
                        if (parameter is bool restore) await browser.SetTabRestoreAsync(restore, token);
                        break;
                    case "Browser.SystemDpi":
                    case "Browser.DoNotTrack":
                    case "Browser.ThirdParty":
                        if (parameter is not bool setting) return;
                        var rendering = browser.BrowserRendering;
                        var changed = command switch
                        {
                            "Browser.SystemDpi" => rendering with { ForceSystemDpi = setting },
                            "Browser.DoNotTrack" => rendering with { DoNotTrack = setting },
                            _ => rendering with { BlockThirdPartyCookiesInChromium = setting }
                        };
                        await browser.SaveBrowserRenderingAsync(changed, token);
                        break;
                    case "Browser.Elements":
                    case "Browser.Console":
                    case "Browser.Network":
                    case "Browser.Right":
                    case "Browser.Bottom":
                    case "Browser.Detached":
                    case "Browser.Preserve":
                    case "Browser.Cache":
                        var preferences = browser.DeveloperToolsPreferences;
                        var option = command["Browser.".Length..];
                        var next = option switch
                        {
                            "Elements" or "Console" or "Network" => preferences with { DefaultPanel = option },
                            "Right" or "Bottom" or "Detached" => preferences with { DockPosition = option },
                            "Preserve" when parameter is bool preserve => preferences with { PreserveNetworkLog = preserve },
                            "Cache" when parameter is bool disable => preferences with { DisableCache = disable },
                            _ => preferences
                        };
                        if (next != preferences) await browser.SaveDeveloperToolsPreferencesAsync(next, token);
                        break;
                    case "Browser.AttachChromium":
                    case "Browser.AttachFirefox":
                    case "Browser.DetachRuntime":
                    case "Browser.ConfirmRuntime":
                    case "Browser.CancelRuntime":
                        await ChangeRuntimeAsync(command, parameter, browser, Current, token);
                        break;
                    case "Browser.DefaultChromium":
                    case "Browser.DefaultFirefox":
                        if (browser.QueryEngineCapability(engine)) await browser.SetDefaultEngineAsync(engine, token);
                        break;
                    case "Browser.RemoveSite":
                    case "Browser.SiteChromium":
                    case "Browser.SiteFirefox":
                        if (parameter is KeyValuePair<string, BrowseEngineKind> rule)
                        {
                            if (!browser.SiteEngineRules.TryGetValue(rule.Key, out var actual) || actual != rule.Value) return;
                            domain = rule.Key;
                        }
                        else if (command == "Browser.RemoveSite" || domain.Length == 0) return;
                        await browser.SaveSiteEngineRuleAsync(domain, command == "Browser.RemoveSite" ? null : engine, token);
                        if (Current() && parameter == null) _siteDomain = "";
                        break;
                    case "Browser.NewRule":
                    case "Browser.EditRule":
                    case "Browser.DeleteRule":
                    case "Browser.RuleBlock":
                    case "Browser.RuleRedirect":
                    case "Browser.RuleLimit":
                    case "Browser.SaveRule":
                    case "Browser.CancelRule":
                        await EditWebsiteRuleAsync(browser, command, parameter, visit, token);
                        break;
                    case "Browser.Allow":
                    case "Browser.Block":
                    case "Browser.Ask":
                        if (parameter is not BrowserSitePermission site || !browser.SitePermissions.Contains(site)) return;
                        var decision = command switch
                        {
                            "Browser.Allow" => BrowserSitePermissionDecision.Allow,
                            "Browser.Block" => BrowserSitePermissionDecision.Deny,
                            _ => BrowserSitePermissionDecision.Ask
                        };
                        if (decision != BrowserSitePermissionDecision.Ask && !browser.CanSetSitePermission(site.Kind)) return;
                        await browser.SaveSitePermissionAsync(site.Origin, site.Kind, decision, token);
                        break;
                    case "Browser.ImportChromium":
                    case "Browser.ImportFirefox":
                        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } picker)
                            throw new NotSupportedException();
                        var files = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
                        {
                            Title = "Import " + EngineName(engine) + " extension",
                            AllowMultiple = false,
                            FileTypeFilter = [new FilePickerFileType("Extension package") { Patterns = ["*.zip", "*.xpi", "manifest.json"] }]
                        });
                        using (var file = files.FirstOrDefault())
                        {
                            if (file == null || !Current() || !await IsAdmittedAsync(token) || !Current()) return;
                            if (file.TryGetLocalPath() is not { } path) throw new NotSupportedException();
                            await browser.ImportBrowserExtensionAsync(path, engine, token);
                            if (Current()) _browserNotice = "Imported and switched off. Review site access before enabling.";
                        }
                        break;
                    case "Browser.Review":
                    case "Browser.Remove":
                    case "Browser.Disable":
                        if (parameter is not BrowseExtensionInfo package || !MatchesCurrent(package)) return;
                        if (command == "Browser.Disable")
                        {
                            if (package.Enabled) await browser.SetBrowserExtensionEnabledAsync(package.Id, false, token);
                            break;
                        }
                        _extensionReview = package;
                        _reviewRemoval = command == "Browser.Remove";
                        break;
                    case "Browser.Cancel":
                        _extensionReview = null;
                        break;
                    case "Browser.Confirm":
                        if (_extensionReview is not { } selected || !MatchesCurrent(selected))
                        {
                            _extensionReview = null;
                            _browserNotice = "The extension changed. Review its access again.";
                            return;
                        }
                        if (_reviewRemoval) await browser.RemoveBrowserExtensionAsync(selected.Id, token);
                        else await browser.SetBrowserExtensionEnabledAsync(selected.Id, true, token);
                        if (Current()) _extensionReview = null;
                        break;
                }
            }, caller);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
        {
            if (Current()) _browserNotice = command switch
            {
                "Browser.ConfirmRuntime" => "Could not change this package. Close its web tabs and check that the package is supported and verified.",
                "Browser.SaveRule" => "Check the parent domain. Use an HTTPS destination without a path or loop, or a daily limit of 1 to 1440 minutes.",
                "Browser.ImportChromium" or "Browser.ImportFirefox" => "Could not import this package. Select a supported, site-specific content extension.",
                "Browser.Disable" or "Browser.Confirm" => "Close this engine’s web tabs and try again.",
                "Browser.SiteFirefox" or "Browser.SiteChromium" => "Could not save the rule. Enter a domain without a path or port.",
                _ => "Could not update these preferences. Check access to this profile and try again."
            };
        }
        finally
        {
            _browserSaving = false;
            if (IsAlive && _active && SettingsTabSelected) PublishBrowserPreferences();
        }

        bool MatchesCurrent(BrowseExtensionInfo expected) => browser.BrowserExtensions.Any(item =>
            item.Id == expected.Id && item.Name == expected.Name && item.Version == expected.Version &&
            item.Enabled == expected.Enabled && item.Engine == expected.Engine && item.Matches.SequenceEqual(expected.Matches));
    }
}
