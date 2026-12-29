using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

internal interface IHostedOptionsSource
{
    HostedOptionsPort? OptionsPort { get; set; }
}

/// <summary>The actual opening receipt is the only target of a save.
/// Expected refusals finish the UI action and leave the draft untouched.</summary>
internal sealed record HostedOptionsPort(
    Func<ChatBranchOptions?> Observe,
    Func<ChatBranchOptions, ChatActionMode, GenerativeUiResponseMode, CancellationToken, Task<string?>> Save)
{
    internal static async Task<string?> AttemptAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (ConversationComposerOptionsConflictException error) { return error.Message; }
        catch (Exception error) when (error is UnauthorizedAccessException or SpacesHistoryAuthorityRefusal) { return "Reopen the chat with the original profile before changing options."; }
        catch (Exception error) when (error is InvalidOperationException or IOException or InvalidDataException
            or System.Data.Common.DbException)
        {
            System.Diagnostics.Trace.TraceWarning("Conversation options unavailable ({0}).", error.GetType().Name);
            return "Couldn’t verify these chat options. Reopen the chat to check its saved settings.";
        }
    }
}

public sealed partial class ChatSpacePage
{
    internal void BindHostedOptions(ChatBranchOptionsOwner owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        _controller.BindOriginalOptions(owner);
        var source = (ChatSpaceComposerSource)_composerView.Source;
        source.OptionsPort = new(() => _controller.State.ThreadSettings?.Original, SaveHostedOptionsAsync);
    }

    private async Task<string?> SaveHostedOptionsAsync(ChatBranchOptions target, ChatActionMode action,
        GenerativeUiResponseMode response, CancellationToken token)
    {
        if (_hostedNavigation is not { IsCurrent: true } navigation)
            return "Reopen the original Team chat before saving.";
        string? error = null;
        await RunHostedNavigationAsync(navigation, async (original, linked) =>
        {
            error = await original.AwaitAsync(HostedOptionsPort.AttemptAsync(
                () => InvokeOriginalSource<Task>(() => _controller.SaveThreadOptionsAsync(target, action, response, linked))));
            original.DemandPublication();
        }, token);
        return error;
    }
}

public sealed partial class NewChatPage
{
    private ChatBranchOptionsOwner? _chatOptionsOwner;
    private ChatBranchOptions? _chatOptions;

    internal void BindHostedOptions(ChatBranchOptionsOwner owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        _chatOptionsOwner = owner;
        _scene.ComposerSource.OptionsPort = new(CurrentHostedOptions, SaveHostedOptionsAsync);
    }

    private ChatBranchOptions? CurrentHostedOptions()
    {
        if (_chatOptions is not { } current || _conversation.Id != current.Conversation.Id ||
            _conversation.IsTemporary || !UsesSharedPersistedChatSnapshot(_conversation)) return null;
        return current;
    }

    internal void RetireSessionActionOverride()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_chatActionModeOverride != ChatActionMode.AllowAllActions) return;
        _chatActionModeOverride = CurrentHostedOptions()?.Saved.ActionMode;
        RefreshResponseControls();
    }

    private void RestoreHostedOptions(ConversationPresentationSnapshot original)
    {
        _chatOptions = _chatOptionsOwner?.Read(original);
        if (_chatOptions is not { } target) return;
        _chatActionModeOverride = target.Saved.ActionMode;
        _chatGenerativeUiResponseModeOverride = target.Saved.ResponseMode;
        RefreshResponseControls();
    }

    private Task<string?> SaveHostedOptionsAsync(ChatBranchOptions expected, ChatActionMode action,
        GenerativeUiResponseMode response, CancellationToken token)
    {
        if (_chatOptionsOwner is not { } owner || IsSending || IsSafetyLocked ||
            !ReferenceEquals(expected, CurrentHostedOptions()))
            return Task.FromResult<string?>("The chat changed. Reopen its options before saving.");
        lock (_originalSendGate)
            if (_originalSend is { IsCompleted: false })
                return Task.FromResult<string?>("Wait for the response to finish before saving.");
        var target = CaptureOriginalConversationTarget();
        return RunChatOriginalAsync<string?>(() => HostedOptionsPort.AttemptAsync(async () =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(RequireChatOriginal().Token, token);
            var updated = await owner.SaveAsync(expected, action, response, linked.Token);
            DemandOriginalChatCurrent();
            if (target != CaptureOriginalConversationTarget() || !ReferenceEquals(expected, CurrentHostedOptions()))
                throw new ConversationComposerOptionsConflictException();
            _chatOptions = updated;
            _chatActionModeOverride = action;
            _chatGenerativeUiResponseModeOverride = updated.Saved.ResponseMode;
            RefreshResponseControls();
        }));
    }
}
