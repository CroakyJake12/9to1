using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;

namespace Haven.Desktop.ViewModels;

/// <summary>Read-only project and subject selection used by retrieval and code intelligence.</summary>
public interface IChatWorkspaceScope
{
    HavenMode Mode { get; }
    ContainerItemViewModel? SelectedContainer { get; }
}

/// <summary>
/// Represents message bubble view model and keeps its related state and behavior together.
/// </summary>
public sealed class MessageBubbleViewModel : ObservableObject
{
    /// <summary>
    /// Stores content locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private string _content;
    /// <summary>
    /// Stores state locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private string _state;
    /// <summary>
    /// Stores confidence score locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private int? _confidenceScore;
    /// <summary>Explains when an unusually creative temperature materially reduced the estimate.</summary>
    private string _confidenceAdvice = string.Empty;
    /// <summary>
    /// Stores is compacted locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private bool _isCompacted;

    public MessageBubbleViewModel(ChatMessage message, bool showConfidence = true)
    {
        Id = message.Id;
        Role = message.Role;
        _content = message.Content;
        AgentName = message.AgentName;
        ModelName = message.ModelName;
        CreatedAt = message.CreatedAt;
        _state = string.Empty;
        _isCompacted = message.IsCompacted;
        Activities.CollectionChanged += (_, _) => RaisePropertyChanged(nameof(HasActivities));
        if (showConfidence && message.Metadata.TryGetValue("confidence", out var confidence) && confidence.TryGetInt32(out var score))
            _confidenceScore = Math.Clamp(score, 0, 100);
    }

