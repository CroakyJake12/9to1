using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

/// <summary>
/// The V10.1 Grants and trust page hosted in Settings. It reads the real V10 Guardian authority
/// through <see cref="V10GuardianService"/>. The page owns only its tab, selection and narrowing
/// draft presentation; grants, revocations, block-caller fences and receipts remain Guardian's.
/// </summary>
internal sealed partial class HomeSettingsDestinationPage
{
    internal V10GuardianService? V10Guardian { get; init; }
    private readonly TextBox _v10NarrowResources = new() { Name = "home-settings-v10-narrow-resources" };
    private readonly TextBox _v10NarrowActions = new() { Name = "home-settings-v10-narrow-actions" };
    private readonly HashSet<string> _v10GuardianNarrowScopes = new(StringComparer.Ordinal);
    private V10GuardianSnapshot? _v10GuardianSnapshot;
    private bool _v10GuardianBusy;
    private bool _v10GuardianLoaded;
    private bool _v10GuardianScheduled;
    private string? _v10GuardianMessage;
    private string _v10GuardianTab = "granted";
    private bool _v10GuardianHistoryOpen;
    private string _v10GuardianHistoryRange = "all";
    private string _v10GuardianHistoryScope = string.Empty;
    private string? _v10GuardianSelectedId;
    private string? _v10GuardianSelectedReviewId;
    private string? _v10GuardianNarrowId;

    private static bool IsV10GuardianCommand(string command) => command is
        "ModelRule.UseSaved" or "ModelRule.Add" or "ModelRule.Remove" or "ModelRule.Toggle" or "ModelRule.Cancel" or
        "SettingsV10GuardianTab" or "SettingsV10GuardianHistory" or "SettingsV10GuardianRefresh" or
        "SettingsV10GuardianSelectGrant" or "SettingsV10GuardianRevoke" or "SettingsV10GuardianBlock" or
        "SettingsV10GuardianSelectReview" or "SettingsV10GuardianReviewRange" or
        "SettingsV10GuardianReviewScope" or "SettingsV10GuardianReviewClearFilters" or
        "SettingsV10GuardianNarrow" or "SettingsV10GuardianNarrowToggle" or
        "SettingsV10GuardianNarrowSave" or "SettingsV10GuardianNarrowCancel";

    private void RegisterV10GuardianControls()
    {
        RegisterModelRules();
        AutomationProperties.SetName(_v10NarrowResources, "Resources this caller can reach");
        AutomationProperties.SetName(_v10NarrowActions, "Actions this caller can perform");
        _v10NarrowResources.TextChanged += (_, _) => { if (_v10GuardianNarrowId is not null) RefreshV10GuardianBindings(); };
        _v10NarrowActions.TextChanged += (_, _) => { if (_v10GuardianNarrowId is not null) RefreshV10GuardianBindings(); };
        _loader.BindAuthoredControl("home-settings-v10-narrow-resources", _ => _v10NarrowResources);
        _loader.BindAuthoredControl("home-settings-v10-narrow-actions", _ => _v10NarrowActions);
    }

    private bool V10GuardianActionAvailable(string command)
    {
        if (_category != "security-permissions" || V10Guardian is null || !_active || _work.IsRetiring || _unavailable || IsBusy)
            return false;
        return command switch
        {
            "ModelRule.UseSaved" => CanEditModelRules && ReadRuleModelAsync is not null && _modelTarget == Haven.Core.ModelPermissionTargetKind.ExactModel,
            "ModelRule.Add" or "ModelRule.Remove" or "ModelRule.Toggle" or "ModelRule.Cancel" => CanEditModelRules,
            "SettingsV10GuardianTab" or "SettingsV10GuardianRefresh" => !_v10GuardianBusy,
            "SettingsV10GuardianHistory" or
                "SettingsV10GuardianReviewRange" or "SettingsV10GuardianReviewScope" or
                "SettingsV10GuardianReviewClearFilters" => true,
            "SettingsV10GuardianSelectGrant" => !_v10GuardianBusy && _v10GuardianSnapshot is not null,
            "SettingsV10GuardianSelectReview" => !_v10GuardianBusy && _v10GuardianSnapshot is not null,
            "SettingsV10GuardianRevoke" or "SettingsV10GuardianBlock" or "SettingsV10GuardianNarrow" =>
                !_v10GuardianBusy && SelectedV10Grant() is { CanAct: true },
            "SettingsV10GuardianNarrowToggle" => !_v10GuardianBusy && _v10GuardianNarrowId is not null,
            "SettingsV10GuardianNarrowSave" => !_v10GuardianBusy && _v10GuardianNarrowId is not null && V10NarrowCanSave(),
            "SettingsV10GuardianNarrowCancel" => !_v10GuardianBusy && _v10GuardianNarrowId is not null,
            _ => false
        };
    }

