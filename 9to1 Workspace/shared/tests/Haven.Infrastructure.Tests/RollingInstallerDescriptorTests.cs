using System.Text.Json;
using Haven.Core;

namespace Haven.Infrastructure.Tests;

/// <summary>
/// On-disk descriptor trust boundary for installed rolling versions: the
/// probe/rollback launch path must validate `MainExecutable` exactly like
/// install-time validation, so a tampered descriptor cannot point execution
/// outside its own version directory.
/// </summary>
public sealed class RollingInstallerDescriptorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(),
        "haven-rolling-descriptor-" + Guid.NewGuid().ToString("N"));

    public RollingInstallerDescriptorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void ValidDescriptorResolvesInsideVersionDirectory()
    {
        WriteDescriptor("1.4.0", "linux-x64", "Haven");

        var resolved = RollingInstaller.FindMainExecutable(_root, "1.4.0-7", "linux-x64");

        Assert.Equal(Path.Combine(VersionDirectory(), "Haven"), resolved);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("subdir/../../escape")]
    [InlineData("/absolute/Haven")]
    [InlineData("..\\escape")]
    [InlineData("")]
    public void TraversingDescriptorIsRefused(string mainExecutable)
    {
        WriteDescriptor("1.4.0", "linux-x64", mainExecutable);

        Assert.Null(RollingInstaller.FindMainExecutable(_root, "1.4.0-7", "linux-x64"));
    }

    [Fact]
    public void WrongPlatformDescriptorIsRefused()
    {
        WriteDescriptor("1.4.0", "linux-arm64", "Haven");

        Assert.Null(RollingInstaller.FindMainExecutable(_root, "1.4.0-7", "linux-x64"));
    }

    [Fact]
    public void MissingDescriptorIsRefused()
    {
        Assert.Null(RollingInstaller.FindMainExecutable(_root, "1.4.0-7", "linux-x64"));
    }

    private string VersionDirectory() =>
        RollingInstallLayout.VersionDirectory(_root, "1.4.0-7");

    private void WriteDescriptor(string version, string platform, string mainExecutable)
    {
        var directory = VersionDirectory();
        Directory.CreateDirectory(directory);
        var descriptor = new UpdatePackageDescriptor(
            platform, version, 7, "d611e00a2ab77633f76c9c1aa2b4f21fb26191e9",
            "preview", mainExecutable);
        File.WriteAllText(
            Path.Combine(directory, RollingInstallLayout.PackageDescriptorFileName),
            JsonSerializer.Serialize(descriptor));
    }
}
