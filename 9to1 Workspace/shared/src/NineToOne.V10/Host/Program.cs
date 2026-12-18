using System.Text.Json;
using NineToOne.V10.Contracts;
using NineToOne.V10.Host;
using NineToOne.V10.Product;
using NineToOne.V10.Support;

namespace NineToOne.V10.Host;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var command = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0] : "verify";
        var dataDirectory = Option(args, "--data") ?? (command == "bootstrap" ? ".v10-data" : Path.Combine(Path.GetTempPath(), $"v10-verify-{Guid.NewGuid():N}"));
        var jsonPath = Option(args, "--json");
        var password = Environment.GetEnvironmentVariable("V10_OWNER_PASSWORD");
        try
        {
            if (command == "bootstrap")
            {
                if (string.IsNullOrWhiteSpace(password))
                {
                    Console.Error.WriteLine("V10_OWNER_PASSWORD is required for an owner profile bootstrap.");
                    return 2;
                }

                var runtime = await V10Runtime.CreateAsync(dataDirectory, password).ConfigureAwait(false);
                if (runtime.RecoveryCode is not null)
                {
                    var recoveryFile = Path.Combine(runtime.DataDirectory, "owner-recovery.txt");
                    await File.WriteAllTextAsync(recoveryFile, runtime.RecoveryCode).ConfigureAwait(false);
                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(recoveryFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                }

                Console.WriteLine($"bootstrap ok data={runtime.DataDirectory} version={V10Runtime.RuntimeVersion} recovery={(runtime.RecoveryCode is null ? "existing" : "written-owner-only-file")}");
                return 0;
            }

            if (command == "verify")
            {
                var generated = string.IsNullOrWhiteSpace(password);
                password ??= Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
                var runtime = await V10Runtime.CreateAsync(dataDirectory, password).ConfigureAwait(false);
                var runner = new VerificationRunner(runtime, password);
                var report = await runner.RunAllAsync().ConfigureAwait(false);
                foreach (var check in report.Checks)
                {
                    Console.WriteLine($"{(check.Passed ? "PASS" : "FAIL")} {check.Name} ({check.ElapsedMs:F0} ms) :: {check.Detail}");
                }

                Console.WriteLine($"SUMMARY version={report.RuntimeVersion} passed={report.PassedCount} failed={report.FailedCount} total={report.Checks.Count} generatedOwnerPassword={generated} data={report.DataDirectory}");
                if (!string.IsNullOrWhiteSpace(jsonPath))
                {
                    var full = Path.GetFullPath(jsonPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    await File.WriteAllTextAsync(full, JsonSerializer.Serialize(report, new JsonSerializerOptions(V10Json.Options) { WriteIndented = true })).ConfigureAwait(false);
                    Console.WriteLine($"report written: {full}");
                }

                return report.AllPassed ? 0 : 1;
            }

            Console.Error.WriteLine($"Unknown command '{command}'. Use 'bootstrap' or 'verify'.");
            return 2;
        }
        catch (Exception exception) when (exception is V10Exception or InvalidOperationException or FormatException or IOException)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
