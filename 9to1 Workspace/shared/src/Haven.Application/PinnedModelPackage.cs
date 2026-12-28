using System.Security.Cryptography;
using System.Text;

namespace Haven.Application;

/// <summary>Read-only public releases accepted by the bundled local adapters. A UI cannot supply a URL or change a pin.</summary>
public sealed class PinnedModelPackage
{
    private PinnedModelPackage(string id, string repository, string revision, string license, HuggingFaceModelFile[] files)
    {
        Id = id; Repository = repository; Revision = revision; License = license;
        Files = Array.AsReadOnly(files);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Match Den's directory digest: sorted relative names, NUL, and binary SHA-256.
        foreach (var file in Files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file.Path));
            hash.AppendData([0]);
            hash.AppendData(Convert.FromHexString(file.Sha256));
        }
        Digest = Convert.ToHexString(hash.GetHashAndReset());
    }

    public string Id { get; }
    public string Repository { get; }
    public string Revision { get; }
    public string License { get; }
    public IReadOnlyList<HuggingFaceModelFile> Files { get; }
    public string Digest { get; }
    public long Bytes => Files.Sum(file => file.Size);
    public string Root(IAppPaths paths) => Path.Combine(Path.GetFullPath(paths.DataDirectory), "Dulche", "Models", Id + "-" + Revision);
    public string Source => "https://huggingface.co/" + Repository + "/tree/" + Revision;

    public static PinnedModelPackage Kokoro { get; } = new("kokoro-82m-english", "onnx-community/Kokoro-82M-v1.0-ONNX",
        "1939ad2a8e416c0acfeecc08a694d14ef25f2231", "Apache 2.0",
        [
            new("onnx/model_quantized.onnx", 92361116, "fbae9257e1e05ffc727e951ef9b9c98418e6d79f1c9b6b13bd59f5c9028a1478"),
            new("tokenizer.json", 3497, "77a02c8e164413299b4b4c403b14f8e0e1c1b727db4d46a09d6327b861060a34"),
            new("voices/af_heart.bin", 522240, "d583ccff3cdca2f7fae535cb998ac07e9fcb90f09737b9a41fa2734ec44a8f0b"),
            new("voices/am_michael.bin", 522240, "1d1f21dd8da39c30705cd4c75d039d265e9bc4a2a93ed09bc9e1b1225eb95ba1"),
            new("voices/bf_emma.bin", 522240, "669fe0647f9dd04fcab92f1439a40eeb4c8b4ab1f82e4996fe3d918ce4a63b73"),
            new("voices/bm_george.bin", 522240, "c4b235a4c1f2cd3b939fed08b899ce9385638b763f7b73a59616c4fc9bd6c9bc")
        ]);

    public static PinnedModelPackage Sdxs { get; } = new("sdxs-512-dreamshaper", "creador/sdxs-512-dreamshaper-onnx",
        "7a623d053b8263812b8bb56440556e7427da83ba", "CreativeML Open RAIL++-M",
        [
            new("manifest.json", 803, "9e53a35df7f6b96bccee60f63678f7c9e327d5ff58ab1cf0e50d356cea4ed5d1"),
            new("text_encoder_fp16.onnx", 246315807, "76dae5ad8080f53edda5743a69583d8a446a0bc6b2316c43b13477e41db9ae93"),
            new("tokenizer.json", 3642034, "5f120510b5c01ccdb9a7d29d2beca07cac667f76472cab123ffb1c2f0b27cdeb"),
            new("unet_fp16.onnx", 631778188, "ada19736853c36825524d73eadf4ef91e827e5f5e6a90c2315f52a08bdc4650b"),
            new("vae_large_decoder_fp16.onnx", 99085225, "b53bb46ab03cd86aa43bb146c963fa2270c5b66771be1dd2d82462cdbfa00276")
        ]);
}
