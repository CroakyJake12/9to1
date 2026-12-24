using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NineToOne.V10.Contracts;

namespace NineToOne.V10.Support;

/// <summary>Deterministic JSON and hashing helpers shared by V10 foundation persistence and receipts.</summary>
public static class V10Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException($"The stored {typeof(T).Name} document was null.");
}

public static class V10Hashing
{
    public static string Sha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public static string Sha256(ReadOnlySpan<byte> value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();

    public static string Digest(object value) => Sha256(V10Json.Serialize(value));
}

/// <summary>Durable atomic JSON state with a last-known-good backup and explicit quarantine on corruption.</summary>
public sealed class JsonState<T> where T : class, new()
{
    private readonly string _path;
    private readonly string _backupPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private T _value;
    private bool _loaded;
    private string? _loadedFileStamp;

    public JsonState(string rootDirectory, string name)
    {
        V10Guard.Required(rootDirectory, nameof(rootDirectory));
        V10Guard.Required(name, nameof(name));
        Directory.CreateDirectory(rootDirectory);
        _path = System.IO.Path.Combine(rootDirectory, name + ".json");
        _backupPath = _path + ".bak";
        _value = new T();
    }

    public string FilePath => _path;
    public string BackupPath => _backupPath;

    public async Task<TResult> ReadAsync<TResult>(Func<T, TResult> reader, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoaded();
            return reader(_value);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TResult> MutateAsync<TResult>(Func<T, TResult> mutator, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoaded();
            var snapshot = V10Json.Serialize(_value);
            try
            {
                var result = mutator(_value);
                Persist();
                return result;
            }
            catch
            {
                _value = V10Json.Deserialize<T>(snapshot);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task MutateAsync(Action<T> mutator, CancellationToken ct = default) =>
        MutateAsync<bool>(state => { mutator(state); return true; }, ct);

    public async Task<bool> QuarantineIfCorruptAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
            {
                return false;
            }

            try
            {
                var text = File.ReadAllText(_path);
                _ = V10Json.Deserialize<T>(text);
                return false;
            }
            catch (JsonException)
            {
                Quarantine();
                return true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string? FileStamp(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var info = new FileInfo(path);
        return $"{info.LastWriteTimeUtc.Ticks}:{info.Length}";
    }

    private void EnsureLoaded()
    {
        var currentStamp = FileStamp(_path);
        if (_loaded)
        {
            // A separate canonical owner process (for example the V10 maintenance CLI)
            // may have committed state while this runtime was open. Refresh before the
            // next read so same-session policy decisions use the current committed store.
            if (currentStamp is not null && _loadedFileStamp is not null &&
                !string.Equals(currentStamp, _loadedFileStamp, StringComparison.Ordinal))
            {
                LoadFromDisk();
            }
            return;
        }

        _loaded = true;
        LoadFromDisk();
    }

    private void LoadFromDisk()
    {
        _loadedFileStamp = null;
        if (File.Exists(_path))
        {
            try
            {
                _value = V10Json.Deserialize<T>(File.ReadAllText(_path));
                _loadedFileStamp = FileStamp(_path);
                return;
            }
            catch (JsonException)
            {
                Quarantine();
            }
        }

        if (File.Exists(_backupPath))
        {
            try
            {
                _value = V10Json.Deserialize<T>(File.ReadAllText(_backupPath));
                Persist();
                return;
            }
            catch (JsonException)
            {
                QuarantineFile(_backupPath);
            }
        }

        _value = new T();
    }

    private void Quarantine() => QuarantineFile(_path);

    private static void QuarantineFile(string file)
    {
        if (!File.Exists(file))
        {
            return;
        }

        var target = $"{file}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}";
        File.Move(file, target, true);
    }

    private void Persist()
    {
        var json = V10Json.Serialize(_value);
        var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        if (File.Exists(_path))
        {
            File.Copy(_path, _backupPath, true);
        }

        File.Move(temp, _path, true);
        _loadedFileStamp = FileStamp(_path);
    }
}

/// <summary>Authenticated encryption for vault material. Key custody stays with the caller's protected store.</summary>
public static class VaultCipher
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static string Encrypt(byte[] key, string plaintext)
    {
        if (key.Length < 32)
        {
            throw new ArgumentException("The vault key must contain at least 32 bytes.", nameof(key));
        }

        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];
        using var aes = new AesGcm(key.AsSpan(0, 32), TagSize);
        aes.Encrypt(nonce, plain, cipher, tag);
        Array.Clear(plain);
        var packed = new byte[NonceSize + TagSize + cipher.Length];
        Buffer.BlockCopy(nonce, 0, packed, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, packed, NonceSize, TagSize);
        Buffer.BlockCopy(cipher, 0, packed, NonceSize + TagSize, cipher.Length);
        return Convert.ToBase64String(packed);
    }

    public static string Decrypt(byte[] key, string packed)
    {
        if (key.Length < 32)
        {
            throw new ArgumentException("The vault key must contain at least 32 bytes.", nameof(key));
        }

        var bytes = Convert.FromBase64String(packed);
        if (bytes.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("The vault record is truncated.");
        }

        var nonce = bytes.AsSpan(0, NonceSize);
        var tag = bytes.AsSpan(NonceSize, TagSize);
        var cipher = bytes.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key.AsSpan(0, 32), TagSize);
        aes.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }
}

/// <summary>HMAC-SHA256 package signer/verifier used for signed extension and update packages.</summary>
public sealed class HmacSignatureService : ISignatureVerifier
{
    private readonly byte[] _key;

    public HmacSignatureService(byte[] key)
    {
        if (key.Length < 32)
        {
            throw new ArgumentException("The signing key must contain at least 32 bytes.", nameof(key));
        }

        _key = key;
    }

    public string Sign(string payload) => Convert.ToBase64String(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload)));

    public Task<bool> VerifyAsync(string payload, string signature, string signer, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        byte[] provided;
        try
        {
            provided = Convert.FromBase64String(signature);
        }
        catch (FormatException)
        {
            return Task.FromResult(false);
        }

        var expected = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload));
        return Task.FromResult(CryptographicOperations.FixedTimeEquals(provided, expected));
    }
}

/// <summary>UTC clock used by foundation services; tests may substitute an alternate fixed clock.</summary>
public interface IV10Clock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemV10Clock : IV10Clock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
