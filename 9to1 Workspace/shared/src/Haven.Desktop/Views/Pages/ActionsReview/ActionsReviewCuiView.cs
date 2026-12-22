using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.ActionsReview;

/// <summary>Renders authored ActionsReview.cui through the real CUI scene
/// host. Organise composer bindings and ACT-01 action review/dispatch are
/// owned by canonical IOrganiseContextService and
/// IOrganisationActionReviewService, with approved effects dispatched through
/// OperationRuntime and real owning-service handlers.</summary>
internal sealed class ActionsReviewCuiView : ContentControl, ICuiWritableBindingContext,
    ICuiActionDispatcher, ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged, IDisposable
{
    private readonly V10OrganisationActionService? _service;
    private readonly CuiSceneHost _host;
    private bool _disposed, _panelOpen = true;
    private string _conversationId = "organise-conv-1", _organiseApp = "files", _accountId = "synthetic-account-1", _accountLabel = "Synthetic Account", _itemsSpec = "item-1|file|Synthetic report|1|files";
    private string _scopeKind = "folder", _scopeId = "folder-1", _scopeLabel = "Synthetic Files folder", _purpose = "Find synthetic files", _accessLevel = "private", _unsentDraft = "Draft synthetic message", _voiceSupported = "true";
    private string _actionId = "act-file-1", _actionKind = "file-move", _owningService = "files-service", _authority = "edit", _actTaskId = "task-act-1", _actConversationId = "conv-act-1", _actTarget = "file:report.docx", _actProposedEffect = "Move report.docx to Reviewed", _actDraftContent = "Move report.docx into the Reviewed folder.", _exactParametersHash = "params-act-1", _expectedRevision = "rev-1", _sharedPolicySpec = "";
    private string _status = "Synthetic-only Organise composer and ACT-01 action review. No real folder, schedule, message, automation or device is changed without approved dispatch.";
    private string _composerMessage = "No Organise composer binding yet.", _actionMessage = "No organisation action drafted yet.";

    public ActionsReviewCuiView(V10OrganisationActionService? service)
    {
        _service = service;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        _host = new CuiSceneHost(registry);
        Content = _host;
        InitializeAsync();
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(ActionsReviewCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Actions.Review.cui")
                ?? throw new InvalidDataException("The authored actions-review CUI is missing.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "ActionsReview.cui");
            await Dispatcher.UIThread.InvokeAsync(() =>
                _host.ShowAsync(new CuiNativeScene("organise.composer-actions", "Organise composer and action review", "Actions", document, this, this, ChatComposerReadiness.Instance)));
        }
        catch (Exception exception) { Status = "Actions unavailable: " + exception.Message; Notify(); }
    }

    public string Title => "Organise composer & ACT-01 review (synthetic only)";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public bool PanelOpen { get => _panelOpen; set { _panelOpen = value; Notify(); } }
    public string ConversationId { get => _conversationId; set { _conversationId = value; Notify(); } }
    public string OrganiseApp { get => _organiseApp; set { _organiseApp = value; Notify(); } }
    public string AccountId { get => _accountId; set { _accountId = value; Notify(); } }
    public string AccountLabel { get => _accountLabel; set { _accountLabel = value; Notify(); } }
    public string ItemsSpec { get => _itemsSpec; set { _itemsSpec = value; Notify(); } }
    public string ScopeKind { get => _scopeKind; set { _scopeKind = value; Notify(); } }
    public string ScopeId { get => _scopeId; set { _scopeId = value; Notify(); } }
    public string ScopeLabel { get => _scopeLabel; set { _scopeLabel = value; Notify(); } }
    public string Purpose { get => _purpose; set { _purpose = value; Notify(); } }
    public string AccessLevel { get => _accessLevel; set { _accessLevel = value; Notify(); } }
    public string UnsentDraft { get => _unsentDraft; set { _unsentDraft = value; Notify(); } }
    public string VoiceSupported { get => _voiceSupported; set { _voiceSupported = value; Notify(); } }
    public string ActionId { get => _actionId; set { _actionId = value; Notify(); } }
    public string ActionKind { get => _actionKind; set { _actionKind = value; Notify(); } }
    public string OwningService { get => _owningService; set { _owningService = value; Notify(); } }
    public string AgentAuthority { get => _authority; set { _authority = value; Notify(); } }
    public string ActTaskId { get => _actTaskId; set { _actTaskId = value; Notify(); } }
    public string ActConversationId { get => _actConversationId; set { _actConversationId = value; Notify(); } }
    public string ActTarget { get => _actTarget; set { _actTarget = value; Notify(); } }
    public string ActProposedEffect { get => _actProposedEffect; set { _actProposedEffect = value; Notify(); } }
    public string ActDraftContent { get => _actDraftContent; set { _actDraftContent = value; Notify(); } }
    public string ExactParametersHash { get => _exactParametersHash; set { _exactParametersHash = value; Notify(); } }
    public string ExpectedRevision { get => _expectedRevision; set { _expectedRevision = value; Notify(); } }
    public string SharedPolicySpec { get => _sharedPolicySpec; set { _sharedPolicySpec = value; Notify(); } }
    public string ComposerMessage { get => _composerMessage; private set { _composerMessage = value; Notify(); } }
    public string ActionMessage { get => _actionMessage; private set { _actionMessage = value; Notify(); } }
    public bool CanStartOrganise => _service is not null && NotBlank(ConversationId, OrganiseApp, AccountId, AccountLabel, ItemsSpec);
    public bool CanBind => _service is not null && NotBlank(ConversationId, ScopeKind, ScopeId, ScopeLabel, Purpose, AccessLevel);
    public bool CanOpenComposer => _service is not null && ConversationId.Trim().Length > 0;
    public bool CanSaveDraft => _service is not null && ConversationId.Trim().Length > 0;
    public bool CanExpand => _service is not null && ConversationId.Trim().Length > 0;
    public bool CanDraftAction => _service is not null && NotBlank(ActionId, ActionKind, OwningService, ActTaskId, ActConversationId, AgentAuthority, ActTarget, ActProposedEffect, ExactParametersHash, ExpectedRevision);
    public bool CanOpenAction => _service is not null && ActionId.Trim().Length > 0;
    public bool CanReviewAction => _service is not null && ActionId.Trim().Length > 0;
    public bool CanApproveExact => _service is not null && ActionId.Trim().Length > 0;
    public bool CanExecuteAction => _service is not null && ActionId.Trim().Length > 0;
    public bool CanPrepareFiles => _service is not null;

    private static bool NotBlank(params string[] values) => values.All(value => value.Trim().Length > 0);

    public bool TrySetValue(string path, object? value)
    {
        var text = value?.ToString() ?? string.Empty;
        switch (path)
        {
            case "Actions.ConversationId": ConversationId = text; return true;
            case "Actions.OrganiseApp": OrganiseApp = text; return true;
            case "Actions.AccountId": AccountId = text; return true;
            case "Actions.AccountLabel": AccountLabel = text; return true;
            case "Actions.ItemsSpec": ItemsSpec = text; return true;
            case "Actions.ScopeKind": ScopeKind = text; return true;
            case "Actions.ScopeId": ScopeId = text; return true;
            case "Actions.ScopeLabel": ScopeLabel = text; return true;
            case "Actions.Purpose": Purpose = text; return true;
            case "Actions.AccessLevel": AccessLevel = text; return true;
            case "Actions.UnsentDraft": UnsentDraft = text; return true;
            case "Actions.VoiceSupported": VoiceSupported = text; return true;
            case "Actions.ActionId": ActionId = text; return true;
            case "Actions.ActionKind": ActionKind = text; return true;
            case "Actions.OwningService": OwningService = text; return true;
            case "Actions.AgentAuthority": AgentAuthority = text; return true;
            case "Actions.ActTaskId": ActTaskId = text; return true;
            case "Actions.ActConversationId": ActConversationId = text; return true;
            case "Actions.ActTarget": ActTarget = text; return true;
            case "Actions.ActProposedEffect": ActProposedEffect = text; return true;
            case "Actions.ActDraftContent": ActDraftContent = text; return true;
            case "Actions.ExactParametersHash": ExactParametersHash = text; return true;
            case "Actions.ExpectedRevision": ExpectedRevision = text; return true;
            case "Actions.SharedPolicySpec": SharedPolicySpec = text; return true;
            default: return false;
        }
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Actions.PanelOpen" => PanelOpen,
            "Actions.Title" => Title,
            "Actions.Status" => Status,
            "Actions.ConversationId" => ConversationId,
            "Actions.OrganiseApp" => OrganiseApp,
            "Actions.AccountId" => AccountId,
            "Actions.AccountLabel" => AccountLabel,
            "Actions.ItemsSpec" => ItemsSpec,
            "Actions.ScopeKind" => ScopeKind,
            "Actions.ScopeId" => ScopeId,
            "Actions.ScopeLabel" => ScopeLabel,
            "Actions.Purpose" => Purpose,
            "Actions.AccessLevel" => AccessLevel,
            "Actions.UnsentDraft" => UnsentDraft,
            "Actions.VoiceSupported" => VoiceSupported,
            "Actions.ActionId" => ActionId,
            "Actions.ActionKind" => ActionKind,
            "Actions.OwningService" => OwningService,
            "Actions.AgentAuthority" => AgentAuthority,
            "Actions.ActTaskId" => ActTaskId,
            "Actions.ActConversationId" => ActConversationId,
            "Actions.ActTarget" => ActTarget,
            "Actions.ActProposedEffect" => ActProposedEffect,
            "Actions.ActDraftContent" => ActDraftContent,
            "Actions.ExactParametersHash" => ExactParametersHash,
            "Actions.ExpectedRevision" => ExpectedRevision,
            "Actions.SharedPolicySpec" => SharedPolicySpec,
            "Actions.ComposerMessage" => ComposerMessage,
            "Actions.ActionMessage" => ActionMessage,
            "Actions.CanStartOrganise" => CanStartOrganise,
            "Actions.CanBind" => CanBind,
            "Actions.CanOpenComposer" => CanOpenComposer,
            "Actions.CanSaveDraft" => CanSaveDraft,
            "Actions.CanExpand" => CanExpand,
            "Actions.CanDraftAction" => CanDraftAction,
            "Actions.CanOpenAction" => CanOpenAction,
            "Actions.CanReviewAction" => CanReviewAction,
            "Actions.CanApproveExact" => CanApproveExact,
            "Actions.CanExecuteAction" => CanExecuteAction,
            "Actions.CanPrepareFiles" => CanPrepareFiles,
            _ => null
        };
        return value is not null;
    }

    public bool? IsActionAvailable(string command) => command switch
    {
        "actions.toggle" or "actions.close" => true,
        "actions.start-organise" => CanStartOrganise,
        "actions.bind" => CanBind,
        "actions.open-composer" => CanOpenComposer,
        "actions.save-draft" => CanSaveDraft,
        "actions.expand" => CanExpand,
        "actions.draft-action" => CanDraftAction,
        "actions.open-action" => CanOpenAction,
        "actions.review-action" => CanReviewAction,
        "actions.approve-exact" => CanApproveExact,
        "actions.execute-action" => CanExecuteAction,
        "actions.prepare-files" or "actions.grant-scopes" => CanPrepareFiles,
        _ => false
    };

    public bool TryGetItemValue(object item, string path, out object? value) { value = null; return false; }
    public bool TrySetItemValue(object item, string path, object? value) => false;

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        if (_service is null) { Status = "Canonical organisation action service is not bound."; return; }
        try
        {
            if (command == "actions.toggle") { PanelOpen = !PanelOpen; return; }
            if (command == "actions.close") { PanelOpen = false; return; }
            if (command == "actions.start-organise")
            {
                var conversation = await _service.StartOrganiseConversationAsync(new OrganiseConversationStartRequest(
                    ConversationId.Trim(), OrganiseApp.Trim(), AccountId.Trim(), AccountLabel.Trim(), ParseItems(ItemsSpec)), token);
                ComposerMessage = FormatConversation(conversation);
                Status = "Started a synthetic Organise context with the selected account and context items.";
            }
            else if (command == "actions.bind")
            {
                var binding = await _service.BindComposerAsync(ConversationId.Trim(), new OrganiseComposerBindingRequest(
                    ScopeKind.Trim(), ScopeId.Trim(), ScopeLabel.Trim(), Purpose.Trim(), AccessLevel.Trim(), UnsentDraft,
                    ParseBool(VoiceSupported, "Voice supported")), token);
                ComposerMessage = FormatBinding(binding);
                Status = "Bound the compact bottom Organise composer entry to the current scope, purpose, access and Voice.";
            }
            else if (command == "actions.open-composer")
            {
                ComposerMessage = FormatBinding(await _service.OpenComposerBindingAsync(ConversationId.Trim(), token));
                Status = "Opened the persisted synthetic Organise composer binding.";
            }
            else if (command == "actions.save-draft")
            {
                ComposerMessage = FormatBinding(await _service.UpdateComposerDraftAsync(ConversationId.Trim(), UnsentDraft, token));
                Status = "Saved the unsent draft on the same Organise conversation/task.";
            }
            else if (command == "actions.expand")
            {
                ComposerMessage = FormatBinding(await _service.ExpandComposerBindingAsync(ConversationId.Trim(), token));
                Status = "Expanded the composer while preserving scoped references, unsent draft and the same conversation/task.";
            }
            else if (command == "actions.draft-action")
            {
                var action = await _service.DraftActionAsync(new OrganisationActionDraftRequest(
                    ActionId.Trim(), ActionKind.Trim(), OwningService.Trim(), ActTaskId.Trim(), ActConversationId.Trim(),
                    AgentAuthority.Trim(), ActTarget.Trim(), ActProposedEffect.Trim(), ActDraftContent,
                    ExactParametersHash.Trim(), ExpectedRevision.Trim(), ParseSharedPolicy(SharedPolicySpec)), token);
                ActionMessage = FormatAction(action);
                Status = "Drafted a synthetic ACT-01 organisation action separate from edit/send authority.";
            }
            else if (command == "actions.open-action")
            {
                ActionMessage = FormatAction(await _service.OpenActionAsync(ActionId.Trim(), token));
                Status = "Opened the persisted synthetic ACT-01 action record.";
            }
            else if (command == "actions.review-action")
            {
                var action = await _service.ReviewActionAsync(ActionId.Trim(), token);
                ActionMessage = FormatAction(action);
                Status = action.State switch
                {
                    "draft-only" => "Read-only authority kept the action as draft-only without edit/send execution.",
                    "review-required" => "Exact external approval " + (action.ApprovalRef ?? "none") + " is required before execution.",
                    "authorised" when action.ExistingPolicyRetained => "Shared policy was reused without redundant approval.",
                    "authorised" => "Guardian authorised the action; shared permission and Control policy remain in force.",
                    "denied" => "Guardian denied the action; the draft remains separate.",
                    _ => "Reviewed the ACT-01 organisation action."
                };
            }
            else if (command == "actions.approve-exact")
            {
                var action = await _service.ApproveExactActionAsync(ActionId.Trim(), token);
                ActionMessage = FormatAction(action);
                Status = "Approved the exact action request and reviewed it for authorised execution.";
            }
            else if (command == "actions.execute-action")
            {
                var dispatch = await _service.ExecuteActionAsync(ActionId.Trim(), token);
                var action = await _service.OpenActionAsync(ActionId.Trim(), token);
                ActionMessage =
                    $"Dispatch receipt {dispatch.Receipt.ReceiptId} · state {dispatch.Receipt.State} · success {dispatch.Receipt.IsSuccess} · replayed {dispatch.Replayed} · result {dispatch.ResultReference ?? "none"}" +
                    (dispatch.Receipt.Error is null ? "" : $"\nError: {dispatch.Receipt.Error.Message}") +
                    "\n" + FormatAction(action);
                Status = dispatch.Receipt.IsSuccess
                    ? "Dispatched the authorised action through canonical OperationRuntime with a confirmed owning-service receipt."
                    : "The owning-service dispatch did not confirm the action; the failure receipt is recorded.";
            }
            else if (command == "actions.prepare-files")
            {
                var fixture = await _service.PrepareFileMoveAsync(token);
                var fixtureId = fixture.Target.Split('@')[0];
                ActionId = "act-file-" + fixtureId[(fixtureId.LastIndexOf('-') + 1)..];
                ActionKind = "file-move";
                OwningService = "files-service";
                AgentAuthority = "edit";
                ActTaskId = "task-act-1";
                ActConversationId = "conv-act-file";
                ActTarget = fixture.Target;
                ActProposedEffect = fixture.ProposedEffect;
                ActDraftContent = fixture.ProposedEffect;
                ExactParametersHash = "params-act-file-1";
                ExpectedRevision = fixture.Revision;
                SharedPolicySpec = "";
                Status = "Prepared a synthetic canonical source file and destination folder through the real Files owning service for the approved file move.";
            }
            else if (command == "actions.grant-scopes")
            {
                await _service.GrantSyntheticActionScopesAsync(token);
                Status = "Granted synthetic profile owner the ACT-01 edit and send scopes needed to verify exact approval review.";
            }
        }
        catch (Exception exception) { Status = command + " could not complete: " + exception.Message; }
        Notify();
    }

    private static string FormatConversation(OrganiseConversationView conversation) =>
        $"{conversation.AppLabel} ({conversation.App}) · conversation {conversation.ConversationId} · account {conversation.Account.AccountLabel} ({conversation.Account.AccountId})\n" +
        $"Items: {string.Join("; ", conversation.SelectedItems.Select(i => $"{i.ItemId} {i.Kind} '{i.Title}'@{i.Revision} [{i.SourceIdentity}]"))}\n" +
        $"Moves/renames {conversation.ProposedMovesRenames.Count} · calendar changes {conversation.CalendarChanges.Count} · drafts {conversation.MessageDrafts.Count} · search selections {conversation.SearchSelections.Count}\nMessage: {conversation.Message}";

    private static string FormatBinding(OrganiseComposerBindingView binding) =>
        $"{binding.AppLabel} ({binding.App}) · conversation {binding.ConversationId} · task {binding.TaskId} · entry {binding.EntryId} · position {binding.Position} · compact {binding.IsCompactContextualEntry}\n" +
        $"Scope {binding.ScopeKind}:{binding.ScopeId} '{binding.ScopeLabel}' · purpose {binding.Purpose} · access {binding.AccessLevel} · context summary: {binding.ContextSummary}\n" +
        $"Voice supported {binding.VoiceSupported} ({binding.VoiceLabel}) · unsent draft '{binding.UnsentDraft}' · expanded {binding.Expanded}\n" +
        $"Preserves scoped references {binding.PreservesScopedReferences} · preserves unsent draft {binding.PreservesUnsentDraft} · retains same conversation/task {binding.RetainsSameConversationAndTask} · launches another task on expand {binding.LaunchesAnotherTaskOnExpand}\n" +
        $"Scoped references: {string.Join("; ", binding.ScopedReferences.Select(i => $"{i.ItemId} {i.Kind} '{i.Title}'@{i.Revision} [{i.SourceIdentity}]"))}\nMessage: {binding.Message}";

    private static string FormatAction(OrganisationActionReviewView a) =>
        $"{a.ActionId} · {a.KindLabel} ({a.Kind}) · owning service {a.OwningService} · state {a.State} · draft {a.IsDraft}\n" +
        $"Authority {a.AgentAuthority} · target {a.Target} · effect '{a.ProposedEffect}' · draft '{a.DraftContent}' · params {a.ExactParametersHash} · expected {a.ExpectedRevision}\n" +
        $"Execution authorised {a.ExecutionAuthorised} · edit/send authority {a.EditOrSendAuthorityGranted} · new approval {a.NewApprovalRequired} · approval requested {a.ApprovalRequested} · approval {a.ApprovalRef ?? "none"}\n" +
        $"Existing policy retained {a.ExistingPolicyRetained} · redundant approval avoided {a.RedundantApprovalAvoided} · policy {a.PolicyRef ?? "none"} · permission {a.PermissionPolicyRef ?? "none"} · control {a.ControlPolicyRef ?? "none"}\n" +
        $"Decision {a.PermissionDecisionId ?? "none"} · reason {a.PermissionReason ?? "none"} · receipt {a.ExecutionReceiptId ?? "none"} · result {a.ExecutionResultReference ?? "none"} · failure {a.ExecutionFailureReason ?? "none"}\n" +
        $"Message: {a.Message}";

    private static List<OrganiseContextItem> ParseItems(string spec) =>
        spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(entry =>
        {
            var parts = entry.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length < 4) throw new FormatException("Each item must be itemId|kind|title|revision|sourceApp.");
            return new OrganiseContextItem(parts[0], parts[1], parts[2], parts[3], parts.Length > 4 && parts[4].Length > 0 ? parts[4] : null);
        }).ToList();

    private static OrganisationSharedActionPolicy? ParseSharedPolicy(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        var parts = spec.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length < 10) throw new FormatException("Shared policy must be policyRef|permissionRef|controlRef|kind|target|effect|revision|params|authorised|controlActive.");
        return new OrganisationSharedActionPolicy(parts[0], parts[1], parts[2], parts[3], parts[4], parts[5], parts[6], parts[7],
            ParseBool(parts[8], "Shared policy authorised"), ParseBool(parts[9], "Shared policy control active"));
    }

    private static bool ParseBool(string value, string label) =>
        bool.TryParse(value.Trim(), out var parsed) ? parsed : throw new FormatException($"{label} must be true or false.");

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Dispose() { if (_disposed) return; _disposed = true; _host.Dispose(); }
}
