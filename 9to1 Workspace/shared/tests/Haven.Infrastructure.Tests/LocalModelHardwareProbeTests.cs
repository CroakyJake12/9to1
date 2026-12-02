using Haven.Infrastructure;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed class LocalModelHardwareProbeTests
{
    [Fact]
    public async Task PciInventoryIncludesVfioBesideObservedModernGpuWithoutInventingMemory()
    {
        var root = Path.Combine(Path.GetTempPath(), "gpu-discovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var modern = Path.Combine(root, "0000:01:00.0");
            var v100 = Path.Combine(root, "0000:05:00.0");
            foreach (var path in new[] { modern, v100 })
            {
                Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, "class"), "0x030200");
                File.WriteAllText(Path.Combine(path, "vendor"), "0x10de");
                File.WriteAllText(Path.Combine(path, "device"), path == v100 ? "0x1db4" : "0x2c02");
            }
            if (!OperatingSystem.IsLinux()) return;
            var driver = Directory.CreateDirectory(Path.Combine(root, "vfio-pci"));
            Directory.CreateSymbolicLink(Path.Combine(v100, "driver"), driver.FullName);
            File.WriteAllText(Path.Combine(v100, "mem_info_vram_total"), "17179869184");
            File.WriteAllText(Path.Combine(v100, "mem_info_vram_used"), "0");
            var gpus = await LocalModelHardwareProbe.ReadLinuxPciAsync(root,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0000:01:00.0" }, CancellationToken.None);
            var gpu = Assert.Single(gpus);
            Assert.Contains("Tesla V100", gpu.Name);
            Assert.Contains("VFIO", gpu.Name);
            Assert.Null(gpu.TotalBytes);
            Assert.Null(gpu.AvailableBytes);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void NvidiaParserRetainsKnownMemoryAndRejectsInvalidPciIdentity()
    {
        var rows = LocalModelHardwareProbe.ParseNvidia("RTX 5080, 16384, 8000, 00000000:01:00.0\nInvalid, 1, 1, not-pci\n");
        Assert.Equal(8000L * 1024 * 1024, Assert.Single(rows).AvailableBytes);
    }
}
