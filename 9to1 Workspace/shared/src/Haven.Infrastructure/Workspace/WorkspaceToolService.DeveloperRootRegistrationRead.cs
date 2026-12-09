using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    private sealed partial class DeveloperCaptureSource : IDeveloperOriginalRootRegistrationReadAuthority
    {
        private sealed partial class RootRead
        {
            internal string RootRegistrationReadReference { get; } =
                DeveloperProjectSetupRootIdentity.RootReadReferencePrefix + Guid.NewGuid().ToString("D");
        }

        public void DemandOriginalRootFolderCommitCurrent(IDeveloperProjectOriginalPhysicalSelection samePhysical,
            IDeveloperProjectOriginalReadSelection sameSelection, IDeveloperProjectOriginalReadAdmission sameRead,
            IDeveloperProjectOriginalExistingRootRead sameRoot, DeveloperProjectSetupRootIdentity expectedIdentity)
        {
            var physical = Require(samePhysical);
            lock (_gate)
            {
                if (_retiring || physical.Sealed || !_issued.Contains(physical) || physical.WindowsRoot is not null ||
                    sameRoot is not RootRead root || !ReferenceEquals(physical.RootReadWitness, root) ||
                    !ReferenceEquals(root.Physical, physical) || !ReferenceEquals(root.Logical, sameSelection) ||
                    !ReferenceEquals(root.Admission, sameRead))
                    throw new UnauthorizedAccessException("The exact held native Linux root READ is not available.");
                DemandCurrent(physical);
                var stable = TryReadLinuxDirectoryTrustIdentity(physical.Project);
                if (stable is null || !StringComparer.Ordinal.Equals(physical.OriginalStableDirectoryIdentity, stable) ||
                    expectedIdentity != new DeveloperProjectSetupRootIdentity(DeveloperProjectSetupRootIdentity.LinuxStatxBirthV1,
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stable))).ToLowerInvariant()))
                    throw new UnauthorizedAccessException("The selected directory no longer has its exact original registration identity.");
            }
        }

        public Task<DeveloperOriginalRootRegistrationIdentityObservation> ObserveOriginalRootRegistrationReadAsync(
            IDeveloperProjectOriginalPhysicalSelection samePhysical, IDeveloperProjectOriginalReadSelection sameSelection,
            IDeveloperProjectOriginalReadAdmission sameRead, IDeveloperProjectOriginalExistingRootRead sameRoot,
            CancellationToken token)
        {
            var physical = Require(samePhysical);
            if (sameRoot is not RootRead root || !ReferenceEquals(root.Physical, physical) ||
                !ReferenceEquals(root.Logical, sameSelection) || !ReferenceEquals(root.Admission, sameRead))
                throw new UnauthorizedAccessException("The actual existing directory root READ must match all original owners.");
            if (physical.WindowsRoot is not null)
                throw new NotSupportedException("Root-only registration requires the supported stable Linux directory identity.");

            return Start(physical, async () =>
            {
                DemandWitness();
                await CheckRootReadAsync(physical, sameSelection, sameRead, token).ConfigureAwait(false);
                var initial = Invoke(() => sameRead.RunOriginalRead(ObserveHeld, token));
                await CheckRootReadAsync(physical, sameSelection, sameRead, token).ConfigureAwait(false);
                var final = Invoke(() => sameRead.RunOriginalRead(ObserveHeld, token));
                DemandWitness();
                if (!StringComparer.Ordinal.Equals(initial, final))
                    throw new UnauthorizedAccessException("The actual native root changed while its identity was observed.");
                var identity = new DeveloperProjectSetupRootIdentity(DeveloperProjectSetupRootIdentity.LinuxStatxBirthV1,
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(final))).ToLowerInvariant());
                var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    purpose = "original-existing-root-registration-read",
                    root.RootRegistrationReadReference, physical.ConfiguredRoot, physical.OriginalProjectRoot, identity
                }))).ToLowerInvariant();
                return new DeveloperOriginalRootRegistrationIdentityObservation(physical.OriginalProjectRoot,
                    root.RootRegistrationReadReference, digest, identity);
            });

            void DemandWitness()
            {
                token.ThrowIfCancellationRequested();
                lock (_gate)
                    if (_retiring || physical.Sealed || !_issued.Contains(physical) ||
                        !ReferenceEquals(physical.RootReadWitness, root))
                        throw new UnauthorizedAccessException("The exact original root registration witness retired.");
            }

            string ObserveHeld()
            {
                DemandCurrent(physical);
                var observed = TryReadLinuxDirectoryTrustIdentity(physical.Project);
                if (observed is null || !StringComparer.Ordinal.Equals(physical.OriginalStableDirectoryIdentity, observed))
                    throw new UnauthorizedAccessException("No unchanged birth-stable original native directory identity is available.");
                return observed;
            }
        }
    }
}
