using System.Text.Json;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Apps.Dev.Host;
using Xunit;

namespace HavenOS.Apps.Dev.HostTests;

/// <summary>
/// Managed provider admission for the isolated native agent host: legacy
/// configurations without a provider keep the Dulche socket route, an explicit
/// opencode-go configuration needs no socket, unknown providers are refused,
/// and the gateway factory never substitutes one route for the other.
/// </summary>
public sealed class HostProviderAdmissionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(),
        "9to1-host-provider-test-" + Guid.NewGuid().ToString("N"));

    public HostProviderAdmissionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void LegacyConfigurationWithoutProviderDefaultsToDulcheSocket()
    {
        var path = WriteConfiguration(provider: null, socket: Path.Combine(_root, "api.sock"));

        var configuration = HostFiles.ReadConfiguration(path);

        Assert.Equal(HostConfiguration.DulcheSocketProvider, configuration.Provider);
        Assert.False(configuration.UsesOpenCodeGo);
    }

    [Fact]
    public void OpenCodeGoConfigurationNeedsNoSocket()
    {
        var path = WriteConfiguration(provider: HostConfiguration.OpenCodeGoProvider, socket: "");

        var configuration = HostFiles.ReadConfiguration(path);

        Assert.Equal(HostConfiguration.OpenCodeGoProvider, configuration.Provider);
        Assert.True(configuration.UsesOpenCodeGo);
    }

    [Fact]
    public void UnknownProviderIsRefused()
    {
        var path = WriteConfiguration(provider: "some-paid-route", socket: Path.Combine(_root, "api.sock"));

        var error = Assert.Throws<InvalidDataException>(() => HostFiles.ReadConfiguration(path));

        Assert.Contains("Unknown native agent provider", error.Message);
    }

    [Fact]
    public void FactorySelectsExactlyTheConfiguredGateway()
    {
        var socket = HostApplication.CreateGateway(
            HostConfiguration.DulcheSocketProvider, Path.Combine(_root, "api.sock"));
        Assert.IsType<DulcheUnixSocketGateway>(socket);

        var cloud = HostApplication.CreateGateway(HostConfiguration.OpenCodeGoProvider, "");
        Assert.IsType<OpenCodeGoDeveloperGateway>(cloud);
        Assert.Equal(OpenCodeGoDeveloperGateway.DefaultEndpoint,
            ((OpenCodeGoDeveloperGateway)cloud).Endpoint);
        (socket as IDisposable)?.Dispose();
        (cloud as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task FactoryRefusesUnknownProviderWithoutNetworkOrFallback()
    {
        await Task.Yield();
        Assert.Throws<ArgumentException>(() =>
            HostApplication.CreateGateway("some-paid-route", Path.Combine(_root, "api.sock")));
    }

    private string WriteConfiguration(string? provider, string socket)
    {
        var options = new DeveloperAutonomousMissionOptions
        {
            RepositoryRoot = _root,
            ProgrammeDirectory = _root,
            StoreDirectory = Path.Combine(_root, "missions"),
            Objective = "Provider admission test",
            WorkerModelId = "muse-ember-1.1-free",
            SupervisorModelId = "muse-ember-1.1-free",
            IntegrationBranch = "test/provider-admission",
            SdkLockPath = Path.Combine(_root, "sdk.lock"),
            DotNetExecutable = Environment.ProcessPath!
        };
        var configuration = new HostConfiguration(
            HostConfiguration.CurrentSchema, "provider-test-mission", socket, options,
            DateTimeOffset.UtcNow, provider ?? HostConfiguration.DulcheSocketProvider);
        var path = Path.Combine(_root, "host-" + Guid.NewGuid().ToString("N") + ".json");
        var json = JsonSerializer.Serialize(configuration, HostFiles.Json);
        if (provider is null)
        {
            // Simulate a pre-provider configuration file exactly as written before this field existed.
            using var document = JsonDocument.Parse(json);
            var legacy = document.RootElement.EnumerateObject()
                .Where(property => !string.Equals(property.Name, "provider", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(property => property.Name, property => property.Value.Clone());
            json = JsonSerializer.Serialize(legacy);
        }
        File.WriteAllText(path, json);
        return path;
    }
}
