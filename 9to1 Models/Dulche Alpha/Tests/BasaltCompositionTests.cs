using Dulche.Runtime;
using Haven.Application;
using Haven.Infrastructure;
using Xunit;

namespace Dulche.Runtime.Tests;

/// <summary>Fake-producer composition gates for Basalt (no pack, server or GPU): partial
/// composition is a configuration error, only genuine pack+server owners together with an
/// enabled profile pinned to the verified donor revision register anything. This is the
/// composition half of the GPU-checkpoint package; live sm_120 execution stays deferred.</summary>
public sealed class BasaltCompositionTests
{
    private static readonly BasaltCandidateProfile EnabledProfile =
        new(true, BasaltDonorPin.Version, BasaltDonorPin.Commit);

    private sealed class FakeObservations : IInferenceRuntimeObservationSource
    {
        public Task<InferenceRuntimeObservation> ObserveOriginalAsync(ModelIdentity sameModel,
            IInferenceEngineOriginalSourceScope originalScope, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Composition constructor tests never observe.");
    }

    private sealed class FakeBasaltModels : IOriginalBasaltModelSource
    {
        public Task<BasaltOriginalModelLease> AcquireOriginalAsync(ModelIdentity sameModel,
            TaskRunAttemptAdmission sameModelUseAdmission, IInferenceEngineOriginalSourceScope originalScope,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public bool IsIssuedOriginalModelLease(BasaltOriginalModelLease sameLease, ModelIdentity sameModel,
            TaskRunAttemptAdmission sameModelUseAdmission) => false;
    }

    private sealed class FakeBasaltBinaries : IOriginalBasaltWorkerSource
    {
        public Task<BasaltOriginalWorkerLease> AcquireOriginalAsync(TaskRunAttemptAdmission sameModelUseAdmission,
            IInferenceEngineOriginalSourceScope originalScope, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public bool IsIssuedOriginalWorkerLease(BasaltOriginalWorkerLease sameLease,
            TaskRunAttemptAdmission sameModelUseAdmission) => false;
    }

    private static ManagedDulcheInferenceComposition Compose(
        IOriginalBasaltModelSource? models = null, IOriginalBasaltWorkerSource? binaries = null,
        BasaltCandidateProfile? profile = null)
        => new(new FakeObservations(), basaltModels: models, basaltBinaries: binaries, basaltProfile: profile);

    [Fact]
    public void Legacy_composition_without_basalt_sources_constructs()
        => Assert.NotNull(Compose());

    [Fact]
    public void Partial_basalt_sources_are_a_configuration_error()
    {
        var models = new FakeBasaltModels();
        var binaries = new FakeBasaltBinaries();
        Assert.Throws<ArgumentException>(() => Compose(models: models));
        Assert.Throws<ArgumentException>(() => Compose(binaries: binaries));
        Assert.Throws<ArgumentException>(() => Compose(models: models, binaries: binaries));
        Assert.Throws<ArgumentException>(() => Compose(profile: EnabledProfile));
    }

    [Fact]
    public void Disabled_or_wrongly_pinned_profile_never_registers()
    {
        var models = new FakeBasaltModels();
        var binaries = new FakeBasaltBinaries();
        Assert.Throws<ArgumentException>(() => Compose(models, binaries, BasaltCandidateProfile.Inactive));
        Assert.Throws<ArgumentException>(() => Compose(models, binaries,
            new BasaltCandidateProfile(true, BasaltDonorPin.Version, "deadbeefwrongpin")));
        Assert.Throws<ArgumentException>(() => Compose(models, binaries,
            new BasaltCandidateProfile(true, "0.0.0", BasaltDonorPin.Commit)));
    }

    [Fact]
    public void Complete_fake_producer_composition_retains_exact_owners()
    {
        var models = new FakeBasaltModels();
        var binaries = new FakeBasaltBinaries();
        var composition = Compose(models, binaries, EnabledProfile);
        Assert.Same(models, Field(composition, "_basaltModels"));
        Assert.Same(binaries, Field(composition, "_basaltBinaries"));
        Assert.Same(EnabledProfile, Field(composition, "_basaltProfile"));
    }

    private static object? Field(object instance, string name) =>
        instance.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(instance);
}
