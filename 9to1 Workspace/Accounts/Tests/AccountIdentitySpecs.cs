using System.Text.Json;
using NineToOne.Accounts;

internal static class AccountIdentitySpecs
{
    public static void Run(string root)
    {
        ExactClientAndRedirect(Path.Combine(root, "local-authorisation.json"));
        ProfileDrafts(Path.Combine(root, "profile-drafts.json"));
        Console.WriteLine("PASS local account authorisation and atomic profile validation");
    }

    private static void ExactClientAndRedirect(string path)
    {
        const string client = "local-client";
        const string redirect = "http://127.0.0.1:48111/callback";
        var clients = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [client] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { redirect }
        };
        var identity = new CakeIdentityService(path, clients);
        var account = new CakeProfile(Guid.NewGuid(), "Local test");
        var verifier = new string('v', 64);
        var challenge = CakeIdentityService.Challenge(verifier);
        Refuse<UnauthorizedAccessException>(() => identity.AuthorizeAuthenticatedAccount(
            account, "LOCAL-CLIENT", redirect, challenge));
        Refuse<UnauthorizedAccessException>(() => identity.AuthorizeAuthenticatedAccount(
            account, client, redirect.ToUpperInvariant(), challenge));
        Refuse<ArgumentException>(() => identity.AuthorizeAuthenticatedAccount(account, client, redirect, null!));
        Check(!File.Exists(path), "Invalid input wrote an authorisation record");

        var code = identity.AuthorizeAuthenticatedAccount(account, client, redirect, challenge);
        var before = File.ReadAllText(path);
        var unregistered = new CakeIdentityService(path, new Dictionary<string, IReadOnlySet<string>>());
        Refuse<UnauthorizedAccessException>(() => unregistered.Exchange(code, client, redirect, verifier, "Desktop"));
        Refuse<UnauthorizedAccessException>(() => identity.Exchange(code, client, redirect, null!, "Desktop"));
        Refuse<UnauthorizedAccessException>(() => identity.Exchange(null!, client, redirect, verifier, "Desktop"));
        Refuse<ArgumentException>(() => identity.Exchange(code, client, redirect, verifier, "Bad\nlabel"));
        Check(File.ReadAllText(path) == before, "A refused exchange changed the pending code");

        var issued = identity.Exchange(code, client, redirect, verifier, "Desktop");
        Check(identity.GetCurrent(issued.AccessToken) == account, "Valid exchange lost the correct account");
        Check(identity.ListSessions(issued.AccessToken).Single().AccessTokenHash == "", "Session list exposed a token hash");
        identity.SignOut(issued.AccessToken);
        Refuse<UnauthorizedAccessException>(() => identity.GetCurrent(issued.AccessToken));
    }

    private static void ProfileDrafts(string path)
    {
        var profiles = new ProfileService(path, Guid.Empty);
        var draft = JsonSerializer.SerializeToElement(new { name = "Local test", username = "local-user" });
        Refuse<UnauthorizedAccessException>(() => profiles.Update(Guid.Empty, 0, draft));
        Refuse<UnauthorizedAccessException>(() => profiles.Get(Guid.Empty));
        Refuse<UnauthorizedAccessException>(() => profiles.UsernameAvailable(Guid.Empty, "local-user"));
        Check(!profiles.HasAccountBoundFreeBusiness(Guid.Empty), "An empty account acquired an allowance");
        Check(!File.Exists(path), "Unauthenticated operations wrote a profile");

        var account = Guid.NewGuid();
        var original = profiles.Update(account, 0, draft);
        var before = File.ReadAllText(path);
        foreach (var json in new[] { "{}", """{"name":"Ada","name":"Ben"}""", """{"name":"Ada","username":" "}""" })
        {
            using var patch = JsonDocument.Parse(json);
            Refuse<ArgumentException>(() => profiles.Update(account, original.Revision, patch.RootElement));
        }
        foreach (var username in new[] { "＠CroakyJake", "@ CroakyJake" })
        {
            Check(!profiles.UsernameAvailable(account, username), "The reserved name was reported available");
            var patch = JsonSerializer.SerializeToElement(new { username });
            Refuse<UnauthorizedAccessException>(() => profiles.Update(account, original.Revision, patch));
        }
        Check(!profiles.UsernameAvailable(Guid.NewGuid(), "＠LOCAL-USER"), "Compatibility spelling hid a duplicate");
        Check(File.ReadAllText(path) == before, "A refused edit changed the profile or its audit history");
        Check(new ProfileService(path, null).Get(account) == original, "Original profile was lost on reopen");
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Refuse<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
