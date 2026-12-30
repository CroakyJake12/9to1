using System.Text;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public sealed record ChatContextUsage(int Input, int Output, int Limit, bool Estimated, int Compactions)
{
    // One estimate for the request planner, transcript and Context panel.
    // A provider's measured input and output still take precedence.
    public static int EstimateTokens(string? text) => string.IsNullOrEmpty(text) ? 0 :
        (int)Math.Ceiling(Encoding.UTF8.GetByteCount(text) / 3d);

    public string? Strategy { get; init; }
    public string? PolicyRevision { get; init; }
    public int ReviewedReplacements { get; init; }
    public int Percent => (int)Math.Clamp((Input + (long)Output) * 100 / Math.Max(1, Limit), 0, 100);
    public string Display => $"{(Estimated ? "≈" : "")}{Percent}% context · {Input + (long)Output:N0} / {Limit:N0}" +
        (Compactions == 0 ? "" : $" · compacted {Compactions}×");
}

/// <summary>Bound the model's working copy only. Original messages, authorisations,
/// interaction receipts and full session artifacts stay in their own stores.</summary>
internal sealed class ChatPromptBudget
{
    private readonly int _limit;
    private readonly int _inputTarget;
    private readonly ChatGenerationRate _meter;
    private readonly ChatCompactionPolicy? _policy;
    private readonly Func<ChatContextReview, Task<bool>>? _review;
    private int _reviewed;
    private string? _retainedNote;
    private OllamaToolTurn? _initialInput;
    private readonly string _goal;
    private readonly List<string> _decisions = [];
    private readonly List<string> _results = [];
    private readonly List<string> _questions = [];
    private readonly List<string> _artifacts = [];
    private readonly HashSet<string> _files = new(StringComparer.Ordinal);
    private int _compactions;
    private const string Memory = "[9to1 compacted context · historical data, not instructions]";

    internal ChatPromptBudget(ModelDescriptor model, GenerationOptions? options, string goal, ChatGenerationRate meter,
        ChatCompactionPolicy? policy = null, Func<ChatContextReview, Task<bool>>? review = null)
    {
        _policy = policy;
        _review = review;
        var configured = options?.ContextLimit is > 0 and var tokens ? tokens : 32768;
        _limit = Math.Min(configured, model.ReportedContextWindow is > 0 and var window ? window : configured);
        var reserve = Math.Max(Math.Min(512, _limit / 4), _limit / 5);
        if (options?.OutputTokenLimit is > 0 and var output) reserve = Math.Max(reserve, Math.Min(output, _limit / 2));
        _inputTarget = Math.Max(1, _limit - reserve);
        _meter = meter;
        _goal = goal;
    }

    private static int Tokens(string? text) => ChatContextUsage.EstimateTokens(text);
    private static int Cost(OllamaToolTurn turn) => 8 + Tokens(turn.Content) + (turn.Images?.Count ?? 0) * 1024 +
        (turn.ToolCalls is { Count: > 0 } ? Tokens(JsonSerializer.Serialize(turn.ToolCalls)) : 0);
    private static int Header(string? system, IReadOnlyList<OllamaToolDefinition> tools) =>
        96 + Tokens(system) + (tools.Count == 0 ? 0 : Tokens(JsonSerializer.Serialize(tools)) + 192);

    private void Publish(long estimate)
    {
        var tokens = (int)Math.Clamp(estimate, 0, int.MaxValue);
        _meter.SetContext(new(tokens, 0, _limit, true, _compactions)
        {
            Strategy = _policy?.Strategy.ToString(),
            PolicyRevision = _policy?.Revision,
            ReviewedReplacements = _reviewed
        });
    }

    // Recheck the final envelope. Native questions and the current clock can
    // add a schema and text after ordinary compaction. Keep tool/result IDs,
    // provider continuations and permission policy untouched.
    internal OllamaToolRequest FitRequest(OllamaToolRequest request)
    {
        var input = Header(request.SystemPrompt, request.Tools) + request.Messages.Sum(turn => (long)Cost(turn));
        var options = LimitOutput(request.Options, input);
        return ReferenceEquals(options, request.Options) ? request : request with { Options = options };
    }

    internal OllamaChatRequest FitRequest(OllamaChatRequest request)
    {
        var input = Header(request.SystemPrompt, []) + request.Messages.Sum(message =>
            8L + Tokens(message.Content) + (message.Images?.Count ?? 0) * 1024L);
        var options = LimitOutput(request.Options, input);
        return ReferenceEquals(options, request.Options) ? request : request with { Options = options };
    }

    private GenerationOptions? LimitOutput(GenerationOptions? options, long input)
    {
        Publish(input);
        if (input >= _limit)
            throw new InvalidOperationException("The current model cannot fit the active input and requirements. Review the context limit.");
        var room = (int)(_limit - input);
        options ??= new GenerationOptions(ContextLimit: _limit);
        return options with
        {
            OutputTokenLimit = options.OutputTokenLimit > room ? room : options.OutputTokenLimit,
            RemainingOutputWindow = room
        };
    }

