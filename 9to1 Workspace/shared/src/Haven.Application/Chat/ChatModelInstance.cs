using System.Text.Json.Serialization;
using Haven.Core;

namespace Haven.Application;

/// <summary>A model participant owned by one Chat roster. An identity is independent of
/// the model it runs on and never resolves through the Assistant library.</summary>
public sealed record ChatModelInstance(Guid Id, ModelProviderIdentity Model, string Name,
    string Role, string Instructions, EffortLevel Effort, bool ToolsEnabled)
{
    public const int MaximumCount = ChatSessionService.DefaultMaxConcurrentCollaborativeParticipants;
    private const string Prefix = "chat-model/";

    [JsonIgnore]
    public string ParticipantId => Prefix + Id.ToString("N");
    public static bool IsInstance(string id) => id.StartsWith(Prefix, StringComparison.Ordinal) && !id.Contains(':');

    public ChatModelInstance Validate()
    {
        static bool Field(string? text, int limit) => !string.IsNullOrWhiteSpace(text) && text.Length <= limit &&
            text == text.Trim() && !text.Any(c => char.IsControl(c) ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
        if (Id == Guid.Empty || Model is null || !Field(Model.ProviderId, 256) || !Field(Model.ModelId, 512))
            throw new ArgumentException("Choose an exact model from this chat’s catalogue.");
        if (!Field(Name, 48) || Name.IndexOfAny(['@', ',']) >= 0)
            throw new ArgumentException("Choose a name up to 48 characters without @ or commas.");
        if (!Field(Role, 80))
            throw new ArgumentException("Enter a role up to 80 characters.");
        if (Instructions is null || Instructions.Length > 2048 ||
            Instructions.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) || !Enum.IsDefined(Effort))
            throw new ArgumentException("Choose a response effort and use up to 2,048 characters of instructions.");
        return this;
    }

    public bool Matches(ModelProviderIdentity? identity, string requestName) =>
        identity == Model && requestName == ProviderModelDescriptor.RequestNameFor(Model.ProviderId, Model.ModelId);

    public CollaborativeParticipant AsParticipant(Guid conversationId, IEnumerable<string>? tools = null)
    {
        if (conversationId == Guid.Empty) throw new ArgumentException("Choose a conversation.");
        return CollaborativeParticipant.Create(ParticipantId, Name, Role,
            $"Your role in this chat is {Role}.\n{Instructions}", $"chat:{conversationId:N}:{ParticipantId}",
            ToolsEnabled ? tools : null, ProviderModelDescriptor.RequestNameFor(Model.ProviderId, Model.ModelId),
            responsibility: Role);
    }
}
