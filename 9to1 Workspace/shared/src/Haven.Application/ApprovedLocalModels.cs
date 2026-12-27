namespace Haven.Application;

/// <summary>
/// A release review approves one standalone file for text inference. Neither a
/// publisher, a family name, a live search result nor another file at the same
/// commit inherits that decision. Update these pins only through source review.
/// </summary>
public static class ApprovedLocalModels
{
    // Public metadata reviewed 27 December 2026. Downloads are a ranking snapshot,
    // never a trust signal. Keep publisher, model card, lineage, licence, scan
    // and LFS metadata checks together when rotating a revision. No adapters,
    // draft models, altered safety variants, split weights or remote code.
    private sealed record Release(string Name, string Repository, string Revision,
        HuggingFaceModelFile File, long Downloads);
    private static readonly Release[] Releases =
    [
        new("Inkling 2 Mini", "unsloth/Inkling-2-Mini-GGUF", "8078d149286eec7193795413b9e0643da6d11fa1",
            new("Inkling-2-Mini-UD-Q4_K_M.gguf", 16_610_544_608L,
                "78fcedcf93c5d1bfe83e225513b71392bb52259be0eaa5f8899c856a2e5834ae"), 9_184_467),
        new("Qwen3.8-27B", "unsloth/Qwen3.8-27B-GGUF", "4af51b3542f775b0a8e4b310bfb3f17e01c306c9",
            new("Qwen3.8-27B-UD-Q4_K_M.gguf", 16_564_259_744L,
                "1bce504dfecd84153666928a41d8a66706f0158d3a317bc5196b72819d7dc529"), 8_121_607),
        new("GPT-OSS-20B", "ggml-org/gpt-oss-20b-GGUF", "41e8a94d15d62070b36cf4553a0250717ecf46b8",
            new("gpt-oss-20b-MXFP4.gguf", 12_109_566_624L,
                "27cd6c432c7672cb812a92f611cf3ba7bbc35928262bb1e1253ff4ee6ae35901"), 838_925),
        new("Gemma 4 E4B", "google/gemma-4-E4B-it-qat-q4_0-gguf", "4b4a2c1d584be7264f87aac328a1bc739ce81b6c",
            new("gemma-4-E4B_q4_0-it.gguf", 5_154_941_280L,
                "676c35070db6dbe52f93e9c864ee0fba4eddea94b9c875d9cb10daff453fbaee"), 794_625),
        new("Nanbeige 4.3 3B", "Nanbeige/Nanbeige4.3-3B-GGUF", "fe50591c889c2beeb957f0bc39a9bec23783846f",
            new("Nanbeige4.3-3B-Q4_K_M.gguf", 2_793_675_360L,
                "13e6af49c47760a4f05cb438ca6d0828ff351f937e9f3fd78ae87a54b23c67d8"), 303_486),
        new("MiniCPM 5 2B", "openbmb/MiniCPM5-2B-GGUF", "8ad02b786ab81e33d465e1c80562640c55ab2877",
            new("MiniCPM5-2B-Q4_K_M.gguf", 1_561_318_368L,
                "ec2d5801640099e97d8d7e8003ad4d81f336e757811f03a26173dddf386602fd"), 706_402),
        new("MiniCPM 5 15B", "openbmb/MiniCPM5-15B-A2.5B-GGUF", "b88a7997e986940c7c55bb6f584ff73d2322ae66",
            new("MiniCPM5-15B-A2.5B-Q4_K_M.gguf", 9_115_883_936L,
                "658e7b698a9ad0a7bd061b9a676a48c5c6acc0cf8bb98e327d6b3c8b306cf523"), 452_034),
        new("Muse Glimmer 1.5", "ggml-org/Muse-Glimmer-1.5-30B-GGUF", "4d7120d7c9272fb8b6a99856c30d1a551dcbc2aa",
            new("Muse-Glimmer-1.5-30B-Q4_K_M.gguf", 19_246_235_712L,
                "46f1b94507d91fe7ffe943504e99e6c82dd763ba7cb380de85d9f6cbca16719a"), 403_057),
        new("MiniCPM 5 1B", "openbmb/MiniCPM5-1B-GGUF", "5385560dd3e232bcc3577fd9442c332cad2facbd",
            new("MiniCPM5-1B-Q4_K_M.gguf", 688_065_920L,
                "81b64d05a23b17b34c475f42b3e72fbde62d4b92cc34541f7a8031d0752deafa"), 40_967),
        new("GPT-OSS-120B", "ggml-org/gpt-oss-120b-GGUF", "f59990363fbbb67f01bce03e5e7bf0929e3e320b",
            new("gpt-oss-120b-MXFP4.gguf", 63_387_346_208L,
                "582bd40f6886200101f4c4ed9f25f3fe80cc14c86e9e2b37746cd8904a0c622d"), 922_484),
    ];

    public static bool IsEligibleName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 512) return false;
        var key = string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return !key.Contains("abliterat", StringComparison.Ordinal) &&
            !key.Contains("abilterat", StringComparison.Ordinal) &&
            !key.Contains("uncensor", StringComparison.Ordinal);
    }

    private static Release? Find(HuggingFaceModelDetails source, HuggingFaceModelFile file) =>
        !source.Gated && source.License == "apache-2.0" && source.Files.Contains(file) &&
        IsEligibleName(source.RepositoryId) && IsEligibleName(file.Path)
            ? Releases.SingleOrDefault(entry => entry.Repository == source.RepositoryId &&
                entry.Revision == source.CommitSha && entry.File == file)
            : null;

    public static bool Contains(HuggingFaceModelDetails source, HuggingFaceModelFile file) =>
        Find(source, file) is not null;

    internal static string? DisplayName(HuggingFaceModelDetails source, HuggingFaceModelFile file) =>
        Find(source, file)?.Name;

    public static IReadOnlyList<LocalModelRecommendation> ForDevice(LocalModelHardware device, int limit,
        IReadOnlyList<HuggingFaceModelSummary>? popularity)
    {
        var counts = popularity?.Where(row => !row.Gated && row.Downloads > 0)
            .GroupBy(row => row.RepositoryId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Max(row => row.Downloads), StringComparer.Ordinal);
        // Public results affect order and availability only. Their repository
        // tips and arbitrary sibling files never become installable suggestions.
        var candidates = Releases.Where(release => counts is null || counts.ContainsKey(release.Repository)).Select(release =>
            (new HuggingFaceModelSummary(release.Repository, counts?[release.Repository] ?? release.Downloads, 0, false),
             new HuggingFaceModelDetails(release.Repository, release.Revision, "apache-2.0", false,
                 Array.AsReadOnly(new[] { release.File })) { ForRecommendation = true }));
        return LocalModelMemoryEstimator.Rank(device, candidates, limit);
    }
}
