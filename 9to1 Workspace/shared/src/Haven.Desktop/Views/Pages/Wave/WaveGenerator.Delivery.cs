#if !ANDROID
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Desktop.Views.Pages.Create;
using PcmWaveformReader = Haven.Infrastructure.Media.PcmWaveformReader;
using HavenOS.Apps.Wave;

namespace Haven.Desktop.Views.Pages.Wave;

internal sealed partial class WaveGenerator
{
    private readonly CreateMediaEncoder _encoder;
    private string[] _formats = ["wav"];
    private static readonly int[] DeliveryRates = [Rate, 44100, 48000];
    private bool _canPlay;

    private async Task ImportAsync(CancellationToken token)
    {
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker?.CanOpen != true) throw new InvalidOperationException("No audio picker is available.");
        var picked = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import WAV · 24 kHz mono mix · up to 3 minutes",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PCM WAV audio") { Patterns = ["*.wav"] }]
        });
        if (picked.Count == 0) return;
        using var file = picked[0];
        if (file.TryGetLocalPath() is not { } path || !path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a local WAV file.");
        await DemandAsync(token);
        Status("Reading audio…");
        var (samples, info) = await Task.Run(() => ReadAudio(path, token), token);
        await DemandAsync(token);
        var overlay = _shown is not null && Choice("placement", 2) == 1;
        if (!overlay && Duration + samples.Length > Rate * 1800L)
            throw new ArgumentException("The mix would exceed 30 minutes.");
        var title = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(title)) title = "Audio";
        _work = null;
        Present();
        Status("Adding track…");
        var session = await _store.AddAsync(_session, title, info, samples, overlay, _life.Token);
        await ShowAsync(session, session.Project.Tracks[^1].TrackId, _life.Token);
        Status($"Added {title} as a 24 kHz mono track. The original file is unchanged.");
    }

    private static (float[], WaveGenerationInfo) ReadAudio(string path, CancellationToken token)
    {
        if (new FileInfo(path) is not { Exists: true, LinkTarget: null, Length: > 44 and <= 75000000 })
            throw new ArgumentException("Choose an unlinked WAV file up to 75 MB.");
        using var input = File.OpenRead(path);
        var digest = Convert.ToHexString(SHA256.HashData(input));
        var audio = PcmWaveformReader.Decode(path);
        var length = audio.DataSize / audio.BlockAlign;
        if (audio.SampleRate is < 8000 or > 96000 || audio.Channels is < 1 or > 2 || length > audio.SampleRate * 180L)
            throw new ArgumentException("Choose mono or stereo WAV from 8 to 96 kHz, up to three minutes.");
        input.Position = audio.DataOffset;
        using var reader = new BinaryReader(input);
        // Integrate each input sample over its overlap with a destination sample.
        // Integer phase keeps non-integral rates such as 44.1 kHz aligned.
        var result = new float[checked((int)((length * Rate + audio.SampleRate - 1) / audio.SampleRate))];
        var index = 0;
        var phase = 0;
        double total = 0;
        for (long frame = 0; frame < length; frame++)
        {
            if ((frame & 4095) == 0) token.ThrowIfCancellationRequested();
            double sample = 0;
            for (var channel = 0; channel < audio.Channels; channel++)
                sample += PcmWaveformReader.ReadNormalizedSample(reader, audio.FormatTag, audio.BitsPerSample);
            sample = Math.Clamp(sample / audio.Channels, -1, 1);
            var remaining = Rate;
            while (remaining > 0)
            {
                var consumed = Math.Min(remaining, audio.SampleRate - phase);
                total += consumed * sample;
                remaining -= consumed;
                phase += consumed;
                if (phase < audio.SampleRate) continue;
                result[index++] = (float)(total / phase);
                total = 0;
                phase = 0;
            }
        }
        if (phase != 0) result[index] = (float)(total / phase);
        input.Position = 0;
        if (Convert.ToHexString(SHA256.HashData(input)) != digest)
            throw new InvalidDataException("The source changed while importing.");
        return (result, new WaveGenerationInfo("import", Path.GetFileName(path), digest));
    }

    private async Task ExportAsync(CancellationToken token)
    {
        if (_shown is not { } project) return;
        var extension = _formats[Choice("format", _formats.Length)];
        var rate = extension == "wav" ? Rate : DeliveryRates[Choice("deliveryRate", DeliveryRates.Length)];
        var start = _loop?.First ?? 0;
        var length = (_loop?.Last ?? Duration) - start;
        var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (picker?.CanSave != true) throw new InvalidOperationException("This device has no save picker.");
        using var folder = await picker.TryGetWellKnownFolderAsync(WellKnownFolder.Music);
        using var fallback = Directory.Exists(folder?.TryGetLocalPath()) ? null :
            await picker.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var track = project.Tracks[0];
        var mixTitle = track.Clips.Any(clip => clip.Generated?.Kind == "speech")
            ? "Wave mix" : SelectedLocalOutput.SuggestedStem(track.Name);
        using var file = await picker.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Wave mix", SuggestedStartLocation = fallback ?? folder, DefaultExtension = extension,
            SuggestedFileName = $"{mixTitle} v{project.Revision}.{extension}",
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant() + " audio") { Patterns = ["*." + extension] }]
        });
        if (file is null) return;
        var path = file.TryGetLocalPath() ?? throw new ArgumentException("Choose a local audio destination.");
        await DemandAsync(token);
        using var output = new SelectedLocalOutput(path, extension);
        Status("Rendering audio…");
        await Task.Run(() => _store.VerifyRevision(project, token), token);
        await DemandAsync(token);
        var scratch = extension == "wav" ? null : Directory.CreateTempSubdirectory("9to1-wave-export-");
        var wave = scratch is null ? output.Pending : Path.Combine(scratch.FullName, "mix.wav");
        var owned = false;
        try
        {
            await Task.Run(() => _store.Render(project, wave, start, length, token), token);
            if (scratch is null) output.AcceptRenderedFile();
            else owned = true;
            var rendered = await Task.Run(() => PcmWaveformReader.Decode(wave), token);
            if (rendered.SampleRate != Rate || rendered.Channels != 1 || rendered.DataSize / rendered.BlockAlign != length)
                throw new InvalidDataException("The rendered mix did not match the chosen range.");
            if (scratch is not null)
            {
                await DemandAsync(token);
                Status("Encoding " + extension.ToUpperInvariant() + "…");
                await using var input = File.OpenRead(wave);
                await using var stream = output.Open();
                await _encoder.AudioAsync(input, extension, rate, stream, token);
                await stream.FlushAsync(token);
                Status("Checking audio…");
                await _encoder.VerifyAsync(stream, extension, rate, 0, 0, 0, token);
            }
        }
        finally
        {
            if (owned) File.Delete(wave);
            scratch?.Delete();
        }
        Status("Finalising mix…");
        await Task.Run(() => _store.VerifyRevision(project, token), token);
        await DemandAsync(token);
        output.Publish(token);
        _work = null;
        Status($"Exported {extension.ToUpperInvariant()} · {rate / 1000d:0.#} kHz · Mono · " +
            $"{length / (double)Rate:0.000} s of audio · {path}");
    }
}
#endif