    private MessageBubbleViewModel(Guid id, MessageRole role, string content, string state, string? agentName, string? modelName)
    {
        Id = id; Role = role; _content = content; _state = state; AgentName = agentName; ModelName = modelName; CreatedAt = DateTimeOffset.Now;
        Activities.CollectionChanged += (_, _) => RaisePropertyChanged(nameof(HasActivities));
    }

    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public Guid Id { get; }
    /// <summary>
    /// Gets or updates role, the bindable or domain state represented by this property.
    /// </summary>
    public MessageRole Role { get; }
    /// <summary>
    /// Gets or updates agent name, the bindable or domain state represented by this property.
    /// </summary>
    public string? AgentName { get; }
    /// <summary>
    /// Gets or updates model name, the bindable or domain state represented by this property.
    /// </summary>
    public string? ModelName { get; }
    /// <summary>
    /// Creates d at with the invariants required by its callers.
    /// </summary>
    public DateTimeOffset CreatedAt { get; }
    /// <summary>
    /// Gets or updates role label, the bindable or domain state represented by this property.
    /// </summary>
    public string RoleLabel => Role switch { MessageRole.User => "YOU", MessageRole.Assistant => "HAVEN", MessageRole.Tool => "TOOL", _ => "SYSTEM" };
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public string DisplayName => Role switch { MessageRole.User => "You", MessageRole.Assistant => AgentName ?? "9to1", MessageRole.Tool => "Activity", _ => "9to1" };
    /// <summary>
    /// Gets or updates avatar label, the bindable or domain state represented by this property.
    /// </summary>
    public string AvatarLabel => Role switch { MessageRole.User => "Y", MessageRole.Assistant => "H", MessageRole.Tool => "A", _ => "H" };
    /// <summary>
    /// Gets or updates time label, the bindable or domain state represented by this property.
    /// </summary>
    public string TimeLabel => CreatedAt.LocalDateTime.ToString("t");
    /// <summary>
    /// Gets or updates model label, the bindable or domain state represented by this property.
    /// </summary>
    public string ModelLabel => Role == MessageRole.Assistant && !string.IsNullOrWhiteSpace(ModelName) ? ModelName : string.Empty;
    /// <summary>
    /// Reports whether model label applies to the current state.
    /// </summary>
    public bool HasModelLabel => !string.IsNullOrWhiteSpace(ModelLabel);
    /// <summary>
    /// Gets or updates rendered content, the bindable or domain state represented by this property.
    /// </summary>
    public string RenderedContent => Content;
    /// <summary>
    /// Reports whether state applies to the current state.
    /// </summary>
    public bool HasState => !string.IsNullOrWhiteSpace(State);
    /// <summary>
    /// Gets or updates activities, the bindable or domain state represented by this property.
    /// </summary>
    public ObservableCollection<ToolActivityViewModel> Activities { get; } = [];
    /// <summary>
    /// Reports whether activities applies to the current state.
    /// </summary>
    public bool HasActivities => Activities.Count > 0;
    /// <summary>
    /// Gets or updates confidence score, the bindable or domain state represented by this property.
    /// </summary>
    public int? ConfidenceScore => _confidenceScore;
    /// <summary>
    /// Reports whether confidence applies to the current state.
    /// </summary>
    public bool HasConfidence => _confidenceScore is not null;
    /// <summary>
    /// Gets or updates confidence label, the bindable or domain state represented by this property.
    /// </summary>
    public string ConfidenceLabel => _confidenceScore is null ? string.Empty : $"Confidence {_confidenceScore}%";
    /// <summary>
    /// Gets or updates confidence width, the bindable or domain state represented by this property.
    /// </summary>
    public double ConfidenceWidth => (_confidenceScore ?? 0) * 1.6;
    public string ConfidenceAdvice => _confidenceAdvice;
    public bool HasConfidenceAdvice => !string.IsNullOrWhiteSpace(_confidenceAdvice);
    /// <summary>
    /// Reports whether compacted applies to the current state.
    /// </summary>
    public bool IsCompacted => _isCompacted;
    /// <summary>
    /// Gets or updates content opacity, the bindable or domain state represented by this property.
    /// </summary>
    public double ContentOpacity => IsCompacted ? 0.68 : 1;
    /// <summary>
    /// Gets or updates alignment, the bindable or domain state represented by this property.
    /// </summary>
    public HorizontalAlignment Alignment => Role == MessageRole.User ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
    /// <summary>
    /// Gets or updates max bubble width, the bindable or domain state represented by this property.
    /// </summary>
    public double MaxBubbleWidth => Role == MessageRole.User ? 720 : 10000;
    /// <summary>
    /// Gives user turns an accent-tinted speech bubble while assistant and system
    /// turns continue to use the neutral conversational surface.
    /// </summary>
    public IBrush BubbleBackground => Role == MessageRole.User
        ? new SolidColorBrush(Color.FromArgb(42, 124, 92, 255))
        : new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
    /// <summary>
    /// Uses a tighter lower-right corner for sent messages so their silhouette reads
    /// as a speech bubble without introducing decorative tails that steal space.
    /// </summary>
    public CornerRadius BubbleCornerRadius => Role == MessageRole.User
        ? new CornerRadius(16, 5, 16, 16)
        : new CornerRadius(5, 16, 16, 16);
    public string Content
    {
        get => _content;
        private set
        {
            if (SetProperty(ref _content, value)) RaisePropertyChanged(nameof(RenderedContent));
        }
    }
    public string State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value)) RaisePropertyChanged(nameof(HasState));
        }
    }

    /// <summary>
    /// Performs the streaming step owned by this component.
    /// </summary>
    public static MessageBubbleViewModel Streaming(Guid id, string agent, string model) => new(id, MessageRole.Assistant, string.Empty, "Streaming…", agent, model);
    /// <summary>
    /// Performs the system notice step owned by this component.
    /// </summary>
    public static MessageBubbleViewModel SystemNotice(string content) => new(Guid.NewGuid(), MessageRole.System, content, string.Empty, "Haven", null);
    /// <summary>
    /// Performs the append step owned by this component.
    /// </summary>
    public void Append(string text) => Content += text;
    /// <summary>
    /// Performs the replace content step owned by this component.
    /// </summary>
    public void ReplaceContent(string text) => Content = text;
    /// <summary>
    /// Performs the mark complete step owned by this component.
    /// </summary>
    public void MarkComplete(int? confidence)
    {
        State = string.Empty;
        _confidenceScore = confidence;
        RaisePropertyChanged(nameof(ConfidenceScore));
        RaisePropertyChanged(nameof(HasConfidence));
        RaisePropertyChanged(nameof(ConfidenceLabel));
        RaisePropertyChanged(nameof(ConfidenceWidth));
    }
    public void SetConfidenceAdvice(string advice)
    {
        _confidenceAdvice = advice;
        RaisePropertyChanged(nameof(ConfidenceAdvice));
        RaisePropertyChanged(nameof(HasConfidenceAdvice));
    }
    /// <summary>
    /// Performs the mark compacted step owned by this component.
    /// </summary>
    public void MarkCompacted()
    {
        _isCompacted = true;
        RaisePropertyChanged(nameof(IsCompacted));
        RaisePropertyChanged(nameof(ContentOpacity));
    }
    /// <summary>
    /// Performs the to message step owned by this component.
    /// </summary>
    public ChatMessage ToMessage(Guid conversationId) => new(Id, conversationId, Role, Content, AgentName, ModelName,
        _confidenceScore is null ? null : JsonSerializer.Serialize(new { confidence = _confidenceScore }), CreatedAt, IsCompacted);
    /// <summary>
    /// Performs the mark complete step owned by this component.
    /// </summary>
    public void MarkComplete() => State = string.Empty;
    /// <summary>
    /// Performs the mark stopped step owned by this component.
    /// </summary>
    public void MarkStopped() => State = "Stopped";
    /// <summary>
    /// Performs the mark failed step owned by this component.
    /// </summary>
    public void MarkFailed(string error) => State = $"Failed · {error}";

}

