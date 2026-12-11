using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;

namespace Haven.Core.Tests;

/// <summary>
/// Rolling-update coverage: platform selection, signed-manifest authenticity, downgrade refusal,
/// safe extraction, a REAL local archive swap against a versioned install fixture (pointer flip +
/// probe + preserved user data), rollback on probe failure, tamper/wrong-arch/dirty-work/wait
/// refusals, and the GitHub provider over fake HTTP with a credential-store token that must never
/// reach disk. Fixture "apps" are shell scripts answering --9to1-update-probe like the real app.
/// </summary>
public sealed class RollingUpdateTests
{
    private const string Platform = "linux-arm64";
    private const string Channel = "rolling-preview";

    // ---------- platform ----------

    [Theory]
    [InlineData(true, false, Architecture.Arm64, "linux-arm64")]
    [InlineData(true, false, Architecture.X64, "linux-x64")]
    [InlineData(false, true, Architecture.Arm64, "win-arm64")]
    [InlineData(false, true, Architecture.X64, "win-x64")]
    [InlineData(true, false, Architecture.X86, null)]
    [InlineData(false, false, Architecture.Arm64, null)]
    public void PlatformIdCombinesOsWithProcessArchitecture(bool linux, bool windows, Architecture arch, string? expected)
    {
        Assert.Equal(expected, RollingPlatform.PlatformIdFor(linux, windows, arch));
    }

    [Theory]
    [InlineData("/usr/lib/9to1/Haven", true)]
    [InlineData("/usr/share/9to1/Haven", true)]
    [InlineData("/home/user/.local/share/9to1", false)]
    [InlineData("/home/user/9to1-install", false)]
    [InlineData("C:\\Program Files\\WindowsApps\\9to1\\Haven.exe", true)]
    public void PackageManagerLocationsAreRefused(string path, bool expected)
    {
        Assert.Equal(expected, RollingPlatform.IsPackageManagerInstallPath(path, out _));
    }

