using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HavenOS.Apps.Dev.Autonomous;

/// <summary>One user-approved Linux desktop publish. The SDK, guard and
/// command are selected by the host. Neither the brief nor the model can
/// supply executable paths, projects, environment settings or switches.</summary>
public static class DeveloperWorkforceBuild
{
    public sealed record Receipt(bool Success, string Folder, string Summary, string DeltaHash)
    {
        public string? OutputDigest { get; init; }
    }

    internal static string OutputDigest(string output)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var name in new[] { "publish.log.guard.json", "desktop/Haven", "desktop/Haven.dll" })
        {
            var item = Path.Combine(output, name);
            if (new FileInfo(item) is { LinkTarget: not null } or { Length: > 512_000_000 })
                throw new InvalidDataException("The saved publish changed.");
            using var input = File.OpenRead(item);
            hash.AppendData(System.Security.Cryptography.SHA256.HashData(input));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static readonly Regex Diagnostic = new(
        @"\b(?:error|warning) [A-Z]{1,12}[0-9]{2,6}\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(100));

    public static bool IsAvailable => OperatingSystem.IsLinux() &&
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64 &&
        File.Exists(PackagedGuard);

    private static string PackagedGuard => Path.Combine(AppContext.BaseDirectory, "Tools", "guarded_lowmem_build.py");

    public static async Task<Receipt> PublishAsync(DeveloperWorkforceWorktree tree,
        DeveloperWorkforceWorktree.Change[] changes, string expectedDiff, string missionDirectory, CancellationToken token)
    {
        if (!IsAvailable || !OperatingSystem.IsLinux())
            throw new InvalidOperationException("Install the Linux desktop build tools first.");
        if (await tree.DiffAsync(changes, token) != expectedDiff)
            throw new InvalidDataException("The working diff no longer matches the approved proposal.");
        if (!File.Exists(Path.Combine(tree.Root, DeveloperWorkforceWorktree.Desktop)) ||
            !File.Exists(Path.Combine(tree.Root, DeveloperWorkforceWorktree.Guard)))
            throw new InvalidDataException("Select a 9to1 desktop checkout with its SDK dependencies prepared.");
        var sdk = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (string.IsNullOrEmpty(sdk) || !Path.IsPathFullyQualified(sdk) || Path.GetFileName(sdk) != ".dotnet" ||
            Path.GetDirectoryName(sdk) is not { } owner || !File.Exists(Path.Combine(sdk, "dotnet")))
            throw new InvalidOperationException("Use the desktop launcher with your .dotnet SDK installed.");
        var lane = Path.Combine(owner, ".local", "state", "9to1-sdk.lock");
        if (!File.Exists(lane) || new FileInfo(lane).LinkTarget != null)
            throw new InvalidOperationException("Prepare the shared serial SDK lock before running a Workforce build.");
        var output = Path.Combine(missionDirectory, "build-" + Guid.NewGuid().ToString("N"));
        if (Available(tree.Root) < (35L << 30) || Available(missionDirectory) < (3L << 30))
            throw new InvalidOperationException("Leave 35 GB free on the source drive and 3 GB in the build location.");
        Directory.CreateDirectory(output, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var log = Path.Combine(output, "publish.log");
        var publish = Path.Combine(output, "desktop");
        var dotnet = Path.Combine(sdk, "dotnet");
        string[] command = [dotnet, "publish", DeveloperWorkforceWorktree.Desktop, "--no-restore",
            "-c", "Release", "-m:1", "-f", "net10.0", "-p:UseSharedCompilation=false",
            "-p:EnableWindowsTargeting=true", "-p:PersonalAccountPublicPilot=true", "-o", publish];
        var info = new ProcessStartInfo("/usr/bin/flock")
        {
            WorkingDirectory = tree.Root, UseShellExecute = false, RedirectStandardError = true,
            RedirectStandardOutput = true, RedirectStandardInput = true, CreateNoWindow = true
        };
        foreach (var arg in new[] { "--close", "-w", "600", lane, "/usr/bin/python3", "-I", "-B", PackagedGuard,
            "--floor-mib", "12000", "--timeout", "2400", "--log", log, "--" }.Concat(command))
            info.ArgumentList.Add(arg);

        info.Environment.Clear();
        info.Environment["HOME"] = output;
        info.Environment["DOTNET_ROOT"] = sdk;
        info.Environment["DOTNET_CLI_HOME"] = output;
        info.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        info.Environment["NUGET_PACKAGES"] = Path.Combine(owner, ".nuget", "packages");
        info.Environment["PATH"] = sdk + ":/usr/bin:/bin";
        info.Environment["LANG"] = "C.UTF-8";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        token.ThrowIfCancellationRequested();
        using var build = Process.Start(info) ?? throw new IOException("The guarded build did not start.");
        build.StandardInput.Close();
        // A stop while publishing prevents the next turn. Keep joining the actual
        // guard so it cannot leave a process, a partial receipt or a held SDK lane.
        await Task.WhenAll(build.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
            build.StandardError.BaseStream.CopyToAsync(Stream.Null), build.WaitForExitAsync(CancellationToken.None));
        token.ThrowIfCancellationRequested();
        if (await tree.DiffAsync(changes, token) != expectedDiff)
            throw new InvalidDataException("Files changed during the build. No result was accepted.");
        var receipt = log + ".guard.json";
        if (!File.Exists(receipt)) throw new IOException("The SDK guard issued no receipt. Check the lock and installed SDK.");
        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(receipt, token));
        var root = json.RootElement;
        if (!root.GetProperty("command").EnumerateArray().Select(value => value.GetString()).SequenceEqual(command) ||
            root.GetProperty("floor_mib").GetInt32() != 12000)
            throw new InvalidDataException("The receipt is for a different build.");
        var success = build.ExitCode == 0 && root.GetProperty("exit_code").GetInt32() == 0 &&
            root.GetProperty("result").GetString() == "OK" && File.Exists(Path.Combine(publish, "Haven")) &&
            File.Exists(Path.Combine(publish, "Haven.dll"));
        var lines = File.ReadLines(log).Where(line => line.Length < 2400 && Diagnostic.IsMatch(line))
            .Select(line => line.Replace(tree.Root + "/", "", StringComparison.Ordinal)
                .Replace(output, "<output>", StringComparison.Ordinal).Replace(owner, "<home>", StringComparison.Ordinal))
            .Where(line => !DeveloperWorkforceRedaction.ContainsSecret(line))
            .OrderByDescending(line => line.Contains("error ", StringComparison.OrdinalIgnoreCase)).Take(4)
            .Select(line => line[..Math.Min(line.Length, 420)]);
        var summary = success ? $"Desktop published · exit 0 · {root.GetProperty("seconds").GetDouble():F1} seconds" :
            $"Publish failed · exit {build.ExitCode}. Inspect publish.log and the guard receipt.";
        return new(success, output, string.Join("\n", lines.Prepend(summary)),
            DeveloperAutonomousMissionStore.Sha256Hex(expectedDiff)) { OutputDigest = success ? OutputDigest(output) : null };
    }

    private static long Available(string path)
    {
        var drive = DriveInfo.GetDrives().Where(d => path.StartsWith(d.Name.TrimEnd('/') + "/", StringComparison.Ordinal))
            .MaxBy(d => d.Name.Length) ?? throw new IOException("Cannot verify disk space.");
        return drive.AvailableFreeSpace;
    }
}
