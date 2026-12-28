using System.Text.Json;
using Avalonia.Controls;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Integrations;

internal sealed partial class IntegrationsCuiView
{
    private sealed record ToolRow(string Name, string Label, string Description, bool Enabled);
    private readonly DesktopConnectors? _connectors;
    private ExternalConnection[] _saved = [];
    private ExternalConnection? _selected;
    private ConnectorPreset? _preset;
    private ConnectorObservation? _data;
    private McpServerDiscovery? _snapshot;
    private McpExternalTool? _tool;
    private CancellationTokenSource? _request;
    private bool _remove, _history;
    private string _filter = "";
    private ConnectorPreset[] MatchingServices => ConnectorCatalogue.All.Where(p =>
        (p.Name + " " + p.Label + " " + p.Host).Contains(_filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
    private string _page = "list", _output = "";
    private readonly TextBox _name = new() { MaxLength = 72, IsUndoEnabled = false };
    private readonly TextBox _target = new() { MaxLength = 256, IsUndoEnabled = false };
    private readonly TextBox _secret = new() { PasswordChar = '•', MaxLength = 4096, RevealPassword = false, IsUndoEnabled = false };
    private readonly TextBox _input = new() { MaxLength = 4096, IsUndoEnabled = false, AcceptsReturn = true };

    private void ClearForm()
    {
        _name.Text = _target.Text = _secret.Text = _input.Text = "";
        _secret.RevealPassword = false;
        _selected = null; _preset = null; _snapshot = null; _tool = null; _data = null;
        _history = _remove = false; _page = "list"; _output = ""; _filter = "";
    }

    private void Overview() => _status = _tab == "packages" ? "Installed actions and skills." :
        _saved.Length == 0 ? "Choose a service to get started." : "Refresh updates saved settings only.";

    private static string Status(ExternalConnection c) => c.State switch
    {
        ExternalConnectionState.Ready => "Verified",
        ExternalConnectionState.Failed => "Check access",
        ExternalConnectionState.Stopped => "Stopped",
        _ => "Recheck"
    };

    private static string Address(ExternalConnection c)
    {
        if (c.Kind == ExternalConnectionKind.Mcp)
            return JsonSerializer.Deserialize<McpConnectionConfiguration>(c.ConfigurationJson)?.Endpoint ?? "";
        return JsonSerializer.Deserialize<ServiceConnectionConfiguration>(c.ConfigurationJson)?.Target ?? "";
    }

    private bool SearchLearn => _preset?.Key == "learn" && _tool?.Name == "microsoft_docs_search";
    private bool SearchCloudflare => _preset?.Key == "cloudflare-docs" && _tool?.Name == "search_cloudflare_documentation";
    private bool Documentation => SearchLearn || SearchCloudflare;
    private bool Enabled(string name) => _selected != null && _snapshot != null &&
        ConnectorCatalogue.ToolSelected(_selected, name, _snapshot.SnapshotVersion);

    private object? ConnectorValue(string key) => key switch
    {
        "Links.Home" => _page == "list",
        "Links.Browse" => _connectors != null && (_page == "pick" || _page == "list" && _saved.Length == 0),
        "Links.Add" => _connectors != null && _page == "list" && _saved.Length > 0,
        "Links.Saved" => _saved,
        "Links.Filter" => _filter,
        "Links.Empty" => MatchingServices.Length == 0,
        "Links.Presets" => MatchingServices,
        "Links.Back" => _page != "list",
        "Links.Setup" => _page == "edit",
        "Links.Details" => _page == "details",
        "Links.Tool" => _page == "tool",
        "Links.Heading" => _page switch
        {
            "edit" => _preset?.Name ?? "", "details" => _selected?.Name ?? "",
            "tool" when SearchLearn => "Search Microsoft Learn",
            "tool" when SearchCloudflare => "Search Cloudflare Docs",
            "tool" => _tool?.Name ?? "", "pick" => "Add connector", _ => "Integrations"
        },
        "Links.Host" => _preset?.Host ?? "",
        "Links.Help" => _preset?.Guidance ?? "",
        "Links.HasTarget" => _preset is { HasTarget: true } or { HasEndpoint: true },
        "Links.Target" => _preset?.HasEndpoint == true ? "Local MCP URL" :
            _preset?.Key == "huggingface" ? "Model ID" : "Repository or project",
        "Links.Hint" => _preset?.Key switch
        {
            "github" => "owner/repository", "gitlab" => "group/project", "huggingface" => "owner/model",
            _ => "http://127.0.0.1:8000/mcp"
        },
        "Links.Token" => _preset?.AcceptsToken == true,
        "Links.TokenLabel" => _preset?.Access == ConnectorAccess.OptionalToken ? "Access token (optional)" :
            _preset?.Access == ConnectorAccess.LocalKey ? "Connector key" : "API token",
        "Links.TokenHint" => _selected != null && ConnectorCatalogue.Access(_selected)?.TokenSlot != null
            ? "Leave blank to keep the saved token" : "Stored privately on this device",
        "Links.SaveLabel" => _selected == null ? "Save setup" : "Save changes",
        "Links.Address" => _selected == null ? "" : _preset?.IsMcp == true ? Address(_selected) :
            _preset?.Destination(Address(_selected)) ?? "",
        "Links.Live" => _selected?.IsEnabled == true && !_remove,
        "Links.Label" => _selected == null ? "" : _selected.State == ExternalConnectionState.Ready
            ? _selected.Status : _selected.Status.StartsWith(Status(_selected), StringComparison.Ordinal) ?
                _selected.Status : Status(_selected) + " · " + _selected.Status,
        "Links.ConnectLabel" => _preset?.Access == ConnectorAccess.OAuth ? "Connect with browser" :
            _selected?.IsEnabled == true ? "Reconnect" : "Connect",
        "Links.Editable" => !_busy,
        "Links.HasResults" => _data != null,
        "Links.Title" => _data?.Summary ?? "",
        "Links.Results" => _data == null ? "" : string.Join("\n\n", _data.Lines),
        "Links.CanCall" => _tool != null && Enabled(_tool.Name) && !_busy,
        "Links.Inspect" => _tool != null && !Enabled(_tool.Name),
        "Links.Catalogue" => _page == "list" && _saved.Length > 0,
        "Links.ListLabel" => _saved.Length == 0 ? "Available services" : "Saved connections",
        "Links.Remove" => _remove,
        "Links.HistoryOpen" => _history,
        "Links.HasHistory" => _selected != null && ConnectorCatalogue.Access(_selected)?.History.Length > 0,
        "Links.History" => !_history || _selected == null ? "" : string.Join("\n", ConnectorCatalogue.Access(_selected)!.History
            .Select(e => e.At.ToLocalTime().ToString("dd MMM  HH:mm") + "   " + e.Label)),
        "Links.Normal" => !_remove,
        "Links.Running" => _request != null,
        "Links.Ready" => _snapshot != null && _selected?.State == ExternalConnectionState.Ready && !_remove,
        "Links.Tools" => _snapshot?.Tools.Select(t => new ToolRow(t.Name, Enabled(t.Name) ? "Disable" : "Enable",
            t.Description.Length > 220 ? t.Description[..220] + "…" : t.Description, Enabled(t.Name))).ToArray() ?? [],
        "Links.Resources" => _snapshot == null ? "" : string.Join("\n", (_snapshot.Resources ?? []).Select(r => "Resource · " + r.Name)
            .Concat((_snapshot.Prompts ?? []).Select(t => "Prompt · " + t.Name))),
        "Links.HasExtras" => _snapshot?.Resources?.Count > 0 || _snapshot?.Prompts?.Count > 0,
        "Links.Server" => _snapshot == null ? "" :
            $"{_snapshot.Identity.Name} · {_snapshot.Identity.Version} · {_snapshot.Identity.ProtocolVersion}",
        "Links.Metadata" => _selected == null ? "" : _selected.UpdatedAt.ToLocalTime().ToString("dd MMM, HH:mm") +
            " · " + (_selected.ProtocolVersion ?? (_preset?.IsMcp == true ? "MCP" : "HTTPS")),
        "Links.Schema" => _tool == null ? "" : JsonSerializer.Serialize(_tool.InputSchema,
            new JsonSerializerOptions { WriteIndented = true }),
        "Links.ToolDescription" when SearchCloudflare => "Search Cloudflare documentation. Only your search phrase goes to the documentation service.",
        "Links.ToolDescription" when SearchLearn => "Find official Microsoft documentation. Only your search phrase goes to Microsoft Learn.",
        "Links.ToolDescription" => _tool == null ? "" : _tool.Description.Length > 260
            ? _tool.Description[..260] + "…" : _tool.Description,
        "Links.InputLabel" => Documentation ? "Search phrase" : "Arguments (JSON)",
        "Links.ShowSchema" => !Documentation,
        "Links.HasOutput" => _output.Length != 0,
        "Links.Output" => _output,
        _ => null
    };

    private bool ConnectorItem(object item, string path, out object? value)
    {
        value = item switch
        {
            ConnectorPreset preset => path switch
            {
                "Key" => preset.Key, "Name" => preset.Name, "Label" => preset.Label,
                "Detail" => preset.Access switch
                {
                    ConnectorAccess.Local => "Local", ConnectorAccess.LocalKey => "Local key", ConnectorAccess.Public => "Public",
                    ConnectorAccess.Token => "Token", ConnectorAccess.OAuth => "Sign in", _ => "Public or token"
                }, _ => null
            },
            ExternalConnection row => path switch
            {
                "Id" => row.Id.ToString("N"), "Name" => row.Name, "Badge" => Status(row),
                "Detail" => row.Kind == ExternalConnectionKind.Mcp ? Address(row) :
                    Address(row).Length == 0 ? ConnectorCatalogue.Get(row.PresetKey).Host : Address(row), _ => null
            },
            ToolRow tool => path switch
            {
                "Name" => tool.Name, "Label" => tool.Label, "Description" => tool.Description,
                "Enabled" => tool.Enabled, _ => null
            },
            string line when path == "Text" => line,
            _ => null
        };
        return value != null;
    }

    private static string FormatCloudflare(string response)
    {
        if (!response.Contains("<result>", StringComparison.Ordinal)) return response;
        var sections = new List<string>();
        foreach (var part in response.Split("<result>").Skip(1).Take(10))
        {
            static string Read(string entry, string tag)
            {
                var at = entry.IndexOf("<" + tag + ">", StringComparison.Ordinal);
                if (at < 0) return "";
                at += tag.Length + 2;
                var end = entry.IndexOf("</" + tag + ">", at, StringComparison.Ordinal);
                return entry[at..(end >= at ? end : entry.Length)].Trim();
            }
            var name = Read(part, "title");
            if (name.Length is 0 or > 220) continue;
            var text = Read(part, "text");
            var summary = text.Split('\n', StringSplitOptions.TrimEntries)
                .FirstOrDefault(s => s.Length >= 40 && char.IsLetter(s[0]) && !s.Contains("]("));
            if (summary?.Length > 240) summary = summary[..240] + "…";
            var link = Uri.TryCreate(Read(part, "url"), UriKind.Absolute, out var url) &&
                url is { Scheme: "https", Host: "developers.cloudflare.com", UserInfo.Length: 0 }
                ? "\n" + url.GetLeftPart(UriPartial.Path) : "";
            sections.Add(name + (summary == null ? "" : "\n" + summary) + link);
        }
        return sections.Count > 0 ? string.Join("\n\n", sections) : "No matching documentation.";
    }

    private static string FormatDocumentation(string response)
    {
        var data = response.TrimStart();
        if (!data.StartsWith('{')) return response;
        try
        {
            // MCP can return several content blocks. The first object is
            // the result set. Provider guidance following it is not a result.
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(data));
            using var body = JsonDocument.ParseValue(ref reader);
            if (!body.RootElement.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array)
                return "No documentation results were supplied.";
            var lines = new List<string>();
            foreach (var row in rows.EnumerateArray().Take(10))
            {
                if (!row.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String) continue;
                var name = title.GetString()!;
                var address = row.TryGetProperty("contentUrl", out var url) && url.ValueKind == JsonValueKind.String &&
                    Uri.TryCreate(url.GetString(), UriKind.Absolute, out var href) && href is { Scheme: "https", Host: "learn.microsoft.com" }
                    ? "\n" + href.GetLeftPart(UriPartial.Path) : "";
                var summary = row.TryGetProperty("content", out var bodyText) && bodyText.ValueKind == JsonValueKind.String
                    ? bodyText.GetString()!.Split('\n', StringSplitOptions.TrimEntries)
                        .FirstOrDefault(s => s.Length >= 45 && char.IsLetter(s[0]) && !s.Contains("](") && !s.Contains('|')) : null;
                if (summary?.Length > 210) summary = summary[..210] + "…";
                lines.Add(name + (summary == null ? "" : "\n" + summary) + address);
            }
            return lines.Count == 0 ? "No matching documentation." : string.Join("\n\n", lines);
        }
        catch (JsonException) { return "The service returned an unreadable search result."; }
    }

    private async Task DoConnectorAsync(string command, object? parameter, CancellationToken token)
    {
        if (_connectors is not { } host || _busy || _disposed || _tab != "connectors") return;
        var registry = host.Registry;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, host.Lifetime);
        var ct = request.Token;
        var selected = _selected;
        var arg = parameter as string;
        _busy = true;
        try
        {
            switch (command)
            {
                case "connector.back":
                    if (_page == "tool" || _page == "edit" && selected != null)
                    {
                        _secret.Text = _input.Text = "";
                        _tool = null; _output = ""; _page = "details"; _status = "Review the saved service and its access.";
                    }
                    else { ClearForm(); Overview(); }
                    return;
                case "connector.add": ClearForm(); _page = "pick"; _status = "Select a service to configure."; return;
                case "connector.preset" when arg != null:
                    ClearForm(); _preset = ConnectorCatalogue.Get(arg); _name.Text = _preset.Name;
                    _target.Text = _preset.HasEndpoint ? _preset.Endpoint : "";
                    _page = "edit"; _status = "Saving does not connect or grant access.";
                    return;
                case "connector.open" when arg != null:
                    ClearForm();
                    _selected = _saved.First(c => c.Id.ToString("N") == arg);
                    _preset = ConnectorCatalogue.Check(_selected, host.Owner.ProfileId);
                    _page = "details"; _status = "Connect to check current access.";
                    return;
                case "connector.edit" when selected != null:
                    _name.Text = selected.Name; _target.Text = Address(selected);
                    _secret.Text = ""; _page = "edit"; _status = "Saving stops the connection and clears tool selections.";
                    return;
                case "connector.save" when _page == "edit" && _preset != null:
                    var secret = _secret.Text;
                    _secret.Text = "";
                    _selected = await registry.SaveForProfileAsync(host.Owner, _preset.Key, _name.Text ?? "",
                        _target.Text ?? "", secret, selected, ct);
                    _data = null; _snapshot = null;
                    _page = "details"; _status = "Saved on this device.";
                    break;
                case "connector.connect" when selected != null && !_remove:
                    _request = request; _status = "Checking connection…"; _snapshot = null; _data = null;
                    Notify();
                    var result = await registry.ConnectForProfileAsync(host.Owner, selected, ct);
                    _selected = result.Connection; _snapshot = result.Discovery; _data = result.Result;
                    _status = _selected.State == ExternalConnectionState.Ready ? "Checked just now." : "Check the settings and try again.";
                    break;
                case "connector.stop" when selected != null:
                    _selected = await registry.StopForProfileAsync(host.Owner, selected, ct);
                    _snapshot = null; _data = null; _status = "Connection stopped.";
                    break;
                case "connector.remove": _remove = true; _status = "Remove this setup and its local credentials?"; return;
                case "connector.history": _history = !_history; return;
                case "connector.keep": _remove = false; Overview(); return;
                case "connector.confirm" when selected != null && _remove:
                    await registry.DeleteForProfileAsync(host.Owner, selected, ct);
                    ClearForm(); _status = "Connector removed from this device.";
                    break;
                case "connector.toggle" when selected != null && _snapshot != null && arg != null:
                    _selected = await registry.ToggleToolAsync(host.Owner, selected, _snapshot, arg, ct);
                    _status = "Tool selection updated. Running it still requires approval.";
                    break;
                case "connector.inspect" when selected != null && _snapshot != null && arg != null:
                    _tool = _snapshot.Tools.Single(t => t.Name == arg);
                    _input.Text = Documentation ? "" : "{}"; _output = ""; _page = "tool"; _status = "Arguments are sent only after approval.";
                    return;
                case "connector.invoke" when selected != null && _tool != null && Enabled(_tool.Name):
                    if (Documentation && string.IsNullOrWhiteSpace(_input.Text))
                    { _status = "Enter a search phrase first."; return; }
                    var reviewed = Documentation ? JsonSerializer.Serialize(new { query = _input.Text }) : _input.Text ?? "";
                    _request = request; _status = "Checking permission…"; _output = "";
                    _input.IsReadOnly = true;
                    Notify();
                    _output = await host.RunAsync(selected, _tool.Name, reviewed, ct);
                    if (SearchLearn) _output = FormatDocumentation(_output);
                    if (SearchCloudflare) _output = FormatCloudflare(_output);
                    _status = "Review the result below.";
                    return;
                default: return;
            }
            _saved = await registry.ListForProfileAsync(host.Owner, ct);
        }
        catch (OperationCanceledException)
        {
            _status = "Stopped waiting. Check the service before retrying.";
            if (!_disposed && !host.Lifetime.IsCancellationRequested)
            {
                _saved = await registry.ListForProfileAsync(host.Owner, host.Lifetime);
                _selected = _saved.FirstOrDefault(x => x.Id == _selected?.Id);
            }
        }
        catch (JsonException) { _status = "Enter valid JSON arguments."; }
        catch (InvalidDataException e) { _status = e.Message; }
        catch (UnauthorizedAccessException) { _status = "Check the current profile and access."; }
        catch (Exception e) when (e is not OutOfMemoryException)
        { _status = "Couldn’t complete this action. Refresh the connection and check the provider."; }
        finally
        {
            _request = null; _busy = false; _input.IsReadOnly = false;
            if (!_disposed) Notify();
        }
    }
}
