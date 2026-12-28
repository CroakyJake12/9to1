using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dulche.Runtime;
using Haven.Application;
using Haven.Infrastructure;
using Microsoft.ML.OnnxRuntime;
using SkiaSharp;

namespace Haven.Desktop.Services;

internal sealed record SdxsRequest(string Prompt, string Ending, int Count, string Movement, IProgress<string>? Progress);

/// <summary>CPU adapter for the specific three-graph release in PinnedModelPackage.
/// Model card and sampling manifest are pinned alongside the graphs. No Python,
/// custom operators, executable model scripts or external tensor paths are loaded.</summary>
internal sealed class DulcheSdxs(DulcheMediaPackages packages) :
    EmbeddedMediaAdapter<SdxsRequest, byte[][]>(new("dulche-onnx", PinnedModelPackage.Sdxs.Id, PinnedModelPackage.Sdxs.Revision), "image"),
    IImagineGenerationService
{
    internal static PinnedModelPackage Package => PinnedModelPackage.Sdxs;
    protected override bool IsInstalled => packages.Present(Package);

    public async Task<ImagineGenerationResult> GenerateAsync(ImagineGenerationRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ReferenceImagePath is not null || request.Size != "512x512" || request.Quality != "standard")
            throw new ArgumentException("This model generates a 512 × 512 frame from text.");
        if (string.IsNullOrWhiteSpace(request.Prompt) || request.Prompt.Length > 1500)
            throw new ArgumentException("Enter a short image description.");
        var seed = request.Seed ?? RandomNumberGenerator.GetInt32(int.MaxValue);
        var frames = await SubmitAsync(new(request.Prompt, "", 1, "Gentle", request.Progress), seed, token).ConfigureAwait(false);
        var bytes = frames.Single();
        return new(true, "Generated on this device.", ProviderId, Model.ModelId, bytes)
            { Width = 512, Height = 512, Seed = seed, Revision = Model.ArtifactRevision };
    }

    internal Task<byte[][]> AnimateAsync(string opening, string ending, int seed, int count, string movement,
        IProgress<string> progress, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(opening) || opening.Length > 1500 || ending.Length > 1500 ||
            count is < 2 or > 32 || movement is not ("Gentle" or "Expressive" or "Loop"))
            throw new ArgumentException("Choose a short opening prompt and a supported animation length.");
        return SubmitAsync(new(opening.Trim(), ending.Trim(), count, movement, progress), seed, token);
    }

    protected override async Task<byte[][]> RenderAsync(SdxsRequest request, int seed, CancellationToken token)
    {
        void Stage(string state) { token.ThrowIfCancellationRequested(); request.Progress?.Report(state); }
        Stage("Checking model and memory");
        var memory = await new LocalModelHardwareProbe().ReadAsync(token).ConfigureAwait(false);
        if (memory.AvailableRamBytes is null or < 8589934592)
            throw new InvalidOperationException("This CPU model needs at least 8 GiB of free memory. Close other apps and retry.");
        if (!await packages.VerifyAsync(Package, token).ConfigureAwait(false))
            throw new InvalidDataException("The model files no longer match the installed revision.");
        using var manifest = JsonDocument.Parse(await packages.ReadAsync(Package, "manifest.json", token).ConfigureAwait(false));
        var sampling = manifest.RootElement.GetProperty("scheduler");
        var sampleScale = sampling.GetProperty("sampleCoefficient").GetSingle();
        var residualScale = sampling.GetProperty("outputCoefficient").GetSingle();
        var timestep = sampling.GetProperty("timestep").GetSingle();
        Stage("Reading the prompt");
        var tokenizer = await packages.ReadAsync(Package, "tokenizer.json", token).ConfigureAwait(false);
        float[] start, end;
        using (var encoder = await LoadAsync("text_encoder_fp16.onnx", token).ConfigureAwait(false))
        {
            float[] Condition(string input)
            {
                using var ids = OrtValue.CreateTensorValueFromMemory(Tokenize(input, tokenizer), [1, 77]);
                return Infer<float>(encoder, new() { ["input_ids"] = ids }, "encoder_hidden_states", 77 * 768, token);
            }
            start = Condition(request.Prompt);
            end = string.IsNullOrWhiteSpace(request.Ending) ? start : Condition(request.Ending);
        }

        Stage(request.Count == 1 ? "Generating the image" : "Preparing the sequence");
        var random = new Random(seed);
        Float16[] Field()
        {
            var field = new Float16[4 * 64 * 64];
            for (var i = 0; i < field.Length; i += 2)
            {
                var radius = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble()));
                var angle = Math.Tau * random.NextDouble();
                field[i] = (Float16)(float)(radius * Math.Cos(angle));
                field[i + 1] = (Float16)(float)(radius * Math.Sin(angle));
            }
            return field;
        }
        var initial = Field();
        var drift = Field();
        var orbit = Field();
        var frames = new byte[request.Count][];
        // Reuse the immutable model sessions, not the rendered pixels. Each
        // time sample runs the UNet and VAE with its own conditioning and a
        // correlated unit-variance Gaussian field. A loop follows a closed
        // path and omits the duplicate endpoint.
        using var unet = await LoadAsync("unet_fp16.onnx", token).ConfigureAwait(false);
        using var decoder = await LoadAsync("vae_large_decoder_fp16.onnx", token).ConfigureAwait(false);
        using var t = OrtValue.CreateTensorValueFromMemory(new[] { timestep }, [1]);
        for (var frame = 0; frame < request.Count; frame++)
        {
            if (request.Count > 1) Stage($"Generating frame {frame + 1} of {request.Count} · CPU");
            token.ThrowIfCancellationRequested();
            var loop = request.Movement == "Loop";
            var u = frame / (double)(loop ? request.Count : Math.Max(1, request.Count - 1));
            var phase = (loop ? Math.Tau : Math.PI) * u;
            var fade = (float)(.5 - .5 * Math.Cos(phase));
            var strength = request.Movement == "Expressive" ? .33 : .12;
            var x = (float)(strength * Math.Sin(phase));
            var y = (float)(strength * (1 - Math.Cos(phase)));
            var z = MathF.Sqrt(1 - x * x - y * y);
            var noise = new Float16[initial.Length];
            for (var i = 0; i < noise.Length; i++)
                noise[i] = (Float16)(z * (float)initial[i] + x * (float)drift[i] + y * (float)orbit[i]);
            var state = new Float16[start.Length];
            for (var i = 0; i < state.Length; i++) state[i] = (Float16)(start[i] + fade * (end[i] - start[i]));
            using var sample = OrtValue.CreateTensorValueFromMemory(noise, [1, 4, 64, 64]);
            using var embeddings = OrtValue.CreateTensorValueFromMemory(state, [1, 77, 768]);
            var predicted = Infer<Float16>(unet, new()
            {
                ["sample"] = sample, ["timestep"] = t, ["encoder_hidden_states"] = embeddings
            }, "noise_pred", noise.Length, token);
            var clean = new Float16[noise.Length];
            for (var i = 0; i < clean.Length; i++)
                clean[i] = (Float16)(sampleScale * (float)noise[i] + residualScale * (float)predicted[i]);
            if (request.Count == 1) Stage("Rendering the full-resolution PNG");
            using var latent = OrtValue.CreateTensorValueFromMemory(clean, [1, 4, 64, 64]);
            var image = Infer<Float16>(decoder, new() { ["latent"] = latent }, "image", 512 * 512 * 3, token);
            frames[frame] = Encode(image, token);
        }
        return frames;
    }

    private async Task<InferenceSession> LoadAsync(string name, CancellationToken token)
    {
        var weights = await packages.ReadAsync(Package, name, token).ConfigureAwait(false);
        using var settings = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 6),
            InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_EXTENDED,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        token.ThrowIfCancellationRequested();
        return new InferenceSession(weights, settings);
    }

    private static T[] Infer<T>(InferenceSession model, Dictionary<string, OrtValue> inputs, string output,
        int length, CancellationToken token) where T : unmanaged
    {
        token.ThrowIfCancellationRequested();
        using var options = new RunOptions();
        using var registration = token.Register(() => options.Terminate = true);
        try
        {
            using var outputs = model.Run(options, inputs, [output]);
            token.ThrowIfCancellationRequested();
            var data = outputs.Single().GetTensorDataAsSpan<T>();
            if (data.Length != length) throw new InvalidDataException("The installed graph has an unexpected output size.");
            return data.ToArray();
        }
        catch (OnnxRuntimeException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }

    private static byte[] Encode(Float16[] image, CancellationToken token)
    {
        using var bitmap = new SKBitmap(512, 512, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var pixels = bitmap.GetPixelSpan();
        const int area = 512 * 512;
        for (var i = 0; i < area; i++)
        {
            if (i % 4096 == 0) token.ThrowIfCancellationRequested();
            for (var channel = 0; channel < 3; channel++)
            {
                var intensity = (float)image[channel * area + i];
                if (!float.IsFinite(intensity)) throw new InvalidDataException("The decoder produced an invalid pixel.");
                pixels[i * 4 + channel] = (byte)Math.Clamp((int)MathF.Round(intensity * 255), 0, 255);
            }
            pixels[i * 4 + 3] = 255;
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100) ?? throw new IOException("PNG encoding failed.");
        return data.ToArray();
    }

    private static int[] Tokenize(string prompt, byte[] tokenizer)
    {
        using var document = JsonDocument.Parse(tokenizer);
        var model = document.RootElement.GetProperty("model");
        var vocab = model.GetProperty("vocab").EnumerateObject()
            .ToDictionary(x => x.Name, x => x.Value.GetInt32(), StringComparer.Ordinal);
        var ranks = new Dictionary<(string Left, string Right), int>();
        foreach (var pair in model.GetProperty("merges").EnumerateArray())
            ranks.Add((pair[0].GetString()!, pair[1].GetString()!), ranks.Count);
        // CLIP byte-level BPE assigns non-printable bytes to consecutive
        // code points above Latin-1, then marks the final symbol of each word.
        var table = new string[256];
        var next = 256;
        for (var i = 0; i < 256; i++)
            table[i] = char.ConvertFromUtf32(i is >= 33 and <= 126 or >= 161 and <= 172 or >= 174 ? i : next++);
        var encoded = Enumerable.Repeat(vocab["<|endoftext|>"], 77).ToArray();
        encoded[0] = vocab["<|startoftext|>"];
        var used = 1;
        foreach (Match part in Regex.Matches(prompt.Normalize().ToLowerInvariant(),
            @"'s|'t|'re|'ve|'m|'ll|'d|[\p{L}]+|[\p{N}]|[^\s\p{L}\p{N}]+", RegexOptions.CultureInvariant))
        {
            var symbols = Encoding.UTF8.GetBytes(part.Value).Select(b => table[b]).ToList();
            symbols[^1] += "</w>";
            while (symbols.Count > 1)
            {
                var best = int.MaxValue;
                var position = -1;
                for (var i = 0; i + 1 < symbols.Count; i++)
                    if (ranks.TryGetValue((symbols[i], symbols[i + 1]), out var rank) && rank < best)
                    { best = rank; position = i; }
                if (position < 0) break;
                var a = symbols[position]; var b = symbols[position + 1];
                for (var j = position; j + 1 < symbols.Count; j++)
                    if (symbols[j] == a && symbols[j + 1] == b)
                    { symbols[j] = a + b; symbols.RemoveAt(j + 1); }
            }
            foreach (var symbol in symbols)
            {
                if (used >= 76) throw new ArgumentException("Shorten the prompt to fit the model’s 75 text tokens.");
                encoded[used++] = vocab[symbol];
            }
        }
        return encoded;
    }
}
