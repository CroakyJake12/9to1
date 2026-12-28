using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    // Expansion is per response, not a global preference or a change to stored messages.
    private readonly HashSet<Guid> _progressExpanded = [];

    private void WireProgressDisclosure(DynamicUIItem item, Guid messageId)
    {
        var toggle = item.GetComponent<HavenButton>("ProgressToggle");
        toggle.Invoked += (_, _) =>
        {
            if (_disposed || !_messageItems.TryGetValue(messageId, out var current) ||
                !ReferenceEquals(current, item) || !_presentedMessages.TryGetValue(messageId, out var message) ||
                string.IsNullOrWhiteSpace(message.Progress.History)) return;
            if (!_progressExpanded.Add(messageId)) _progressExpanded.Remove(messageId);
            ApplyProgressDisclosure(item, message);
        };
    }

    private void ApplyProgressDisclosure(DynamicUIItem item, ChatSceneMessage message)
    {
        var available = !string.IsNullOrWhiteSpace(message.Progress.History);
        var expanded = available && _progressExpanded.Contains(message.Id);
        var toggle = item.GetComponent<HavenButton>("ProgressToggle");
        toggle.Content = expanded ? "Hide progress" : "Show progress";
        toggle.IconKey = expanded ? "chevron-up" : "chevron-down";
        toggle.Accessibility.AccessibleName = toggle.Content;
        toggle.Accessibility.Description = "Observed response stages. " + (expanded ? "Expanded." : "Collapsed.");
        toggle.SetState(HavenElementState.Expanded, expanded);
        toggle.SetValue(HavenProperties.Visibility, available ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        item.GetComponent<HavenText>("Thinking").SetValue(HavenProperties.Visibility,
            expanded ? HavenVisibility.Visible : HavenVisibility.Collapsed);
    }
}
