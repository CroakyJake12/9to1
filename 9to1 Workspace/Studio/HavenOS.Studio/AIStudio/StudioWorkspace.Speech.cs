namespace HavenOS.AIStudio;

public sealed record StudioSpeechOption(string Id, string Name, bool IsDefault);
public sealed record StudioSpeech(Func<bool> Available,
    Func<IReadOnlyList<StudioSpeechOption>> Voices,
    Func<IReadOnlyList<StudioSpeechOption>> Outputs,
    Func<string, string?, string?, CancellationToken, Task> SpeakAsync);

public sealed partial class StudioCuiBindings
{
    private readonly StudioSpeech? _speech;
    private string _text = "";
    private string? _voice, _device;

    private StudioCuiRow[] Options(bool voices)
    {
        if (_page != "Speech" || _speech?.Available() != true) return [];
        var options = voices ? _speech.Voices() : _speech.Outputs();
        var selected = (voices ? _voice : _device) ?? options.FirstOrDefault(option => option.IsDefault)?.Id;
        return options.Select(option => new StudioCuiRow(option.Id, voices ? "voice" : "device",
            option.Id == selected ? $"✓ {option.Name}" : option.Name, "", option.Id)).ToArray();
    }

    private async Task SpeakAsync(CancellationTokenSource owner)
    {
        await Task.Yield();
        try
        {
            owner.Token.ThrowIfCancellationRequested();
            if (_speech?.Available() != true) throw new InvalidOperationException();
            await _speech.SpeakAsync(_text, _voice, _device, owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            Notice("Playback finished", "The text was read aloud.");
        }
        catch (OperationCanceledException) { Notice("Stopped", "Speech was interrupted."); }
        catch (Exception) { Notice("Speech unavailable", "Check the selected voice and audio output."); }
        finally
        {
            _run = null;
            owner.Dispose();
            _busy = false;
            Notify();
        }
    }
}