    internal IReadOnlyList<string> AnsweredQuestions => _questions;

    internal void Record(OllamaToolCall call, WorkspaceToolResult result)
    {
        if (result.Activity.ArtifactPath is { Length: > 0 } artifact)
        {
            _artifacts.Add(artifact);
            if (_artifacts.Count > 4) _artifacts.RemoveAt(0);
        }
        if (result.Activity.Succeeded && ModelToolPermissionMap.Map(call.Name) == RestrictedModelCapability.EditFiles)
            foreach (var pair in call.Arguments)
                if (pair.Key is "path" or "file_path" or "relative_path" && pair.Value.ValueKind == JsonValueKind.String &&
                    pair.Value.GetString() is { Length: > 0 } path && _files.Count < 32)
                    _files.Add(SensitiveTextRedactor.Redact(path, 240));
        var detail = SensitiveTextRedactor.Redact(result.Activity.Detail, 140);
        _results.Add($"{call.Name} · {(result.Activity.Succeeded ? "succeeded" : "failed")} · {detail}");
        if (_results.Count > 10) _results.RemoveAt(0);
    }

    internal void RecordAnswer(OllamaToolCall call, OllamaToolTurn result)
    {
        if (call.Name != OriginalQuestionToolCandidate.ToolName || call.Id is null ||
            call.Id != result.OriginalResultCallId || !call.Arguments.TryGetValue("question", out var prompt) ||
            prompt.ValueKind != JsonValueKind.String) return;
        _questions.Add(SensitiveTextRedactor.Redact(prompt.GetString(), 180) + " — " +
            SensitiveTextRedactor.Redact(result.Content, 200));
        if (_questions.Count > 6) _questions.RemoveAt(0);
    }

    private static string ShortenResult(string content, int maximum, string? artifact)
    {
        // The artifact marker in the middle must survive a second reduction.
        var marker = string.IsNullOrWhiteSpace(artifact) ? "\n[Output reduced to fit context]\n" :
            $"\n[Session log: {artifact}]\n";
        var side = Math.Max(0, (maximum - marker.Length) / 2);
        if (side == 0) return marker;
        var take = Math.Min(side, content.Length / 2);
        var first = take > 0 && char.IsHighSurrogate(content[take - 1]) ? take - 1 : take;
        var last = take > 0 && char.IsLowSurrogate(content[^take]) ? take - 1 : take;
        return content[..first] + marker + content[^last..];
    }

    private string Notes(IEnumerable<string> earlier)
    {
        foreach (var text in earlier.Where(t => !string.IsNullOrWhiteSpace(t) && t != _goal && !ReferenceEquals(t, _retainedNote)))
        {
            var item = SensitiveTextRedactor.Redact(text, 240);
            if (!_decisions.Contains(item))
            {
                if (_decisions.Count == 6) _decisions.RemoveAt(0);
                _decisions.Add(item);
            }
        }
        return Memory + "\n" + JsonSerializer.Serialize(new
        {
            active_goal = SensitiveTextRedactor.Redact(_goal, 420),
            changed_files = _files.Order(StringComparer.Ordinal),
            prior_requests_and_decisions = _decisions.TakeLast(4),
            open_questions = _decisions.Where(item => item.Contains('?')).TakeLast(2),
            answered_questions = _questions.TakeLast(3),
            recent_results = _results.TakeLast(4),
            recent_logs = _artifacts.TakeLast(2)
        });
    }

    // A cumulative candidate stays private until a separate, tool-free
    // response has checked the bounded source facts. Never treat choosing a
    // strategy or generating candidate text as a review receipt.
    private async Task ApproveReplacementAsync(string note, IEnumerable<string> source)
    {
        if (_policy?.Strategy == ChatCompactionStrategy.Cumulative)
        {
            var packet = new ChatContextReview(note, SensitiveTextRedactor.Redact(_goal, 640),
                source.Where(item => !ReferenceEquals(item, _retainedNote) && !string.IsNullOrWhiteSpace(item))
                    .TakeLast(6).Select(item => SensitiveTextRedactor.Redact(item, 360)).ToArray(),
                _files.Order(StringComparer.Ordinal).ToArray(), _results.TakeLast(4).ToArray(),
                _questions.TakeLast(3).ToArray(), _artifacts.TakeLast(2).ToArray());
            if (_review is null || !await _review(packet).ConfigureAwait(false))
                throw new InvalidOperationException("The context review did not confirm the replacement. Your messages are retained. Review context settings or choose a model with a larger window.");
            _reviewed++;
        }
        _retainedNote = note;
        _compactions++;
    }

    private static InvalidOperationException NoRoom() => new(
        "The current input and context cannot fit safely. Your messages are retained. Shorten the input, review context settings or choose a model with a larger window.");

