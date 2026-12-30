using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerBindings
{
    // Only the attached options visit can use this read-only projection.
    // Rows carry fresh UI keys. A label never becomes a command or a grant.
    private sealed record RegisterItem(string Label, string Count, bool Enabled, bool Section)
    {
        internal string Key { get; } = Guid.NewGuid().ToString("N");
    }

    private ChatToolRegisterPreview? _register;
    private ModelDescriptor? _inspectedModel;
    private RegisterItem[] _registerItems = [];
    private ToolRegisterSchema? _schema;
    private string? _section;
    private string _filter = "";
    private string _parameters = "";
    private long _registerVisit;

    private bool RegisterVisible => _register is not null;
    private bool HasRegisterSource => HostedOptions?.Inspect is not null &&
        _openingBranchOptions?.Conversation.SpaceId == SpaceRegistry.ChatSpaceId &&
        _openingApproval is { SessionOnly: false };
    private bool CanInspectRegister => HasRegisterSource && CanEditOptions && _permissionsExpanded &&
        !PendingOptions && _optionsConversationOwner?.Current?.ApprovalPolicy == _openingApproval;
    private bool RegisterCurrent => RegisterVisible && CanInspectRegister &&
        (!RuntimeSafetyState.IsSafeMode || _register?.Register is null) &&
        _openingBranchOptions is { } original && ReferenceEquals(_inspectedModel, HostedOptions?.ToolModel?.Invoke(original));

    private bool CanOpenRegisterPermissions => RegisterCurrent && _register?.ReviewPermissions == true &&
        HostedOptions?.OpenSettings is not null;

    private void ClearRegister()
    {
        _registerVisit++;
        _register = null;
        _inspectedModel = null;
        _registerItems = [];
        _schema = null;
        _section = null;
        _filter = "";
        _parameters = "";
    }

    private async ValueTask InspectRegisterAsync(CancellationToken token)
    {
        if (!CanInspectRegister || RegisterVisible || HostedOptions is not { Inspect: { } read } port ||
            _openingApproval is not { } policy || _openingBranchOptions is not { } target) return;
        ClearRegister();
        var visit = _registerVisit;
        _inspectedModel = port.ToolModel?.Invoke(target);
        _register = ChatToolRegisterPreview.Unavailable("Checking the current tool set…");
        RefreshOptionsPage();
        ChatToolRegisterPreview result;
        try { result = await read(target, _source.ActionMode, policy, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (visit == _registerVisit) { ClearRegister(); RefreshOptionsPage(); }
            return;
        }
        catch (Exception error) when (UnavailableRegister(error))
        {
            result = ChatToolRegisterPreview.Unavailable(
                "The tool catalogue could not be verified. Review this profile’s Spaces and tool library settings.");
        }
        if (visit != _registerVisit || !RegisterCurrent) return;
        _register = result;
        SetRegisterRows();
        RefreshOptionsPage();
    }

    private static bool UnavailableRegister(Exception error) =>
        error is InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException or
            System.Data.Common.DbException || error is AggregateException group && group.InnerExceptions.Count > 0 &&
            group.InnerExceptions.All(UnavailableRegister);

    private bool DirectedFunction(string name) =>
        _register?.FunctionOwners.TryGetValue(name, out var id) == true &&
        Editor?.InlineItems.Any(item => item.Position.Kind == "capability" && item.Position.Id == id) == true;

    private string RegisterNotice()
    {
        if (_register is not { Register.Count: > 0 } current) return _register?.Notice ?? "";
        var priority = current.FunctionOwners.Keys.Count(DirectedFunction);
        return current.Notice + (priority > 0
            ? $" {priority} marked “Should use” for this message." : " No tools prioritized.");
    }

    private void SetRegisterRows()
    {
        _registerItems = [];
        if (_register?.Register is not { Count: > 0 } register || _schema is not null) return;
        _registerItems = _section is null && string.IsNullOrWhiteSpace(_filter)
            ? register.Sections().Select(pair =>
                new RegisterItem(pair.Key, pair.Value.Length.ToString(), pair.Value.Length > 0, true)).ToArray()
            : register.Find(_filter.Trim(), _section).Select(name =>
                new RegisterItem(name, DirectedFunction(name) ? "Should use" : "Could use", true, false)).ToArray();
    }

    private bool ChangeRegisterFilter(object? value)
    {
        if (!RegisterCurrent || _schema is not null) return false;
        var next = value?.ToString() ?? "";
        if (next == _filter) return true;
        _filter = next;
        SetRegisterRows();
        Refresh();
        return true;
    }

    private void ShowRegisterItem(object? key)
    {
        if (!RegisterCurrent || _register?.Register is not { } register || key is not string id ||
            _registerItems.FirstOrDefault(row => row.Key == id && row.Enabled) is not { } row) return;
        if (row.Section) { _section = row.Label; _filter = ""; }
        else if (register.Inspect(row.Label) is { } schema)
        {
            _schema = schema;
            _parameters = DescribeParameters(schema.Parameters);
        }
        SetRegisterRows();
        RefreshOptionsPage();
    }

    private void RegisterBack()
    {
        if (_schema is not null) { _schema = null; _parameters = ""; }
        else if (_section is not null || _filter.Length > 0) { _section = null; _filter = ""; }
        else ClearRegister();
        SetRegisterRows();
        RefreshOptionsPage();
    }

    private static string PlainDescription(string text) => text.Replace("`", "", StringComparison.Ordinal);

    private static string DescribeParameters(JsonElement schema)
    {
        if (!schema.TryGetProperty("properties", out var fields) || fields.ValueKind != JsonValueKind.Object)
            return "No parameter definitions supplied.";
        var required = schema.TryGetProperty("required", out var names) && names.ValueKind == JsonValueKind.Array
            ? names.EnumerateArray().Select(name => name.GetString()).ToHashSet(StringComparer.Ordinal) : [];
        var items = fields.EnumerateObject().Select(field =>
        {
            var value = field.Value;
            var type = value.TryGetProperty("type", out var kind) ? kind.ToString() : "value";
            var detail = value.TryGetProperty("description", out var text) ? text.ToString() : "";
            var need = required.Contains(field.Name) ? "required" : "optional";
            return $"{field.Name} · {type} · {need}" + (detail.Length == 0 ? "" : Environment.NewLine + PlainDescription(detail));
        }).ToArray();
        return items.Length == 0 ? "No arguments." : string.Join(Environment.NewLine + Environment.NewLine, items);
    }

    private string RegisterBackLabel => _schema is not null
        ? _section ?? "Search results" : _section is not null || _filter.Length != 0 ? "All categories" : "Tool availability";

    private bool TryReadRegister(string path, out object? value)
    {
        value = null;
        if (!path.StartsWith("Composer.Register", StringComparison.Ordinal)) return false;
        var current = RegisterCurrent;
        var schema = current ? _schema : null;
        value = path switch
        {
            "Composer.RegisterAvailable" => HasRegisterSource,
            "Composer.RegisterPermissions" => CanOpenRegisterPermissions,
            "Composer.RegisterCanOpen" => CanInspectRegister && !RegisterVisible,
            "Composer.RegisterOpen" => RegisterVisible,
            "Composer.RegisterNotice" => !current ? "The chat changed. Reopen the register." : RegisterNotice(),
            "Composer.RegisterHasTools" => current && _register?.Register is { Count: > 0 },
            "Composer.RegisterList" => current && schema is null && _register?.Register is { Count: > 0 },
            "Composer.RegisterHeading" => _section ?? (_filter.Length == 0 ? "Categories" : "Search results"),
            "Composer.RegisterFilter" => current ? _filter : "",
            "Composer.RegisterItems" => current ? _registerItems : Array.Empty<RegisterItem>(),
            "Composer.RegisterEmpty" => current && _registerItems.Length == 0,
            "Composer.RegisterDetails" => schema is not null,
            "Composer.RegisterTool" => schema?.Name ?? "",
            "Composer.RegisterDescription" => schema is null ? "" :
                (DirectedFunction(schema.Name) ? "Should use · " : "Could use · ") + PlainDescription(schema.Description),
            "Composer.RegisterParameters" => schema is null ? "" : _parameters,
            _ => null
        };
        return value is not null;
    }

    private bool ReadRegisterItem(RegisterItem row, string path, out object? value)
    {
        var valid = RegisterCurrent && _registerItems.Any(item => ReferenceEquals(row, item));
        value = path switch
        {
            "Key" => row.Key,
            "Label" => valid ? row.Label : "",
            "Count" => valid ? row.Count : "",
            "Enabled" => valid && row.Enabled,
            _ => null
        };
        return value is not null;
    }
}