    private Task RunV10GuardianActionAsync(string command, object? parameter, CancellationToken caller)
    {
        switch (command)
        {
            case "ModelRule.UseSaved":
                return RunV10GuardianAuthoritativeAsync(command, null, caller);
            case "ModelRule.Add" or "ModelRule.Remove" or "ModelRule.Toggle" or "ModelRule.Cancel":
                return EditModelRuleAsync(command, parameter, caller);
            case "SettingsV10GuardianTab":
                _v10GuardianTab = parameter switch
                {
                    "blocked" => "blocked", "defaults" => "defaults",
                    "models" when ModelPermissions is not null => "models",
                    _ => "granted"
                };
                _modelRemoval = null;
                _modelPolicy = null;
                _modelRuleNotice = "";
                _v10GuardianHistoryOpen = false;
                _v10GuardianMessage = null;
                EnsureV10GuardianSelection();
                if (ShowingModelRules) return RunV10GuardianAuthoritativeAsync("ModelRule.Load", null, caller);
                RefreshV10GuardianBindings();
                _loader.RefreshBindings();
                return Task.CompletedTask;
            case "SettingsV10GuardianHistory":
                _v10GuardianHistoryOpen = !_v10GuardianHistoryOpen;
                _v10GuardianMessage = null;
                RefreshV10GuardianBindings();
                _loader.RefreshBindings();
                return Task.CompletedTask;
            case "SettingsV10GuardianSelectGrant":
                if (parameter is string selected && FindV10Grant(selected) is not null)
                {
                    _v10GuardianSelectedId = selected;
                    _v10GuardianNarrowId = null;
                    _v10GuardianMessage = null;
                }
                RefreshV10GuardianBindings();
                _loader.RefreshBindings();
                return Task.CompletedTask;
            case "SettingsV10GuardianSelectReview":
                if (parameter is string review && FilteredV10ReviewHistory(_v10GuardianSnapshot).Any(item => item.EventId == review))
                    _v10GuardianSelectedReviewId = review;
                RefreshV10GuardianBindings();
                _loader.RefreshBindings();
                return Task.CompletedTask;
            case "SettingsV10GuardianReviewRange":
                if (parameter is string range && range is ("all" or "1h" or "24h" or "7d" or "30d"))
                    _v10GuardianHistoryRange = range;
                RefreshV10GuardianBindings();
                _loader.RefreshBindings();
                return Task.CompletedTask;
            case "SettingsV10GuardianReviewScope":
                var reviewScope = parameter as string ?? string.Empty;
                if (reviewScope.Length == 0 || _v10GuardianSnapshot?.ReviewHistory.Any(item => string.Equals(item.Scope, reviewScope, StringComparison.Ordinal)) == true)
                    _v10GuardianHistoryScope = reviewScope;
                RefreshV10GuardianBindings();
                _loader.RefreshBindings();
                return Task.CompletedTask;
            case "SettingsV10GuardianReviewClearFilters":
                _v10GuardianHistoryRange = "all";
                _v10GuardianHistoryScope = string.Empty;
                RefreshV10GuardianBindings();
                _loader.RefreshBindings();
                return Task.CompletedTask;
            case "SettingsV10GuardianNarrowCancel":
                _v10GuardianNarrowId = null;
                _v10GuardianMessage = null;
                RefreshV10GuardianBindings();
                _loader.RefreshBindings();
                return Task.CompletedTask;
            case "SettingsV10GuardianNarrowToggle":
                if (parameter is string scope && _v10GuardianNarrowId is not null)
                {
                    if (!_v10GuardianNarrowScopes.Remove(scope)) _v10GuardianNarrowScopes.Add(scope);
                    RefreshV10GuardianBindings();
                    _loader.RefreshBindings();
                }
                return Task.CompletedTask;
            case "SettingsV10GuardianNarrow":
                BeginV10Narrow();
                return Task.CompletedTask;
            case "SettingsV10GuardianRefresh" when ShowingModelRules:
                return RunV10GuardianAuthoritativeAsync("ModelRule.Load", null, caller);
            case "SettingsV10GuardianRefresh":
            case "SettingsV10GuardianRevoke":
            case "SettingsV10GuardianBlock":
            case "SettingsV10GuardianNarrowSave":
                return RunV10GuardianAuthoritativeAsync(command, parameter, caller);
            default:
                return Task.CompletedTask;
        }
    }