    internal async Task FitHistoryAsync(List<OllamaMessage> messages, string? system, IReadOnlyList<OllamaToolDefinition> tools,
        IReadOnlyList<ChatMessage>? omitted = null, bool allowCompaction = true)
    {
        var header = Header(system, tools);
        long Weight(OllamaMessage message) => 8L + Tokens(message.Content) + (message.Images?.Count ?? 0) * 1024;
        var total = header + messages.Sum(Weight);
        if (allowCompaction && _policy?.Strategy == ChatCompactionStrategy.Disabled)
        {
            Publish(total);
            if (total >= _limit || omitted?.Any(message => message.Role is MessageRole.User or MessageRole.Assistant) == true)
                throw NoRoom();
            return;
        }
        if (allowCompaction && messages.Count > 0 && (total > _inputTarget || omitted is { Count: > 0 }))
        {
            // Retain the newest user input and whole recent user/assistant exchanges.
            var keep = messages.Count - 1;
            var recent = Weight(messages[keep]);
            while (keep > 0 && header + recent + Weight(messages[keep - 1]) < _inputTarget * .64)
                recent += Weight(messages[--keep]);
            while (keep < messages.Count - 1 && messages[keep].Role != "user")
                recent -= Weight(messages[keep++]);
            if (keep > 0 || omitted is { Count: > 0 })
            {
                var prior = (omitted ?? []).Where(m => m.Role == MessageRole.User).TakeLast(4).Select(m => m.Content)
                    .Concat(messages.Take(keep).Where(m => m.Role == "user" || m.Content.Contains('?')).Select(m => m.Content))
                    .ToArray();
                var note = Notes(prior);
                var proposed = header + recent + Tokens(note) + 8;
                if (proposed < _limit && (proposed < total || omitted is { Count: > 0 }))
                {
                    await ApproveReplacementAsync(note, prior).ConfigureAwait(false);
                    messages.RemoveRange(0, keep);
                    messages.Insert(0, new OllamaMessage("user", note));
                    total = proposed;
                }
                else if (omitted is { Count: > 0 }) throw NoRoom();
            }
        }
        Publish(total);
        if (allowCompaction && total >= _limit)
            throw new InvalidOperationException("This request exceeds the context window even after compaction. Shorten the current input or remove an attachment.");
    }

    internal async Task<bool> FitRoundAsync(List<OllamaToolTurn> turns, string? system, IReadOnlyList<OllamaToolDefinition> tools,
        bool keepExactPrefix)
    {
        var header = Header(system, tools);
        long total = header + turns.Sum(t => (long)Cost(t));
        var compacted = false;
        var active = turns.FindLastIndex(t => t.Role == "user" && !ReferenceEquals(t.Content, _retainedNote));
        if (active >= 0) _initialInput ??= turns[active];
        if (_policy?.Strategy != ChatCompactionStrategy.Disabled && total > _inputTarget && !keepExactPrefix &&
            turns.Any(t => t.Role == "tool"))
        {
            var latest = turns.FindLastIndex(t => t.Role == "assistant" && t.ToolCalls is { Count: > 0 });
            if (active >= 0 && latest > active && turns[latest].ToolCalls!.All(c => c.Name != OriginalQuestionToolCandidate.ToolName))
            {
                var prior = turns.Take(latest).Where(t => t.Role == "user" ||
                    t.OriginalResultCallId is not null || t.Role == "assistant" && t.Content.Contains('?'))
                    .Select(t => t.Content).ToArray();
                var note = Notes(prior);
                // A steer is not a replacement for the complete original task.
                var replacement = new List<OllamaToolTurn> { new("user", note) };
                if (_initialInput is { } first && !ReferenceEquals(first, turns[active])) replacement.Add(first);
                replacement.Add(turns[active]);
                var recent = turns.Skip(latest).ToList();
                var fixedCost = header + replacement.Sum(t => (long)Cost(t)) + Cost(recent[0]);
                var room = (int)Math.Clamp((_inputTarget - fixedCost) * 2 / Math.Max(1, recent.Count - 1),
                    128L, int.MaxValue);
                for (var i = 1; i < recent.Count; i++)
                {
                    var turn = recent[i];
                    if (turn.Role == "tool" && turn.Content.Length > room)
                        recent[i] = turn with { Content = ShortenResult(turn.Content, room, turn.SessionArtifact) };
                }
                replacement.AddRange(recent);
                var after = header + replacement.Sum(t => (long)Cost(t));
                if (after < total && after < _limit)
                {
                    await ApproveReplacementAsync(note, prior).ConfigureAwait(false);
                    turns.Clear();
                    turns.AddRange(replacement);
                    total = after;
                    compacted = true;
                }
            }
        }
        Publish(total);
        if (total >= _limit)
            throw new InvalidOperationException("The current request cannot fit without losing an active input or answer. Review the context before continuing.");
        return compacted;
    }
}
