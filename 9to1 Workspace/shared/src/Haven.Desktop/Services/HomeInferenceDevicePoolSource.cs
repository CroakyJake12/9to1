using Haven.Application;
using HavenOS.Home;

namespace Haven.Desktop.Services;

/// <summary>Maps the bounded read-only hardware observation into the Model Hub inference device
/// pool. A device identity is only the observed PCI address; a device without one is named by its
/// observed order rather than invented as a physical identity.</summary>
public static class HomeInferenceDevicePoolSource
{
    public static HomeModelInferenceDevicePool Read(LocalModelHardware hardware)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        var devices = hardware.Gpus.Select((gpu, index) => new HomeModelInferenceDevice(
            string.IsNullOrWhiteSpace(gpu.DeviceId) ? $"{gpu.Name}#{index}" : gpu.DeviceId,
            gpu.Name, gpu.TotalBytes, gpu.AvailableBytes)).ToArray();
        return new HomeModelInferenceDevicePool(hardware.ObservedAt, hardware.TotalRamBytes,
            hardware.AvailableRamBytes, devices, hardware.Limitation);
    }
}