    private void BeginV10Narrow()
    {
        if (SelectedV10Grant() is not { CanAct: true } grant) return;
        _v10GuardianNarrowId = grant.GrantId;
        _v10GuardianNarrowScopes.Clear();
        foreach (var scope in grant.Scopes) _v10GuardianNarrowScopes.Add(scope);
        _v10NarrowResources.Text = grant.ResourcePattern;
        _v10NarrowActions.Text = grant.CapabilityPattern;
        _v10GuardianMessage = null;
        RefreshV10GuardianBindings();
        _loader.RefreshBindings();
    }

    private Task RunV10GuardianAuthoritativeAsync(string command, object? parameter, CancellationToken caller) => _work.RunAsync(async original =>
    {
        var service = V10Guardian ?? throw new InvalidOperationException("The V10 Guardian owner is unavailable.");
        var generation = _generation;
        var category = _category;
        var modelRules = command is "ModelRule.Load" or "ModelRule.Save" or "ModelRule.UseSaved";
        var visit = _modelRuleVisit;
        original.BindPublicationGuard(() => _active && IsAlive && generation == _generation && category == _category &&
            (!modelRules || ShowingModelRules && SettingsTabSelected && visit == _modelRuleVisit));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, caller);
        var token = linked.Token;
        _v10GuardianBusy = true;
        _v10GuardianMessage = null;
        RefreshV10GuardianBindings();
        _loader.RefreshBindings();
        try
        {
            if (!await original.AwaitAsync(IsAdmittedAsync(token)))
            {
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(RefreshV10GuardianPresentation);
                return;
            }
            if (!original.IsAcceptedPublicationCurrent) return;
            token.ThrowIfCancellationRequested();
            if (modelRules)
            {
                var owner = ModelPermissions ?? throw new InvalidOperationException("Model rules are unavailable.");
                if (command == "ModelRule.UseSaved")
                {
                    if (ReadRuleModelAsync is not { } read) return;
                    var saved = await original.AwaitAsync(read(generation, token));
                    if (original.IsAcceptedPublicationCurrent)
                        original.RunAcceptedPublicationCallback(() =>
                        {
                            if (string.IsNullOrWhiteSpace(saved))
                                ResetModelDecision("No chat model is saved for this profile. Enter the model ID.");
                            else
                            {
                                _modelRuleMatch.Text = saved;
                                ResetModelDecision("Check the saved model ID before adding this rule.");
                            }
                        });
                    return;
                }
                var edit = parameter as RuleEdit;
                if (command == "ModelRule.Save" && (edit is null || !ReferenceEquals(edit.Before, _modelPolicy))) return;
                var applied = edit is not null && await original.AwaitAsync(owner.TryReplaceAsync(edit.Before, edit.After, token));
                var policy = applied ? edit!.After : await original.AwaitAsync(owner.GetPolicyAsync(token));
                if (original.IsAcceptedPublicationCurrent)
                    original.RunAcceptedPublicationCallback(() => AcceptModelRules(policy, edit, applied));
                return;
            }
            V10GuardianOutcome outcome;
            if (command == "SettingsV10GuardianRefresh")
            {
                var snapshot = await original.AwaitAsync(service.InspectAsync(token));
                outcome = new(true, V10GuardianOutcomeKind.Ok, string.Empty, snapshot);
            }
            else if (command == "SettingsV10GuardianRevoke")
            {
                var grantId = SelectedV10Grant()?.GrantId ?? throw new InvalidOperationException("Choose a grant to revoke.");
                outcome = await original.AwaitAsync(service.RevokeGrantAsync(grantId, token));
            }
            else if (command == "SettingsV10GuardianBlock")
            {
                var grantId = SelectedV10Grant()?.GrantId ?? throw new InvalidOperationException("Choose a caller to block.");
                outcome = await original.AwaitAsync(service.BlockCallerAsync(grantId, token));
            }
            else
            {
                var grantId = _v10GuardianNarrowId ?? throw new InvalidOperationException("Choose a grant to narrow.");
                var request = new V10GuardianNarrowRequest(grantId,
                    _v10NarrowResources.Text ?? string.Empty, _v10NarrowActions.Text ?? string.Empty,
                    _v10GuardianNarrowScopes.ToArray());
                outcome = await original.AwaitAsync(service.NarrowGrantAsync(request, token));
            }
            if (!original.IsAcceptedPublicationCurrent) return;
            original.RunAcceptedPublicationCallback(() =>
            {
                if (outcome.Snapshot is not null) _v10GuardianSnapshot = outcome.Snapshot;
                _v10GuardianMessage = outcome.Message;
                if (outcome.Succeeded && command == "SettingsV10GuardianNarrowSave")
                {
                    var narrowedId = _v10GuardianNarrowId;
                    _v10GuardianNarrowId = null;
                    if (_v10GuardianSelectedId == narrowedId && SelectedV10Grant() is { CanAct: false } oldGrant)
                    {
                        var replacement = _v10GuardianSnapshot?.Grants.FirstOrDefault(grant =>
                            grant.CanAct && string.Equals(grant.Caller, oldGrant.Caller, StringComparison.Ordinal));
                        _v10GuardianSelectedId = replacement?.GrantId;
                    }
                }
                if (command is "SettingsV10GuardianRevoke" or "SettingsV10GuardianBlock") _v10GuardianNarrowId = null;
                EnsureV10GuardianSelection();
                RefreshV10GuardianPresentation();
            });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception failure)
        {
            if (original.IsAcceptedPublicationCurrent)
                original.RunAcceptedPublicationCallback(() =>
                {
                    if (command == "ModelRule.UseSaved") _modelRuleNotice = "Could not read the saved model. Enter the model ID.";
                    else if (modelRules)
                    {
                        _modelPolicy = null;
                        _modelRuleNotice = "The policy could not be confirmed. Refresh before editing.";
                    }
                    else _v10GuardianMessage = "Guardian did not complete the request: " + failure.Message;
                    RefreshV10GuardianPresentation();
                });
            else original.Retain(failure);
        }
        finally
        {
            _v10GuardianBusy = false;
            if (_active && IsAlive && ShowingModelRules && SettingsTabSelected && !_v10GuardianLoaded)
                MaybeScheduleV10GuardianLoad();
            if (_active && IsAlive)
            {
                if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshV10GuardianPresentation);
                else _work.RunSynchronous(current =>
                {
                    current.BindPublicationGuard(() => _active && IsAlive);
                    current.RunAcceptedPublicationCallback(RefreshV10GuardianPresentation);
                });
            }
        }
    });

    private void RefreshV10GuardianPresentation()
    {
        RefreshV10GuardianBindings();
        _loader.RefreshBindings();
    }

    private void RefreshV10GuardianBindings()
    {
        var visible = _category == "security-permissions" && V10Guardian is not null;
        _bindings.Set("SettingsV10GuardianVisible", visible);
        PresentModelRules(visible);
        if (!visible)
        {
            _bindings.Set("SettingsV10GuardianTabGranted", false);
            _bindings.Set("SettingsV10GuardianTabBlocked", false);
            _bindings.Set("SettingsV10GuardianTabDefaults", false);
            _bindings.Set("SettingsV10GrantTableVisible", false);
            _bindings.Set("SettingsV10DefaultsVisible", false);
            _bindings.Set("SettingsV10GrantDetailVisible", false);
            _bindings.Set("SettingsV10NarrowVisible", false);
            _bindings.Set("SettingsV10GuardianHistoryOpen", false);
            _bindings.Set("SettingsV10Grants", Array.Empty<object>());
            _bindings.Set("SettingsV10DetailScopes", Array.Empty<object>());
            _bindings.Set("SettingsV10NarrowScopes", Array.Empty<object>());
            _bindings.Set("SettingsV10GuardianReviewRows", Array.Empty<object>());
            HomeSettingsInputs.SetChoices(_bindings, "SettingsV10ReviewRangeRows", []);
            HomeSettingsInputs.SetChoices(_bindings, "SettingsV10ReviewScopeRows", []);
            _bindings.Set("SettingsV10GuardianReviewSummary", string.Empty);
            _bindings.Set("SettingsV10GuardianReviewEmpty", string.Empty);
            _bindings.Set("SettingsV10GuardianHistoryFilterClearVisible", false);
            _bindings.Set("SettingsV10GuardianStatus", string.Empty);
            _bindings.Set("SettingsV10GuardianEmpty", string.Empty);
            _bindings.Set("SettingsV10GuardianNoGrants", false);
            _bindings.Set("SettingsV10GuardianNoReview", false);
            _bindings.Set("SettingsV10GuardianAuditStatus", string.Empty);
            _bindings.Set("SettingsV10ApprovalLevels", Array.Empty<object>());
            return;
        }

        var snapshot = _v10GuardianSnapshot;
        var grantedTab = _v10GuardianTab == "granted";
        var blockedTab = _v10GuardianTab == "blocked";
        var defaultsTab = _v10GuardianTab == "defaults";
        _bindings.Set("SettingsV10GuardianTabGranted", grantedTab);
        _bindings.Set("SettingsV10GuardianTabBlocked", blockedTab);
        _bindings.Set("SettingsV10GuardianTabDefaults", defaultsTab);
        _bindings.Set("SettingsV10GrantTableVisible", grantedTab || blockedTab);
        _bindings.Set("SettingsV10DefaultsVisible", defaultsTab);
        _bindings.Set("SettingsV10GuardianHistoryOpen", _v10GuardianHistoryOpen);
        _bindings.Set("SettingsV10HistoryCanFilter", V10GuardianActionAvailable("SettingsV10GuardianReviewRange"));
        var debug = DebugPreferences?.Current?.Value.Enabled == true;
        var status = _v10GuardianBusy ? "Updating permissions…" : _v10GuardianMessage ?? string.Empty;
        _bindings.Set("SettingsV10GuardianStatus", status);
        _bindings.Set("SettingsV10HasStatus", status.Length != 0);
        // Verification failures are actionable even when diagnostics are off.
        _bindings.Set("SettingsV10HasAudit", snapshot is not null && (debug || !snapshot.AuditChainValid));
        _bindings.Set("SettingsV10GuardianAuditStatus", snapshot is null ? string.Empty
            : snapshot.AuditChainValid ? $"Audit chain verified for {snapshot.AuditTotal:N0} recorded events."
            : "Review history could not be verified. Treat these records as incomplete.");

        const Haven.Application.ConversationApprovalLevel currentDefault = Haven.Application.ConversationApprovalPolicyService.DefaultLevel;
        var label = Haven.Application.ConversationApprovalPolicyService.Label(currentDefault);
        _bindings.Set("SettingsV10ApprovalIntroduction",
            $"New chats start at {label}. Choose a level in the composer for each chat. " +
            "File, app, network, device and sandbox restrictions still apply.");
        _bindings.Set("SettingsV10ApprovalLevels", Enum.GetValues<Haven.Application.ConversationApprovalLevel>()
            .Select(level => ApprovalLevelRow(currentDefault, level, Haven.Application.ConversationApprovalPolicyService.Description(level),
                level == currentDefault ? "Default for new conversations" : "Choose in the conversation composer")).ToArray());

        var rows = new List<Dictionary<string, object?>>();
        var list = blockedTab ? snapshot?.BlockedCallers ?? [] : snapshot?.Grants ?? [];
        foreach (var grant in list)
        {
            rows.Add(new Dictionary<string, object?>
            {
                ["Key"] = grant.GrantId,
                ["Selected"] = string.Equals(grant.GrantId, _v10GuardianSelectedId, StringComparison.Ordinal),
                ["Icon"] = grant.IsOwnerGrant ? "icon:settings" : "icon:shield",
                ["Caller"] = grant.Caller,
                ["Kind"] = grant.CallerKind,
                ["Access"] = debug ? grant.AccessSummary : GrantSummary(grant),
                ["Trust"] = grant.TrustSummary,
                ["Condition"] = !debug && grant.IsOwnerGrant ? "This device" : grant.ConditionSummary,
                ["State"] = grant.State
            });
        }
        _bindings.Set("SettingsV10Grants", rows.ToArray());
        _bindings.Set("SettingsV10GuardianNoGrants", snapshot is not null && rows.Count == 0);
        _bindings.Set("SettingsV10GuardianEmpty", blockedTab
            ? "No revoked or expired callers. Revoked grants and blocked callers appear here."
            : "No active grants. Grants issued from Files or another owning app appear here.");

        var selected = SelectedV10Grant();
        var showDetail = selected is not null && _v10GuardianNarrowId is null;
        _bindings.Set("SettingsV10GrantDetailVisible", showDetail);
        if (selected is not null)
        {
            _bindings.Set("SettingsV10DetailTitle", selected.Caller);
            _bindings.Set("SettingsV10DetailScope", (debug ? selected.CallerDetail + " · " : "") +
                selected.CallerKind + (selected.IsOwnerGrant ? " · this device" : string.Empty));
            _bindings.Set("SettingsV10DetailTimes", debug ? selected.DetailTimes : selected.IssuedSummary);
            _bindings.Set("SettingsV10DetailAccess", debug ? selected.AccessDetail : GrantSummary(selected));
            _bindings.Set("SettingsV10DetailTrust", selected.TrustSummary);
            _bindings.Set("SettingsV10DetailCondition", selected.ConditionSummary);
            _bindings.Set("SettingsV10DetailExclusions", selected.Exclusions);
            _bindings.Set("SettingsV10ShowExclusions", debug || selected.HasExclusions);
            _bindings.Set("SettingsV10DetailCanAct", selected.CanAct && !_v10GuardianBusy);
            _bindings.Set("SettingsV10DetailScopes", selected.Scopes.Select(scope => new Dictionary<string, object?>
            {
                ["Key"] = selected.GrantId + "|" + scope,
                ["Text"] = ScopeLabel(scope)
            }).ToArray());
        }

        var narrow = snapshot?.Grants.FirstOrDefault(grant => string.Equals(grant.GrantId, _v10GuardianNarrowId, StringComparison.Ordinal));
        var showNarrow = narrow is not null && _v10GuardianNarrowId is not null;
        _bindings.Set("SettingsV10NarrowVisible", showNarrow);
        if (narrow is not null)
        {
            _bindings.Set("SettingsV10NarrowCaller", narrow.Caller + " · " + (debug ? narrow.AccessDetail : GrantSummary(narrow)));
            _bindings.Set("SettingsV10NarrowScopes", narrow.Scopes.Select(scope => new Dictionary<string, object?>
            {
                ["Key"] = scope,
                ["Label"] = ScopeLabel(scope),
                ["Selected"] = _v10GuardianNarrowScopes.Contains(scope)
            }).ToArray());
            var resources = _v10NarrowResources.Text ?? string.Empty;
            var actions = _v10NarrowActions.Text ?? string.Empty;
            var kept = narrow.Scopes.Where(_v10GuardianNarrowScopes.Contains).ToArray();
            _bindings.Set("SettingsV10NarrowCanSave", V10NarrowCanSave());
            _bindings.Set("SettingsV10NarrowPreview", V10NarrowPreview(narrow, resources, actions, kept));
        }
        else
        {
            _bindings.Set("SettingsV10NarrowCaller", string.Empty);
            _bindings.Set("SettingsV10NarrowScopes", Array.Empty<object>());
            _bindings.Set("SettingsV10NarrowCanSave", false);
            _bindings.Set("SettingsV10NarrowPreview", string.Empty);
        }

        var allHistory = snapshot?.ReviewHistory ?? [];
        var scopes = allHistory.Select(item => item.Scope).Where(scope => !string.IsNullOrWhiteSpace(scope))
            .Distinct(StringComparer.Ordinal).OrderBy(scope => scope, StringComparer.Ordinal).ToArray();
        if (_v10GuardianHistoryScope.Length > 0 && !scopes.Contains(_v10GuardianHistoryScope, StringComparer.Ordinal))
            _v10GuardianHistoryScope = string.Empty;
        HomeSettingsInputs.SetChoices(_bindings, "SettingsV10ReviewRangeRows", new[]
        {
            ReviewRangeRow("all", "All time"),
            ReviewRangeRow("1h", "Last hour"),
            ReviewRangeRow("24h", "Last 24 hours"),
            ReviewRangeRow("7d", "Last 7 days"),
            ReviewRangeRow("30d", "Last 30 days")
        }, "Label", "Selected");
        HomeSettingsInputs.SetChoices(_bindings, "SettingsV10ReviewScopeRows", new[] { ReviewScopeRow(string.Empty, "All scopes") }
            .Concat(scopes.Select(scope => ReviewScopeRow(scope, scope))).ToArray(), "Label", "Selected");
        var history = FilteredV10ReviewHistory(snapshot);
        if (_v10GuardianSelectedReviewId is { } selectedReview && history.All(item => item.EventId != selectedReview))
            _v10GuardianSelectedReviewId = null;
        _bindings.Set("SettingsV10GuardianHistoryFilterClearVisible",
            _v10GuardianHistoryRange != "all" || _v10GuardianHistoryScope.Length > 0);
        _bindings.Set("SettingsV10GuardianReviewSummary", snapshot is null ? string.Empty
            : $"{history.Count} of {allHistory.Count} decisions");
        _bindings.Set("SettingsV10GuardianReviewEmpty", allHistory.Count == 0
            ? "No recorded review or grant decisions yet."
            : "No recorded reviews match the current time and scope filters.");
        var owners = snapshot?.Grants.Concat(snapshot.BlockedCallers)
            .DistinctBy(grant => grant.PrincipalId).ToDictionary(grant => grant.PrincipalId, grant => grant.Caller);
        string Caller(string principal) => owners?.GetValueOrDefault(principal) ??
            (principal.Contains(':') ? principal[(principal.IndexOf(':') + 1)..] : principal);
        _bindings.Set("SettingsV10GuardianReviewRows", history.Select(review => new Dictionary<string, object?>
        {
            ["Key"] = review.EventId,
            ["Selected"] = string.Equals(review.EventId, _v10GuardianSelectedReviewId, StringComparison.Ordinal),
            ["Summary"] = (review.IsApproval ? "Approval" : "Grant") + " · " + review.RequestSummary,
            ["Caller"] = debug ? review.Caller + " → " + review.Target : Caller(review.Caller) + " · " + review.Outcome,
            ["ShowDecision"] = debug || review.EventId == _v10GuardianSelectedReviewId,
            ["Decision"] = debug ? review.Decision + " · " + review.DecisionMaker + " · " + review.Outcome
                : "Reviewed by " + Caller(review.DecisionMaker) + " · " + Caller(review.Target),
            ["Time"] = debug ? review.OccurredSummary + " · " + review.Scope : review.OccurredSummary,
            ["ShowReceipt"] = debug && review.EventId == _v10GuardianSelectedReviewId,
            ["Receipt"] = review.ReceiptDetail
        }).ToArray());
        _bindings.Set("SettingsV10GuardianNoReview", snapshot is not null && history.Count == 0);
    }

    private IReadOnlyList<V10GuardianReviewView> FilteredV10ReviewHistory(V10GuardianSnapshot? snapshot)
    {
        var history = snapshot?.ReviewHistory ?? [];
        if (history.Count == 0) return history;
        DateTimeOffset? cutoff = _v10GuardianHistoryRange switch
        {
            "1h" => snapshot!.At.AddHours(-1),
            "24h" => snapshot!.At.AddHours(-24),
            "7d" => snapshot!.At.AddDays(-7),
            "30d" => snapshot!.At.AddDays(-30),
            _ => null
        };
        return history.Where(item =>
            (cutoff is null || item.OccurredAt >= cutoff) &&
            (_v10GuardianHistoryScope.Length == 0 ||
             string.Equals(item.Scope, _v10GuardianHistoryScope, StringComparison.Ordinal))).ToArray();
    }

    private Dictionary<string, object?> ReviewRangeRow(string key, string label) => new()
    {
        ["Key"] = key,
        ["Label"] = label,
        ["Selected"] = string.Equals(_v10GuardianHistoryRange, key, StringComparison.Ordinal)
    };

    private Dictionary<string, object?> ReviewScopeRow(string key, string label) => new()
    {
        ["Key"] = key,
        ["Label"] = label,
        ["Selected"] = string.Equals(_v10GuardianHistoryScope, key, StringComparison.Ordinal)
    };

    private static Dictionary<string, object?> ApprovalLevelRow(
        Haven.Application.ConversationApprovalLevel current,
        Haven.Application.ConversationApprovalLevel level, string explanation, string scope) => new()
    {
        ["Key"] = level.ToString(),
        ["Title"] = Haven.Application.ConversationApprovalPolicyService.Label(level),
        ["Explanation"] = explanation,
        ["Scope"] = scope,
        ["Selected"] = current == level
    };

    private bool V10NarrowCanSave()
    {
        if (SelectedV10Grant() is not { CanAct: true } grant || _v10GuardianNarrowId != grant.GrantId) return false;
        var resources = _v10NarrowResources.Text ?? string.Empty;
        var actions = _v10NarrowActions.Text ?? string.Empty;
        var kept = grant.Scopes.Where(_v10GuardianNarrowScopes.Contains).ToArray();
        return !_v10GuardianBusy && !string.IsNullOrWhiteSpace(resources) && !string.IsNullOrWhiteSpace(actions) &&
            kept.Length > 0 &&
            V10GuardianService.IsNarrowerPattern(grant.ResourcePattern, resources.Trim()) &&
            V10GuardianService.IsNarrowerPattern(grant.CapabilityPattern, actions.Trim()) &&
            (resources.Trim() != grant.ResourcePattern || actions.Trim() != grant.CapabilityPattern || kept.Length != grant.Scopes.Count);
    }

    private static string V10NarrowPreview(V10GuardianGrantView grant, string resources, string actions, IReadOnlyList<string> kept)
    {
        var resourcePattern = resources.Trim();
        var actionPattern = actions.Trim();
        if (string.IsNullOrWhiteSpace(resourcePattern) || string.IsNullOrWhiteSpace(actionPattern))
            return "Keep a resource pattern and an action pattern. Narrowing cannot widen the current grant.";
        if (kept.Count == 0)
            return "Keep at least one allowed scope; use Revoke to remove all access.";
        if (!V10GuardianService.IsNarrowerPattern(grant.ResourcePattern, resourcePattern) ||
            !V10GuardianService.IsNarrowerPattern(grant.CapabilityPattern, actionPattern))
            return "Narrowing cannot widen the current resources or actions. Keep the existing pattern or make it more specific.";
        if (resourcePattern == grant.ResourcePattern && actionPattern == grant.CapabilityPattern && kept.Count == grant.Scopes.Count)
            return "Nothing changed. Remove a scope or narrow a pattern before saving.";
        return "After saving: " + actionPattern + " on " + resourcePattern + " with " +
            string.Join(", ", kept.Select(ScopeLabel)) + ". The previous broader grant will be revoked after the narrower one is committed.";
    }

    private V10GuardianGrantView? SelectedV10Grant() => _v10GuardianSelectedId is { } id ? FindV10Grant(id) : null;

    private V10GuardianGrantView? FindV10Grant(string grantId) => _v10GuardianSnapshot is null ? null
        : _v10GuardianSnapshot.Grants.Concat(_v10GuardianSnapshot.BlockedCallers)
            .FirstOrDefault(grant => string.Equals(grant.GrantId, grantId, StringComparison.Ordinal));

    private void EnsureV10GuardianSelection()
    {
        if (_v10GuardianSnapshot is not { } snapshot) return;
        var all = snapshot.Grants.Concat(snapshot.BlockedCallers).ToArray();
        if (_v10GuardianSelectedId is null || all.All(grant => grant.GrantId != _v10GuardianSelectedId))
            _v10GuardianSelectedId = snapshot.Grants.FirstOrDefault()?.GrantId ?? snapshot.BlockedCallers.FirstOrDefault()?.GrantId;
        if (_v10GuardianNarrowId is { } narrow && all.All(grant => grant.GrantId != narrow)) _v10GuardianNarrowId = null;
        if (_v10GuardianSelectedReviewId is { } review && FilteredV10ReviewHistory(snapshot).All(item => item.EventId != review))
            _v10GuardianSelectedReviewId = null;
    }

    private void MaybeScheduleV10GuardianLoad()
    {
        if (_category != "security-permissions" || V10Guardian is null || !_active || _work.IsRetiring)
        {
            _v10GuardianLoaded = false;
            return;
        }
        if (_v10GuardianLoaded || _v10GuardianScheduled || _v10GuardianBusy || ShowingModelRules && !SettingsTabSelected) return;
        _v10GuardianScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _v10GuardianScheduled = false;
            if (!_active || _work.IsRetiring || _category != "security-permissions" ||
                V10Guardian is null || _v10GuardianLoaded || _v10GuardianBusy || ShowingModelRules && !SettingsTabSelected) return;
            _v10GuardianLoaded = true;
            ObserveNotification(RunV10GuardianActionAsync("SettingsV10GuardianRefresh", null, CancellationToken.None));
        }, DispatcherPriority.Background);
    }

    private static string GrantSummary(V10GuardianGrantView grant)
    {
        if (grant.CapabilityPattern == "*" && grant.ResourcePattern == "*")
            return grant.IsOwnerGrant ? "Full local access" : "All actions in the granted scope";
        var action = grant.CapabilityPattern == "*" ? "All actions" : grant.CapabilityPattern;
        var resource = grant.ResourcePattern == "*" ? "all resources" : grant.ResourcePattern;
        return action + " · " + resource;
    }

    private static string ScopeLabel(string scope) => scope switch
    {
        "admin" => "Manage configuration",
        "secret" => "Access secrets",
        "act" => "Perform actions",
        "" => scope,
        _ => char.ToUpperInvariant(scope[0]) + scope[1..].Replace('_', ' ')
    };
}