/// <summary>
/// Represents agent item view model and keeps its related state and behavior together.
/// </summary>
public sealed class AgentItemViewModel(AgentDefinition definition)
{
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public Guid Id => definition.Id;
    /// <summary>
    /// Gets or updates name, the bindable or domain state represented by this property.
    /// </summary>
    public string Name => definition.Name;
    /// <summary>
    /// Gets or updates description, the bindable or domain state represented by this property.
    /// </summary>
    public string Description => definition.Description;
    /// <summary>
    /// Gets or updates icon key, the bindable or domain state represented by this property.
    /// </summary>
    public string IconKey => definition.IconKey;
    /// <summary>
    /// Gets or updates instructions, the bindable or domain state represented by this property.
    /// </summary>
    public string Instructions => definition.Instructions;
    /// <summary>
    /// Gets or updates detection rules, the bindable or domain state represented by this property.
    /// </summary>
    public string DetectionRules => definition.DetectionRules;
    /// <summary>
    /// Performs the to string step owned by this component.
    /// </summary>
    public override string ToString() => Name;
}

/// <summary>
/// Represents plugin item view model and keeps its related state and behavior together.
/// </summary>
public sealed class CapabilityItemViewModel(CapabilityPickerDefinition definition, HavenMode mode, bool showAgenticInChat) : ObservableObject
{
    /// <summary>
    /// Stores is active locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private bool _isActive;
    /// <summary>
    /// Stores is runtime available locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private bool _isRuntimeAvailable = true;
    /// <summary>
    /// Stores availability reason locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private string _availabilityReason = string.Empty;
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public Guid Id => definition.Id;
    /// <summary>
    /// Gets or updates name, the bindable or domain state represented by this property.
    /// </summary>
    public string Name => definition.Name;
    /// <summary>
    /// Gets or updates description, the bindable or domain state represented by this property.
    /// </summary>
    public string Description => definition.Description;
    /// <summary>
    /// Gets or updates icon key, the bindable or domain state represented by this property.
    /// </summary>
    public string IconKey => definition.IconKey;
    /// <summary>
    /// Gets or updates instructions, the bindable or domain state represented by this property.
    /// </summary>
    public string Instructions => definition.Instructions;
    /// <summary>
    /// Gets or updates persists, the bindable or domain state represented by this property.
    /// </summary>
    public bool Persists => definition.Persists;
    /// <summary>
    /// Reports whether agentic applies to the current state.
    /// </summary>
    public bool IsAgentic => definition.IsAgentic;
    /// <summary>
    /// Reports whether available in mode applies to the current state.
    /// </summary>
    public bool IsAvailableInMode => CatalogVisibility.IsAllowed(definition.AllowedModesJson, mode);
    /// <summary>
    /// Gets or updates allowed modes label, the bindable or domain state represented by this property.
    /// </summary>
    public string AllowedModesLabel => CatalogVisibility.Label(definition.AllowedModesJson);
    /// <summary>
    /// Reports whether runtime available applies to the current state.
    /// </summary>
    public bool IsRuntimeAvailable => _isRuntimeAvailable;
    /// <summary>
    /// Gets or updates availability reason, the bindable or domain state represented by this property.
    /// </summary>
    public string AvailabilityReason => _availabilityReason;
    /// <summary>
    /// Reports whether visible in picker applies to the current state.
    /// </summary>
    public bool IsVisibleInPicker => IsAvailableInMode && IsRuntimeAvailable && (!definition.IsAgentic || mode is not (HavenMode.Chat or HavenMode.Study) || showAgenticInChat);
    public IReadOnlyList<string> Conflicts
    {
        get
        {
            try { return System.Text.Json.JsonSerializer.Deserialize<string[]>(definition.ConflictsJson) ?? []; }
            catch (System.Text.Json.JsonException) { return []; }
        }
    }
    /// <summary>
    /// Reports whether active applies to the current state.
    /// </summary>
    public bool IsActive { get => _isActive; set { if (SetProperty(ref _isActive, value)) RaisePropertyChanged(nameof(DisplayName)); } }
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public string DisplayName => $"@{Name}";
    /// <summary>
    /// Performs the set runtime availability step owned by this component.
    /// </summary>
    public void SetRuntimeAvailability(bool available, string reason)
    {
        if (_isRuntimeAvailable == available && string.Equals(_availabilityReason, reason, StringComparison.Ordinal)) return;
        _isRuntimeAvailable = available;
        _availabilityReason = reason;
        RaisePropertyChanged(nameof(IsRuntimeAvailable));
        RaisePropertyChanged(nameof(AvailabilityReason));
        RaisePropertyChanged(nameof(IsVisibleInPicker));
    }
}

