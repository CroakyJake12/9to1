using Haven.Core;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed partial class AssistantsCuiBindings
{
    private bool CanRefreshConversationModels => _snapshot.ConversationBinding is not null && !Busy && !_streaming;

    private void RefreshConversationAvailability(bool usable)
    {
        var hasConversation = _snapshot.ConversationBinding is not null;
        var isTask = _snapshot.Conversation?.Conversation.Kind == ConversationKind.Task;
        Set("CanRefreshConversationModels", usable && CanRefreshConversationModels);
        Set("ShowChatComposer", !isTask);
        Set("EmptyConversationHint", isTask ? "Describe the result you want your assistant to work towards." : "Send a message to start the conversation.");
        Set("ShowTaskComposer", isTask);
        Set("ShowModelAvailabilityHelp", hasConversation && _selectedModel is null);
        Set("ModelAvailabilityHelp", !hasConversation
            ? "Create or open a conversation to check available models."
            : _snapshot.Models.Count == 0
                ? "No model available. Use Model preferences, then refresh. You can save a draft."
                : "Choose a model in Workspace. Your saved preference is unchanged.");
        var status = !hasConversation ? ""
            : _snapshot.SelectedAssistant?.Configuration.Enabled != true ? "Enable this assistant in its settings to send messages."
            : _streaming ? "Responding…"
            : _selectedModel is null && !Busy ? "Choose an available model in the toolbar. Your draft will be saved."
            : "";
        Set("ComposerAvailability", status);
        Set("HasComposerAvailability", status.Length > 0);
    }
}
