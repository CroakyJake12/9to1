using Xunit;

namespace Haven.Infrastructure.Tests;

/// <summary>First-use path resolution: the application-data root must stay absolute
/// even when ~/.config does not exist yet (fresh account/profile), so provisioning
/// creates it instead of using a relative path under the working directory.</summary>
public sealed class AppPathsTests
{
    [Fact]
    public void ApplicationDataDirectoryIsFullyQualified()
    {
        var resolved = AppPaths.ResolveApplicationDataDirectory();
        Assert.True(Path.IsPathFullyQualified(resolved), resolved);
        Assert.False(string.IsNullOrWhiteSpace(resolved));
    }

    [Fact]
    public void LocalApplicationDataDirectoryIsFullyQualified()
    {
        var resolved = AppPaths.ResolveLocalApplicationDataDirectory();
        Assert.True(Path.IsPathFullyQualified(resolved), resolved);
    }

    [Fact]
    public void FreshProfileWithoutConfigDirectoryStillResolvesAbsolutePaths()
    {
        if (!OperatingSystem.IsLinux()) return;
        var home = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "haven-apppaths-" + Guid.NewGuid().ToString("N"))).FullName;
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        var previousConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        try
        {
            Environment.SetEnvironmentVariable("HOME", home);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", null);
            var resolved = AppPaths.ResolveApplicationDataDirectory();
            Assert.True(Path.IsPathFullyQualified(resolved), resolved);
            Assert.Equal(Path.Combine(home, ".config"), resolved);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", previousHome);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", previousConfig);
            Directory.Delete(home, true);
        }
    }
}
