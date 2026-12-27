/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/WhisperModelManager.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns WhisperModelManager, ModelDefinition. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Security.Cryptography;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Downloads the multilingual whisper.cpp model files consumed by Whisper.net.
/// Downloads are cancellable and atomically promoted so a partial file is never
/// reported as installed.
/// </summary>
public sealed class WhisperModelManager(HttpClient httpClient, IAppPaths paths) : ISpeechModelManager
{
    /// <summary>
    /// Stores definitions locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly IReadOnlyDictionary<SpeechModelSize, ModelDefinition> Definitions =
        new Dictionary<SpeechModelSize, ModelDefinition>
        {
            [SpeechModelSize.Tiny] = new(
                "Tiny · fastest", "ggml-tiny.bin", 77691713,
                "https://huggingface.co/ggerganov/whisper.cpp/resolve/80da2d8bfee42b0e836fc3a9890373e5defc00a6/ggml-tiny.bin",
                "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21"),
            [SpeechModelSize.Base] = new(
                "Base · recommended", "ggml-base.bin", 147951465,
                "https://huggingface.co/ggerganov/whisper.cpp/resolve/80da2d8bfee42b0e836fc3a9890373e5defc00a6/ggml-base.bin",
                "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe"),
            [SpeechModelSize.Small] = new(
                "Small · more accurate", "ggml-small.bin", 487601967,
                "https://huggingface.co/ggerganov/whisper.cpp/resolve/80da2d8bfee42b0e836fc3a9890373e5defc00a6/ggml-small.bin",
                "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b")
        };

    /// <summary>
    /// Stores models directory locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly string _modelsDirectory = Path.Combine(paths.DataDirectory, "SpeechModels");
    /// <summary>
    /// Stores download gate locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly SemaphoreSlim _downloadGate = new(1, 1);

    /// <summary>
    /// Retrieves models async for the current operation.
    /// </summary>
    public Task<IReadOnlyList<SpeechModelInfo>> GetModelsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_modelsDirectory);
        IReadOnlyList<SpeechModelInfo> result = Definitions
            .Select(pair => CreateInfo(pair.Key, pair.Value))
            .ToArray();
        return Task.FromResult(result);
    }

    /// <summary>
    /// Performs download asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public async Task<SpeechModelInfo> DownloadAsync(
        SpeechModelSize size,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (!Definitions.TryGetValue(size, out var definition))
            throw new ArgumentOutOfRangeException(nameof(size));

        await _downloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_modelsDirectory);
            var destination = Path.Combine(_modelsDirectory, definition.FileName);
            if (File.Exists(destination))
            {
                var present = CreateInfo(size, definition);
                await VerifyAsync(present, cancellationToken).ConfigureAwait(false);
                return present;
            }

            var partial = destination + "." + Guid.NewGuid().ToString("N") + ".download";
            try
            {
                using var response = await httpClient.GetAsync(
                    definition.DownloadUri,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var total = definition.ApproximateSizeBytes;
                if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps ||
                    response.Content.Headers.ContentLength is { } expected && expected != total)
                    throw new InvalidDataException("The speech model did not match the expected release.");
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var target = new FileStream(
                    partial,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    128 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                var buffer = new byte[128 * 1024];
                long written = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (written + read > total) throw new InvalidDataException("The speech model exceeded its published size.");
                    digest.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    written += read;
                    progress?.Report(total > 0 ? Math.Clamp((double)written / total, 0, 1) : 0);
                }
                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
                target.Close();
                if (written != total || !Convert.ToHexString(digest.GetHashAndReset()).Equals(definition.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The speech model could not be verified.");
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(partial, destination, overwrite: false);
                progress?.Report(1);
                return CreateInfo(size, definition);
            }
            catch
            {
                try { if (File.Exists(partial)) File.Delete(partial); }
                catch (IOException) { /* Preserve the original transfer error. */ }
                throw;
            }
        }
        finally
        {
            _downloadGate.Release();
        }
    }

    /// <summary>
    /// Performs delete asynchronously so I/O does not block the caller's thread.
    /// </summary>
    public Task DeleteAsync(SpeechModelSize size, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Definitions.TryGetValue(size, out var definition))
            throw new ArgumentOutOfRangeException(nameof(size));
        var path = Path.Combine(_modelsDirectory, definition.FileName);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Creates info with the invariants required by its callers.
    /// </summary>
    internal static async Task VerifyAsync(SpeechModelInfo model, CancellationToken cancellationToken)
    {
        var file = new FileInfo(model.LocalPath);
        if (!Definitions.TryGetValue(model.Size, out var definition) || !file.Exists || file.LinkTarget != null ||
            file.Length != definition.ApproximateSizeBytes || file.Name != definition.FileName)
            throw new InvalidDataException("Choose a verified local Whisper model.");
        await using var stream = file.OpenRead();
        var digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        if (!Convert.ToHexString(digest).Equals(definition.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The local Whisper model does not match the published file.");
    }

    private SpeechModelInfo CreateInfo(SpeechModelSize size, ModelDefinition definition)
    {
        var localPath = Path.Combine(_modelsDirectory, definition.FileName);
        return new SpeechModelInfo(
            size,
            definition.DisplayName,
            definition.FileName,
            definition.ApproximateSizeBytes,
            File.Exists(localPath),
            localPath);
    }

    /// <summary>
    /// Represents model definition and keeps its related state and behavior together.
    /// </summary>
    private sealed record ModelDefinition(
        string DisplayName,
        string FileName,
        long ApproximateSizeBytes,
        string DownloadUri,
        string Digest);
}
