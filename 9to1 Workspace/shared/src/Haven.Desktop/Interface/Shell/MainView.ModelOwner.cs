using Haven.Core;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Chat;

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    // A real Classic conversation surface can still own its model and effort.
    // In New Haven, CurrentChat is a retained compatibility page, not an
    // authority for an unrelated mounted Home/Studio/Training/Chat surface.
    private ChatPage? GetShellLegacyModelOwner() => CurrentPage switch
    {
        ChatPage mountedClassic => mountedClassic,
        NewChatPage => null,
        _ when _edition == HavenShellEdition.Classic => CurrentChat,
        _ => null
    };

    private string? ReadShellModelName() => (CurrentPage switch
    {
        NewChatPage conversation => conversation.SelectedModelName,
        TrainingPageViewModel training => training.SelectedModel,
        _ => GetShellLegacyModelOwner()?.SelectedModel?.Name
    }) ?? _preferences.DefaultModel;

    // New Chat doesn't expose a current context-usage observation through this
    // old shell control. Display its configured window, not the hidden Classic
    // conversation's unrelated token count.
    private int? ReadShellContextTokens() => GetShellLegacyModelOwner()?.ContextTokens;

    private void ApplyShellModelSelection(ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (CurrentPage is NewChatPage conversation)
        {
            // SelectModel already owns the current catalogue admission and
            // persists its compatibility default. Never repeat that write.
            conversation.SelectModel(model);
            return;
        }

        if (CurrentPage is TrainingPageViewModel training)
            training.SelectedModel = model.Name;
        else if (GetShellLegacyModelOwner() is { } classic)
            classic.SelectedModel = model;

        // A non-conversation New surface uses the actual configured default.
        // The Classic setter may already have persisted it; save at most once.
        if (!string.Equals(_preferences.DefaultModel, model.Name, StringComparison.Ordinal))
            _preferences.SetModelDefaults(model.Name, _preferences.DefaultEffort);
    }

    private void ApplyShellReasoningDefault(EffortLevel effort)
    {
        if (GetShellLegacyModelOwner() is { } classic && classic.SelectedEffort != effort)
        {
            // The real Classic setter already writes the existing preference,
            // including the identity of the model to which it belongs.
            classic.SelectedEffort = effort;
            return;
        }
        if (_preferences.DefaultEffort != effort)
            _preferences.SetModelDefaults(_preferences.DefaultModel, effort);
    }
}
