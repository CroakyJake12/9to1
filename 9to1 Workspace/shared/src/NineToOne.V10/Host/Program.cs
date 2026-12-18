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

            if (command == "hold")
            {
                var resourceId = Option(args, "--resource");
                var holdText = Option(args, "--hold") ?? "on";
                if (string.IsNullOrWhiteSpace(resourceId))
                {
                    Console.Error.WriteLine("--resource files:<item-id> is required for a legal-hold operation.");
                    return 2;
                }

                var keyPath = Path.Combine(Path.GetFullPath(dataDirectory), "owner.key");
                if (!File.Exists(keyPath))
                {
                    Console.Error.WriteLine("The product V10 owner key is not present in this data directory.");
                    return 1;
                }

                var ownerPassword = (await File.ReadAllTextAsync(keyPath).ConfigureAwait(false)).Trim();
                var runtime = await V10Runtime.CreateAsync(dataDirectory, ownerPassword, "user:local-owner").ConfigureAwait(false);
                ResourceRef? existing = null;
                foreach (var type in new[] { "folder", "document", "file", "note" })
                {
                    var resolved = await runtime.Resources.ResolveAsync(new ResourceRef(resourceId, runtime.Owner.PrincipalId, type), runtime.OwnerContext).ConfigureAwait(false);
                    if (resolved.Availability == ResourceAvailability.Available && resolved.Resource is not null)
                    {
                        existing = resolved.Resource.Ref;
                        break;
                    }
                }

                if (existing is null)
                {
                    Console.Error.WriteLine($"The resource '{resourceId}' is not available to the local owner.");
                    return 1;
                }

                var on = holdText is "on" or "true" or "1" or "set";
                var receipt = await runtime.Privacy.SetRetentionAsync(
                    existing,
                    new RetentionPolicy("verify-legal-hold", 30, on, on ? "verification legal hold" : "verification legal hold released"),
                    runtime.OwnerContext).ConfigureAwait(false);
                Console.WriteLine($"hold {(on ? "set" : "released")} resource={existing.IdentityKey} policy={receipt.RetentionPolicy}");
                return 0;
            }

            if (command == "revoke-grant")
            {
                var grantId = Option(args, "--grant");
                if (string.IsNullOrWhiteSpace(grantId)) { Console.Error.WriteLine("--grant is required."); return 2; }
                var v10Root = Path.Combine(Path.GetFullPath(dataDirectory), "V10");
                var keyPath = Path.Combine(File.Exists(Path.Combine(v10Root, "owner.key")) ? v10Root : Path.GetFullPath(dataDirectory), "owner.key");
                if (!File.Exists(keyPath)) { Console.Error.WriteLine("The product V10 owner key is not present in this data directory."); return 1; }
                var root = Path.GetDirectoryName(keyPath)!;
                var ownerPassword = (await File.ReadAllTextAsync(keyPath).ConfigureAwait(false)).Trim();
                var runtime = await V10Runtime.CreateAsync(root, ownerPassword, "user:local-owner").ConfigureAwait(false);
                var receipt = await runtime.Permissions.RevokeGrantAsync(grantId, "verification cleanup", runtime.OwnerContext).ConfigureAwait(false);
                Console.WriteLine($"revoked={receipt.Fenced} grant={grantId}");
                return 0;
            }

            if (command == "search")
            {
                var query = Option(args, "--query");
                var principalId = Option(args, "--principal") ?? "user:local-owner";
                if (string.IsNullOrWhiteSpace(query))
                {
                    Console.Error.WriteLine("--query is required for a canonical search.");
                    return 2;
                }

                var v10Directory = Path.Combine(Path.GetFullPath(dataDirectory), "V10");
                var keyPath = Path.Combine(File.Exists(Path.Combine(v10Directory, "owner.key")) ? v10Directory : Path.GetFullPath(dataDirectory), "owner.key");
                if (!File.Exists(keyPath))
                {
                    Console.Error.WriteLine("The product V10 owner key is not present in this data directory.");
                    return 1;
                }

                var ownerPassword = (await File.ReadAllTextAsync(keyPath).ConfigureAwait(false)).Trim();
                var v10Root = Path.GetDirectoryName(keyPath)!;
                var runtime = await V10Runtime.CreateAsync(v10Root, ownerPassword, "user:local-owner").ConfigureAwait(false);
                var principal = new PrincipalRef(principalId, PrincipalKind.User);
                var context = RequestContext.For(principal, new Scope("local", "main", principalId));
                var page = await runtime.Search.QueryAsync(new SearchQuery(query, null, context.Scope, 20), context).ConfigureAwait(false);
                Console.WriteLine($"principal={principalId} query={query} total={page.Total}");
                foreach (var result in page.Results)
                    Console.WriteLine($"result={result.Title} resource={result.Resource.IdentityKey} anchor={result.MatchedAnchor ?? "<none>"}");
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

            Console.Error.WriteLine($"Unknown command '{command}'. Use 'bootstrap', 'hold', 'revoke-grant', 'search' or 'verify'.");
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