/// <summary>
/// Represents prompt item view model and keeps its related state and behavior together.
/// </summary>
public sealed class PromptItemViewModel(PromptDefinition definition, HavenMode mode, bool showAgenticInChat) : ObservableObject
{
    /// <summary>
    /// Stores is active locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private bool _isActive;
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public Guid Id => definition.Id;
    /// <summary>
    /// Gets or updates name, the bindable or domain state represented by this property.
    /// </summary>
    public string Name => definition.Name;
    /// <summary>
    /// Gets or updates description, the bindable or domain state represented by this property.
    /// </summary>
    public string Description => definition.Description;
    /// <summary>
    /// Gets or updates icon key, the bindable or domain state represented by this property.
    /// </summary>
    public string IconKey => definition.IconKey;
    /// <summary>
    /// Gets or updates instructions, the bindable or domain state represented by this property.
    /// </summary>
    public string Instructions => definition.Instructions;
    /// <summary>
    /// Gets or updates persists, the bindable or domain state represented by this property.
    /// </summary>
    public bool Persists => definition.Persists;
    /// <summary>
    /// Reports whether agentic applies to the current state.
    /// </summary>
    public bool IsAgentic => definition.IsAgentic;
    /// <summary>
    /// Reports whether available in mode applies to the current state.
    /// </summary>
    public bool IsAvailableInMode => CatalogVisibility.IsAllowed(definition.AllowedModesJson, mode);
    /// <summary>
    /// Gets or updates allowed modes label, the bindable or domain state represented by this property.
    /// </summary>
    public string AllowedModesLabel => CatalogVisibility.Label(definition.AllowedModesJson);
    /// <summary>
    /// Reports whether visible in picker applies to the current state.
    /// </summary>
    public bool IsVisibleInPicker => IsAvailableInMode && (!definition.IsAgentic || mode is not (HavenMode.Chat or HavenMode.Study) || showAgenticInChat);
    /// <summary>
    /// Reports whether active applies to the current state.
    /// </summary>
    public bool IsActive { get => _isActive; set { if (SetProperty(ref _isActive, value)) RaisePropertyChanged(nameof(DisplayName)); } }
    /// <summary>
    /// Gets or updates display name, the bindable or domain state represented by this property.
    /// </summary>
    public string DisplayName => $">{Name}";
}

/// <summary>
/// Represents catalog visibility and keeps its related state and behavior together.
/// </summary>
internal static class CatalogVisibility
{
    /// <summary>
    /// Reports whether allowed applies to the current state.
    /// </summary>
    public static bool IsAllowed(string json, HavenMode mode)
    {
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(json) ?? [];
            return values.Length == 0 || values.Any(value => value.Equals(mode.ToString(), StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return true; }
    }

    /// <summary>
    /// Performs the label step owned by this component.
    /// </summary>
    public static string Label(string json)
    {
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(json) ?? [];
            return values.Length == 0 ? "all modes" : string.Join(" or ", values);
        }
        catch (JsonException) { return "all modes"; }
    }
}

