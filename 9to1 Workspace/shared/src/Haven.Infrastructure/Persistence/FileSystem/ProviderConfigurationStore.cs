/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Infrastructure/ProviderConfigurationStore.cs, in the Infrastructure layer, where persistence, providers, Windows integration, and external I/O are implemented.
 * What: This file owns ProviderConfigurationStore. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: Platform and persistence details are contained here so higher layers do not acquire external-system coupling.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

/// <summary>
/// Represents provider configuration store and keeps its related state and behavior together.
/// </summary>
public sealed partial class ProviderConfigurationStore : IProviderConfigurationStore, IProviderConfigurationMutations, IProviderCredentialStagingStore, IProviderConnectionLeaseCustody, IDisposable
{
    /// <summary>
    /// Stores maximum providers locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaximumProviders = 64;
    /// <summary>
    /// Stores maximum metadata entries locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaximumMetadataEntries = 64;
    /// <summary>
    /// Stores maximum metadata key length locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaximumMetadataKeyLength = 80;
    /// <summary>
    /// Stores maximum metadata value length locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaximumMetadataValueLength = 4096;
    /// <summary>
    /// Stores maximum display name length locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaximumDisplayNameLength = 120;
    /// <summary>
    /// Stores maximum endpoint length locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaximumEndpointLength = 2048;
    /// <summary>
    /// Stores maximum store bytes locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const long MaximumStoreBytes = 1024L * 1024;
    /// <summary>
    /// Stores json options locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    /// <summary>
    /// Stores secret like terms locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly string[] SecretLikeTerms =
    /// <summary>
    /// Stores path locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
        ["secret", "token", "password", "authorization", "apikey", "credential", "bearer", "accesskey"];
    // Built-in defaults are synthesized on every read. Their configuration identity must stay
    // stable across reads so canonical Task route capture and revalidation compare equal.
    private static readonly DateTimeOffset BuiltInDefaultUpdatedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const string MissingDigest = "absent";
    private const int MaximumCustodyBytes = 4096;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
    private readonly string _path;
    private readonly string _backupPath;
    private readonly string _lockPath;
    private readonly string _custodyPath;
    private readonly string _directory;
    private readonly string _locationBinding;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    // The primary remains the existing JSON array. The custody record contains no provider rows:
    // only its exact metadata digest, durable monotonic generation and pending/committed witness.
    // The permanent lock is never renamed/unlinked and binds that witness to this physical store.
    private sealed record Custody(int Format, Guid StoreId, long Generation, string Digest, bool Pending);
    private sealed record LockIdentity(Guid StoreId, bool RequiresCustody);
    private sealed class LockLease(FileStream stream, LockIdentity identity) : IDisposable
    {
        public FileStream Stream { get; } = stream;
        public LockIdentity Identity { get; set; } = identity;
        public void Dispose() => Stream.Dispose();
    }

