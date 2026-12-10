using Dulche.Runtime;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>Genuine verified-installation observations for a Basalt candidate, supplied by the
/// actual installation owner (the Basalt analogue of <c>StrataVerifiedInstallationLease</c>).
/// Constructing this lease, naming a path or matching a digest issues no authority: the SAME
/// current Task admission and the installation owner's own current binding remain independently
/// mandatory, exactly as on the Strata path. Missing producer or missing evidence is
/// setup-required and fails closed in <see cref="BasaltNativeArtifactSource"/>.</summary>
public abstract class BasaltVerifiedInstallationLease : IAsyncDisposable
{
    public abstract TaskRunAttemptAdmission OriginalAdmission { get; }
    public abstract ModelIdentity OriginalModel { get; }
    /// <summary>Root holding the pinned donor server executable (single-file <c>basalt</c>).</summary>
    public abstract string OriginalServerRoot { get; }
    public abstract StrataInstalledFile OriginalServerFile { get; }
    /// <summary>Root holding the single version-2 <c>.basalt</c> pack.</summary>
    public abstract string OriginalPackRoot { get; }
    public abstract StrataInstalledFile OriginalPackFile { get; }
    public abstract InferenceModelRequirements OriginalRequirements { get; }
    /// <summary>Loopback base address the bundled server must publish (qualification: 127.0.0.1:18762).</summary>
    public abstract Uri OriginalLoopbackBaseAddress { get; }
    /// <summary>Actual verified build capability inventory for the pinned donor build; null when
    /// absent (never synthesized from requirements or settings).</summary>
    public virtual InferenceEngineSupport? OriginalBuildSupport => null;
    /// <summary>Producer-measured KV bytes/token for this exact pack/build; null stays at the
    /// conservative single-slot plan (never invented from a model name).</summary>
    public virtual long? OriginalKvBytesPerToken => null;
    /// <summary>Site-packages directory carrying the donor's pinned serving packages for the
    /// python launcher the server binary execs; null when the producer observes none (the
    /// worker then inherits only its cleared-environment passthrough).</summary>
    public virtual string? OriginalServePythonPath => null;
    public abstract IReadOnlyList<int> OriginalCudaDeviceIndices { get; }
    public abstract void DemandCurrentOriginalInstallation();
    public abstract ValueTask DisposeAsync();
}

public interface IBasaltVerifiedInstallationSource
{
    Task<BasaltVerifiedInstallationLease> AcquireOriginalAsync(ModelIdentity sameModel,
        TaskRunAttemptAdmission sameAdmission, IInferenceEngineOriginalSourceScope originalScope,
        CancellationToken token);
    bool IsIssuedOriginalInstallation(BasaltVerifiedInstallationLease sameLease,
        ModelIdentity sameModel, TaskRunAttemptAdmission sameAdmission);
}

/// <summary>Pure tuple validation for a captured Basalt installation. Factored out so the
/// fail-closed rules are unit-verifiable without a live Task admission: version-2 Basalt pack
/// format, centralized topology, sane context/registration, bounded single pack + server files
/// with hex digests, distinct canonical roots, distinct non-negative CUDA devices, and an
/// explicit loopback server address on an explicit port. Naming a path or matching a digest
/// here grants nothing by itself.</summary>
public static class BasaltArtifactTupleValidator
{
    public static void DemandValid(BasaltVerifiedInstallationLease installation, ModelIdentity requested)
    {
        ArgumentNullException.ThrowIfNull(installation);
        var req = installation.OriginalRequirements
            ?? throw new InvalidDataException("No genuine Basalt requirements were issued.");
        if (installation.OriginalModel != requested
            || req.Model != requested
            || req.WeightFormat != "Basalt"
            || req.Topology != "centralized"
            || req.ContextTokens <= 0
            || string.IsNullOrWhiteSpace(req.NativeRegistration)
            || req.MinimumRamBytes < 0 || req.MinimumVramBytes < 0)
            throw new InvalidDataException("The genuine Basalt pack requirements are unsupported.");
        if (!Root(installation.OriginalServerRoot) || !Root(installation.OriginalPackRoot)
            || installation.OriginalServerRoot == installation.OriginalPackRoot)
            throw new InvalidDataException("Basalt server/pack roots must be distinct canonical roots.");
        if (!File(installation.OriginalServerFile) || !File(installation.OriginalPackFile)
            || !installation.OriginalPackFile.RelativeName.EndsWith(".basalt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The genuine Basalt server/pack file observations are invalid.");
        var devices = installation.OriginalCudaDeviceIndices;
        if (devices is null || devices.Count is < 1 or > 64
            || devices.Any(d => d < 0) || devices.Distinct().Count() != devices.Count)
            throw new InvalidDataException("The genuine Basalt CUDA device selection is invalid.");
        var addr = installation.OriginalLoopbackBaseAddress;
        if (addr is null || !addr.IsLoopback || addr.Port <= 0)
            throw new InvalidDataException("The Basalt server must publish an explicit loopback port.");
        if (installation.OriginalKvBytesPerToken is <= 0)
            throw new InvalidDataException("The producer-measured Basalt KV cost must be positive when present.");
    }

    private static bool File(StrataInstalledFile? file) => file is not null
        && file.RelativeName is { Length: > 0 and <= 255 } and not ("." or "..")
        && file.RelativeName.IndexOfAny(['/', '\\', '\0']) < 0
        && file.Length is > 0 and <= 64L * 1024 * 1024 * 1024
        && file.Sha256 is { Length: 64 } && file.Sha256.All(Uri.IsHexDigit);

    private static bool Root(string? value) => value is { Length: > 1 and <= 4096 }
        && !value.Any(char.IsControl)
        && (Path.IsPathFullyQualified(value) ? value == Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)) : IsCanonicalPosixRoot(value));

    private static bool IsCanonicalPosixRoot(string value) => value[0] == '/'
        && !value.Contains('\\') && !value.EndsWith('/')
        && value.Split('/').Skip(1).All(segment => segment is not ("" or "." or ".."));
}
