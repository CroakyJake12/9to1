using System.Net.Http.Json;
using System.Text.Json;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed record TeamsParticipant(string Id, string Name, string Address)
{
    public string Label => string.IsNullOrWhiteSpace(Address) ? Name : $"{Name} <{Address}>";
}

public sealed record TeamsConversation(Guid AccountId, string Id, string Topic, bool Direct,
    IReadOnlyList<TeamsParticipant> Members)
{
    public string Title => string.IsNullOrWhiteSpace(Topic)
        ? string.Join(", ", Members.Select(person => person.Label)) : Topic;
}

public sealed record TeamsPost(string Id, string Author, DateTimeOffset Timestamp, string Body,
    bool Html, bool Edited, IReadOnlyList<string> Attachments, IReadOnlyList<string> Reactions);

public sealed record TeamsTranscript(TeamsConversation Room, IReadOnlyList<TeamsPost> Posts,
    bool HasOlder, bool CanPost);

/// <summary>Existing Microsoft work or school chats only. Neither the calendar
/// grant nor Mail.ReadWrite admits a chat request. No implicit consent flow.</summary>
public sealed class ConnectTeamsProvider(IHttpClientFactory clients,
    IConnectedAccountAccessTokenProvider tokens, IMailService accounts)
    : MailHttpProviderBase(clients, tokens)
{
    private static readonly Uri Root = new("https://graph.microsoft.com/v1.0/chats");
    protected override CalendarProviderKind ProviderKind => CalendarProviderKind.Microsoft;
    protected override IReadOnlyCollection<string> Scopes => ["Chat.Read"];

    public async Task<(IReadOnlyList<TeamsConversation> Rooms, bool More)> ListAsync(
        Guid accountId, CancellationToken token)
    {
        await DemandAccountAsync(accountId, token).ConfigureAwait(false);
        using var response = await SendJsonAsync(accountId, HttpMethod.Get,
            new Uri(Root, "?$expand=members&$top=50&$orderby=lastMessagePreview/createdDateTime%20desc"),
            null, token).ConfigureAwait(false);
        var rooms = response.RootElement.GetProperty("value").EnumerateArray()
            .Where(item => Text(item, "chatType") is "oneOnOne" or "group" or "meeting")
            .Select(item => new TeamsConversation(accountId, Identifier(item), Text(item, "topic"),
                Text(item, "chatType") == "oneOnOne", Members(item.GetProperty("members"))))
            .Where(room => !string.IsNullOrWhiteSpace(room.Title)).DistinctBy(room => room.Id).ToArray();
        return (rooms, response.RootElement.TryGetProperty("@odata.nextLink", out _));
    }

    public async Task<TeamsTranscript> ReadAsync(TeamsConversation room, CancellationToken token)
    {
        var grant = await DemandAccountAsync(room.AccountId, token).ConfigureAwait(false);
        var participants = await ParticipantsAsync(room, token).ConfigureAwait(false);
        using var response = await SendJsonAsync(room.AccountId, HttpMethod.Get,
            Endpoint(room, "messages?$top=50&$orderby=createdDateTime%20desc"), null, token).ConfigureAwait(false);
        var posts = response.RootElement.GetProperty("value").EnumerateArray()
            .Where(item => Text(item, "messageType") == "message" && Text(item, "deletedDateTime").Length == 0)
            .Select(ToPost).DistinctBy(post => post.Id).OrderBy(post => post.Timestamp).ToArray();
        return new(room with { Members = participants }, posts,
            response.RootElement.TryGetProperty("@odata.nextLink", out _),
            grant.Scopes.Contains("ChatMessage.Send") && participants.Count > 0);
    }

    public async Task<string> PostAsync(TeamsConversation reviewed, string text, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text) || reviewed.Members.Count == 0)
            throw new MailProviderException(MailFailureKind.InvalidRequest, "Review the chat and message.");
        await DemandAccountAsync(reviewed.AccountId, token).ConfigureAwait(false);

        // $expand=members is capped. Always re-read the full roster at the send boundary.
        var current = await ParticipantsAsync(reviewed, token).ConfigureAwait(false);
        if (!current.SequenceEqual(reviewed.Members))
            throw new MailProviderException(MailFailureKind.InvalidRequest, "Chat participants changed. Review them again.");

        using var payload = JsonContent.Create(new { body = new { contentType = "text", content = text } });
        try
        {
            using var response = await SendJsonAsync(reviewed.AccountId, HttpMethod.Post,
                Endpoint(reviewed, "messages"), payload, token, additionalScopes: ["ChatMessage.Send"]).ConfigureAwait(false);
            return Identifier(response.RootElement);
        }
        catch (MailProviderException ex) when (ex.FailureKind is MailFailureKind.PermissionDenied
            or MailFailureKind.ReconnectRequired or MailFailureKind.InvalidRequest or MailFailureKind.NotConnected)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Losing the response is not proof that Teams rejected the message.
            throw new MailProviderException(MailFailureKind.SendUnconfirmed,
                "Check the conversation before composing another message.", ex);
        }
    }

    private async Task<ConnectedAccountAccessToken> DemandAccountAsync(Guid id, CancellationToken token)
    {
        if (!(await accounts.GetAccountsAsync(token).ConfigureAwait(false))
            .Any(account => account.AccountId == id && account.Provider == ProviderKind))
            throw new MailProviderException(MailFailureKind.NotConnected, "Select a connected Microsoft account.");
        return await GetTokenAsync(id, token).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<TeamsParticipant>> ParticipantsAsync(TeamsConversation room, CancellationToken token)
    {
        using var response = await SendJsonAsync(room.AccountId, HttpMethod.Get,
            Endpoint(room, "members"), null, token).ConfigureAwait(false);
        if (response.RootElement.TryGetProperty("@odata.nextLink", out _))
            throw new MailProviderException(MailFailureKind.InvalidRequest, "The full membership list is unavailable.");
        return Members(response.RootElement.GetProperty("value"));
    }

    private static Uri Endpoint(TeamsConversation room, string resource)
    {
        if (string.IsNullOrWhiteSpace(room.Id) || room.Id is "." or "..")
            throw new MailProviderException(MailFailureKind.InvalidRequest, "Choose a conversation.");
        return new Uri($"{Root}/{Uri.EscapeDataString(room.Id)}/{resource}");
    }

    private static TeamsParticipant[] Members(JsonElement values) => values.EnumerateArray()
        .Select(item => new TeamsParticipant(Identifier(item), Text(item, "displayName"), Text(item, "email")))
        .OrderBy(person => person.Id, StringComparer.Ordinal).ToArray();

    private static TeamsPost ToPost(JsonElement item)
    {
        var body = item.GetProperty("body");
        var sender = item.TryGetProperty("from", out var from) && from.ValueKind == JsonValueKind.Object
            && from.TryGetProperty("user", out var user) ? Text(user, "displayName") : "";
        return new(Identifier(item), sender.Length == 0 ? "Sender unavailable" : sender,
            item.GetProperty("createdDateTime").GetDateTimeOffset(), Text(body, "content"),
            Text(body, "contentType") == "html", Text(item, "lastEditedDateTime").Length > 0,
            Labels(item, "attachments", "name"), Labels(item, "reactions", "reactionType"));
    }

    private static string[] Labels(JsonElement item, string list, string key) =>
        item.TryGetProperty(list, out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Select(entry => Text(entry, key)).Where(value => value.Length > 0).ToArray()
            : [];

    private static string Identifier(JsonElement item) => Text(item, "id") is { Length: > 0 } id
        ? id : throw new InvalidDataException("Missing Teams identifier.");

    private static string Text(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString() ?? "" : "";
}
