using System.Collections.Frozen;
using Haven.Application;

namespace Dulche.Runtime;

/// <summary>Pinned Basalt donor identity. The donor source is the gitlink at
/// <c>InferenceEngines/NativeBasalt/Source/basalt</c> (tag v0.7.2); no donor source is modified
/// by this adapter, so no fork is required under AGENTS.md donor rules. Builds and packaging
/// must use exactly this revision.</summary>
public static class BasaltDonorPin
{
    public const string Version = "0.7.2";
    public const string Tag = "v0.7.2";
    public const string Commit = "c696074aa19b348df8efcdf2ce5da31f3a61293e";
    public const string UpstreamUrl = "https://github.com/jesdga95/basalt.git";
    /// <summary>Stable runtime fingerprint format shared with the observation producer. The
    /// trailing component is the trusted bundled-server digest (owned mode) so a different
    /// binary can never reuse measurements recorded for another build.</summary>
    public static string RuntimeFingerprint(string bundledServerSha256)
        => $"basalt/{Version}/{Commit}/{bundledServerSha256.ToLowerInvariant()}";
}

/// <summary>One donor model family row from the pinned donor's <c>docs/models/models.json</c>
/// plus its <c>BASALT_MODELS</c> build id from <c>docs/building.md</c>. Capability data only:
/// selection never keys on a single model name, and unknown architectures fall through to the
/// producing build's declared support sets plus the generic donor limits.</summary>
public sealed record BasaltModelProfile(string Id, string Name, string Family, string BuildId,
    int MaxContextTokens, IReadOnlySet<string> Inputs, int MaxGpus, bool ExpertsInRam);

public static class BasaltDonorCatalog
{
    /// <summary>Largest context any v0.7.2 donor model declares (1M class packs).</summary>
    public const int MaximumContextTokens = 1_048_576;

    private static BasaltModelProfile Row(string id, string name, string family, string buildId,
        int maxContext, string[] inputs, int maxGpus, bool expertsInRam)
        => new(id, name, family, buildId, maxContext,
            inputs.ToFrozenSet(StringComparer.Ordinal), maxGpus, expertsInRam);

    public static IReadOnlyList<BasaltModelProfile> Entries { get; } =
    [
        Row("Qwen3.8-Flash-Next", "Qwen3.8 Flash-Next", "qwen", "qwen4exp", 262144, ["text", "image", "video"], 8, true),
        Row("DeepSeek-V4.1-Flash", "DeepSeek V4.1 Flash", "deepseek", "deepseek41", 1048576, ["text", "image"], 5, true),
        Row("Qwen3.8-27B", "Qwen3.8 27B", "qwen", "qwen35", 262144, ["text", "image", "video"], 8, false),
        Row("Qwen4-35B-A3B", "Qwen4 35B A3B", "qwen", "qwen4exp", 1048576, ["text", "image", "video"], 1, true),
        Row("Qwen3.6-35B-A3B", "Qwen3.6 35B A3B", "qwen", "qwen35moe", 262144, ["text", "image", "video"], 1, false),
        Row("Hy4-flash", "Hy4-flash", "tencent", "hy4flash", 1048576, ["text", "image"], 4, true),
        Row("Inkling-2-Mini", "Inkling 2 Mini", "thinking-machines", "inkling2", 1048576, ["text", "image"], 2, true),
        Row("ERNIE-5.5-Flash", "ERNIE 5.5 Flash", "baidu", "ernie55", 1048576, ["text"], 4, true),
        Row("Gemma-4-26B-A4B", "Gemma 4 26B A4B", "google", "gemma4", 262144, ["text", "image"], 1, true),
        Row("Gemma-4-31B", "Gemma 4 31B", "google", "gemma4", 262144, ["text", "image"], 1, false),
        Row("Gemma-4-12B", "Gemma 4 12B", "google", "gemma4", 262144, ["text"], 1, false),
        Row("GLM-5.3-Flash", "GLM-5.3 Flash", "zhipu", "glm5next", 1048576, ["text"], 2, true),
    ];

    private static string Normalize(string value)
        => string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>Matches by donor model id first, then by a unique BASALT_MODELS build id.
    /// A build id shared by several models is ambiguous and deliberately does not match.
    /// When the producer also names a family token, it must name this row's family; an
    /// unrecognised family token simply yields no catalog row (support sets still apply).</summary>
    public static bool TryGet(string architecture, string family, out BasaltModelProfile profile)
    {
        profile = null!;
        if (string.IsNullOrWhiteSpace(architecture)) return false;
        var wanted = Normalize(architecture);
        var byId = Entries.Where(row => Normalize(row.Id) == wanted).ToArray();
        BasaltModelProfile? found = byId.Length == 1 ? byId[0] : null;
        if (found is null && byId.Length == 0)
        {
            var byBuild = Entries.Where(row => Normalize(row.BuildId) == wanted).ToArray();
            if (byBuild.Length == 1) found = byBuild[0];
        }
        if (found is null) return false;
        if (!string.IsNullOrWhiteSpace(family)
            && Entries.Any(row => Normalize(row.Family) == Normalize(family))
            && Normalize(found.Family) != Normalize(family))
            return false;
        profile = found;
        return true;
    }