    private sealed record State(ProviderConfigurationRevision Revision,
        IReadOnlyList<ProviderConfiguration> Stored, IReadOnlyList<ProviderConfiguration> Defaults)
    {
        public IReadOnlyList<ProviderConfiguration> All()
        {
            var merged = Defaults.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var configuration in Stored) merged[configuration.Id] = configuration;
            return merged.Values.OrderByDescending(item => item.IsLocal)
                .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public ProviderConfigurationSnapshot Snapshot(string id) =>
            new(id, Stored.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? Defaults.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)), Revision);
    }

    public ProviderConfigurationStore(IAppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.DataDirectory));
        _locationBinding = Digest(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? _directory.ToUpperInvariant() : _directory));
        _path = Path.Combine(_directory, "model-providers.json");
        _backupPath = _path + ".bak";
        _lockPath = _path + ".lock";
        _custodyPath = _path + ".custody";
    }

    public async Task<IReadOnlyList<ProviderConfiguration>> GetAllAsync(CancellationToken cancellationToken) =>
        await InStoreAsync((_, current) => Task.FromResult(current.All()), cancellationToken).ConfigureAwait(false);

    public async Task<ProviderConfiguration?> GetAsync(string providerId, CancellationToken cancellationToken) =>
        (await ReadSnapshotAsync(providerId, cancellationToken).ConfigureAwait(false)).Configuration;

    public Task<IReadOnlyList<ProviderConfigurationSnapshot>> ReadAllSnapshotsAsync(CancellationToken cancellationToken) =>
        InStoreAsync((_, current) => Task.FromResult<IReadOnlyList<ProviderConfigurationSnapshot>>(
            current.All().Select(row => new ProviderConfigurationSnapshot(row.Id, row, current.Revision)).ToArray()),
            cancellationToken);

    public Task<ProviderConfigurationSnapshot> ReadSnapshotAsync(string providerId, CancellationToken cancellationToken)
    {
        ValidateIdentifier(providerId, nameof(providerId));
        var id = providerId.ToLowerInvariant();
        return InStoreAsync((_, current) => Task.FromResult(current.Snapshot(id)), cancellationToken);
    }

    // Compatibility writers use the SAME physical transaction and advance the SAME revision.
    // Until their own key/config workflows migrate, their full-row intent remains unconditional;
    // this does not claim concurrent configuration/credential safety or authorise a new writer.
    public async Task UpsertAsync(ProviderConfiguration configuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.PendingCredential is not null) throw PendingRefusal();
        var normalized = Normalize(configuration);
        await InStoreAsync((lease, current) =>
        {
            if (current.Snapshot(normalized.Id).Configuration?.PendingCredential is not null) throw PendingRefusal();
            return SaveRowAsync(lease, current, normalized, cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string providerId, CancellationToken cancellationToken)
    {
        ValidateIdentifier(providerId, nameof(providerId));
        await InStoreAsync(async (lease, current) =>
        {
            if (current.Snapshot(providerId).Configuration?.PendingCredential is not null) throw PendingRefusal();
            var stored = current.Stored.Where(item => !item.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (stored.Length == current.Stored.Count) return current;
            return await CommitAsync(lease, current, stored, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<ProviderConfigurationSnapshot> UpdateRoutingAsync(ProviderConfigurationSnapshot expected,
        ProviderRoutingPolicyPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return CompareAndWriteAsync(expected, actual =>
        {
            var row = actual.Configuration ?? throw new ProviderConfigurationConflictException();
            var metadata = new Dictionary<string, string>(row.Metadata, StringComparer.OrdinalIgnoreCase);
            SetMetadata(metadata, "fallback-chain", patch.FallbackChain);
            SetPrice(metadata, "input-price-per-million", patch.InputPricePerMillion);
            SetPrice(metadata, "output-price-per-million", patch.OutputPricePerMillion);
            SetPrice(metadata, "cached-price-per-million", patch.CachedPricePerMillion);
            SetPrice(metadata, "reasoning-price-per-million", patch.ReasoningPricePerMillion);
            var currency = patch.PricingCurrency?.Trim().ToUpperInvariant() ?? string.Empty;
            if (currency.Length is not (0 or 3) || currency.Any(character => !char.IsLetter(character)))
                throw new ArgumentException("Pricing currency must be a three-letter code such as GBP or USD.");
            SetMetadata(metadata, "pricing-currency", currency);
            return row with { AllowCloudFallback = patch.AllowCloudFallback, Metadata = metadata };
        }, cancellationToken);
    }

    public Task<ProviderConfigurationSnapshot> ConfigureLocalAsync(ProviderConfigurationSnapshot expected,
        LocalProviderConfigurationPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return CompareAndWriteAsync(expected, actual =>
        {
            var id = actual.ProviderId;
            string display;
            if (id == StrataLoopbackModelProvider.ProviderId)
            {
                if (!StrataLoopbackModelProvider.IsAllowedEndpoint(patch.Endpoint))
                    throw new ArgumentException("An explicit literal-loopback /v1 Strata endpoint is required.");
                display = "Strata on this device";
            }
            else if (id == "llama-cpp")
            {
                if (!Uri.TryCreate(patch.Endpoint, UriKind.Absolute, out var target)
                    || target.Scheme is not ("http" or "https") || !target.IsLoopback
                    || !string.IsNullOrEmpty(target.UserInfo) || !string.IsNullOrEmpty(target.Query)
                    || !string.IsNullOrEmpty(target.Fragment))
                    throw new ArgumentException("An explicit loopback logical llama.cpp endpoint is required.");
                display = "Local llama.cpp";
            }
            else throw new InvalidOperationException("This provider has no maintained local metadata command.");

            var row = actual.Configuration;
            if (row is not null && (row.Kind != ModelProviderKind.OpenAICompatible || !row.IsLocal
                || row.Metadata.ContainsKey("connectedProfile")))
                throw new InvalidOperationException("The existing provider is not the exact expected device-local configuration. Its settings were not changed.");
            row ??= new ProviderConfiguration(id, ModelProviderKind.OpenAICompatible, display,
                patch.Endpoint, true, true, false, new Dictionary<string, string>(), BuiltInDefaultUpdatedAt);
            return row with { Endpoint = patch.Endpoint, IsEnabled = true, IsLocal = true, AllowCloudFallback = false };
        }, cancellationToken);
    }

    public Task<ProviderConfigurationSnapshot> CreateIfAbsentAsync(ProviderConfigurationSnapshot expected,
        ProviderConfiguration configuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(expected);
        if (configuration.PendingCredential is not null) throw PendingRefusal();
        var normalized = Normalize(configuration);
        if (!normalized.Id.Equals(expected.ProviderId, StringComparison.Ordinal) || expected.Configuration is not null)
            throw new ProviderConfigurationConflictException();
        // Only the existing bundled-local bootstrap calls this creation port in this tranche.
        // Do not introduce another way to enable arbitrary new cloud connections before the
        // credential and actor-bound mutation owners have migrated.
        if (normalized.Id != "llama-cpp" || normalized.Kind != ModelProviderKind.OpenAICompatible
            || !normalized.IsLocal || normalized.AllowCloudFallback || normalized.Metadata.Count != 0
            || !Uri.TryCreate(normalized.Endpoint, UriKind.Absolute, out var logical) || !logical.IsLoopback)
            throw new InvalidOperationException("Only the maintained device-local llama.cpp bootstrap may create an absent provider through this capability.");
        return CompareAndWriteAsync(expected, actual =>
        {
            if (actual.Configuration is not null) throw new ProviderConfigurationConflictException();
            return normalized;
        }, cancellationToken);
    }

    public Task<ProviderConfigurationSnapshot> BeginDisabledStageAsync(ProviderConfigurationSnapshot expected,
        PendingProviderCredentialBinding binding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return CompareAndWriteAsync(expected, actual =>
        {
            var row = actual.Configuration ?? throw new ProviderConfigurationConflictException();
            // Do not disable a live connection, adopt another/legacy owner, alter an endpoint,
            // create a new provider, or claim a key exists. This is only a pending reference on
            // an already-disabled exact observed remote row.
            var pending = row with { PendingCredential = binding };
            DemandDisabledPending(pending, row.IsLocal);
            return pending;
        }, cancellationToken);
    }

    private static ProviderCredentialStagingConflictException PendingRefusal() =>
        new("The provider has a pending protected slot reference. No existing settings operation may replace, remove or enable it.");

    // Verification is evidence about a protocol, never a grant. Bind the result
    // to the connection that actually answered, including the local server epoch.
    private const string ToolCheckPrefix = "toolcheck.";
    private static string ToolCheckKey(string model) => ToolCheckPrefix + Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(model)));

    private static string ToolCheckIdentity(ProviderConfiguration row, string model, string? runtime) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { row.Id, row.Endpoint,
                row.Metadata.GetValueOrDefault("connectedProfile"), model, runtime })));

    internal static bool HasToolCheck(ProviderConfiguration row, string model, string? runtime = null) =>
        row.IsEnabled && row.PendingCredential is null && row.IsLocal == (runtime is not null) &&
        row.Metadata.GetValueOrDefault(ToolCheckKey(model)) == ToolCheckIdentity(row, model, runtime);

    internal Task<ProviderConfigurationSnapshot> RecordToolCheckAsync(ProviderConfigurationSnapshot original,
        string model, string? runtime, bool supported, CancellationToken token) =>
        CompareAndWriteAsync(original, current =>
        {
            if (current.Configuration is not { IsEnabled: true } row || row.IsLocal != (runtime is not null))
                throw new ProviderConfigurationConflictException();
            var metadata = new Dictionary<string, string>(row.Metadata, StringComparer.OrdinalIgnoreCase);
            var key = ToolCheckKey(model);
            if (supported) metadata[key] = ToolCheckIdentity(row, model, runtime);
            else metadata.Remove(key);
            return row with { Metadata = metadata };
        }, token);

    private Task<ProviderConfigurationSnapshot> CompareAndWriteAsync(ProviderConfigurationSnapshot expected,
        Func<ProviderConfigurationSnapshot, ProviderConfiguration> createPatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ValidateIdentifier(expected.ProviderId, nameof(expected.ProviderId));
        if (expected.ProviderId != expected.ProviderId.ToLowerInvariant()) throw new ProviderConfigurationConflictException();
        return InStoreAsync(async (lease, current) =>
        {
            var actual = current.Snapshot(expected.ProviderId);
            if (current.Revision != expected.Revision || !SameRow(actual.Configuration, expected.Configuration))
                throw new ProviderConfigurationConflictException();
            if (actual.Configuration?.PendingCredential is not null) throw PendingRefusal();
            var requested = Normalize(createPatch(actual));
            if (requested.Id != actual.ProviderId) throw new InvalidOperationException("A provider metadata patch cannot change its identity.");
            var saved = await SaveRowAsync(lease, current, requested, cancellationToken).ConfigureAwait(false);
            return saved.Snapshot(actual.ProviderId);
        }, cancellationToken);
    }

    private static bool SameRow(ProviderConfiguration? left, ProviderConfiguration? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.Id == right.Id && left.Kind == right.Kind && left.DisplayName == right.DisplayName
            && left.Endpoint == right.Endpoint && left.IsEnabled == right.IsEnabled && left.IsLocal == right.IsLocal
            && left.AllowCloudFallback == right.AllowCloudFallback && left.UpdatedAt == right.UpdatedAt
            && left.PendingCredential == right.PendingCredential
            && left.Metadata.Count == right.Metadata.Count
            && left.Metadata.All(pair => right.Metadata.TryGetValue(pair.Key, out var value) && value == pair.Value);
    }

    private static void SetMetadata(IDictionary<string, string> metadata, string key, string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) metadata.Remove(key);
        else metadata[key] = trimmed;
    }

    private static void SetPrice(IDictionary<string, string> metadata, string key, string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) { metadata.Remove(key); return; }
        if (!decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var price) || price < 0)
            throw new ArgumentException("Token prices must be non-negative numbers using a dot for decimals.");
        metadata[key] = price.ToString(CultureInfo.InvariantCulture);
    }

    private Task<State> SaveRowAsync(LockLease lease, State current, ProviderConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var previous = current.Snapshot(configuration.Id).Configuration;
        if ((!configuration.IsEnabled || previous is null || previous.Endpoint != configuration.Endpoint ||
             previous.Metadata.GetValueOrDefault("connectedProfile") != configuration.Metadata.GetValueOrDefault("connectedProfile")) &&
            configuration.Metadata.Keys.Any(key => key.StartsWith(ToolCheckPrefix, StringComparison.OrdinalIgnoreCase)))
            configuration = configuration with { Metadata = configuration.Metadata
                .Where(pair => !pair.Key.StartsWith(ToolCheckPrefix, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase) };
        var stamp = DateTimeOffset.UtcNow;
        if (previous is not null && stamp <= previous.UpdatedAt)
            stamp = previous.UpdatedAt.AddTicks(1);
        var stored = current.Stored.Where(item => item.Id != configuration.Id)
            .Append(configuration with { UpdatedAt = stamp }).OrderBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        if (stored.Length > MaximumProviders)
            throw new InvalidOperationException($"9to1 supports at most {MaximumProviders} provider configurations.");
        return CommitAsync(lease, current, stored, cancellationToken);
    }

    private async Task<T> InStoreAsync<T>(Func<LockLease, State, Task<T>> action, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var lease = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
            var current = await LoadAsync(lease, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return await action(lease, current).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<LockLease> AcquireLockAsync(CancellationToken token)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_directory);
        else Directory.CreateDirectory(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        DemandOrdinaryPath(_directory, directory: true);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            FileStream? stream = null;
            try
            {
                var created = false;
                if (!Exists(_lockPath))
                {
                    try
                    {
                        stream = OpenPrivate(_lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                        created = true;
                    }
                    catch (IOException ex) when (IsContention(ex) || Exists(_lockPath)) { }
                }
                if (stream is null)
                {
                    DemandOrdinaryPath(_lockPath);
                    stream = OpenPrivate(_lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                // The runtime's exclusive share is also the inter-process fence. Prove a separate
                // open is refused; do not treat a non-enforcing filesystem as a lock.
                try
                {
                    using var probe = OpenPrivate(_lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    throw Recovery("The provider configuration filesystem did not enforce its process lock.");
                }
                catch (IOException ex) when (IsContention(ex)) { }

                LockIdentity identity;
                if (created)
                {
                    if (Exists(_custodyPath))
                        throw Recovery("Provider custody exists without its original lock identity.");
                    identity = new(Guid.NewGuid(), false);
                    byte[] header = Encoding.ASCII.GetBytes("L" + identity.StoreId.ToString("N"));
                    stream.Write(header);
                    stream.Flush(true);
                    FlushDirectory();
                }
                else
                {
                    if (stream.Length != 33) throw Recovery("The provider configuration lock identity is incomplete.");
                    var header = new byte[33];
                    stream.ReadExactly(header);
                    if (header[0] != (byte)'L' && header[0] != (byte)'C'
                        || !Guid.TryParseExact(Encoding.ASCII.GetString(header.AsSpan(1)), "N", out var id) || id == Guid.Empty)
                        throw Recovery("The provider configuration lock identity is invalid.");
                    identity = new(id, header[0] == (byte)'C');
                }
                token.ThrowIfCancellationRequested();
                return new LockLease(stream, identity);
            }
            catch (IOException ex) when (IsContention(ex))
            {
                stream?.Dispose();
                if (timer.Elapsed >= LockTimeout)
                    throw new IOException("Provider configuration is busy in another process. No changes were made.", ex);
                await Task.Delay(25, token).ConfigureAwait(false);
            }
            catch { stream?.Dispose(); throw; }
        }
    }

    private async Task<State> LoadAsync(LockLease lease, CancellationToken token)
    {
        var bytes = await ReadBoundedAsync(_path, MaximumStoreBytes, token).ConfigureAwait(false);
        var digest = bytes is null ? MissingDigest : Digest(bytes);
        var custodyBytes = await ReadBoundedAsync(_custodyPath, MaximumCustodyBytes, token).ConfigureAwait(false);
        Custody? custody = null;
        try
        {
            if (custodyBytes is not null)
            {
                using var document = JsonDocument.Parse(custodyBytes);
                DemandUniqueProperties(document.RootElement);
                if (document.RootElement.EnumerateObject().Count() != 5)
                    throw Recovery("The provider configuration custody is incomplete.");
                custody = JsonSerializer.Deserialize<Custody>(custodyBytes, JsonOptions);
                if (custody is null || custody.Format != 1 || custody.StoreId != lease.Identity.StoreId
                    || custody.Generation < 0 || (custody.Generation == 0 && custody.Pending)
                    || (!IsDigest(custody.Digest) && !(custody.Generation == 0 && custody.Digest == MissingDigest)))
                    throw Recovery("Provider configuration custody is invalid.");
                if (!lease.Identity.RequiresCustody || custody.Digest != digest)
                    throw Recovery("The provider configuration does not match the exact recorded commit.");
            }
            else if (lease.Identity.RequiresCustody)
                throw Recovery("Provider configuration custody is missing.");
            else if (bytes is null && (Exists(_backupPath)
                || Directory.EnumerateFileSystemEntries(_directory, "model-providers.json.corrupt-*").Any()
                || Directory.EnumerateFileSystemEntries(_directory, "model-providers.json.tmp-*").Any()
                || Directory.EnumerateFileSystemEntries(_directory, "model-providers.json.custody.tmp-*").Any()))
                throw Recovery("The original provider configuration is missing but older or interrupted recovery material exists.");

            ProviderConfiguration[] stored = bytes is null ? [] : ReadRows(bytes);
            if (stored.Length > MaximumProviders)
                throw Recovery("The provider configuration contains too many rows.");
            stored = stored.Select(Normalize).OrderBy(row => row.Id, StringComparer.OrdinalIgnoreCase).ToArray();
            if (stored.Select(row => row.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != stored.Length)
                throw Recovery("The original provider configuration contains ambiguous duplicate identities.");

            var defaults = BuiltInDefaults();
            if (custody is null)
            {
                // Witness a legitimate legacy array (or genuine initial absence) without changing
                // any original row. Future disappearance of this known primary is not first use.
                token.ThrowIfCancellationRequested();
                DemandHeldLock(lease);
                await DemandPrimaryDigestAsync(digest, token).ConfigureAwait(false);
                RequireCustody(lease);
                custody = new Custody(1, lease.Identity.StoreId, 0, digest, false);
                await WriteCustodyAsync(custody).ConfigureAwait(false);
            }
            // A pending record is never a source of configuration. It can be finalized only after
            // the original primary exists, its exact digest matches the already-prepared commit
            // under the same lock identity, and its rows pass normal validation.
            if (custody is { Pending: true })
            {
                token.ThrowIfCancellationRequested();
                DemandHeldLock(lease);
                await DemandPrimaryDigestAsync(digest, token).ConfigureAwait(false);
                await WriteCustodyAsync(custody with { Pending = false }).ConfigureAwait(false);
            }
            return new State(new(lease.Identity.StoreId, custody?.Generation ?? 0, digest,
                Digest(JsonSerializer.SerializeToUtf8Bytes(defaults, JsonOptions)), _locationBinding), stored, defaults);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidDataException or NotSupportedException
            or NullReferenceException)
        {
            // Never quarantine/move the only original, recover a backup, or fall back to enabled
            // built-in defaults after seeing an invalid existing file.
            throw Recovery("The original provider configuration could not be validated.", ex);
        }
    }

    private static ProviderConfiguration[] ReadRows(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw Recovery("The original provider configuration is not the maintained metadata array.");
        foreach (var row in document.RootElement.EnumerateArray())
        {
            DemandUniqueProperties(row);
            foreach (var property in row.EnumerateObject())
            {
                if (property.Name.Equals("metadata", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind != JsonValueKind.Null)
                    DemandUniqueProperties(property.Value);
                if (property.Name.Equals("pendingCredential", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind != JsonValueKind.Null)
                {
                    DemandUniqueProperties(property.Value);
                    if (property.Value.EnumerateObject().Count() != 3)
                        throw Recovery("A pending provider slot reference has the wrong shape.");
                    foreach (var field in property.Value.EnumerateObject())
                        if (field.Name.Equals("slot", StringComparison.OrdinalIgnoreCase))
                        {
                            DemandUniqueProperties(field.Value);
                            if (field.Value.EnumerateObject().Count() != 2)
                                throw Recovery("An opaque provider slot has the wrong shape.");
                        }
                }
            }
        }
        return JsonSerializer.Deserialize<ProviderConfiguration[]>(bytes, JsonOptions)
            ?? throw Recovery("The original provider configuration is empty.");
    }

    private static void DemandUniqueProperties(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Recovery("A provider configuration or custody record has the wrong shape.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
            if (!keys.Add(property.Name))
                throw Recovery("A provider configuration or custody record contains ambiguous duplicate fields.");
    }

    private async Task<State> CommitAsync(LockLease lease, State current,
        IReadOnlyList<ProviderConfiguration> stored, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(stored, JsonOptions);
        if (bytes.LongLength > MaximumStoreBytes)
            throw new InvalidOperationException("The provider configuration exceeds its safety limit.");
        var generation = checked(current.Revision.Generation + 1);
        var digest = Digest(bytes);
        var next = new Custody(1, lease.Identity.StoreId, generation, digest, true);
        string? temporary = await PrepareAsync(_path, bytes, token).ConfigureAwait(false);
        try
        {
            // Cancellation is observed before the commit fence. Past it this exact transaction
            // must settle or remain explicitly uncertain; never roll back to an older enabled file.
            token.ThrowIfCancellationRequested();
            DemandHeldLock(lease);
            await DemandPrimaryDigestAsync(current.Revision.PrimaryDigest, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!lease.Identity.RequiresCustody) throw Recovery("The provider configuration has no original custody.");
            await WriteCustodyAsync(next).ConfigureAwait(false);
            DemandHeldLock(lease);
            await DemandPrimaryDigestAsync(current.Revision.PrimaryDigest, CancellationToken.None).ConfigureAwait(false);
            ReplaceDurably(temporary, _path);
            temporary = null;
            DemandHeldLock(lease);
            await DemandPrimaryDigestAsync(digest, CancellationToken.None).ConfigureAwait(false);
            await WriteCustodyAsync(next with { Pending = false }).ConfigureAwait(false);
            return new State(new(next.StoreId, generation, digest, current.Revision.DefaultsDigest, _locationBinding), stored, current.Defaults);
        }
        finally { TryDeleteTemporary(temporary); }
    }

    private void RequireCustody(LockLease lease)
    {
        // Set the permanent lock marker before the first witness. Interrupted initialization
        // cannot silently fall back to legacy/default state on later reads.
        lease.Stream.Position = 0;
        lease.Stream.WriteByte((byte)'C');
        lease.Stream.Flush(true);
        FlushDirectory();
        lease.Identity = lease.Identity with { RequiresCustody = true };
    }

    private void DemandHeldLock(LockLease lease)
    {
        // All maintained writers cooperate with this stable lock path. Recheck exclusivity
        // immediately before publication; an absent/replaced/reparse lock is never accepted.
        DemandOrdinaryPath(_lockPath);
        try
        {
            using var probe = OpenPrivate(_lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            throw Recovery("The original provider configuration lock is no longer enforced.");
        }
        catch (IOException ex) when (IsContention(ex)) { }
        lease.Stream.Position = 0;
        var header = new byte[33];
        lease.Stream.ReadExactly(header);
        var expected = (lease.Identity.RequiresCustody ? "C" : "L") + lease.Identity.StoreId.ToString("N");
        if (Encoding.ASCII.GetString(header) != expected)
            throw Recovery("The original provider configuration lock identity changed.");
    }

    private async Task DemandPrimaryDigestAsync(string expected, CancellationToken token)
    {
        // Additional out-of-band change detection, not an alternative to the process lock and
        // not a promise that an older uncooperative binary is safe to share this profile.
        var bytes = await ReadBoundedAsync(_path, MaximumStoreBytes, token).ConfigureAwait(false);
        if ((bytes is null ? MissingDigest : Digest(bytes)) != expected)
            throw Recovery("The original provider configuration changed outside its recorded transaction.");
    }

    private async Task WriteCustodyAsync(Custody custody)
    {
        var temp = await PrepareAsync(_custodyPath, JsonSerializer.SerializeToUtf8Bytes(custody, JsonOptions),
            CancellationToken.None).ConfigureAwait(false);
        try { ReplaceDurably(temp, _custodyPath); }
        finally { TryDeleteTemporary(temp); }
    }

    private async Task<string> PrepareAsync(string target, byte[] bytes, CancellationToken token)
    {
        var temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var stream = OpenPrivate(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(true);
            }
            return temporary;
        }
        catch { TryDeleteTemporary(temporary); throw; }
    }

    private static async Task<byte[]?> ReadBoundedAsync(string path, long maximum, CancellationToken token)
    {
        if (!Exists(path)) return null;
        DemandOrdinaryPath(path);
        var length = new FileInfo(path).Length;
        if (length <= 0 || length > maximum)
            throw Recovery("A provider configuration or custody file has an invalid length.");
        await using var stream = OpenPrivate(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > maximum)
            throw Recovery("A provider configuration or custody file has an invalid length.");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (stream.ReadByte() != -1) throw Recovery("Provider configuration changed during collection.");
        return bytes;
    }

    private static FileStream OpenPrivate(string path, FileMode mode, FileAccess access, FileShare share)
    {
        var options = new FileStreamOptions { Mode = mode, Access = access, Share = share,
            BufferSize = 4096, Options = access == FileAccess.Read ? FileOptions.Asynchronous : FileOptions.Asynchronous | FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows() && mode == FileMode.CreateNew)
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void DemandOrdinaryPath(string path, bool directory = false)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0 || attributes.HasFlag(FileAttributes.Directory) != directory
            || (attributes & FileAttributes.Device) != 0)
            throw Recovery("A provider configuration path is not the expected ordinary file or directory.");
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) &
            (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            throw Recovery("A provider configuration path is writable by another account.");
    }

    private void ReplaceDurably(string temporary, string target)
    {
        if (Exists(target)) DemandOrdinaryPath(target);
        if (OperatingSystem.IsWindows())
        {
            // Same-directory atomic rename with write-through; no copying and no earlier backup.
            if (!MoveFileEx(temporary, target, 1 | 8))
                throw new IOException("Could not publish the provider configuration.", Marshal.GetLastPInvokeError());
        }
        else
        {
            File.Move(temporary, target, overwrite: true);
            FlushDirectory();
        }
    }

    private void FlushDirectory()
    {
        if (OperatingSystem.IsWindows()) return; // MoveFileEx publishes with MOVEFILE_WRITE_THROUGH.
        var fd = OpenDirectory(_directory, 0);
        if (fd < 0) throw new IOException("Could not open provider configuration directory for durable publication.", Marshal.GetLastPInvokeError());
        try
        {
            if (SyncDirectory(fd) != 0)
                throw new IOException("Could not flush provider configuration directory.", Marshal.GetLastPInvokeError());
        }
        finally { _ = CloseDirectory(fd); }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenDirectory(string path, int flags);
    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int SyncDirectory(int fd);
    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int CloseDirectory(int fd);
    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existingPath, string newPath, int flags);

    private static bool IsContention(IOException error)
    {
        var code = error.HResult & 0xffff;
        return OperatingSystem.IsWindows() ? code is 32 or 33
            : OperatingSystem.IsMacOS() ? code == 35
            : (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid()) && code == 11;
    }

    private static void TryDeleteTemporary(string? temporary)
    {
        if (temporary is null) return;
        try { File.Delete(temporary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static bool IsDigest(string? digest) => digest is { Length: 64 } && digest.All(Uri.IsHexDigit);
    private static ProviderConfigurationRecoveryException Recovery(string message, Exception? inner = null) => new(message, inner);

    /// <summary>
    /// Performs the normalize step owned by this component.
    /// </summary>
    private static ProviderConfiguration Normalize(ProviderConfiguration configuration)
    {
        ValidateIdentifier(configuration.Id, nameof(configuration.Id));
        if (!Enum.IsDefined(configuration.Kind))
            throw new ArgumentOutOfRangeException(nameof(configuration.Kind), "The provider kind is not supported.");

        var displayName = configuration.DisplayName?.Trim() ?? string.Empty;
        if (displayName.Length == 0 || displayName.Length > MaximumDisplayNameLength)
            throw new ArgumentException($"Provider display name must contain 1 to {MaximumDisplayNameLength} characters.");

        var endpointText = configuration.Endpoint?.Trim() ?? string.Empty;
        Uri? endpoint = null;
        if (endpointText.Length > 0)
        {
            if (endpointText.Length > MaximumEndpointLength
                || !Uri.TryCreate(endpointText, UriKind.Absolute, out endpoint)
                || endpoint.Scheme is not ("http" or "https")
                || string.IsNullOrWhiteSpace(endpoint.Host))
            {
                throw new ArgumentException("Provider endpoint must be an absolute HTTP or HTTPS URL.");
            }
            if (!string.IsNullOrEmpty(endpoint.UserInfo)
                || !string.IsNullOrEmpty(endpoint.Query)
                || !string.IsNullOrEmpty(endpoint.Fragment))
            {
                throw new ArgumentException(
                    "Provider endpoints cannot contain credentials, query strings, or fragments. Store secrets in Windows Credential Manager.");
            }
            if (endpoint.Scheme == Uri.UriSchemeHttp && !IsLocalNetworkHost(endpoint.Host))
                throw new ArgumentException("Plain HTTP provider endpoints are allowed only for loopback or private-network hosts.");
            endpointText = endpoint.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";
        }

        if (configuration.IsEnabled && configuration.Kind == ModelProviderKind.OpenAICompatible && endpoint is null)
            throw new ArgumentException("An enabled OpenAI-compatible provider requires an endpoint.");

        var metadataSource = configuration.Metadata ?? new Dictionary<string, string>();
        if (metadataSource.Count > MaximumMetadataEntries)
            throw new ArgumentException($"Provider metadata supports at most {MaximumMetadataEntries} entries.");
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in metadataSource)
        {
            var key = pair.Key?.Trim() ?? string.Empty;
            var value = pair.Value ?? string.Empty;
            if (key.Length == 0
                || key.Length > MaximumMetadataKeyLength
                || key.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_' or '.')))
            {
                throw new ArgumentException(
                    $"Provider metadata keys must contain 1 to {MaximumMetadataKeyLength} letters, numbers, dash, underscore, or dot characters.");
            }
            if (value.Length > MaximumMetadataValueLength)
                throw new ArgumentException($"Provider metadata '{key}' exceeds {MaximumMetadataValueLength} characters.");

            var canonicalKey = new string(key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            if (SecretLikeTerms.Any(term => canonicalKey.Contains(term, StringComparison.Ordinal)))
                throw new ArgumentException($"Provider metadata '{key}' looks secret. Store it through IProviderSecretStore instead.");
            if (!metadata.TryAdd(key, value))
                throw new ArgumentException($"Provider metadata contains duplicate key '{key}'.");
        }

        var isLocal = configuration.Kind switch
        {
            ModelProviderKind.Ollama => true,
            ModelProviderKind.OpenAICompatible => configuration.IsLocal
                                                  && endpoint is not null
                                                  && IsLocalNetworkHost(endpoint.Host),
            _ => false
        };

        var normalized = configuration with
        {
            Id = configuration.Id.Trim().ToLowerInvariant(),
            DisplayName = displayName,
            Endpoint = endpointText,
            IsLocal = isLocal,
            Metadata = new ReadOnlyDictionary<string, string>(metadata)
        };
        if (normalized.PendingCredential is not null)
            DemandDisabledPending(normalized, configuration.IsLocal);
        return normalized;
    }

    private static void DemandDisabledPending(ProviderConfiguration configuration, bool declaredLocal)
    {
        var binding = configuration.PendingCredential;
        if (binding is null || binding.OperationId == Guid.Empty
            || binding.Slot is not { } slot || !slot.IsCanonical()
            || slot.ProviderId != configuration.Id
            || configuration.IsEnabled || configuration.IsLocal || declaredLocal || configuration.AllowCloudFallback
            || configuration.Kind is not (ModelProviderKind.OpenAI or ModelProviderKind.OpenAICompatible
                or ModelProviderKind.OpenRouter or ModelProviderKind.Anthropic or ModelProviderKind.Gemini)
            || !configuration.Metadata.TryGetValue("connectedProfile", out var owner)
            || string.IsNullOrWhiteSpace(owner) || owner != binding.OwnerProfileId || owner.Any(char.IsControl)
            || !Uri.TryCreate(configuration.Endpoint, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("http" or "https") || endpoint.Scheme == "http" && !endpoint.IsLoopback)
            // Validation failures while reading persisted original state are recovery refusals,
            // never a partially accepted enabled/default row.
            throw new ArgumentException("A pending credential reference requires the exact already-disabled owned remote provider and endpoint, without cloud fallback.");
    }

    /// <summary>
    /// Reports whether local network host applies to the current state.
    /// </summary>
    private static bool IsLocalNetworkHost(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(host, out var address)) return false;
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal) return true;
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 4)
        {
            return bytes[0] == 10
                   || bytes[0] == 127
                   || bytes[0] == 169 && bytes[1] == 254
                   || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
                   || bytes[0] == 192 && bytes[1] == 168;
        }
        return bytes.Length == 16 && (bytes[0] & 0xFE) == 0xFC;
    }

    /// <summary>
    /// Performs the built in defaults step owned by this component.
    /// </summary>
    private static IReadOnlyList<ProviderConfiguration> BuiltInDefaults()
    {
        var ollamaEndpoint = Environment.GetEnvironmentVariable("OLLAMA_HOST")?.Trim();
        if (string.IsNullOrWhiteSpace(ollamaEndpoint)) ollamaEndpoint = "http://127.0.0.1:11434/";
        var now = BuiltInDefaultUpdatedAt;
        ProviderConfiguration ollama;
        try
        {
            ollama = Normalize(ProviderConfiguration.LocalOllama(ollamaEndpoint) with { UpdatedAt = now });
        }
        catch (ArgumentException)
        {
            ollama = Normalize(ProviderConfiguration.LocalOllama("http://127.0.0.1:11434/") with { UpdatedAt = now });
        }

        return
        [
            ollama,
            Normalize(new("openai", ModelProviderKind.OpenAI, "OpenAI", "https://api.openai.com/v1/", false, false, false, new Dictionary<string, string>(), now)),
            Normalize(new("anthropic", ModelProviderKind.Anthropic, "Anthropic", "https://api.anthropic.com/v1/", false, false, false, new Dictionary<string, string>(), now)),
            Normalize(new("gemini", ModelProviderKind.Gemini, "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/", false, false, false, new Dictionary<string, string>(), now)),
            Normalize(new("openrouter", ModelProviderKind.OpenRouter, "OpenRouter", "https://openrouter.ai/api/v1/", false, false, false, new Dictionary<string, string>(), now)),
            // Disabled until the user stores an entitled key through the secure setup UI;
            // the authorised Go endpoint only, never the pay-per-use Zen base.
            Normalize(new(OpenCodeGoModelProvider.ProviderId, ModelProviderKind.OpenAICompatible, "OpenCode Go", OpenCodeGoModelProvider.DefaultEndpointForConfiguration, false, false, false, new Dictionary<string, string>(), now)),
            Normalize(new(StrataLoopbackModelProvider.ProviderId, ModelProviderKind.OpenAICompatible, "Strata on this device", StrataLoopbackModelProvider.DefaultUrl, false, true, false, new Dictionary<string, string>(), now)),
            // Desktop Dulche socket provider ("dulche-local"): device-local, supervised by
            // 9to1 and addressed over a Unix socket rather than this placeholder loopback URL.
            // The canonical Task route authority requires an enabled local provider admission.
            Normalize(new("dulche-local", ModelProviderKind.OpenAICompatible, "Dulche on this device", "http://127.0.0.1/", true, true, false, new Dictionary<string, string>(), now)),
            Normalize(new("openai-compatible", ModelProviderKind.OpenAICompatible, "OpenAI-compatible", string.Empty, false, false, false, new Dictionary<string, string>(), now))
        ];
    }

    /// <summary>
    /// Validates identifier before it crosses the next trust or persistence boundary.
    /// </summary>
    private static void ValidateIdentifier(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 80
            || value.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_' or '.')))
        {
            throw new ArgumentException(
                "Use a provider identifier containing only letters, numbers, dash, underscore, or dot.",
                parameterName);
        }
    }

    /// <summary>
    /// Performs the throw if disposed step owned by this component.
    /// </summary>
    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

    /// <summary>
    /// Performs the dispose step owned by this component.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        // The store is application-lifetime. Do not dispose the semaphore beneath
        // an in-flight atomic save during coordinated service-provider shutdown.
    }
}
