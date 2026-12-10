using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>Bounded, read-only OS adapter. Never starts an inference engine or changes GPU settings.</summary>
public sealed class LocalModelHardwareProbe : ILocalModelHardwareProbe
{
    public async Task<LocalModelHardware> ReadAsync(CancellationToken cancellationToken)
    {
        long? total = null, available = null;
        var gpus = new List<LocalModelGpu>();
        var observedPci = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? limitation = null;
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var memory = await File.ReadAllLinesAsync("/proc/meminfo", cancellationToken).ConfigureAwait(false);
                total = ReadKiB(memory, "MemTotal:"); available = ReadKiB(memory, "MemAvailable:");
            }
            catch (IOException) { limitation = "RAM observation unavailable."; }
            catch (UnauthorizedAccessException) { limitation = "RAM observation unavailable."; }
            // Use the installed vendor observer, with a fixed argv and no shell. Its output is data only.
            if (File.Exists("/usr/bin/nvidia-smi"))
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                using var process = new Process { StartInfo = new ProcessStartInfo("/usr/bin/nvidia-smi")
                    { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true } };
                process.StartInfo.ArgumentList.Add("--query-gpu=name,memory.total,memory.free,pci.bus_id");
                process.StartInfo.ArgumentList.Add("--format=csv,noheader,nounits");
                try
                {
                    if (process.Start())
                    {
                        var output = ReadBoundedAsync(process.StandardOutput, deadline.Token);
                        var errors = ReadBoundedAsync(process.StandardError, deadline.Token);
                        try
                        {
                            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                            await errors.ConfigureAwait(false);
                            if (process.ExitCode == 0)
                            {
                                foreach (var (gpu, pci) in ParseNvidiaWithPci(await output.ConfigureAwait(false)))
                                {
                                    if (pci is null || observedPci.Add(pci)) gpus.Add(gpu);
                                }
                            }
                        }
                        finally
                        {
                            if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); }
                            try { await Task.WhenAll(output, errors).ConfigureAwait(false); }
                            catch (OperationCanceledException) { }
                            catch (IOException) { }
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { limitation = "GPU observation timed out."; }
                catch (System.ComponentModel.Win32Exception) { limitation = "GPU observer unavailable."; }
                catch (IOException) { limitation = "GPU observation unavailable."; }
            }
            // NVML cannot see a PCI device assigned to vfio-pci. Always merge physical
            // PCI inventory, even when the modern GPU was successfully observed.
            try
            {
                var physical = await ReadLinuxPciAsync("/sys/bus/pci/devices", observedPci, cancellationToken).ConfigureAwait(false);
                gpus.AddRange(physical);
                if (physical.Any(gpu => gpu.Name.Contains("VFIO", StringComparison.Ordinal)))
                    limitation = (limitation is null ? "" : limitation + " ") +
                        "VFIO devices are physically present; guest memory and runtime readiness are unverified.";
            }
            catch (IOException) { limitation ??= "Physical PCI GPU observation unavailable."; }
            catch (UnauthorizedAccessException) { limitation ??= "Physical PCI GPU observation unavailable."; }

        }
        else limitation = "Device memory detection is unavailable on this platform.";
        cancellationToken.ThrowIfCancellationRequested();
        return new(DateTimeOffset.UtcNow, RuntimeInformation.ProcessArchitecture.ToString(), Environment.ProcessorCount,
            total, available, gpus, limitation);
    }

    private static long? ReadKiB(IEnumerable<string> lines, string prefix)
    {
        var line = lines.FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal));
        var parts = line?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: >= 3 } && parts[2] == "kB" && long.TryParse(parts[1], out var number) && number is >= 0 and < long.MaxValue / 1024
            ? number * 1024 : null;
    }
    private static async Task<long?> ReadNumberAsync(string path, CancellationToken token) => File.Exists(path) &&
        long.TryParse((await File.ReadAllTextAsync(path, token).ConfigureAwait(false)).Trim(), out var value) && value >= 0 ? value : null;

    public static IReadOnlyList<LocalModelGpu> ParseNvidia(string output) =>
        ParseNvidiaWithPci(output).Select(row => row.Gpu).ToArray();

    private static IEnumerable<(LocalModelGpu Gpu, string? Pci)> ParseNvidiaWithPci(string output)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(64))
        {
            var parts = line.Split(',').Select(value => value.Trim()).ToArray();
            if (parts.Length is not (3 or 4) || parts[0].Length is < 1 or > 200 || parts[0].Any(char.IsControl)) continue;
            var pci = parts.Length == 4 ? NormalizePci(parts[3]) : null;
            if (parts.Length == 4 && pci is null) continue;
            var total = MiB(parts[1]); var free = MiB(parts[2]);
            yield return (new(parts[0], total, free <= total ? free : null, pci), pci);
        }
    }

    private static string? NormalizePci(string value)
    {
        // NVML uses an eight-digit domain; Linux sysfs uses four. Compare exact BDF.
        if (value.Length == 16 && value.StartsWith("0000", StringComparison.Ordinal)) value = value[4..];
        return System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[0-9a-fA-F]{4}:[0-9a-fA-F]{2}:[0-9a-fA-F]{2}\.[0-7]\z")
            ? value.ToLowerInvariant() : null;
    }

    public static async Task<IReadOnlyList<LocalModelGpu>> ReadLinuxPciAsync(string root,
        IReadOnlySet<string> alreadyObserved, CancellationToken token)
    {
        var result = new List<LocalModelGpu>();
        if (!Directory.Exists(root)) return result;
        foreach (var path in Directory.EnumerateDirectories(root).Take(4096))
        {
            token.ThrowIfCancellationRequested();
            var pci = NormalizePci(Path.GetFileName(path));
            if (pci is null || alreadyObserved.Contains(pci)) continue;
            try
            {
                var kind = (await File.ReadAllTextAsync(Path.Combine(path, "class"), token).ConfigureAwait(false)).Trim();
                if (kind.Length != 8 || !kind.StartsWith("0x03", StringComparison.OrdinalIgnoreCase)) continue;
                var vendor = (await File.ReadAllTextAsync(Path.Combine(path, "vendor"), token).ConfigureAwait(false)).Trim().ToLowerInvariant();
                var device = (await File.ReadAllTextAsync(Path.Combine(path, "device"), token).ConfigureAwait(false)).Trim().ToLowerInvariant();
                var driverPath = Path.Combine(path, "driver");
                var driver = Directory.Exists(driverPath) ? Path.GetFileName(new DirectoryInfo(driverPath).LinkTarget) : null;
                var vfio = string.Equals(driver, "vfio-pci", StringComparison.Ordinal);
                var name = (vendor, device) switch
                {
                    ("0x10de", "0x1db4") => "NVIDIA Tesla V100 PCIe",
                    ("0x10de", _) => "NVIDIA GPU",
                    ("0x1002", _) => "AMD GPU",
                    ("0x8086", _) => "Intel GPU",
                    _ => "PCI display GPU"
                };
                // No host free-memory claims for a detached device. Never infer memory
                // from the PCI product ID or let it influence model fit estimates.
                var total = vfio ? null : await ReadNumberAsync(Path.Combine(path, "mem_info_vram_total"), token).ConfigureAwait(false);
                var used = vfio ? null : await ReadNumberAsync(Path.Combine(path, "mem_info_vram_used"), token).ConfigureAwait(false);
                result.Add(new(name + " (" + pci + (vfio ? ", VFIO; guest route" : "") + ")", total,
                    total is > 0 && used is >= 0 && used <= total ? total - used : null, pci));
            }
            catch (IOException) { } // Device can disappear during enumeration.
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }
    private static long? MiB(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
        number is >= 0 and < long.MaxValue / (1024 * 1024) ? number * 1024 * 1024 : null;

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken token)
    {
        var buffer = new char[2048];
        var output = new System.Text.StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > 64 * 1024) throw new IOException("Device observer output exceeds the bounded observation size.");
            output.Append(buffer, 0, count);
        }
        return output.ToString();
    }
}
