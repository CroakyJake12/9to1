using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Core;
using Microsoft.Extensions.DependencyInjection;
using NineToOne.V10.Contracts;
using NineToOne.V10.Product;
using NineToOne.V10.Support;

namespace Haven.Desktop.Services;

internal sealed record ChatMemoryChoices(bool Enabled = false,
    RememberFrequency Frequency = RememberFrequency.Sometimes, Guid Revision = default);
internal sealed record ChatMemoryRow(ChatMemoryUse Reference, ChatMemoryFact Fact, string Source, bool Corrected);
internal sealed record ChatMemoryView(string Scope, ChatMemoryChoices Choices, IReadOnlyList<ChatMemoryRow> Rows);
internal sealed record ChatMemoryChange(ChatMemoryView Before, ChatMemoryChoices? Choices = null,
    ChatMemoryUse? Entry = null, string? Correction = null);

internal sealed partial class OriginalSpaceRequestPolicySource : IChatSpaceMemorySource
{
    private const string MemoryType = "spaces.chat.preference.v1";
    private const int MaximumMemories = 96;
    private readonly SemaphoreSlim _memoryGate = new(1, 1);

    private sealed record Origin(Guid Conversation, Guid Message, string Digest, DateTimeOffset When);
    private sealed record Preference(string Scope, string KeyId, Origin Origin, ChatMemoryFact Fact, bool Corrected);
    private sealed record Entry(ChatMemoryUse Reference, Preference Data);
    private sealed record MemoryOwner(string Scope, IProviderSecretStore Keys,
        V10FoundationService Foundation, IConversationRepository Chats)
    {
        public string KeyName(string id) => Scope + "." + id;
        public async Task<ChatMemoryChoices> ChoicesAsync(CancellationToken token)
        {
            var data = await Keys.GetAsync(MemoryType, KeyName("settings"), token).ConfigureAwait(false);
            if (data is null) return new();
            if (JsonSerializer.Deserialize<ChatMemoryChoices>(data) is not { } choices ||
                !Enum.IsDefined(choices.Frequency) || choices.Revision == Guid.Empty)
                throw new InvalidDataException("Review local memory preferences.");
            return choices;
        }

        public async Task<bool> CurrentAsync(Origin origin, CancellationToken token)
        {
            if (!PlainChat(await Chats.GetAsync(origin.Conversation, token).ConfigureAwait(false))) return false;
            var messages = await Chats.GetMessagesAsync(origin.Conversation, token).ConfigureAwait(false);
            return messages.Any(row => row.Id == origin.Message && row.ConversationId == origin.Conversation &&
                row.Role == MessageRole.User && Fingerprint(row.Content) == origin.Digest);
        }

        public async Task<byte[]> GetKeyAsync(string id, CancellationToken token)
        {
            var encoded = await Keys.GetAsync(MemoryType, KeyName(id), token).ConfigureAwait(false)
                ?? throw new CryptographicException("The memory key is unavailable.");
            var key = Convert.FromBase64String(encoded);
            if (key.Length == 32) return key;
            CryptographicOperations.ZeroMemory(key);
            throw new CryptographicException("The memory key could not be read.");
        }

        public async Task<IReadOnlyList<Entry>> EntriesAsync(V10Runtime runtime, CancellationToken token)
        {
            var rows = await runtime.Memory.ListOwnedAsync(MemoryType, Scope, runtime.OwnerContext, token).ConfigureAwait(false);
            var results = new List<Entry>();
            foreach (var row in rows.OrderByDescending(r => r.UpdatedAt))
            {
                if (row.Classification != Classification.Private || row.TypeName != MemoryType ||
                    row.Provenance is not { } id || !Guid.TryParseExact(id, "N", out _))
                    throw new InvalidDataException("An unexpected memory needs review.");
                var key = await GetKeyAsync(id, token).ConfigureAwait(false);
                try
                {
                    var value = JsonSerializer.Deserialize<Preference>(VaultCipher.Decrypt(key, row.Content));
                    if (value is null || value.Scope != Scope || value.KeyId != id || value.Fact is null ||
                        value.Origin is null || !ChatMemoryText.Safe(value.Fact.Text))
                        throw new InvalidDataException("An unexpected memory needs review.");
                    results.Add(new(new(row.RecordId, row.Revision), value));
                }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            return results;
        }

        // A new record has its own credential. Neither its history nor a spare
        // copy of the GMP store carries a decryption key or the source prompt.
        public async Task<ChatMemoryUse> SaveAsync(V10Runtime runtime, ChatMemoryFact fact, Origin source,
            Entry? before, bool correction, CancellationToken token)
        {
            var id = before?.Data.KeyId ?? Guid.NewGuid().ToString("N");
            var key = before is null ? RandomNumberGenerator.GetBytes(32) : await GetKeyAsync(id, token).ConfigureAwait(false);
            try
            {
                var packed = VaultCipher.Encrypt(key, JsonSerializer.Serialize(new Preference(Scope, id, source, fact, correction)));
                var ctx = runtime.OwnerContext;
                var service = runtime.Memory;
                if (before is not null)
                {
                    var updated = await service.CorrectAsync(before.Reference.Id, before.Reference.Revision, packed, ctx, token).ConfigureAwait(false);
                    return new(updated.RecordId, updated.Revision);
                }
                await service.RegisterTypeAsync(new(MemoryType, "1", ["preference"], [], "until forgotten"), ctx, token).ConfigureAwait(false);
                if (await Keys.GetAsync(MemoryType, KeyName(id), token).ConfigureAwait(false) is not null)
                    throw new CryptographicException("The new memory key id is already in use.");
                await Keys.SetAsync(MemoryType, KeyName(id), Convert.ToBase64String(key), token).ConfigureAwait(false);
                try
                {
                    var record = await service.WriteAsync(new(MemoryType, MemoryCompartment.Private, packed,
                        ScopeKey: Scope, Provenance: id), ctx, token).ConfigureAwait(false);
                    return new(record.RecordId, record.Revision);
                }
                catch
                {
                    await Keys.DeleteAsync(MemoryType, KeyName(id), CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
    }

    private static bool PlainChat(Conversation? chat) => chat is { Mode: HavenMode.Chat, Kind: ConversationKind.Chat,
        IsTemporary: false, IsArchived: false, ContainerId: null, LessonId: null } && chat.SpaceId == SpaceRegistry.ChatSpaceId;

    private static string Fingerprint(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private MemoryOwner MemoryFor(Authority authority) =>
        new(Fingerprint(JsonSerializer.Serialize(new { authority.Actor.ProfileId, authority.Actor.ActorId,
                authority.Store.StoreId, Space = SpaceRegistry.ChatSpaceId })),
            _services.GetRequiredService<IProviderSecretStore>(),
            _services.GetRequiredService<V10FoundationService>(),
            _services.GetRequiredService<IConversationRepository>());

    internal Task<ChatMemoryView> ManageMemoryAsync(ChatMemoryChange? change, Action<Action> acquire, CancellationToken token) =>
        Run(acquire, async ledger =>
        {
            var owners = ledger.Invoke(CurrentOwners);
            var authority = await ReadAuthorityAsync(owners, ledger, token).ConfigureAwait(false);
            var owner = ledger.Invoke(() => MemoryFor(authority));
            if (change is not null && change.Before.Scope != owner.Scope) throw new UnauthorizedAccessException();
            await _memoryGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var choices = await ledger.AwaitAsync(ledger.Invoke(() => owner.ChoicesAsync(token))).ConfigureAwait(false);
                if (change != null && change.Before.Choices != choices) throw new InvalidOperationException("Memory settings have changed.");
                var runtime = await ledger.AwaitAsync(ledger.Invoke(() => owner.Foundation.GetRuntimeAsync(token))).ConfigureAwait(false);
                var entries = await ledger.AwaitAsync(ledger.Invoke(() => owner.EntriesAsync(runtime, token))).ConfigureAwait(false);
                await DemandAuthorityAsync(owners, authority, ledger, token).ConfigureAwait(false);
                if (change?.Choices is { } updated && Enum.IsDefined(updated.Frequency))
                {
                    choices = updated with { Revision = Guid.NewGuid() };
                    await ledger.AwaitAsync(ledger.Invoke(() => owner.Keys.SetAsync(MemoryType, owner.KeyName("settings"),
                        JsonSerializer.Serialize(choices), token))).ConfigureAwait(false);
                }
                else if (change?.Entry is { } item)
                {
                    var target = entries.Single(r => r.Reference == item);
                    if (change.Correction is { } edit)
                    {
                        if (!ChatMemoryText.Safe(edit)) throw new ArgumentException("Choose a short, non-sensitive preference.");
                        var fact = target.Data.Fact with { Text = edit };
                        await ledger.AwaitAsync(ledger.Invoke(() => owner.SaveAsync(runtime, fact, target.Data.Origin, target, true, token))).ConfigureAwait(false);
                    }
                    else
                    {
                        await ledger.AwaitAsync(ledger.Invoke(() => runtime.Memory.DeleteAsync(item.Id, item.Revision, runtime.OwnerContext, token))).ConfigureAwait(false);
                        await ledger.AwaitAsync(ledger.Invoke(() => owner.Keys.DeleteAsync(MemoryType, owner.KeyName(target.Data.KeyId), CancellationToken.None))).ConfigureAwait(false);
                    }
                    entries = await ledger.AwaitAsync(ledger.Invoke(() => owner.EntriesAsync(runtime, token))).ConfigureAwait(false);
                }

                var rows = new List<ChatMemoryRow>();
                foreach (var entry in entries)
                {
                    var source = entry.Data.Origin;
                    var current = await ledger.AwaitAsync(ledger.Invoke(() => owner.CurrentAsync(source, token))).ConfigureAwait(false);
                    var label = current ? $"Chat · {source.When.ToLocalTime():d MMM yyyy, HH:mm}" : "Original message unavailable · excluded";
                    rows.Add(new(entry.Reference, entry.Data.Fact, label, entry.Data.Corrected));
                }
                await DemandAuthorityAsync(owners, authority, ledger, token).ConfigureAwait(false);
                return new ChatMemoryView(owner.Scope, choices, rows);
            }
            finally { _memoryGate.Release(); }
        });
}
