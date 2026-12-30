using Avalonia.Automation;
using Avalonia.Controls;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Settings;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal IModelPermissionStore? ModelPermissions { get; init; }
    internal Func<long, CancellationToken, Task<string?>>? ReadRuleModelAsync { get; init; }

    private readonly TextBox _modelRuleMatch = new() { Name = "model-rule-match" };
    private readonly HashSet<RestrictedModelCapability> _modelDenied = [];
    private ModelPermissionTargetKind _modelTarget;
    private ModelPermissionScope _modelScope;
    private ModelPermissionPolicy? _modelPolicy;
    private Guid? _modelRemoval;
    private long _modelRuleVisit;
    private bool RuleTabSelected => _pageCommands is null || _pageCommands is { IsHosted: true, IsSelected: true };
    private string _modelRuleNotice = "";
    private bool ShowingModelRules => _v10GuardianTab == "models" && ModelPermissions is not null;

    private sealed record RuleEdit(ModelPermissionPolicy Before, ModelPermissionPolicy After, bool Removal);

    private void RegisterModelRules()
    {
        _loader.BindAuthoredControl("model-rule-match", _ => _modelRuleMatch);
        _modelRuleMatch.TextChanged += (_, _) =>
        {
            if (_modelRemoval.HasValue && CanEditModelRules) ResetModelDecision();
        };
        HomeSettingsInputs.BindSelect(_bindings, "ModelRuleTargets", item =>
        {
            if (item is not ModelPermissionTargetKind target || !CanEditModelRules || target == _modelTarget) return;
            _modelTarget = target;
            _modelRuleMatch.Text = "";
            ResetModelDecision();
        });
        HomeSettingsInputs.BindSelect(_bindings, "ModelRuleScopes", item =>
        {
            if (item is not ModelPermissionScope scope || !CanEditModelRules || scope == _modelScope) return;
            _modelScope = scope;
            ResetModelDecision();
        });
    }

    private bool CanEditModelRules => RuleTabSelected && ShowingModelRules && _category == "security-permissions" &&
        _active && IsAlive && !IsBusy && !_unavailable && !_v10GuardianBusy && _modelPolicy is not null;

    private void ResetModelDecision(string notice = "")
    {
        _modelRemoval = null;
        _modelRuleNotice = notice;
        RefreshV10GuardianPresentation();
    }

    private void PresentModelRules(bool permissions)
    {
        _bindings.Set("ModelRulesAvailable", permissions && ModelPermissions is not null);
        _bindings.Set("ModelRulesVisible", permissions && ShowingModelRules);
        _bindings.Set("ModelRulesEditable", CanEditModelRules);
        _bindings.Set("ModelRuleCanUseSaved", ReadRuleModelAsync is not null && _modelTarget == ModelPermissionTargetKind.ExactModel);
        _bindings.Set("ModelRuleStatus", _v10GuardianBusy && ShowingModelRules ? "Checking the saved rules…" : _modelRuleNotice);
        _bindings.Set("ModelRuleRemoving", _modelRemoval.HasValue);
        var label = _modelTarget switch
        {
            ModelPermissionTargetKind.ExactModel => "Model ID, optionally prefixed with the provider ID",
            ModelPermissionTargetKind.ModelFamily => "Model family",
            ModelPermissionTargetKind.Provider => "Provider ID",
            ModelPermissionTargetKind.ParameterSizeBelow => "Size in billions of parameters",
            _ => ""
        };
        _bindings.Set("ModelRuleWantsText", label.Length > 0);
        _bindings.Set("ModelRuleField", label);
        AutomationProperties.SetName(_modelRuleMatch, label);
        HomeSettingsInputs.SetChoices(_bindings, "ModelRuleTargets", Enum.GetValues<ModelPermissionTargetKind>()
            .Select(target => new Dictionary<string, object?>
            {
                ["Name"] = ModelPermissionChanges.Targets[(int)target], ["Target"] = target, ["IsSelected"] = target == _modelTarget
            }).ToArray());
        HomeSettingsInputs.SetChoices(_bindings, "ModelRuleScopes", Enum.GetValues<ModelPermissionScope>()
            .Select(scope => new Dictionary<string, object?>
            {
                ["Name"] = ModelPermissionChanges.Scopes[(int)scope], ["Target"] = scope, ["IsSelected"] = scope == _modelScope
            }).ToArray());
        _bindings.Set("ModelRuleChoices", Enum.GetValues<RestrictedModelCapability>()
            .Select(item => new Dictionary<string, object?>
            {
                ["Key"] = item.ToString(), ["Label"] = ModelPermissionChanges.Capabilities[(int)item],
                ["Selected"] = _modelDenied.Contains(item)
            }).ToArray());
        var rules = permissions && ShowingModelRules ? _modelPolicy?.Rules ?? [] : [];
        _bindings.Set("ModelRulesEmpty", _modelPolicy is not null && rules.Count == 0);
        _bindings.Set("ModelRules", rules.Select(rule => new Dictionary<string, object?>
        {
            ["Key"] = rule.Id.ToString("N"), ["Title"] = ModelPermissionChanges.Describe(rule),
            ["Button"] = rule.Id == _modelRemoval ? "Confirm removal" : "Remove"
        }).ToArray());
    }

    private Task EditModelRuleAsync(string command, object? parameter, CancellationToken token)
    {
        if (!CanEditModelRules || _modelPolicy is not { } before) return Task.CompletedTask;
        if (command == "ModelRule.Toggle" && parameter is string name &&
            Enum.TryParse<RestrictedModelCapability>(name, out var item) && item.ToString() == name && Enum.IsDefined(item))
        {
            if (!_modelDenied.Add(item)) _modelDenied.Remove(item);
            ResetModelDecision();
            return Task.CompletedTask;
        }
        if (command == "ModelRule.Cancel")
        {
            ResetModelDecision("Removal cancelled. The restriction is still in place.");
            return Task.CompletedTask;
        }
        var remove = command == "ModelRule.Remove";
        ModelPermissionPolicy? next;
        if (remove)
        {
            if (parameter is not string id || !Guid.TryParseExact(id, "N", out var key) ||
                (next = ModelPermissionChanges.Remove(before, key)) is null)
            {
                ResetModelDecision("Select a current rule to remove.");
                return Task.CompletedTask;
            }
            if (_modelRemoval != key)
            {
                _modelRemoval = key;
                _modelRuleNotice = "Removing this rule can restore access. Confirm the selected rule below or cancel.";
                RefreshV10GuardianPresentation();
                return Task.CompletedTask;
            }
        }
        else if (command == "ModelRule.Add")
        {
            next = ModelPermissionChanges.Add(before, _modelTarget, _modelScope, _modelRuleMatch.Text,
                _modelRuleMatch.Text, _modelDenied, out var error);
            if (next is null) { ResetModelDecision(error); return Task.CompletedTask; }
        }
        else return Task.CompletedTask;
        _modelRemoval = null;
        return RunV10GuardianAuthoritativeAsync("ModelRule.Save", new RuleEdit(before, next, remove), token);
    }

    private void AcceptModelRules(ModelPermissionPolicy policy, RuleEdit? edit, bool applied)
    {
        _modelPolicy = policy;
        _modelRemoval = null;
        if (edit is null) _modelRuleNotice = "Matching rules can restrict tools. They cannot grant access.";
        else if (!applied) _modelRuleNotice = "Another change was saved first. Review the refreshed list before trying again.";
        else
        {
            _modelRuleNotice = edit.Removal ? "Rule removed." : "Rule saved.";
            if (!edit.Removal)
            {
                _modelRuleMatch.Text = "";
                _modelDenied.Clear();
            }
        }
        RefreshV10GuardianPresentation();
    }
}
