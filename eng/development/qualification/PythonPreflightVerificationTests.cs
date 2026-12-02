using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace NineToOne.Development.Qualification;

/// <summary>
/// Temporary compatibility bridge for the native Host's fixed dotnet runner.
/// The actual Python owning suite executes unchanged. One bridge test is not
/// represented as the number of Python tests, or as production independence.
/// This verifier is an immutable input outside the agent's allowed edit scope.
/// </summary>
public sealed class PythonPreflightVerificationTests(ITestOutputHelper output)
{
    // The engine retires its successful disposable worktree. Keep actual Python
    // evidence outside that worktree, in this explicitly reviewed task directory.
    private const string EvidenceRoot = "/home/jacob/.local/state/9to1-independence/20261129/integrator-cpu-preflight-output/python-verification";

    [Fact]
    public async Task ActualOwningPythonSuitePassesWithoutSkipsOrSourceChanges()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("This native task verifier requires Linux.");
        var root = FindRepository();
        var source = Path.Combine(root, "eng", "development", "sprint_integration_preflight.py");
        var tests = Path.Combine(root, "eng", "development", "test_sprint_integration_preflight.py");
        var before = new[] { Hash(source), Hash(tests) };
        var evidence = Path.Combine(EvidenceRoot,
            DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(evidence, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var arguments = new[] { "-I", "-B", "-m", "unittest", "discover", "-s",
            Path.Combine(root, "eng", "development"), "-p", "test_sprint_integration_preflight.py", "-v" };
        var start = new ProcessStartInfo("/usr/bin/python3")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        foreach (var name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY",
            "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_NAMESPACE", "GIT_COMMON_DIR" })
            start.Environment.Remove(name);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Python did not start.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        var timedOut = false;
        var watch = Stopwatch.StartNew();
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(180)))
        {
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                using var settlement = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await process.WaitForExitAsync(settlement.Token);
            }
        }
        var stdout = await stdoutTask.WaitAsync(TimeSpan.FromSeconds(10));
        var stderr = await stderrTask.WaitAsync(TimeSpan.FromSeconds(10));
        File.WriteAllText(Path.Combine(evidence, "python.stdout.txt"), stdout);
        File.WriteAllText(Path.Combine(evidence, "python.stderr.txt"), stderr);
        output.WriteLine("Actual Python verification evidence: " + evidence);
        var after = new[] { Hash(source), Hash(tests) };
        var summary = Regex.Match(stderr, @"(?m)^Ran (?<count>\d+) tests? in [0-9.]+s\r?$");
        var actualPythonTests = summary.Success ? int.Parse(summary.Groups["count"].Value) : 0;
        var skipped = Regex.Match(stderr, @"(?m)^OK \([^\r\n]*skipped=(?<count>\d+)[^\r\n]*\)\r?$");
        var skippedPythonTests = skipped.Success ? int.Parse(skipped.Groups["count"].Value) : 0;
        File.WriteAllText(Path.Combine(evidence, "receipt.json"), JsonSerializer.Serialize(new
        {
            schema = "9to1.python-native-verification-bridge/v1",
            executable = "/usr/bin/python3", arguments, workingDirectory = root,
            exitCode = process.ExitCode, timedOut, elapsedSeconds = watch.Elapsed.TotalSeconds,
            actualPythonTests, skippedPythonTests, sourceSha256Before = before,
            sourceSha256After = after, sourcePaths = new[] { source, tests },
            bridgeTestCount = 1, independenceQualified = false
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        output.WriteLine(stdout);
        output.WriteLine(stderr);
        Assert.False(timedOut, "Owning Python suite exceeded 180 seconds; raw evidence: " + evidence);
        Assert.True(process.ExitCode == 0, "Owning Python suite failed; raw evidence: " + evidence);
        Assert.True(summary.Success && actualPythonTests >= 14,
            "Expected the real owning suite (at least the 14 existing cases); raw evidence: " + evidence);
        Assert.Equal(0, skippedPythonTests);
        Assert.Equal(before, after);
    }

    private static string FindRepository()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var root = directory.FullName;
            if ((File.Exists(Path.Combine(root, ".git")) || Directory.Exists(Path.Combine(root, ".git")))
                && File.Exists(Path.Combine(root, "eng", "development", "sprint_integration_preflight.py"))
                && File.Exists(Path.Combine(root, "eng", "development", "test_sprint_integration_preflight.py")))
                return root;
        }
        throw new InvalidOperationException("The owning repository and Python tests are unavailable.");
    }

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
}
