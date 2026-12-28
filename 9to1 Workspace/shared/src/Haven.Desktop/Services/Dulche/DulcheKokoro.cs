using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dulche.Runtime;
using Haven.Application;
using Haven.Infrastructure;
using Microsoft.ML.OnnxRuntime;

namespace Haven.Desktop.Services;

internal sealed record KokoroSpeech(string Text, string Voice, float Speed, IProgress<string> Stage);

/// <summary>Local Kokoro synthesis. The public release supplies one English tokenizer,
/// a CPU graph, and per-length style rows. It has no access to the microphone.</summary>
internal sealed class DulcheKokoro(DulcheMediaPackages packages) : EmbeddedMediaAdapter<KokoroSpeech, float[]>(
    new("dulche-onnx", PinnedModelPackage.Kokoro.Id, PinnedModelPackage.Kokoro.Revision), "speech")
{
    internal static PinnedModelPackage Package => PinnedModelPackage.Kokoro;
    internal static readonly (string Key, string Name)[] Voices =
    [
        ("bf_emma", "Emma · British"), ("bm_george", "George · British"),
        ("af_heart", "Heart · American"), ("am_michael", "Michael · American")
    ];
    protected override bool IsInstalled => packages.Present(Package);
    internal Task<float[]> SynthesizeAsync(KokoroSpeech request, CancellationToken token) => SubmitAsync(request, 0, token);

    protected override async Task<float[]> RenderAsync(KokoroSpeech request, int seed, CancellationToken token)
    {
        if (request.Text.Length is < 1 or > 800 || !request.Text.Any(char.IsLetterOrDigit) ||
            request.Text.Contains('\0') || request.Text.Contains("[[", StringComparison.Ordinal))
            throw new ArgumentException("Enter 1 to 800 characters of plain English text.");
        if (!Voices.Any(v => v.Key == request.Voice) || !float.IsFinite(request.Speed) || request.Speed is < 0.7f or > 1.4f)
            throw new ArgumentException("Select an English voice and a supported speaking speed.");
        request.Stage.Report("Checking local voice model");
        var hardware = await new LocalModelHardwareProbe().ReadAsync(token).ConfigureAwait(false);
        if (hardware.AvailableRamBytes is null or < 5368709120)
            throw new InvalidOperationException("Free at least 5 GiB of RAM for speech generation.");
        if (!await packages.VerifyAsync(Package, token).ConfigureAwait(false))
            throw new InvalidDataException("The installed voice model could not be verified.");
        var style = await packages.ReadAsync(Package, "voices/" + request.Voice + ".bin", token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await packages.ReadAsync(Package, "tokenizer.json", token).ConfigureAwait(false));
        var vocab = json.RootElement.GetProperty("model").GetProperty("vocab").EnumerateObject()
            .ToDictionary(x => x.Name, x => x.Value.GetInt64(), StringComparer.Ordinal);
        var chunks = EnglishPhones.Encode(request.Text, request.Voice[0] == 'b', vocab, token);
        if (chunks.Count == 0) throw new ArgumentException("Choose a line with English words to speak.");
        using var settings = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 6), InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        var weights = await packages.ReadAsync(Package, "onnx/model_quantized.onnx", token).ConfigureAwait(false);
        using var model = new InferenceSession(weights, settings);
        using var options = new RunOptions();
        using var registration = token.Register(() => options.Terminate = true);
        var audio = new List<float>();
        for (var index = 0; index < chunks.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            request.Stage.Report($"Speaking passage {index + 1} of {chunks.Count}");
            var ids = chunks[index];
            var row = new float[256];
            Buffer.BlockCopy(style, (ids.Length - 2) * 256 * sizeof(float), row, 0, row.Length * sizeof(float));
            using var text = OrtValue.CreateTensorValueFromMemory(ids, [1, ids.Length]);
            using var voice = OrtValue.CreateTensorValueFromMemory(row, [1, 256]);
            using var rate = OrtValue.CreateTensorValueFromMemory(new[] { request.Speed }, [1]);
            try
            {
                using var output = model.Run(options, new Dictionary<string, OrtValue>
                {
                    ["input_ids"] = text, ["style"] = voice, ["speed"] = rate
                }, ["waveform"]);
                token.ThrowIfCancellationRequested();
                var samples = output.Single().GetTensorDataAsSpan<float>();
                if (samples.Length == 0 || samples.Length + audio.Count > 24000 * 180)
                    throw new InvalidDataException("The voice produced no audio or exceeded three minutes.");
                if (index > 0) audio.AddRange(new float[3600]);
                audio.AddRange(samples);
            }
            catch (OnnxRuntimeException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        }
        return audio.ToArray();
    }

    // eSpeak NG's synchronous phoneme API is process-global, so selecting
    // a dialect and consuming all clauses must be one operation. No playback.
    private static class EnglishPhones
    {
        private static readonly object Gate = new();
        private static bool _ready;
        private const string Library = "libespeak-ng.so.1";
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int espeak_Initialize(int output, int length, nint path, int options);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int espeak_SetVoiceByName([MarshalAs(UnmanagedType.LPUTF8Str)] string voice);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern nint espeak_TextToPhonemes(ref nint text, int textMode, int phoneMode);

        internal static List<long[]> Encode(string text, bool british, Dictionary<string, long> vocab, CancellationToken token)
        {
            if (!OperatingSystem.IsLinux())
                throw new NotSupportedException("This build supports speech generation on Linux with eSpeak NG.");
            lock (Gate)
            {
                // AUDIO_OUTPUT_SYNCHRONOUS, espeakINITIALIZE_DONT_EXIT.
                if (!_ready && espeak_Initialize(2, 0, 0, 0x8000) <= 0)
                    throw new NotSupportedException("The system speech pronunciation data is unavailable.");
                _ready = true;
                // eSpeak's British voice file is gmw/en. en-gb is its
                // language tag, not a voice identifier on some Linux releases.
                if (espeak_SetVoiceByName(british ? "en" : "en-us") != 0)
                    throw new NotSupportedException("The selected pronunciation is unavailable.");
                var chunks = new List<long[]>();
                var sentence = new List<long>();
                void Flush()
                {
                    if (sentence.Count > 0) chunks.Add([0L, .. sentence, 0L]);
                    sentence.Clear();
                }
                foreach (Match clause in Regex.Matches(Regex.Replace(text, @"\s+", " "), @"[^.!?]+[.!?]*"))
                {
                    token.ThrowIfCancellationRequested();
                    var words = clause.Value.Trim();
                    if (words.Length == 0) continue;
                    var source = Marshal.StringToCoTaskMemUTF8(words);
                    try
                    {
                        var cursor = source;
                        var rendered = new StringBuilder();
                        while (cursor != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            var previous = cursor;
                            var phonemes = espeak_TextToPhonemes(ref cursor, 1, 2);
                            if (phonemes == 0 || cursor == previous) throw new InvalidDataException("Could not read the English text.");
                            var part = Marshal.PtrToStringUTF8(phonemes)?.Trim();
                            if (string.IsNullOrEmpty(part)) continue;
                            if (rendered.Length > 0) rendered.Append(", ");
                            rendered.Append(part);
                        }
                        if (rendered.Length == 0) continue;
                        if (words[^1] is '.' or '?' or '!') rendered.Append(words[^1]);
                        var ipa = rendered.ToString().Replace('r', 'ɹ').Replace('ʲ', 'j').Replace('x', 'k').Replace('ɬ', 'l');
                        var symbols = ipa.Select(c => c.ToString()).Where(vocab.ContainsKey).Select(c => vocab[c]).ToArray();
                        if (symbols.Length > 509) throw new ArgumentException("Split the long sentence with a full stop.");
                        if (symbols.Length == 0) continue;
                        if (sentence.Count + symbols.Length + 1 > 320) Flush();
                        if (sentence.Count > 0) sentence.Add(vocab[" "]);
                        sentence.AddRange(symbols);
                    }
                    finally { Marshal.FreeCoTaskMem(source); }
                }
                Flush();
                return chunks;
            }
        }
    }
}
