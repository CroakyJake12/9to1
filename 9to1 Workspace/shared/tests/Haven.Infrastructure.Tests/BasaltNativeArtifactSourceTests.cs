using Dulche.Runtime;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Infrastructure.Tests;

/// <summary>Basalt producer custody negatives + pure tuple validation. No live Task admission,
/// Home approval or GPU/model bytes are synthesized; a positive held-lease path requires the
/// genuine coordinator/authority/installation graph and stays for integration coverage.</summary>
public sealed class BasaltNativeArtifactSourceTests
{
    private static readonly ModelIdentity Model = new("local-engine", "Qwen4-35B-A3B", "rev-qual");

    [Fact]
    public async Task Missing_verified_installation_source_fails_closed_before_any_lookup()
    {
        var source = new BasaltNativeArtifactSource(null!, null!);
        var scope = new Scope();
        var raw = source.AcquireOriginalAsync(Model, Admission(), scope, default);
        var error = await Assert.ThrowsAsync<InferenceEngineException>(() => raw);
        Assert.Equal(DulcheErrorCode.ProviderUnavailable, error.Error.Code);
        Assert.Equal("BASALT_VERIFIED_INSTALLATION_SOURCE_REQUIRED", error.Error.Message);
        Assert.Equal(Model.StableKey, error.Error.Target);
        Assert.NotEmpty(scope.Raw);
        Assert.True(raw.IsFaulted);
        // Source close joins the retained driver and surfaces the same single cause.
        var close = source.DisposeAsync().AsTask();
        var failure = await Assert.ThrowsAsync<AggregateException>(() => close);
        Assert.All(failure.Flatten().InnerExceptions, cause => Assert.Same(error, cause));
    }

    [Fact]
    public void Tuple_validator_accepts_a_well_formed_qualification_tuple()
    {
        var lease = new FakeInstallation(ValidRequirements());
        BasaltArtifactTupleValidator.DemandValid(lease, Model);
    }

    [Fact]
    public void Tuple_validator_refuses_non_basalt_pack_format()
    {
        var lease = new FakeInstallation(ValidRequirements() with { WeightFormat = "GGUF" });
        Assert.Throws<InvalidDataException>(() => BasaltArtifactTupleValidator.DemandValid(lease, Model));
    }

    [Fact]
    public void Tuple_validator_refuses_model_mismatch_and_non_loopback()
    {
        Assert.Throws<InvalidDataException>(() =>
            BasaltArtifactTupleValidator.DemandValid(new FakeInstallation(ValidRequirements()),
                new ModelIdentity("local-engine", "Other-Model", "rev-qual")));
        var remote = new FakeInstallation(ValidRequirements(),
            address: new Uri("http://192.0.2.10:18762"));
        Assert.Throws<InvalidDataException>(() => BasaltArtifactTupleValidator.DemandValid(remote, Model));
    }

    private static InferenceModelRequirements ValidRequirements() => new(Model, "artifact-fp",
        "Qwen4-35B-A3B", "qwen", "Basalt", "NVFP4", new HashSet<string>(), 1, 1, 8192,
        NativeRegistration: "qwen4exp");

    private sealed class FakeInstallation(InferenceModelRequirements requirements,
        Uri? address = null) : BasaltVerifiedInstallationLease
    {
        private static readonly string Hex64 = new string('a', 64);
        public override TaskRunAttemptAdmission OriginalAdmission => throw new UnauthorizedAccessException();
        public override ModelIdentity OriginalModel => Model;
        public override string OriginalServerRoot => "/opt/basalt/server";
        public override StrataInstalledFile OriginalServerFile => new("basalt", 214580416, Hex64);
        public override string OriginalPackRoot => "/opt/basalt/packs";
        public override StrataInstalledFile OriginalPackFile => new("Qwen4-35B-A3B-NVFP4.basalt", 34384266513, Hex64);
        public override InferenceModelRequirements OriginalRequirements => requirements;
        public override Uri OriginalLoopbackBaseAddress => address ?? new Uri("http://127.0.0.1:18762");
        public override IReadOnlyList<int> OriginalCudaDeviceIndices => [0];
        public override void DemandCurrentOriginalInstallation() { }
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static TaskRunAttemptAdmission Admission()
    {
        var snapshot = new TaskExecutionSnapshot(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "unconfigured negative",
            TaskExecutionLifecycle.Running, TaskExecutionDurability.PersistedPlan, 1, [], [], [], [], null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        return new(snapshot, Guid.NewGuid(), new UnissuedLease());
    }

    private sealed class UnissuedLease : ITaskRunAdmissionLease
    {
        public TaskExecutionOwnerBinding Owner => throw new UnauthorizedAccessException();
        public Guid AttemptId => Guid.Empty;
        public TaskRunRouteCandidate Candidate => throw new UnauthorizedAccessException();
        public string ReceiptReference => "unissued";
        public ValueTask RevalidateAsync(CancellationToken token) => throw new UnauthorizedAccessException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Scope : IInferenceEngineOriginalSourceScope
    {
        public readonly List<Task> Raw = [];
        public T InvokeOriginalFactory<T>(Func<T> factory) => factory();
        public T InvokeOriginalCleanup<T>(Func<T> cleanup) => cleanup();
        public void RetainOriginalTask(Task raw) => Raw.Add(raw);
    }
}
