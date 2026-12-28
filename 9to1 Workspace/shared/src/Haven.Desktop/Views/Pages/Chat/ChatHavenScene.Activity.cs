using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    internal static string ToolActivityStatus(ToolActivity activity)
    {
        // This flag records registration, not the continuation's current state.
        var observedResult = activity.Succeeded ? "Completed" : "Failed";
        return activity.HasDeferredInvocations ? observedResult + " · follow-up registered" : observedResult;
    }
}