/// <summary>
/// Represents container item view model and keeps its related state and behavior together.
/// </summary>
public sealed class ContainerItemViewModel(ContainerDefinition definition)
{
    /// <summary>
    /// Gets or updates definition, the bindable or domain state represented by this property.
    /// </summary>
    public ContainerDefinition Definition => definition;
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public Guid Id => definition.Id;
    /// <summary>
    /// Gets or updates name, the bindable or domain state represented by this property.
    /// </summary>
    public string Name => definition.Name;
    /// <summary>
    /// Gets or updates root path, the bindable or domain state represented by this property.
    /// </summary>
    public string? RootPath => definition.RootPath;
    /// <summary>
    /// Performs the to string step owned by this component.
    /// </summary>
    public override string ToString() => Name;
}

/// <summary>
/// Represents lesson item view model and keeps its related state and behavior together.
/// </summary>
public sealed class LessonItemViewModel(Lesson lesson)
{
    /// <summary>
    /// Gets or updates definition, the bindable or domain state represented by this property.
    /// </summary>
    public Lesson Definition => lesson;
    /// <summary>
    /// Gets or updates id, the bindable or domain state represented by this property.
    /// </summary>
    public Guid Id => lesson.Id;
    /// <summary>
    /// Gets or updates name, the bindable or domain state represented by this property.
    /// </summary>
    public string Name => lesson.Name;
    /// <summary>
    /// Gets or updates topic group, the bindable or domain state represented by this property.
    /// </summary>
    public string TopicGroup => lesson.TopicGroup;
    /// <summary>
    /// Performs the to string step owned by this component.
    /// </summary>
    public override string ToString() => Name;
}

/// <summary>
/// Represents lesson group view model and keeps its related state and behavior together.
/// </summary>
public sealed class LessonGroupViewModel(string name, IReadOnlyList<LessonItemViewModel> lessons)
{
    /// <summary>
    /// Gets or updates name, the bindable or domain state represented by this property.
    /// </summary>
    public string Name => name;
    /// <summary>
    /// Gets or updates lessons, the bindable or domain state represented by this property.
    /// </summary>
    public IReadOnlyList<LessonItemViewModel> Lessons => lessons;
    /// <summary>
    /// Gets or updates count, the bindable or domain state represented by this property.
    /// </summary>
    public int Count => lessons.Count;
}

/// <summary>
/// Represents tool activity view model and keeps its related state and behavior together.
/// </summary>
public sealed record ToolActivityViewModel(string Title, string Detail, bool Succeeded, string Duration, int LinesAdded = 0, int LinesRemoved = 0)
{
    /// <summary>
    /// Gets or updates change label, the bindable or domain state represented by this property.
    /// </summary>
    public string ChangeLabel => LinesAdded == 0 && LinesRemoved == 0 ? string.Empty : $"+{LinesAdded}/-{LinesRemoved}";
    /// <summary>
    /// Reports whether changes applies to the current state.
    /// </summary>
    public bool HasChanges => LinesAdded != 0 || LinesRemoved != 0;
}

/// <summary>
/// Represents one persisted conversation context row projected for the context card, with a human category label
/// and the removal flag that keeps protected compact summaries out of individual deletion.
/// </summary>
public sealed record ContextEntryViewModel(
    Guid EntryId,
    string Label,
    string CategoryLabel,
    string Preview,
    bool IsRemovable,
    DateTimeOffset CreatedAt)
{
    /// <summary>
    /// Maps a persisted context kind to its human-readable category label; compact summaries are explicitly marked protected.
    /// </summary>
    public static string CategoryLabelFor(ContextEntryKind kind) => kind switch
    {
        ContextEntryKind.Registered => "Registered context",
        ContextEntryKind.CompactSummary => "Compacted summary (protected)",
        ContextEntryKind.Decision => "Decision",
        ContextEntryKind.ErrorPattern => "Error pattern",
        ContextEntryKind.HandoffEvidence => "Handoff evidence",
        _ => "Context"
    };
}

/// <summary>
/// Represents attachment item view model and keeps its related state and behavior together.
/// </summary>
public sealed class AttachmentItemViewModel(string path)
{
    /// <summary>
    /// Gets or updates path, the bindable or domain state represented by this property.
    /// </summary>
    public string Path => path;
    /// <summary>
    /// Gets or updates name, the bindable or domain state represented by this property.
    /// </summary>
    public string Name => System.IO.Path.GetFileName(path);
    /// <summary>
    /// Reports whether image applies to the current state.
    /// </summary>
    public bool IsImage => new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif" }.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Gets or updates kind label, the bindable or domain state represented by this property.
    /// </summary>
    public string KindLabel => IsImage ? "Image" : "File";
}
