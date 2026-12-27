using System.Net.Http.Headers;
using System.Net.Mail;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using NineToOne.Accounts;
using OtpNet;

namespace NineToOne.PersonalAccount;

internal sealed record Credentials(string Email, string Password, string Code, string Challenge,
    string? Claim = null, string? DisplayName = null, bool UseEmail = false);
internal sealed record Redeem(string Code, string Verifier, string Device);
internal sealed record Verification(string Code);
internal sealed record LoginResponse(string Token, Guid SessionId, string DisplayName, DateTimeOffset ExpiresAt, bool EmailVerified);
internal sealed class Rejection(int status = 401) : Exception
{
    internal int Status { get; } = status;
}

// Authentication, one-use credentials and revocation are serialized by the
// single process owner. CakeIdentityService remains the token and PKCE issuer.
internal sealed class PersonalLogin : IDisposable
{
    private const string Client = "9to1-personal";
    private const string Callback = "9to1://account/personal";
    private readonly AccountStore _store;
    private readonly CakeIdentityService _identity;
    private readonly PasswordHasher<CakeProfile> _hasher = new(Options.Create(new PasswordHasherOptions
    {
        IterationCount = 210_000
    }));
    private readonly HttpClient _mail = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false
    }) { Timeout = TimeSpan.FromSeconds(10) };
    private sealed record PendingMail(string Code, DateTimeOffset Until, Guid? Session, int Remaining);
    private PendingMail? _verification;
    internal PersonalLogin(AccountStore store)
    {
        _store = store;
        _identity = new(Path.Combine(store.Root, "sessions.json"),
            new Dictionary<string, IReadOnlySet<string>> { [Client] = new HashSet<string> { Callback } });
    }

    private static bool Equal(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static bool Digits(string? code) => code is { Length: 6 } && code.All(char.IsAsciiDigit);

    private void CheckDelay()
    {
        if (_store.User.RetryAt > DateTimeOffset.UtcNow) throw new Rejection(429);
    }

    private Rejection Failed()
    {
        var count = Math.Min(12, _store.User.Failures + 1);
        var seconds = count < 5 ? 0 : Math.Min(300, 5 * (1 << (count - 5)));
        _store.Save(_store.User with { Failures = count, RetryAt = DateTimeOffset.UtcNow.AddSeconds(seconds) });
        return new Rejection();
    }

    private Owner PasswordProof(Credentials request)
    {
        CheckDelay();
        var user = _store.User;
        if (user.Password is null || request.Password is not { Length: >= 15 and <= 256 } ||
            request.Email is not { Length: > 0 and <= 254 }) throw new Rejection();
        var proof = _hasher.VerifyHashedPassword(user.Profile, user.Password, request.Password);
        if (proof == PasswordVerificationResult.Failed ||
            !string.Equals(request.Email.Trim(), user.Email, StringComparison.OrdinalIgnoreCase))
            throw Failed();
        return user;
    }

    private Owner ProveTotp(Owner user, string? code)
    {
        var totp = new Totp(Base32Encoding.ToBytes(user.TotpKey));
        if (!Digits(code) || !totp.VerifyTotp(code, out var step, new VerificationWindow(1, 1)) || step <= user.LastStep)
            throw Failed();
        return user with { LastStep = step };
    }

    internal string Authorize(Credentials request, bool claim)
    {
        if (request.Challenge is not { Length: 43 } ||
            request.Challenge.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new Rejection(400);
        var user = _store.User;
        if (claim)
        {
            // Only the already provisioned profile can be claimed, once.
            if (user.Password != null || user.ClaimHash is null || request.Claim is not { Length: 43 } ||
                DateTimeOffset.UtcNow >= user.ClaimExpiry || !Equal(CakeIdentityService.Challenge(request.Claim), user.ClaimHash))
                throw new Rejection();
            CheckDelay();
            if (request.UseEmail || request.Password is not { Length: >= 15 and <= 256 } ||
                string.IsNullOrWhiteSpace(request.Password) || request.DisplayName is not { Length: > 0 and <= 64 } ||
                string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Any(char.IsControl) ||
                request.Email is not { Length: > 0 and <= 254 } || !MailAddress.TryCreate(request.Email, out var address) ||
                address.Address != request.Email || request.Email.Any(char.IsControl))
                throw new Rejection(400);
            user = ProveTotp(user, request.Code);
            var profile = user.Profile with { DisplayName = request.DisplayName.Trim() };
            user = user with
            {
                Profile = profile, Email = request.Email, Password = _hasher.HashPassword(profile, request.Password),
                ClaimHash = null, ClaimExpiry = default
            };
        }
        else
        {
            user = PasswordProof(request);
            if (request.UseEmail)
            {
                if (!user.EmailVerified) throw new Rejection();
                ConsumeMail(request.Code, null);
            }
            else user = ProveTotp(user, request.Code);
        }
        _store.Save(user with { Failures = 0, RetryAt = default });
        _verification = null;
        if (claim && File.Exists(_store.InvitePath)) File.Delete(_store.InvitePath);
        return _identity.AuthorizeAuthenticatedAccount(user.Profile, Client, Callback, request.Challenge);
    }

    internal LoginResponse Exchange(Redeem request)
    {
        if (request.Code is not { Length: 43 } || request.Verifier is not { Length: >= 43 and <= 128 } ||
            request.Device is not { Length: > 0 and <= 80 } || request.Device.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(request.Device)) throw new Rejection(400);
        var issued = _identity.Exchange(request.Code, Client, Callback, request.Verifier, request.Device);
        return new(issued.AccessToken, issued.Session.SessionID, _store.User.Profile.DisplayName,
            issued.Session.ExpiresAt, _store.User.EmailVerified);
    }

    internal CakeSession Authenticate(string token)
    {
        var session = _identity.Authenticate(token);
        if (session.AccountID != _store.User.Profile.AccountID || session.RegisteredClientID != Client) throw new Rejection();
        return session;
    }

    internal object Devices(string token) => _identity.ListSessions(token)
        .Select(s => new { s.SessionID, s.DeviceName, s.CreatedAt, s.ExpiresAt }).ToArray();

    internal void SignOut(string token, Guid? id)
    {
        if (id is { } session) _identity.RevokeSession(token, session);
        else _identity.SignOut(token);
    }

    internal async Task SendMailAsync(Credentials? login, Guid? enrollment, CancellationToken token)
    {
        var user = _store.User;
        if (login is not null)
        {
            user = PasswordProof(login);
            if (!user.EmailVerified || enrollment != null) throw new Rejection();
        }
        else if (enrollment is null || user.EmailVerified) throw new Rejection();
        CheckDelay();
        if (DateTimeOffset.UtcNow < user.NextMail) throw new Rejection(429);
        var source = Path.Combine(_store.Root, "mail.key");
        if (_store.Data.LocalOnly || !File.Exists(source)) throw new Rejection(503);
        var key = (await File.ReadAllTextAsync(source, token)).Trim();
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit)) throw new Rejection(503);
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        _verification = null;
        _store.Save(user with { NextMail = DateTimeOffset.UtcNow.AddSeconds(60) });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://pilot.9to1.uk/internal/verification")
        {
            Content = JsonContent.Create(new { recipient = user.Email, code })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var result = await _mail.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (result.StatusCode != System.Net.HttpStatusCode.NoContent) throw new Rejection(503);
        _verification = new(code, DateTimeOffset.UtcNow.AddMinutes(5), enrollment, 5);
    }

    private void ConsumeMail(string? code, Guid? expectedSession)
    {
        var value = _verification;
        if (value == null || value.Session != expectedSession || value.Until <= DateTimeOffset.UtcNow) throw new Rejection();
        _verification = value.Remaining > 1 ? value with { Remaining = value.Remaining - 1 } : null;
        if (!Digits(code) || !Equal(value.Code, code!)) throw Failed();
        _verification = null;
    }

    internal void EnrolEmail(Guid sessionId, Verification proof)
    {
        CheckDelay();
        ConsumeMail(proof.Code, sessionId);
        _store.Save(_store.User with { EmailVerified = true, Failures = 0, RetryAt = default });
    }

    public void Dispose() => _mail.Dispose();
}