    /// <summary>Basalt v0.7.2 main kernels exist only for Blackwell sm_120 (x64) and sm_121
    /// (integrated Arm64). sm_89 may be a secondary peer in a PEER_ADA build, never the main
    /// device; Volta sm_70 is served by the separate Volta Forever path.</summary>
    public static bool IsMainCompute(int computeMajor, int computeMinor)
        => computeMajor == 12 && computeMinor is 0 or 1;
}

/// <summary>Explicit candidate enablement for the Basalt backend. Inactive by default: a
/// profile that is not enabled, or that does not name the pinned donor revision exactly,
/// makes the factory (and the support builder) fail closed before any acquisition.</summary>
public sealed record BasaltCandidateProfile(bool Enabled, string Version, string SourceCommit,
    int MaxRunningCap = 8, long? KvBytesPerToken = null, TimeSpan? StartupTimeout = null)
{
    /// <summary>Owner-requested backend-independent agent concurrency for this profile. Null keeps
    /// the legacy desired-cap admission; when set, the shared planner must guarantee the context
    /// floor or the factory refuses (zero slots) instead of launching an unsupported allocation.</summary>
    public AgentConcurrencyPolicy? ConcurrencyPolicy { get; init; }
    /// <summary>Separate requests-per-endpoint cap (s4.C.b.i.12), distinct from agent concurrency.</summary>
    public int? RequestsPerEndpointCap { get; init; }
    public static BasaltCandidateProfile Inactive { get; } =
        new(false, BasaltDonorPin.Version, BasaltDonorPin.Commit);

    public InferenceEngineException? Refusal(ModelIdentity? model)
    {
        if (Enabled && Version == BasaltDonorPin.Version && SourceCommit == BasaltDonorPin.Commit
            && MaxRunningCap is >= 1 and <= 64 && KvBytesPerToken is null or > 0)
            return null;
        return new InferenceEngineException(new(DulcheErrorCode.ProviderUnavailable,
            "Basalt is inactive unless an explicit candidate profile pins donor v0.7.2 "
            + $"({BasaltDonorPin.Commit}) with a sane concurrency cap and KV estimate.",
            model?.StableKey ?? "basalt", false));
    }
}

/// <summary>Builders for the Basalt <see cref="InferenceEngineSupport"/> row consumed by the
/// canonical compatibility registry. The producer (host observation source) owns the factual
/// architecture/family/quantization/feature sets of its verified build; this helper only
/// fixes the engine identity, pack format and platform envelope the donor actually supports,
/// and refuses to advertise availability for an inactive or unpinned profile.</summary>
public static class BasaltEngineSupport
{
    public static InferenceEngineSupport CreateVerifiedBuild(string runtimeBuild, bool available,
        string? unavailableReason, IReadOnlySet<string> architectures, IReadOnlySet<string> families,
        IReadOnlySet<string> quantizations, IReadOnlySet<string> features,
        BasaltCandidateProfile profile, ModelIdentity? model = null,
        IReadOnlySet<string>? nativeRegistrations = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var refusal = profile.Refusal(model);
        if (refusal is not null)
            return new(InferenceEngine.Basalt, runtimeBuild, false, refusal.Error.Message,
                architectures, families, new HashSet<string> { "Basalt" }, quantizations, features,
                new HashSet<string> { "Linux", "Windows" }, new HashSet<string> { "x64", "Arm64" },
                new HashSet<string>(), MinimumCudaComputeMajor: 12, MinimumCudaComputeMinor: 0,
                RequiresCuda: true, NativeRegistrations: nativeRegistrations);
        if (!available)
            return new(InferenceEngine.Basalt, runtimeBuild, false, unavailableReason,
                architectures, families, new HashSet<string> { "Basalt" }, quantizations, features,
                new HashSet<string> { "Linux", "Windows" }, new HashSet<string> { "x64", "Arm64" },
                new HashSet<string>(), MinimumCudaComputeMajor: 12, MinimumCudaComputeMinor: 0,
                RequiresCuda: true, NativeRegistrations: nativeRegistrations);
        return new(InferenceEngine.Basalt, runtimeBuild, true, null,
            architectures, families, new HashSet<string> { "Basalt" }, quantizations, features,
            new HashSet<string> { "Linux", "Windows" }, new HashSet<string> { "x64", "Arm64" },
            new HashSet<string>(), MinimumCudaComputeMajor: 12, MinimumCudaComputeMinor: 0,
            RequiresCuda: true, NativeRegistrations: nativeRegistrations);
    }

