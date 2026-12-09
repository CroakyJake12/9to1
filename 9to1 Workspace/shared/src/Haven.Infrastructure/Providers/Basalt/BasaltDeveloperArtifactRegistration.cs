using Dulche.Runtime;
using HavenOS.Home.Core;
using Haven.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Infrastructure;

public static class BasaltDeveloperArtifactRegistration
{
    /// <summary>The measured candidate inputs (candidate-calibration-20261209): donor-reported
    /// slot cap 8 at the 65536-per-worker floor, producer-measured KV 12902 bytes/token, and
    /// the backend-independent dynamic policy (max 12, requests-per-endpoint 8). Admission is
    /// still re-derived per load by the shared planner; these constants grant nothing alone.</summary>
    public static BasaltCandidateProfile QualifiedCandidateProfile { get; } = new(
        true, BasaltDonorPin.Version, BasaltDonorPin.Commit,
        MaxRunningCap: 8, KvBytesPerToken: 12902)
    {
        ConcurrencyPolicy = AgentConcurrencyPolicy.Dynamic(
            maximumWorkers: 12, minimumWorkerContextTokens: 65536,
            minimumWorkers: 1, requestedContextTokensPerWorker: 65536),
        RequestsPerEndpointCap = 8
    };

    /// <summary>Opt-in only, after the SAME maintained local Home registration. This does
    /// not install, start or approve Basalt. The default source remains setup-required until
    /// an explicit developer tuple and the original Task-scoped individual Home Accept exist.</summary>
    public static IServiceCollection AddHavenApprovedDeveloperBasaltArtifacts(this IServiceCollection services,
        HomeLocalDomainComposition sameHome)
    {
        ArgumentNullException.ThrowIfNull(services); ArgumentNullException.ThrowIfNull(sameHome);
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The protected developer Basalt source requires Linux.");
        if (services.Any(row => row.ServiceType == typeof(IBasaltVerifiedInstallationSource)
            || row.ServiceType == typeof(HomeApprovedBasaltDeveloperArtifactSource)
            || row.ServiceType == typeof(BasaltCandidateProfile)))
            throw new InvalidOperationException("An original Basalt installation/read source or candidate profile is already configured; never replace its issuer.");
        var registrations = services.Where(row => row.ServiceType == typeof(HomeLocalDomainComposition)).ToArray();
        if (registrations.Length != 1 || !ReferenceEquals(registrations[0].ImplementationInstance, sameHome))
            throw new InvalidOperationException("The SAME supplied original Home domain must already be registered.");
        services.AddSingleton<HomeApprovedBasaltDeveloperArtifactSource>(provider =>
        {
            if (!ReferenceEquals(provider.GetRequiredService<HomeLocalDomainComposition>(), sameHome))
                throw new UnauthorizedAccessException("The original Home composition changed.");
            return new(sameHome, provider.GetRequiredService<TaskExecutionCoordinator>(), provider.GetRequiredService<TaskRunPermissionAuthority>());
        });
        services.AddSingleton<IBasaltVerifiedInstallationSource>(provider => provider.GetRequiredService<HomeApprovedBasaltDeveloperArtifactSource>());
        services.AddSingleton(QualifiedCandidateProfile);
        return services;
    }
}
