using System.ComponentModel;
using System.Diagnostics;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Services;

/// <summary>
/// Wakes a local Ollama installation without blocking the UI and verifies that it
/// is genuinely reachable before chat continues.
/// </summary>
public sealed class OllamaWakeService(IModelProviderRegistry registry, IProviderConfigurationStore configurations)
{
    // The historical auto-wake preference only covers the Windows installation
    // on this computer. Never infer the backend from a colon or another
    // provider's health, or start a server for a managed or remote route.
    public async Task<bool> PrepareSelectionAsync(ModelDescriptor selected, bool autoWake, CancellationToken token)
    {
        var identity = selected.ProviderIdentity;
        if (identity is null || !identity.IsLocal || !OperatingSystem.IsWindows() ||
            registry.Find(identity.ProviderId) is not { IsLocal: true, Kind: ModelProviderKind.Ollama } provider)
            return true;
        var configured = await configurations.GetAsync(provider.Id, token).ConfigureAwait(false);
        if (configured?.IsEnabled == false) return false;
        var endpoint = configured?.Endpoint ?? Environment.GetEnvironmentVariable("OLLAMA_HOST") ?? "http://127.0.0.1:11434";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var address) || !address.IsLoopback) return true;
        if (autoWake) return await EnsureAvailableAsync(provider, token).ConfigureAwait(false);
        return (await provider.CheckHealthAsync(token).ConfigureAwait(false)).IsHealthy;
    }

    /// <summary>
    /// Returns immediately when Ollama is available; otherwise starts `ollama serve`
    /// and polls for up to fifteen seconds so send can produce a useful outcome.
    /// </summary>
    private static async Task<bool> EnsureAvailableAsync(IModelProvider provider, CancellationToken cancellationToken)
    {
        if ((await provider.CheckHealthAsync(cancellationToken).ConfigureAwait(false)).IsHealthy) return true;

        try
        {
            var executable = ResolveExecutable();
            _ = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "serve",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return false;
        }

        for (var attempt = 0; attempt < 30; attempt++)
        {
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            if ((await provider.CheckHealthAsync(cancellationToken).ConfigureAwait(false)).IsHealthy) return true;
        }
        return false;
    }

    /// <summary>Prefers Ollama's standard Windows install path and otherwise uses PATH resolution.</summary>
    private static string ResolveExecutable()
    {
        var installed = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama.exe");
        return File.Exists(installed) ? installed : "ollama.exe";
    }
}
