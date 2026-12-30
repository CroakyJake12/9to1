using System.Globalization;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Settings;

/// <summary>One editor for the Settings views. Edits have no authority until the
/// original store accepts a replacement against the displayed policy.</summary>
internal static class ModelPermissionChanges
{
    internal static readonly string[] Targets =
        ["Exact model", "Model family", "Provider", "Parameter size below", "All local models", "All cloud models"];
    internal static readonly string[] Scopes = ["This device", "Across mesh"];
    internal static readonly string[] Capabilities = ["Edit files", "Run commands", "Computer use", "Browser automation"];

    internal static string Describe(ModelPermissionRule rule)
    {
        var target = rule.Target switch
        {
            ModelPermissionTargetKind.ExactModel => $"Model “{rule.Match}”",
            ModelPermissionTargetKind.ModelFamily => $"Family “{rule.Match}”",
            ModelPermissionTargetKind.Provider => $"Provider “{rule.Match}”",
            ModelPermissionTargetKind.ParameterSizeBelow =>
                $"Models below {rule.MaxParameterBillion?.ToString("G", CultureInfo.InvariantCulture)}B",
            _ => Targets[(int)rule.Target]
        };
        var actions = string.Join(", ", rule.Denied.Order().Select(value => value switch
        {
            RestrictedModelCapability.EditFiles => "file editing",
            RestrictedModelCapability.RunCommands => "commands",
            RestrictedModelCapability.ComputerUse => "computer use",
            RestrictedModelCapability.BrowserAutomation => "browser automation",
            _ => "unknown action"
        }));
        return $"{target} · {Scopes[(int)rule.Scope]} · Blocks {actions}";
    }

    internal static ModelPermissionPolicy? Add(ModelPermissionPolicy current, ModelPermissionTargetKind? target,
        ModelPermissionScope? scope, string? match, string? size, IEnumerable<RestrictedModelCapability> selected,
        out string problem)
    {
        if (target is not { } kind || !Enum.IsDefined(kind) || scope is not { } range || !Enum.IsDefined(range))
        { problem = "Choose a target and scope for the rule."; return null; }
        var text = (match ?? "").Trim();
        double? maximum = null;
        if (kind is ModelPermissionTargetKind.ExactModel or ModelPermissionTargetKind.ModelFamily or ModelPermissionTargetKind.Provider)
        {
            if (text.Length is 0 or > 512 || text.Any(char.IsControl))
            { problem = "Enter a model, family or provider ID of up to 512 characters."; return null; }
        }
        else
        {
            text = "";
            if (kind == ModelPermissionTargetKind.ParameterSizeBelow)
            {
                if (!double.TryParse(size?.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                        out var value) || !double.IsFinite(value) || value <= 0)
                { problem = "Enter a positive size in billions, for example 7.5."; return null; }
                maximum = value;
            }
        }
        var denied = selected.ToHashSet();
        if (denied.Count == 0 || denied.Any(value => !Enum.IsDefined(value)))
        { problem = "Choose at least one action to block."; return null; }
        if (current.Rules.Any(rule => rule.Target == kind && rule.Scope == range &&
            string.Equals(rule.Match, text, StringComparison.OrdinalIgnoreCase) && rule.MaxParameterBillion == maximum &&
            rule.Denied.SetEquals(denied)))
        { problem = "This rule is already saved."; return null; }
        problem = "";
        return new([.. current.Rules, new ModelPermissionRule(Guid.NewGuid(), kind, text, maximum, range, denied)]);
    }

    internal static ModelPermissionPolicy? Remove(ModelPermissionPolicy current, Guid id) =>
        id != Guid.Empty && current.Rules.Count(rule => rule.Id == id) == 1
            ? new(current.Rules.Where(rule => rule.Id != id).ToArray()) : null;
}
