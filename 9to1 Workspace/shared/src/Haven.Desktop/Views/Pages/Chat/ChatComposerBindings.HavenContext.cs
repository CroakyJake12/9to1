using System.Globalization;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerBindings
{
    private bool TryGetHavenContextValue(string path, out object? value)
    {
        value = null;
        if (!path.StartsWith("Composer.", StringComparison.Ordinal)) return false;
        var owner = _source.HavenContext;
        var details = owner?.Details;
        switch (path)
        {
            case "Composer.HasHavenContext":
                value = owner is { HasContext: true } && (owner.Pills.Count > 0 || owner.Details is not null);
                return true;
            case "Composer.HavenContextPills":
                value = owner?.Pills ?? [];
                return true;
            case "Composer.HasHavenContextPills":
                value = owner is { Pills.Count: > 0 };
                return true;
            case "Composer.HavenContextStaleMessage":
                value = owner?.StaleMessage ?? string.Empty;
                return true;
            case "Composer.ShowHavenContextStaleMessage":
                value = owner is { HasContext: true } && !string.IsNullOrEmpty(owner.StaleMessage);
                return true;
            case "Composer.HavenContextFreshTargetRequested":
                value = owner is { FreshTargetRequested: true };
                return true;
            case "Composer.HavenOperationChoices":
                value = owner?.OperationChoices ?? [];
                return true;
            case "Composer.HasHavenOperationChoices":
                value = owner is { OperationChoices.Count: > 0 };
                return true;
            case "Composer.HavenContextDetailsVisible":
                value = owner is { HasContext: true } && details is not null;
                return true;
            case "Composer.HavenContextDetailsTitle":
                value = details?.Heading ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsKind":
                value = details?.KindLabel ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsIdentity":
                value = details?.IdentityLine ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsRevision":
                value = details?.RevisionLine ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsCapturedSource":
                value = details?.CapturedSourceText ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsCapturedSourceNote":
                value = details?.CapturedSourceNote ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsShowCapturedSource":
                value = details?.ShowCapturedSource == true;
                return true;
            case "Composer.HavenContextDetailsScope":
                value = details?.ScopeLine ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsAccess":
                value = details?.AccessLine ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsPermittedOperations":
                value = details?.PermittedOperationsLine ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsShowStaleExplanation":
                value = details?.ShowStaleExplanation == true;
                return true;
            case "Composer.HavenContextDetailsStaleExplanation":
                value = details?.StaleExplanationText ?? string.Empty;
                return true;
            case "Composer.HavenContextDetailsState":
                value = details?.StateLabel ?? string.Empty;
                return true;
            case "Composer.HavenContextFreshVisible":
                value = owner is { HasContext: true } && !string.IsNullOrEmpty(owner.StaleMessage) && details is not null;
                return true;
            case "Composer.HavenContextFreshQuery":
                value = owner?.FreshQuery ?? string.Empty;
                return true;
            case "Composer.HavenContextFreshChoices":
                value = owner?.FreshChoices ?? [];
                return true;
            case "Composer.HasHavenContextFreshChoices":
                value = owner is { FreshChoices.Count: > 0 };
                return true;
            case "Composer.HavenContextFreshMessage":
                value = owner?.FreshMessage ?? string.Empty;
                return true;
            case "Composer.ShowHavenContextFreshMessage":
                value = !string.IsNullOrEmpty(owner?.FreshMessage);
                return true;
            case "Composer.HavenContextAttachOpen":
                value = owner is { HasContext: true, AttachOpen: true };
                return true;
            case "Composer.HavenContextAttachQuery":
                value = owner?.AttachQuery ?? string.Empty;
                return true;
            case "Composer.HavenContextAttachChoices":
                value = owner?.AttachChoices ?? [];
                return true;
            case "Composer.HasHavenContextAttachChoices":
                value = owner is { AttachChoices.Count: > 0 };
                return true;
            case "Composer.HavenContextAttachMessage":
                value = owner?.AttachMessage ?? string.Empty;
                return true;
            case "Composer.ShowHavenContextAttachMessage":
                value = !string.IsNullOrEmpty(owner?.AttachMessage);
                return true;
            default:
                return false;
        }
    }

    private bool TrySetHavenContextValue(string path, object? value)
    {
        if (path is not ("Composer.HavenContextFreshQuery" or "Composer.HavenContextAttachQuery")) return false;
        if (_source.HavenContext is not { HasContext: true } owner) return false;
        var query = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        if (path == "Composer.HavenContextAttachQuery") _ = owner.SetAttachQuery(query);
        else _ = owner.SetFreshQuery(query);
        return true;
    }

    private bool TryGetHavenContextItemValue(object item, string path, out object? value)
    {
        value = null;
        switch (item)
        {
            case ChatComposerHavenPill pill:
                value = path switch
                {
                    "PillId" => pill.PillId,
                    "Kind" => pill.Kind,
                    "ItemId" => pill.ItemId,
                    "Title" => pill.Title,
                    "IconSource" => pill.IconSource,
                    "ItemIdentity" => pill.ItemIdentity,
                    "StateLabel" => pill.StateLabel,
                    "ShowStateLabel" => pill.ShowStateLabel,
                    "AccessibleName" => pill.AccessibleName,
                    "DetailsAccessibleName" => pill.DetailsAccessibleName,
                    "RemoveAccessibleName" => pill.RemoveAccessibleName,
                    _ => null
                };
                return value is not null;
            case ChatComposerHavenOperationChoice choice:
                value = path switch
                {
                    "ChoiceId" => choice.ChoiceId,
                    "Label" => choice.Label,
                    "Selected" => choice.Selected,
                    "Description" => choice.Description,
                    "Indicator" => choice.Indicator,
                    "AccessibleName" => choice.AccessibleName,
                    "StateLabel" => choice.StateLabel,
                    _ => null
                };
                return value is not null;
            case ChatComposerHavenFreshChoice fresh:
                value = path switch
                {
                    "ChoiceId" => fresh.ChoiceId,
                    "Kind" => fresh.Kind,
                    "ItemId" => fresh.ItemId,
                    "Title" => fresh.Title,
                    "IconSource" => fresh.IconSource,
                    "Subtitle" => fresh.Subtitle,
                    "AccessibleName" => fresh.AccessibleName,
                    _ => null
                };
                return value is not null;
            case ChatComposerHavenAttachChoice attach:
                value = path switch
                {
                    "ChoiceId" => attach.ChoiceId,
                    "Kind" => attach.Kind,
                    "ItemId" => attach.ItemId,
                    "Title" => attach.Title,
                    "IconSource" => attach.IconSource,
                    "Subtitle" => attach.Subtitle,
                    "AccessibleName" => attach.AccessibleName,
                    _ => null
                };
                return value is not null;
            default:
                return false;
        }
    }

    private bool IsHavenContextActionAvailable(string command)
    {
        var owner = _source.HavenContext;
        return command switch
        {
            "composer.haven-context-close-details" => owner is { HasContext: true, Details: not null },
            "composer.haven-context-details" or "composer.haven-context-remove"
                or "composer.haven-context-operation" or "composer.haven-context-pick" =>
                owner is { HasContext: true },
            "composer.haven-context-add" => owner is { HasContext: true, AttachOpen: true },
            _ => false
        };
    }

    private ValueTask DispatchHavenContextAsync(string command, object? parameter)
    {
        var owner = _source.HavenContext;
        if (owner is null || !owner.HasContext)
            return ValueTask.FromException(new InvalidOperationException(
                "The Haven contextual agent context is no longer available. The draft was retained."));
        switch (command)
        {
            case "composer.haven-context-details" when parameter is string pillId:
                return RunHavenContextAsync(() => owner.OpenDetails(pillId));
            case "composer.haven-context-close-details":
                return RunHavenContextAsync(owner.CloseDetails);
            case "composer.haven-context-remove" when parameter is string pillId:
                return RunHavenContextAsync(() => owner.RemoveTarget(pillId));
            case "composer.haven-context-operation" when parameter is string choiceId:
                return RunHavenContextAsync(() => owner.ToggleOperation(choiceId));
            case "composer.haven-context-pick" when parameter is string choiceId:
                return RunHavenContextAsync(() => owner.PickFreshTarget(choiceId));
            case "composer.haven-context-add" when parameter is string choiceId:
                return RunHavenContextAsync(() => owner.AddTarget(choiceId));
            default:
                return ValueTask.FromException(new InvalidOperationException(
                    $"Shared composer Haven context command '{command}' is not available for this target."));
        }
    }

    private async ValueTask RunHavenContextAsync(Func<ValueTask> operation)
    {
        await operation().ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(Refresh).GetTask().ConfigureAwait(false);
    }
}
