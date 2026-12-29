using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class NewChatPage
{
    private readonly ISpeechOutputService? _speechOutput;
    private readonly ICallCoordinator? _speechCallOwner;
    private CancellationTokenSource? _reading;
    private Guid? _readingMessage;

    private async Task ReadResponseAsync(ChatMessage message)
    {
        if (_reading != null)
        {
            _reading.Cancel();
            if (_readingMessage == message.Id) return;
        }
        if (message.Role != MessageRole.Assistant || message.ConversationId != _conversation.Id ||
            string.IsNullOrWhiteSpace(message.Content)) return;
        if (_speechOutput is not { IsAvailable: true } speech)
        {
            SetProjectionStatus(_speechOutput?.UnavailableReason ?? "No voice is available on this device.");
            return;
        }
        if (_speechCallOwner?.IsActive == true)
        {
            SetProjectionStatus("Finish the call before reading a response aloud.");
            return;
        }

        // Cancel only this reading. StopAsync on the shared voice would also stop other owners.
        using var current = CancellationTokenSource.CreateLinkedTokenSource(RequireChatOriginal().Token);
        _reading = current;
        _readingMessage = message.Id;
        try
        {
            _scene.SetReadingState(true, message.Id);
            await speech.SpeakAsync(message.Content, null, null, current.Token);
        }
        catch (OperationCanceledException) { /* Stop, close, or another voice request. */ }
        catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (!_originalWork.IsRetiring && !current.IsCancellationRequested && _conversation.Id == message.ConversationId)
                SetProjectionStatus("Couldn’t play this response. Check your device’s speech output.");
        }
        finally
        {
            if (ReferenceEquals(_reading, current))
            {
                _reading = null;
                _readingMessage = null;
                if (!_originalWork.IsRetiring) _scene.SetReadingState(speech.IsAvailable, null);
            }
        }
    }
}
