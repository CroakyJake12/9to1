using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Chat;

internal static class ChatGeneratedContentRecovery
{
    internal const string RetryLabel = "Regenerate reply in a new branch";

    public static Button CreateRetryButton(Action retry)
    {
        ArgumentNullException.ThrowIfNull(retry);
        var button = new Button
        {
            Name = "Chat.GenUi.Retry",
            Content = RetryLabel,
            Variant = ButtonVariant.Secondary
        };
        button.Accessibility.AccessibleName = RetryLabel;
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(34));
        button.SetValue(HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Start);
        button.SetValue(HavenProperties.FontSize, 13d);
        button.IconKey = "refresh";
        button.Invoked += (_, _) => retry();
        return button;
    }
}