    [Fact]
    public void InstallRootResolvesVersionsLayoutFromExecutablePath()
    {
        var exe = Path.Combine(Path.GetTempPath(), "9to1root", "versions", "1.0.0-1", "Haven");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "9to1root"), RollingPlatform.ResolveInstallRoot(exe, null));
        var portable = Path.Combine(Path.GetTempPath(), "portable", "Haven");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "portable"), RollingPlatform.ResolveInstallRoot(portable, null));
        Assert.Equal("/explicit/root", RollingPlatform.ResolveInstallRoot(portable, "/explicit/root"));
    }

    // ---------- signed manifest ----------

    [Fact]
    public void SignedManifestVerifiesAndTamperingFails()
    {
        using var rsa = RSA.Create(2048);
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
        var manifest = SignManifest(rsa, version: "1.2.0", build: 2, platform: Platform, sha: Sha(new byte[] { 1 }), size: 10);
        Assert.True(RollingReleaseManifestCodec.VerifySignature(manifest, publicPem));

        var tampered = manifest with { Asset = manifest.Asset with { Sha256 = Sha(new byte[] { 2 }) } };
        Assert.False(RollingReleaseManifestCodec.VerifySignature(tampered, publicPem));

        using var other = RSA.Create(2048);
        Assert.False(RollingReleaseManifestCodec.VerifySignature(manifest, other.ExportSubjectPublicKeyInfoPem()));
    }

    [Fact]
    public void ManifestExpectationsRejectWrongPlatformAndChannel()
    {
        using var rsa = RSA.Create(2048);
        var manifest = SignManifest(rsa, "1.2.0", 2, "win-x64", Sha(new byte[] { 1 }), 10);
        Assert.Throws<InvalidDataException>(() => RollingReleaseManifestCodec.ValidateExpectations(manifest, Channel, Platform));
    }

    [Theory]
    [InlineData("1.2.0", 2, "1.1.9", 99, true)]   // newer version wins regardless of build ordering across versions
    [InlineData("1.2.0", 2, "1.2.0", 1, true)]    // equal version, newer build
    [InlineData("1.2.0", 2, "1.2.0", 2, false)]   // identical build: no-op, not an update
    [InlineData("1.1.0", 99, "1.2.0", 2, false)]  // downgrade refused even with a bigger build number
    public void DowngradeComparison(string candidateVersion, long candidateBuild, string currentVersion, long currentBuild, bool expected)
    {
        var manifest = new RollingReleaseManifest(1, candidateVersion, candidateBuild, "rev", Channel, Platform,
            DateTimeOffset.UtcNow.AddHours(-1), "", new RollingAsset("a.zip", Sha(new byte[] { 1 }), 1), "sig");
        Assert.Equal(expected, RollingReleaseManifestCodec.IsNewer(manifest, currentVersion, currentBuild));
    }

    [Fact]
    public void ProbeOutputMustProveExactVersionAndBuild()
    {
        Assert.True(RollingUpdateProbe.OutputMatches("noise\n9TO1-PROBE version=1.2.0 build=7 revision=abc platform=linux-arm64\n", "1.2.0", 7));
        Assert.False(RollingUpdateProbe.OutputMatches("9TO1-PROBE version=1.2.0 build=6 revision=abc platform=linux-arm64", "1.2.0", 7));
        Assert.False(RollingUpdateProbe.OutputMatches("9TO1-PROBE version=1.2.1 build=7 revision=abc platform=linux-arm64", "1.2.0", 7));
        Assert.False(RollingUpdateProbe.OutputMatches("hello", "1.2.0", 7));
    }

    // ---------- safe extraction ----------

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("/abs/evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("a\\evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("a//b.txt")]
    public void UnsafeEntryNamesAreRejected(string name)
    {
        Assert.Throws<InvalidDataException>(() => SafeArchiveExtractor.ValidateEntryName(name));
    }

    [Fact]
    public async Task ExtractionRejectsTraversalSymlinkDuplicateAndOversizeEntries()
    {
        var root = NewTempDirectory();
        try
        {
            // Traversal
            var traversalZip = WriteZip(Path.Combine(root, "trav.zip"), ("../evil.txt", new byte[] { 1 }));
            await Assert.ThrowsAsync<InvalidDataException>(() => SafeArchiveExtractor.ExtractAsync(traversalZip, Path.Combine(root, "out1"), new SafeArchiveLimits(), CancellationToken.None));
            Assert.False(File.Exists(Path.Combine(root, "evil.txt")));

            // Symlink (Unix file type 0o120000 in the high ExternalAttributes word)
            var symlinkZip = WriteZip(Path.Combine(root, "link.zip"), new (string, byte[])[] { ("link", new byte[] { 1 }) }, unixModeOverride: 0xA1FF);
            await Assert.ThrowsAsync<InvalidDataException>(() => SafeArchiveExtractor.ExtractAsync(symlinkZip, Path.Combine(root, "out2"), new SafeArchiveLimits(), CancellationToken.None));

            // Duplicate (case-insensitive)
            var dupZip = WriteZip(Path.Combine(root, "dup.zip"), ("A.txt", new byte[] { 1 }), ("a.txt", new byte[] { 2 }));
            await Assert.ThrowsAsync<InvalidDataException>(() => SafeArchiveExtractor.ExtractAsync(dupZip, Path.Combine(root, "out3"), new SafeArchiveLimits(), CancellationToken.None));

            // Oversize total
            var bigZip = WriteZip(Path.Combine(root, "big.zip"), ("big.bin", new byte[4096]));
            await Assert.ThrowsAsync<InvalidDataException>(() => SafeArchiveExtractor.ExtractAsync(bigZip, Path.Combine(root, "out4"),
                new SafeArchiveLimits(MaxEntries: 10, MaxEntryBytes: 100_000, MaxTotalBytes: 1024), CancellationToken.None));
        }
        finally { DeleteTree(root); }
    }

    // ---------- real local archive swap + rollback ----------

    [Fact]
    public async Task InstallerSwapsVersionAtomicallyProbesAndPreservesUserData()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
            var installRoot = CreateInstallRoot(root, version: "1.0.0", build: 1);
            var userData = CreateUserData(root);

            var (zipPath, manifest) = BuildFixturePackage(root, rsa, version: "1.2.0", build: 2, probeOk: true);
            var installer = new RollingInstaller(new RollingInstallOptions(installRoot, publicPem, Platform, LaunchAfterApply: false));
            var beforeHashes = SnapshotHashes(userData);

            var result = await installer.ApplyAsync(new RollingInstallRequest(zipPath, manifest, null), CancellationToken.None);

            Assert.True(result.Success, result.Message);
            Assert.False(result.RolledBack);
            Assert.Equal("1.2.0-2", RollingInstallLayout.ReadCurrentVersionId(installRoot));
            Assert.Equal("1.2.0-2", result.CurrentVersionId);

            // The new executable actually runs and identifies as the new build.
            var newMain = Path.Combine(installRoot, "versions", "1.2.0-2", "Haven");
            Assert.True(File.Exists(newMain));
            var probe = await RollingInstaller.ProbeAsync(newMain, manifest, TimeSpan.FromSeconds(10), CancellationToken.None);
            Assert.True(probe.Ok, probe.Detail);

            // Previous version retained for rollback; user projects/settings/credentials untouched.
            Assert.True(Directory.Exists(Path.Combine(installRoot, "versions", "1.0.0-1")));
            Assert.Equal(beforeHashes, SnapshotHashes(userData));
            var journal = File.ReadAllText(Path.Combine(installRoot, RollingInstallLayout.TransactionFileName));
            Assert.Contains("committed", journal, StringComparison.Ordinal);
        }
        finally { DeleteTree(root); }
    }

    [Fact]
    public async Task InstallerRollsBackWhenNewBuildFailsProbe()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            var installRoot = CreateInstallRoot(root, "1.0.0", 1);
            var (zipPath, manifest) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: false);
            var installer = new RollingInstaller(new RollingInstallOptions(installRoot, rsa.ExportSubjectPublicKeyInfoPem(), Platform, LaunchAfterApply: false));

            var result = await installer.ApplyAsync(new RollingInstallRequest(zipPath, manifest, null), CancellationToken.None);

            Assert.False(result.Success);
            Assert.True(result.RolledBack);
            Assert.Equal("1.0.0-1", RollingInstallLayout.ReadCurrentVersionId(installRoot));
            Assert.Equal("1.0.0-1", result.CurrentVersionId);

            // Bad version quarantined (not deleted silently, never pointed at); previous still runnable.
            Assert.False(Directory.Exists(Path.Combine(installRoot, "versions", "1.2.0-2")));
            Assert.True(Directory.Exists(Path.Combine(installRoot, "versions", "1.2.0-2.failed")));
            var previousMain = Path.Combine(installRoot, "versions", "1.0.0-1", "Haven");
            var probeManifest = SignManifest(rsa, "1.0.0", 1, Platform, Sha(new byte[] { 1 }), 1);
            var probe = await RollingInstaller.ProbeAsync(previousMain, probeManifest, TimeSpan.FromSeconds(10), CancellationToken.None);
            Assert.True(probe.Ok, probe.Detail);
        }
        finally { DeleteTree(root); }
    }

    [Fact]
    public async Task InstallerRefusesTamperedPackageAndWrongArchitectureArchive()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
            var installRoot = CreateInstallRoot(root, "1.0.0", 1);
            var installer = new RollingInstaller(new RollingInstallOptions(installRoot, publicPem, Platform, LaunchAfterApply: false));

            // Tamper: flip a byte in the zip after signing.
            var (zipPath, manifest) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: true);
            var bytes = await File.ReadAllBytesAsync(zipPath, CancellationToken.None);
            bytes[^10] ^= 0xFF;
            var tamperedPath = Path.Combine(root, "tampered.zip");
            await File.WriteAllBytesAsync(tamperedPath, bytes, CancellationToken.None);
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.ApplyAsync(new RollingInstallRequest(tamperedPath, manifest, null), CancellationToken.None));
            Assert.Equal("1.0.0-1", RollingInstallLayout.ReadCurrentVersionId(installRoot));

            // Wrong architecture: descriptor says win-x64 while manifest/platform say linux-arm64.
            var (wrongArchZip, wrongArchManifest) = BuildFixturePackage(root, rsa, "1.3.0", 3, probeOk: true, descriptorPlatform: "win-x64");
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.ApplyAsync(new RollingInstallRequest(wrongArchZip, wrongArchManifest, null), CancellationToken.None));
            Assert.Equal("1.0.0-1", RollingInstallLayout.ReadCurrentVersionId(installRoot));

            // Installer-side downgrade: an older version (even with a larger build) never moves the pointer back.
            var (olderZip, olderManifest) = BuildFixturePackage(root, rsa, "0.9.0", 9, probeOk: true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => installer.ApplyAsync(new RollingInstallRequest(olderZip, olderManifest, null), CancellationToken.None));
            Assert.Equal("1.0.0-1", RollingInstallLayout.ReadCurrentVersionId(installRoot));
        }
        finally { DeleteTree(root); }
    }

    [Fact]
    public async Task InstallerRefusesToSwapWhilePreviousProcessStillRunning()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        Process? sleeper = null;
        try
        {
            using var rsa = RSA.Create(2048);
            var installRoot = CreateInstallRoot(root, "1.0.0", 1);
            var (zipPath, manifest) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: true);
            sleeper = Process.Start(new ProcessStartInfo { FileName = "sleep", Arguments = "30", UseShellExecute = false })!;
            var installer = new RollingInstaller(new RollingInstallOptions(
                installRoot, rsa.ExportSubjectPublicKeyInfoPem(), Platform,
                WaitForExitTimeout: TimeSpan.FromMilliseconds(400), LaunchAfterApply: false));

            await Assert.ThrowsAsync<TimeoutException>(() =>
                installer.ApplyAsync(new RollingInstallRequest(zipPath, manifest, sleeper.Id), CancellationToken.None));
            Assert.Equal("1.0.0-1", RollingInstallLayout.ReadCurrentVersionId(installRoot));
        }
        finally
        {
            try { sleeper?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            sleeper?.Dispose();
            DeleteTree(root);
        }
    }

    [Fact]
    public async Task InstallerWaitsForCleanExitThenSwaps()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        Process? sleeper = null;
        try
        {
            using var rsa = RSA.Create(2048);
            var installRoot = CreateInstallRoot(root, "1.0.0", 1);
            var (zipPath, manifest) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: true);
            sleeper = Process.Start(new ProcessStartInfo { FileName = "sleep", Arguments = "1", UseShellExecute = false })!;
            var installer = new RollingInstaller(new RollingInstallOptions(
                installRoot, rsa.ExportSubjectPublicKeyInfoPem(), Platform, LaunchAfterApply: false));

            var result = await installer.ApplyAsync(new RollingInstallRequest(zipPath, manifest, sleeper.Id), CancellationToken.None);

            Assert.True(result.Success, result.Message);
            Assert.Equal("1.2.0-2", RollingInstallLayout.ReadCurrentVersionId(installRoot));
        }
        finally { DeleteTree(root); }
    }

    [Fact]
    public async Task InstallerRefusesPackageManagerInstallRoot()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            var (zipPath, manifest) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: true);
            var installer = new RollingInstaller(new RollingInstallOptions("/usr/lib/9to1", rsa.ExportSubjectPublicKeyInfoPem(), Platform, LaunchAfterApply: false));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                installer.ApplyAsync(new RollingInstallRequest(zipPath, manifest, null), CancellationToken.None));
        }
        finally { DeleteTree(root); }
    }

    // ---------- GitHub provider over fake HTTP ----------

    [Fact]
    public async Task GitHubProviderChecksDownloadsAndStagesSignedPlatformAsset()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            var dataDirectory = Path.Combine(root, "data");
            var (zipPath, manifest) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: true);
            var zipBytes = await File.ReadAllBytesAsync(zipPath, CancellationToken.None);
            var manifestJson = JsonSerializer.Serialize(manifest);
            var handler = new FakeGitHubHandler(manifestJson, zipBytes, manifest);
            var provider = CreateGitHubProvider(dataDirectory, rsa, handler, ("1.0.0", 1));

            var offered = await provider.CheckForUpdateAsync("1.0.0", CancellationToken.None);
            Assert.NotNull(offered);
            Assert.Equal("1.2.0", offered!.Version);
            Assert.Equal(manifest.Asset.Sha256, offered.Sha256);

            var stagedPath = await provider.DownloadAndStageAsync(offered, progress: null, CancellationToken.None);
            Assert.True(File.Exists(stagedPath));
            Assert.Equal(manifest.Asset.Sha256, Sha(await File.ReadAllBytesAsync(stagedPath, CancellationToken.None)));

            // Token reached the API requests but never the staged package or its sidecar.
            Assert.Equal("Bearer secret-token-value", handler.LastAuthorization);
            Assert.DoesNotContain("secret-token-value", File.ReadAllText(GitHubRollingUpdateProvider.RollingSidecarPath(dataDirectory, "1.2.0")), StringComparison.Ordinal);
            Assert.DoesNotContain("secret-token-value", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(stagedPath, CancellationToken.None)), StringComparison.Ordinal);

            // Sidecar carries the signed manifest the installer will re-verify.
            var sidecar = RollingReleaseManifestCodec.Deserialize(
                File.ReadAllText(GitHubRollingUpdateProvider.RollingSidecarPath(dataDirectory, "1.2.0")), DateTimeOffset.UtcNow);
            Assert.Equal(manifest.Asset.Sha256, sidecar.Asset.Sha256);
            Assert.True(RollingReleaseManifestCodec.VerifySignature(sidecar, rsa.ExportSubjectPublicKeyInfoPem()));
        }
        finally { DeleteTree(root); }
    }

    [Fact]
    public async Task GitHubProviderRefusesBadSignatureWrongPlatformAndDowngrade()
    {
        var root = NewTempDirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            using var attacker = RSA.Create(2048);
            var dataDirectory = Path.Combine(root, "data");

            // Bad signature: handler serves a manifest signed by the attacker's key.
            var (zipPath, _) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: true);
            var zipBytes = await File.ReadAllBytesAsync(zipPath, CancellationToken.None);
            var forged = SignManifest(attacker, "1.2.0", 2, Platform, Sha(zipBytes), zipBytes.Length);
            var badHandler = new FakeGitHubHandler(JsonSerializer.Serialize(forged), zipBytes, forged);
            var badProvider = CreateGitHubProvider(dataDirectory, rsa, badHandler, ("1.0.0", 1));
            await Assert.ThrowsAsync<InvalidDataException>(() => badProvider.CheckForUpdateAsync("1.0.0", CancellationToken.None));

            // Wrong platform: signed correctly but for win-x64.
            var wrongPlatform = SignManifest(rsa, "1.2.0", 2, "win-x64", Sha(zipBytes), zipBytes.Length);
            var wrongHandler = new FakeGitHubHandler(JsonSerializer.Serialize(wrongPlatform), zipBytes, wrongPlatform);
            var wrongProvider = CreateGitHubProvider(dataDirectory, rsa, wrongHandler, ("1.0.0", 1));
            await Assert.ThrowsAsync<InvalidDataException>(() => wrongProvider.CheckForUpdateAsync("1.0.0", CancellationToken.None));

            // Downgrade: offered version older than the running one yields no update (never a silent downgrade).
            var older = SignManifest(rsa, "0.9.0", 9, Platform, Sha(zipBytes), zipBytes.Length);
            var olderHandler = new FakeGitHubHandler(JsonSerializer.Serialize(older), zipBytes, older);
            var olderProvider = CreateGitHubProvider(dataDirectory, rsa, olderHandler, ("1.0.0", 1));
            Assert.Null(await olderProvider.CheckForUpdateAsync("1.0.0", CancellationToken.None));
        }
        finally { DeleteTree(root); }
    }

    [Fact]
    public async Task GitHubProviderNotConfiguredFailsHonestly()
    {
        var provider = new GitHubRollingUpdateProvider(new GitHubRollingOptions { DataDirectory = NewTempDirectory() });
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.CheckForUpdateAsync("1.0.0", CancellationToken.None));
    }

    // ---------- orchestrator rolling apply (dirty-work guard + restart hand-off) ----------

    [Fact]
    public async Task OrchestratorLaunchesUpdaterAndRequestsRestartForVerifiedRollingPackage()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            var dataDirectory = Path.Combine(root, "data");
            var (zipPath, manifest) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: true);
            var zipBytes = await File.ReadAllBytesAsync(zipPath, CancellationToken.None);
            var handler = new FakeGitHubHandler(JsonSerializer.Serialize(manifest), zipBytes, manifest);
            var provider = CreateGitHubProvider(dataDirectory, rsa, handler, ("1.0.0", 1));
            var launcher = new RecordingLauncher();

            var orchestrator = CreateOrchestrator(provider, launcher, hasUnsavedWork: false);
            var restartRequested = false;
            orchestrator.RollingRestartRequested += () => restartRequested = true;
            await orchestrator.SetPreferencesAsync(new UpdatePreferences(true, UpdateChannel.RollingPreview), CancellationToken.None);
            await orchestrator.CheckInBackgroundAsync(CancellationToken.None);
            Assert.Equal(UpdateState.Available, (await orchestrator.GetStatusAsync(CancellationToken.None)).State);

            await orchestrator.DownloadUpdateAsync(progress: null, CancellationToken.None);
            await orchestrator.ApplyStagedUpdateAsync(CancellationToken.None);

            Assert.True(restartRequested);
            Assert.Equal(1, launcher.Calls);
            Assert.Equal("1.2.0", launcher.LastManifest!.Version);
            Assert.Equal(UpdateState.RestartingForUpdate, (await orchestrator.GetStatusAsync(CancellationToken.None)).State);
            Assert.Equal(Environment.ProcessId, launcher.LastWaitPid);
        }
        finally { DeleteTree(root); }
    }

    [Fact]
    public async Task OrchestratorRefusesRollingApplyWhileUnsavedWorkIsOpen()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = NewTempDirectory();
        try
        {
            using var rsa = RSA.Create(2048);
            var dataDirectory = Path.Combine(root, "data");
            var (zipPath, manifest) = BuildFixturePackage(root, rsa, "1.2.0", 2, probeOk: true);
            var zipBytes = await File.ReadAllBytesAsync(zipPath, CancellationToken.None);
            var handler = new FakeGitHubHandler(JsonSerializer.Serialize(manifest), zipBytes, manifest);
            var provider = CreateGitHubProvider(dataDirectory, rsa, handler, ("1.0.0", 1));
            var launcher = new RecordingLauncher();

            var orchestrator = CreateOrchestrator(provider, launcher, hasUnsavedWork: true);
            await orchestrator.SetPreferencesAsync(new UpdatePreferences(true, UpdateChannel.RollingPreview), CancellationToken.None);
            await orchestrator.CheckInBackgroundAsync(CancellationToken.None);
            await orchestrator.DownloadUpdateAsync(progress: null, CancellationToken.None);

            await Assert.ThrowsAsync<InvalidOperationException>(() => orchestrator.ApplyStagedUpdateAsync(CancellationToken.None));
            Assert.Equal(0, launcher.Calls);
            Assert.False(File.Exists(RollingUpdateJob.PathForDataDirectory(dataDirectory)));
        }
        finally { DeleteTree(root); }
    }

    [Fact]
    public async Task CancelledStagingLeavesNoPackageBehind()
    {
        var root = NewTempDirectory();
        try
        {
            var dataDirectory = Path.Combine(root, "data");
            var provider = new HavenDirectUpdateProvider(new DirectUpdateOptions { DataDirectory = dataDirectory });
            var manifest = new UpdateManifest("9.9.9", "stable", "https://updates.example/p.zip", Sha(new byte[] { 1 }), 1024, "", DateTimeOffset.UtcNow.AddHours(-1));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                provider.StageFromStreamAsync(new MemoryStream(new byte[1024]), manifest, progress: null, cts.Token));
            Assert.Empty(Directory.GetFiles(Path.Combine(dataDirectory, "updates", "staging")));
            Assert.Empty(Directory.GetFiles(Path.Combine(dataDirectory, "updates", "pending")));
        }
        finally { DeleteTree(root); }
    }

    // ---------- fixtures & helpers ----------

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static RollingReleaseManifest SignManifest(RSA rsa, string version, long build, string platform, string sha, long size) =>
        RollingReleaseManifestCodec.Sign(new RollingReleaseManifest(
            1, version, build, "abc1234", Channel, platform, DateTimeOffset.UtcNow.AddHours(-2),
            "fixture", new RollingAsset($"9to1-{version}-{platform}.zip", sha, size), string.Empty), rsa);

    private static string ProbeScript(string version, long build, bool probeOk) =>
        "#!/bin/sh\n" +
        $"if [ \"$1\" = \"--9to1-update-probe\" ]; then if [ \"{probeOk.ToString().ToLowerInvariant()}\" = \"true\" ]; then echo \"9TO1-PROBE version={version} build={build} revision=abc1234 platform={Platform}\"; exit 0; else echo \"broken build\" >&2; exit 3; fi; fi\n" +
        $"echo \"fixture-app-{version}\"\n";

    /// <summary>Builds a real fixture zip (descriptor + executable script), signs its manifest, returns both.</summary>
    private static (string ZipPath, RollingReleaseManifest Manifest) BuildFixturePackage(
        string root, RSA rsa, string version, long build, bool probeOk, string? descriptorPlatform = null)
    {
        var workDirectory = Path.Combine(root, $"pkg-{version}-{build}-{Guid.NewGuid():n}");
        Directory.CreateDirectory(workDirectory);
        File.WriteAllText(Path.Combine(workDirectory, "Haven"), ProbeScript(version, build, probeOk));
        var descriptor = new UpdatePackageDescriptor(descriptorPlatform ?? Platform, version, build, "abc1234", Channel, "Haven");
        File.WriteAllText(Path.Combine(workDirectory, RollingInstallLayout.PackageDescriptorFileName), JsonSerializer.Serialize(descriptor));

        var zipPath = Path.Combine(root, $"9to1-{version}-{Platform}.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.GetFiles(workDirectory))
            {
                var entry = archive.CreateEntry(Path.GetFileName(file), CompressionLevel.Optimal);
                entry.ExternalAttributes = unchecked((int)(((0x8000 | 0x1ED) << 16))); // regular file 0755 (Unix)
                using var entryStream = entry.Open();
                var bytes = File.ReadAllBytes(file);
                entryStream.Write(bytes, 0, bytes.Length);
            }
        }
        var zipBytes = File.ReadAllBytes(zipPath);
        return (zipPath, SignManifest(rsa, version, build, Platform, Sha(zipBytes), zipBytes.Length));
    }

    private static string CreateInstallRoot(string root, string version, long build)
    {
        var installRoot = Path.Combine(root, "install");
        var versionDirectory = Path.Combine(installRoot, "versions", $"{version}-{build}");
        Directory.CreateDirectory(versionDirectory);
        var script = Path.Combine(versionDirectory, "Haven");
        File.WriteAllText(script, ProbeScript(version, build, probeOk: true));
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var descriptor = new UpdatePackageDescriptor(Platform, version, build, "abc1234", Channel, "Haven");
        File.WriteAllText(Path.Combine(versionDirectory, RollingInstallLayout.PackageDescriptorFileName), JsonSerializer.Serialize(descriptor));
        RollingInstallLayout.WriteCurrentVersionId(installRoot, $"{version}-{build}");
        return installRoot;
    }

    private static string CreateUserData(string root)
    {
        var data = Path.Combine(root, "user-data");
        Directory.CreateDirectory(Path.Combine(data, "Projects", "MyGame"));
        File.WriteAllText(Path.Combine(data, "Projects", "MyGame", "scene.json"), "{\"dirty\":false,\"edits\":42}");
        Directory.CreateDirectory(Path.Combine(data, "Settings"));
        File.WriteAllText(Path.Combine(data, "Settings", "haven.json"), "{\"theme\":\"atlas\"}");
        Directory.CreateDirectory(Path.Combine(data, "Credentials"));
        File.WriteAllText(Path.Combine(data, "Credentials", "github"), "not-a-real-token");
        return data;
    }

    private static Dictionary<string, string> SnapshotHashes(string directory) =>
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(
            p => Path.GetRelativePath(directory, p), p => Sha(File.ReadAllBytes(p)), StringComparer.Ordinal);

    private static string WriteZip(string path, params (string Name, byte[] Bytes)[] entries) =>
        WriteZip(path, entries, unixModeOverride: null);

    private static string WriteZip(string path, (string Name, byte[] Bytes)[] entries, int? unixModeOverride)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, bytes) in entries)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
            if (unixModeOverride is { } mode)
            {
                entry.ExternalAttributes = unchecked((int)((mode << 16) | 0x20));
            }
            using var stream = entry.Open();
            stream.Write(bytes, 0, bytes.Length);
        }
        return path;
    }

    private static GitHubRollingUpdateProvider CreateGitHubProvider(
        string dataDirectory, RSA rsa, HttpMessageHandler handler, (string Version, long Build) current)
    {
        var options = new GitHubRollingOptions
        {
            DataDirectory = dataDirectory,
            Repository = "owner/private-9to1",
            ApiBaseUrl = "https://api.github.com",
            SigningPublicKeyPem = rsa.ExportSubjectPublicKeyInfoPem(),
            PlatformIdOverride = Platform,
            CurrentBuildProvider = () => current,
            AccessTokenProvider = _ => Task.FromResult<string?>("secret-token-value"),
        };
        return new GitHubRollingUpdateProvider(options, new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) });
    }

    private static UpdateOrchestrator CreateOrchestrator(GitHubRollingUpdateProvider provider, RecordingLauncher launcher, bool hasUnsavedWork)
    {
        var providers = new Dictionary<InstallationSource, IUpdateProvider>
        {
            [InstallationSource.MicrosoftStore] = provider,
            [InstallationSource.DirectInstall] = provider,
        };
        return new UpdateOrchestrator(
            () => new InstallationInfo(InstallationSource.DirectInstall, null),
            providers,
            new VersionedUpdatePreferenceStore(new FakeVersionedSettingsStore()),
            () => "1.0.0",
            launcher,
            () => hasUnsavedWork);
    }

    private static string NewTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "haven-rolling-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTree(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class RecordingLauncher : IRollingUpdateLauncher
    {
        public int Calls;
        public RollingReleaseManifest? LastManifest;
        public int LastWaitPid;

        public Task LaunchRollingUpdateAsync(RollingReleaseManifest manifest, string stagedPackagePath, int currentProcessId, CancellationToken cancellationToken)
        {
            Calls++;
            LastManifest = manifest;
            LastWaitPid = currentProcessId;
            _ = stagedPackagePath;
            return Task.CompletedTask;
        }
    }

    /// <summary>Fake api.github.com: release-by-tag + asset downloads. Captures the Authorization header for assertions.</summary>
    private sealed class FakeGitHubHandler(string manifestJson, byte[] packageBytes, RollingReleaseManifest manifest) : HttpMessageHandler
    {
        public string? LastAuthorization;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastAuthorization = request.Headers.Authorization?.ToString();
            var path = request.RequestUri!.AbsolutePath;
            HttpResponseMessage response;
            if (path.Contains("/releases/tags/", StringComparison.Ordinal))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    tag_name = "rolling-rolling-preview",
                    assets = new[]
                    {
                        new { id = 11, name = $"rolling-manifest-{Channel}-{Platform}.json" },
                        new { id = 12, name = manifest.Asset.Name },
                    },
                });
                response = Json(payload);
            }
            else if (path.EndsWith("/assets/11", StringComparison.Ordinal))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifestJson, Encoding.UTF8, "application/octet-stream") };
            }
            else if (path.EndsWith("/assets/12", StringComparison.Ordinal))
            {
                response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(packageBytes) };
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            return Task.FromResult(response);
        }

        private static HttpResponseMessage Json(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class FakeVersionedSettingsStore : IVersionedSettingsStore
    {
        private readonly Dictionary<string, string> _settings = new(StringComparer.OrdinalIgnoreCase);

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken) where T : class
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_settings.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json) : null);
        }

        public Task SetAsync<T>(string key, T value, CancellationToken cancellationToken) where T : class
        {
            cancellationToken.ThrowIfCancellationRequested();
            _settings[key] = JsonSerializer.Serialize(value);
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _settings.Remove(key);
            return Task.CompletedTask;
        }

        public Task<SettingsExportManifest> ExportAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new SettingsExportManifest { Settings = new Dictionary<string, string>(_settings) });
        }

        public Task<SettingsImportResult> ImportAsync(SettingsExportManifest manifest, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var (key, value) in manifest.Settings) _settings[key] = value;
            return Task.FromResult(new SettingsImportResult(true, new Dictionary<string, string>(_settings), $"Imported {manifest.Settings.Count} settings"));
        }
    }
}
