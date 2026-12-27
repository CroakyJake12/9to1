using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using NineToOne.Accounts;
using OtpNet;
using QRCoder;

namespace NineToOne.PersonalAccount;

internal sealed record Owner(CakeProfile Profile, string TotpKey, long LastStep,
    string? ClaimHash, DateTimeOffset ClaimExpiry, string? Email = null, string? Password = null,
    bool EmailVerified = false, int Failures = 0, DateTimeOffset RetryAt = default,
    DateTimeOffset NextMail = default);

internal sealed record Volume(string Mount, string DeviceId, string Folder, string Marker);
internal sealed record AccountData(bool LocalOnly, Volume Storage, Owner User);

// One pre-provisioned account per installation. The public service has neither a
// registration endpoint nor code that can issue an invitation or change the SSD.
internal sealed class AccountStore
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private readonly IDataProtectionProvider _keys;
    private readonly string _state;
    private readonly string _account;
    internal string Root => _state;
    internal AccountData Data { get; private set; }
    internal Owner User => Data.User;
    internal IDataProtector Purpose(string name) => _keys.CreateProtector("personal-account/v1/" + name);

    internal AccountStore(string state, bool newAccount)
    {
        if (!Path.IsPathFullyQualified(state)) throw new ArgumentException("An absolute private directory is required.");
        _state = Path.TrimEndingDirectorySeparator(Path.GetFullPath(state));
        if (!Directory.Exists(state) || new DirectoryInfo(state).LinkTarget != null ||
            (File.GetUnixFileMode(state) & ~(Private | UnixFileMode.UserExecute)) != 0)
            throw new InvalidOperationException("Create an owner-only directory first (0700).");
        _account = Path.Combine(_state, "owner.sealed");
        if (newAccount == File.Exists(_account))
            throw new InvalidOperationException("The account store does not match the requested operation.");
        var keyPath = Path.Combine(state, "keys");
        if (newAccount)
        {
            if (Directory.Exists(keyPath) || File.Exists(InvitePath))
                throw new InvalidOperationException("Choose a fresh account directory.");
            Directory.CreateDirectory(keyPath, Private | UnixFileMode.UserExecute);
        }
        if (!Directory.Exists(keyPath) || new DirectoryInfo(keyPath).LinkTarget != null)
            throw new InvalidDataException("Key storage unavailable.");
        _keys = DataProtectionProvider.Create(new DirectoryInfo(keyPath), b => b.SetApplicationName("9to1.PrivateAccount.V1"));
        Data = newAccount ? null! : Read<AccountData>(_account, "identity");
    }

    internal string InvitePath => Path.Combine(_state, "owner.9to1invite");

    internal void Provision(string? mount, string? device)
    {
        if (Data != null || File.Exists(_account)) throw new InvalidOperationException("Account already exists.");
        var local = mount == null && device == null;
        if (!local && (string.IsNullOrWhiteSpace(mount) || string.IsNullOrWhiteSpace(device)))
            throw new ArgumentException("Both SSD parameters are required.");
        var storage = PrivateVault.Prepare(this, mount ?? _state, device ?? "", local);
        var secret = Base32Encoding.ToString(RandomNumberGenerator.GetBytes(20));
        var claim = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var expires = DateTimeOffset.UtcNow.AddDays(7);
        var profile = new CakeProfile(Guid.NewGuid(), "Personal");
        var owner = new Owner(profile, secret, -1, CakeIdentityService.Challenge(claim), expires);
        var uri = "otpauth://totp/9to1:" + (local ? "Local%20preview" : "Personal") +
            "?issuer=9to1&algorithm=SHA1&digits=6&period=30&secret=" + secret;
        var qr = PngByteQRCodeHelper.GetQRCode(uri, QRCodeGenerator.ECCLevel.M, 5);
        // Transfer this local file out of band to the owner's desktop, never over the public API.
        WritePrivate(InvitePath, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format = "9to1-activation-v1", LocalOnly = local, Claim = claim, Authenticator = secret,
            ExpiresAt = expires, QrPng = qr
        }), false);
        Data = new(local, storage, owner);
        Write(_account, "identity", Data, false);
    }

    internal void Save(Owner owner)
    {
        if (owner.Profile.AccountID != Data.User.Profile.AccountID)
            throw new InvalidOperationException("The owner cannot change.");
        var next = Data with { User = owner };
        Write(_account, "identity", next, true);
        Data = next;
    }

    internal T Read<T>(string path, string purpose) =>
        JsonSerializer.Deserialize<T>(Purpose(purpose).Unprotect(File.ReadAllBytes(path))) ??
            throw new InvalidDataException("Invalid protected record.");

    internal void Write<T>(string path, string purpose, T value, bool replace) =>
        WritePrivate(path, Purpose(purpose).Protect(JsonSerializer.SerializeToUtf8Bytes(value)), replace);

    private static void WritePrivate(string path, byte[] data, bool replace)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".new";
        try
        {
            using (var output = new FileStream(temp, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = Private
            }))
            {
                output.Write(data);
                output.Flush(true);
            }
            File.Move(temp, path, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