    /// <summary>Truthful inactive row: an uncalibrated automatic selection can never pick it
    /// because <see cref="InferenceEngineSupport.Available"/> is false.</summary>
    public static InferenceEngineSupport Inactive(string reason)
        => new(InferenceEngine.Basalt, "basalt-unverified", false, reason,
            new HashSet<string>(), new HashSet<string>(), new HashSet<string> { "Basalt" },
            new HashSet<string>(), new HashSet<string>(),
            new HashSet<string> { "Linux", "Windows" }, new HashSet<string> { "x64", "Arm64" },
            new HashSet<string>(), MinimumCudaComputeMajor: 12, MinimumCudaComputeMinor: 0,
            RequiresCuda: true);
}

/// <summary>A trusted artifact owner supplies a held SAME Basalt pack binding, not a path as
/// permission. Mirrors the Strata model lease so the canonical factory custody applies.</summary>
public abstract class BasaltOriginalModelLease : IAsyncDisposable
{
    public abstract InferenceModelRequirements Requirements { get; }
    /// <summary>Held path of the SAME single <c>.basalt</c> pack the owned server loads.</summary>
    public abstract string OriginalPackFilePath { get; }
    public abstract IReadOnlyList<int> ActualCudaDeviceIndices { get; }
    /// <summary>Same independently observed build metadata; absent never grants support.</summary>
    public virtual InferenceEngineSupport? OriginalBuildSupport => null;
    /// <summary>Observed byte count of the SAME held pack inventory; 0 means unobserved.</summary>
    public virtual long OriginalPackSizeBytes => 0;
    public abstract void DemandCurrentOriginalBinding();
    public abstract ValueTask DisposeAsync();
}

/// <summary>Trusted installed Basalt server identity supplied by the protected producer:
/// launcher path + digest, the loopback base address it must serve, an optional interpreter
/// for script launchers, and the names of environment variables the producer explicitly
/// allows through (for example PATH / LD_LIBRARY_PATH on the qualification host).</summary>
public sealed record BasaltBundledServer(string ExecutablePath, string ExpectedSha256, Uri BaseAddress,
    string? InterpreterPath = null, IReadOnlyList<string>? EnvironmentPassthrough = null,
    IReadOnlyDictionary<string, string>? ExplicitEnvironment = null);

/// <summary>Held protected installed Basalt server. Expected hashes alone do not establish
/// execution trust; the actual source must preserve the original binding until whole close.</summary>
public abstract class BasaltOriginalWorkerLease : IAsyncDisposable
{
    public abstract BasaltBundledServer OriginalServer { get; }
    public abstract void DemandCurrentOriginalBinding();
    public abstract ValueTask DisposeAsync();
}

public interface IOriginalBasaltModelSource
{
    Task<BasaltOriginalModelLease> AcquireOriginalAsync(ModelIdentity sameModel,
        TaskRunAttemptAdmission sameModelUseAdmission, IInferenceEngineOriginalSourceScope originalScope,
        CancellationToken cancellationToken);
    bool IsIssuedOriginalModelLease(BasaltOriginalModelLease sameLease, ModelIdentity sameModel,
        TaskRunAttemptAdmission sameModelUseAdmission);
}

public interface IOriginalBasaltWorkerSource
{
    Task<BasaltOriginalWorkerLease> AcquireOriginalAsync(TaskRunAttemptAdmission sameModelUseAdmission,
        IInferenceEngineOriginalSourceScope originalScope, CancellationToken cancellationToken);
    bool IsIssuedOriginalWorkerLease(BasaltOriginalWorkerLease sameLease,
        TaskRunAttemptAdmission sameModelUseAdmission);
}

/// <summary>Optional genuine held-model hardware observation for measured-plan computation.</summary>
public interface IBasaltOriginalHardwareBinding
{ InferenceHardware OriginalHardwareObservation { get; } }

/// <summary>Optional producer-measured KV cost. Absent stays at the conservative single-slot
/// plan; no per-token cost is invented from a model name.</summary>
public interface IBasaltOriginalKvEstimateSource
{ long OriginalKvBytesPerToken { get; } }

/// <summary>Common actual-worker surface shared with Strata so the SAME managed lease,
/// raw-provider composition and calibration custody can own either worker. Transport only:
/// it never grants tools, vision or fallback authority.</summary>
public interface IBasaltNativeWorker : IStrataNativeWorker
{
    bool SupportsVision { get; }
    BasaltConcurrencyPlan Plan { get; }
    /// <summary>Last server-reported generation accounting (accepted tokens only).</summary>
    StrataGenerationObservation? LastGeneration { get; }
    string RuntimeFingerprint { get; }
}
