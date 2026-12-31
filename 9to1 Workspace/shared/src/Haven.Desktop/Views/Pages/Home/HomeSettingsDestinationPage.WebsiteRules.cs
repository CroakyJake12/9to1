using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private BrowseWebsiteRule? _websiteOriginal;
    private bool _websiteEditing, _websiteRemoving;
    private string _websiteKind = "Block", _websiteDomain = "", _websiteDestination = "", _websiteMinutes = "";

    private void EndWebsiteEdit()
    {
        _websiteOriginal = null;
        _websiteEditing = _websiteRemoving = false;
        _websiteDomain = _websiteDestination = _websiteMinutes = "";
        _websiteKind = "Block";
    }

    private void RegisterWebsiteInputs()
    {
        foreach (var key in new[] { "WebsiteDomain", "WebsiteDestination", "WebsiteMinutes" })
        {
            _bindings.Set(key, "");
            _bindings.OnInput(key, input =>
            {
                if (!_websiteEditing || _browserSaving || input is not string text) return;
                if (key == "WebsiteDomain" && _websiteOriginal == null) _websiteDomain = text;
                else if (key == "WebsiteDestination") _websiteDestination = text;
                else if (key == "WebsiteMinutes") _websiteMinutes = text;
                else return;
                _bindings.Set(key, text);
            });
        }
    }

    private void PublishWebsiteRules(BrowseChrome browser)
    {
        _bindings.Set("WebsiteList", !_websiteEditing);
        _bindings.Set("WebsiteEditor", _websiteEditing);
        _bindings.Set("WebsiteRemoving", _websiteRemoving);
        _bindings.Set("WebsiteOptions", !_websiteRemoving);
        _bindings.Set("WebsiteCanName", _websiteOriginal == null);
        _bindings.Set("WebsiteDomain", _websiteDomain);
        _bindings.Set("WebsiteDestination", _websiteDestination);
        _bindings.Set("WebsiteMinutes", _websiteMinutes);
        _bindings.Set("WebsiteBlock", _websiteKind == "Block");
        _bindings.Set("WebsiteRedirect", _websiteKind == "Redirect");
        _bindings.Set("WebsiteLimit", _websiteKind == "Limit");
        _bindings.Set("WebsiteCommit", _websiteRemoving ? "Remove rule" : "Save rule");
        _bindings.Set("WebsiteRules", browser.WebsiteRules.OrderBy(rule => rule.Domain)
            .Select(rule => new Dictionary<string, object?>
            {
                ["Key"] = rule.Domain, ["Target"] = rule,
                ["Detail"] = rule.Blocked ? "Blocked" : rule.Redirect is { } target
                    ? "Redirect to " + target : $"{rule.DailyMinutes} minutes per day"
            }).ToArray());
    }

    private async Task EditWebsiteRuleAsync(BrowseChrome browser, string command, object? parameter,
        long visit, CancellationToken token)
    {
        switch (command)
        {
            case "Browser.NewRule":
                EndWebsiteEdit();
                _websiteEditing = true;
                return;
            case "Browser.CancelRule": EndWebsiteEdit(); return;
            case "Browser.RuleBlock": _websiteKind = "Block"; return;
            case "Browser.RuleLimit": _websiteKind = "Limit"; return;
            case "Browser.RuleRedirect": _websiteKind = "Redirect"; return;
            case "Browser.EditRule":
            case "Browser.DeleteRule":
                if (parameter is not BrowseWebsiteRule rule || !browser.WebsiteRules.Contains(rule)) return;
                _websiteEditing = true;
                _websiteRemoving = command == "Browser.DeleteRule";
                _websiteOriginal = rule;
                _websiteKind = rule.Blocked ? "Block" : rule.Redirect != null ? "Redirect" : "Limit";
                _websiteDomain = rule.Domain;
                _websiteDestination = rule.Redirect ?? "";
                _websiteMinutes = rule.DailyMinutes?.ToString() ?? "";
                return;
        }
        if (!_websiteEditing || command != "Browser.SaveRule") return;
        if (_websiteOriginal is { } previous && !browser.WebsiteRules.Contains(previous))
        {
            EndWebsiteEdit();
            _browserNotice = "This rule changed. Select the current rule and try again.";
            return;
        }
        if (_websiteRemoving && _websiteOriginal is { } remove)
            await browser.RemoveWebsiteRuleAsync(remove.Domain, token);
        else
        {
            var input = _websiteDomain.Trim();
            if (!Uri.TryCreate(input.Contains("://", StringComparison.Ordinal) ? input : "https://" + input,
                    UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            {
                _browserNotice = "Enter a parent domain, such as example.com.";
                return;
            }
            if (_websiteOriginal == null && browser.WebsiteRules.Any(item =>
                string.Equals(item.Domain, uri.IdnHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)))
            {
                _browserNotice = "This domain already has a rule. Cancel and edit that rule instead.";
                return;
            }
            int? minutes = null;
            if (_websiteKind == "Limit")
            {
                if (!int.TryParse(_websiteMinutes, out var value) || value is < 1 or > 1440)
                {
                    _browserNotice = "Enter a daily limit of 1 to 1440 minutes.";
                    return;
                }
                minutes = value;
            }
            await browser.SaveWebsiteRuleAsync(new(input, _websiteKind == "Block",
                _websiteKind == "Redirect" ? _websiteDestination.Trim() : null, minutes), token);
        }
        if (_browserVisit == visit) EndWebsiteEdit();
    }
}
