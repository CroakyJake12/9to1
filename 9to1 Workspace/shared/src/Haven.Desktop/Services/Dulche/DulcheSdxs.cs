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

/// <summary>CPU adapter for the specific three-graph release in PinnedModelPackage.
/// Model card and sampling manifest are pinned alongside the graphs. No Python,
/// custom operators, executable model scripts or external tensor paths are loaded.</summary>
internal sealed class DulcheSdxs(DulcheMediaPackages packages) :
    EmbeddedMediaAdapter<ImagineGenerationRequest, byte[]>(new("dulche-onnx", PinnedModelPackage.Sdxs.Id, PinnedModelPackage.Sdxs.Revision), "image"),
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
        var bytes = await SubmitAsync(request, seed, token).ConfigureAwait(false);
        return new(true, "Generated on this device.", ProviderId, Model.ModelId, bytes)
            { Width = 512, Height = 512, Seed = seed, Revision = Model.ArtifactRevision };
    }

    protected override async Task<byte[]> RenderAsync(ImagineGenerationRequest request, int seed, CancellationToken token)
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
        var tokens = Tokenize(request.Prompt, await packages.ReadAsync(Package, "tokenizer.json", token).ConfigureAwait(false));
        using var ids = OrtValue.CreateTensorValueFromMemory(tokens, [1, 77]);
        var states = await InferAsync<float>("text_encoder_fp16.onnx", new() { ["input_ids"] = ids },
            "encoder_hidden_states", 77 * 768, token).ConfigureAwait(false);

        Stage("Generating the image");
        var random = new Random(seed);
        var noise = new Float16[4 * 64 * 64];
        for (var i = 0; i < noise.Length; i += 2)
        {
            var radius = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble()));
            var angle = Math.Tau * random.NextDouble();
            noise[i] = (Float16)(float)(radius * Math.Cos(angle));
            noise[i + 1] = (Float16)(float)(radius * Math.Sin(angle));
        }
        using var sample = OrtValue.CreateTensorValueFromMemory(noise, [1, 4, 64, 64]);
        using var t = OrtValue.CreateTensorValueFromMemory(new[] { timestep }, [1]);
        using var embeddings = OrtValue.CreateTensorValueFromMemory(Array.ConvertAll(states, x => (Float16)x), [1, 77, 768]);
        var predicted = await InferAsync<Float16>("unet_fp16.onnx", new()
        {
            ["sample"] = sample, ["timestep"] = t, ["encoder_hidden_states"] = embeddings
        }, "noise_pred", noise.Length, token).ConfigureAwait(false);
        var clean = new Float16[noise.Length];
        for (var i = 0; i < clean.Length; i++)
            clean[i] = (Float16)(sampleScale * (float)noise[i] + residualScale * (float)predicted[i]);

        Stage("Rendering the full-resolution PNG");
        using var latent = OrtValue.CreateTensorValueFromMemory(clean, [1, 4, 64, 64]);
        var image = await InferAsync<Float16>("vae_large_decoder_fp16.onnx", new() { ["latent"] = latent },
            "image", 512 * 512 * 3, token).ConfigureAwait(false);
        return Encode(image, token);
    }

    private async Task<T[]> InferAsync<T>(string name, Dictionary<string, OrtValue> inputs, string output,
        int length, CancellationToken token) where T : unmanaged
    {
        var weights = await packages.ReadAsync(Package, name, token).ConfigureAwait(false);
        using var settings = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 6),
            InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_EXTENDED,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        using var model = new InferenceSession(weights, settings);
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
