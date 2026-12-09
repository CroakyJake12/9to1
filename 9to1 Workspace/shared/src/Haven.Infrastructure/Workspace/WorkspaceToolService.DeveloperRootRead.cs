using Haven.Application;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    // Kernel-private brand: callers cannot manufacture a statx result or export it as a token.
    private interface IRegisteredDirectoryPhysicalRoot
    {
        LinuxIdentity DemandHeldLinuxIdentity(IDeveloperProjectOriginalReadSelection logical,
            IDeveloperProjectOriginalReadAdmission admission);
    }

    private sealed partial class DeveloperCaptureSource
    {
        private sealed partial class RootRead(DeveloperCaptureSource owner, PhysicalSelection physical,
            IDeveloperProjectOriginalReadSelection logical, IDeveloperProjectOriginalReadAdmission admission)
            : IDeveloperProjectOriginalExistingRootRead, IRegisteredDirectoryPhysicalRoot
        {
            private DeveloperCaptureSource Owner => owner;
            public PhysicalSelection Physical => physical;
            public IDeveloperProjectOriginalReadSelection Logical => logical;
            public IDeveloperProjectOriginalReadAdmission Admission => admission;
            public string OriginalProjectRoot => physical.OriginalProjectRoot;
            public Task RevalidateOriginalAsync(CancellationToken token) => owner.RevalidateRootReadAsync(this, token);
            // The witness is one-shot for this physical selection. Close joins the original
            // held descriptor's work, while Home READ lifetime remains owned by its caller.
            public ValueTask DisposeAsync() => new(owner.Close(physical));

            LinuxIdentity IRegisteredDirectoryPhysicalRoot.DemandHeldLinuxIdentity(
                IDeveloperProjectOriginalReadSelection sameLogical, IDeveloperProjectOriginalReadAdmission sameAdmission)
            {
                lock (owner._gate)
                {
                    if (owner._retiring || physical.Sealed || !owner._issued.Contains(physical) ||
                        !ReferenceEquals(physical.RootReadWitness, this) || !ReferenceEquals(logical, sameLogical) ||
                        !ReferenceEquals(admission, sameAdmission))
                        throw new UnauthorizedAccessException("The exact directory READ root is not held.");
                    if (physical.WindowsRoot is not null)
                        throw new NotSupportedException("Registered metadata pages need the native Linux directory provider.");
                    owner.DemandCurrent(physical);
                    return ReadLinuxIdentity(physical.Project);
                }
            }
        }

        public Task<IDeveloperProjectOriginalExistingRootRead> CaptureOriginalRootReadAsync(
            IDeveloperProjectOriginalPhysicalSelection actual,
            IDeveloperProjectOriginalReadSelection logical,
            IDeveloperProjectOriginalReadAdmission admission, CancellationToken token)
        {
            var original = Require(actual);
            return Start<IDeveloperProjectOriginalExistingRootRead>(original, async () =>
            {
                await CheckRootReadAsync(original, logical, admission, token).ConfigureAwait(false);
                var witness = new RootRead(this, original, logical, admission);
                lock (_gate)
                {
                    if (_retiring || original.Sealed || original.CaptureAttempted)
                        throw new UnauthorizedAccessException("The exact root selection has retired or already issued a source observation.");
                    original.CaptureAttempted = true;
                    original.RootReadWitness = witness;
                }
                return witness;
            });
        }

        private Task RevalidateRootReadAsync(RootRead witness, CancellationToken token)
        {
            var original = Require(witness.Physical);
            return Start(original, async () =>
            {
                lock (_gate)
                    if (!ReferenceEquals(original.RootReadWitness, witness))
                        throw new UnauthorizedAccessException("Foreign original project root observation.");
                await CheckRootReadAsync(original, witness.Logical, witness.Admission, token).ConfigureAwait(false);
                return true;
            });
        }

        private async Task CheckRootReadAsync(PhysicalSelection original, IDeveloperProjectOriginalReadSelection logical,
            IDeveloperProjectOriginalReadAdmission admission, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var configured = Invoke(selections);
            if (!Invoke(() => configured.IsIssuedOriginalPhysicalBinding(logical, original)))
                throw new UnauthorizedAccessException("The original project selection does not own this held native directory.");
            await Observe(original, () => admissions.ValidateOriginalAsync(logical, admission, token)).ConfigureAwait(false);
            Invoke(() => admission.RunOriginalRead(() => { DemandCurrent(original); return true; }, token));
            await Observe(original, () => admissions.ValidateOriginalAsync(logical, admission, token)).ConfigureAwait(false);
            Invoke(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(configured, selections()) || !configured.IsIssuedOriginalPhysicalBinding(logical, original))
                    throw new UnauthorizedAccessException("The original Files root selection changed during its native directory observation.");
                return true;
            });
        }
    }
}
