#if !ANDROID
using Haven.Application;
using HavenOS.AIStudio;

namespace Haven.Desktop.Views.Pages.Studio;

/// <summary>Borrow the host's scoped speech service. Never stop another app's audio.</summary>
internal static class StudioSpeechSource
{
    public static StudioSpeech Create(ISpeechOutputService output, ICallCoordinator calls)
    {
        bool Available() => !RuntimeSafetyState.IsSafeMode && !calls.IsActive && output.IsAvailable;
        return new(Available,
            () => output.Voices.Select(v => new StudioSpeechOption(v.Id, v.Name, v.IsDefault)).ToArray(),
            () => output.Devices.Select(d => new StudioSpeechOption(d.Id, d.Name, d.IsDefault)).ToArray(),
            (text, voice, device, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (!Available() || voice is not null && !output.Voices.Any(v => v.Id == voice)
                    || device is not null && !output.Devices.Any(d => d.Id == device))
                    throw new InvalidOperationException("The selected voice or audio output is unavailable.");
                return output.SpeakAsync(text, voice, device, token);
            });
    }
}
#endif
