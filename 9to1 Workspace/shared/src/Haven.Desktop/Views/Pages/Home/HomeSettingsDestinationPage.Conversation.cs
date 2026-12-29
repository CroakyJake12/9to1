using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal HavenLayoutPreferences<ConversationLayout>? ConversationPreferences { get; init; }
    private string _widthMessage = "";
    private bool _widthSaving;
    private ConversationWidth? _widthPending;
    private bool CanSetContentWidth => IsAlive && _active && !_widthSaving && ConversationPreferences?.Current is not null;

    private void RefreshContentWidth()
    {
        var selected = _widthPending ?? ConversationPreferences?.Current?.Value.Width ?? ConversationWidth.Natural;
        _bindings.Set("ContentWidthAvailable", ConversationPreferences is not null);
        _bindings.Set("ContentWidthValue", (double)selected);
        _bindings.Set("CanSetContentWidth", CanSetContentWidth);
        _bindings.Set("ContentWidthHint", _widthMessage.Length != 0 ? _widthMessage :
            ConversationPreferences?.Current is null ? "Reopen Settings to read this preference." :
            "Adjust the width of pages, editors and conversations across 9to1.");
    }

    private void ShowWidthChoice(double value)
    {
        if (!double.IsFinite(value)) return;
        var selected = (ConversationWidth)(int)Math.Clamp(Math.Round(value), 0, 2);
        HomeSettingsInputs.SetChoices(_bindings, "ContentWidthOptions", Enum.GetValues<ConversationWidth>().Select(width =>
            new Dictionary<string, object?>
            {
                ["Name"] = width.ToString(), ["Target"] = width.ToString(), ["IsSelected"] = selected == width
            }).ToArray());
    }

    private void PublishWidth()
    {
        RefreshContentWidth();
        _loader.RefreshBindings();
    }

    private ValueTask SetContentWidthAsync(object? parameter, CancellationToken cancellationToken)
    {
        if (ConversationPreferences is not { Current: { } before } store ||
            parameter is not string value || !Enum.TryParse<ConversationWidth>(value, out var width) ||
            !Enum.IsDefined(width) || before.Value.Width == width || !CanSetContentWidth)
            return ValueTask.CompletedTask;
        var generation = _generation;
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => _active && IsAlive && generation == _generation);
            _widthSaving = true;
            _widthPending = width;
            _widthMessage = "Saving…";
            try
            {
                PublishWidth();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(original.Token, cancellationToken);
                if (!await original.AwaitAsync(IsAdmittedAsync(linked.Token)))
                {
                    if (original.IsAcceptedPublicationCurrent)
                        _widthMessage = "The current profile is unavailable. Reopen Home and try again.";
                    Deny(original, false);
                    return;
                }
                if (!original.IsAcceptedPublicationCurrent) return;
                var result = await original.AwaitAsync(store.SaveAsync(before, new ConversationLayout(width), linked.Token));
                if (!original.IsAcceptedPublicationCurrent) return;
                _widthMessage = result.Saved ? "" : result.Message ?? "Couldn’t save the width.";
                if (!result.Saved) await original.AwaitAsync(store.RestoreAsync(linked.Token));
            }
            catch (OperationCanceledException) when (original.Token.IsCancellationRequested || cancellationToken.IsCancellationRequested)
            {
                if (original.IsAcceptedPublicationCurrent) _widthMessage = "Save cancelled. Try again.";
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (original.IsAcceptedPublicationCurrent) _widthMessage = "Couldn’t save the width. Try again.";
            }
            finally
            {
                _widthPending = null;
                _widthSaving = false;
                if (original.IsAcceptedPublicationCurrent) PublishWidth();
            }
        }));
    }
}
