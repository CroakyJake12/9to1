using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Cards.CUI;

/// <summary>The host's canonical Files/permission owner supplies an authorised, current set.
/// Returning a set here does not mean that it has been modified or saved.</summary>
public interface ICardCuiSetSource
{
    Task<CardSet?> OpenCurrentAsync(CancellationToken cancellationToken);
}

/// <summary>Use the maintained Shared Productivity Engine. No plain-text fallback
/// may silently overwrite graphs, media, ink, typography or unknown content.</summary>
public interface ICardCuiRichEditor
{
    bool CanEditSide(CardSide side) => true;
    Task<CardSide?> EditProposedAsync(Guid setId, Guid cardId, bool front, CardSide current,
        string proposedText, CancellationToken cancellationToken) =>
        EditAsync(setId, cardId, front, current with { SearchText = proposedText }, cancellationToken);

    Task<CardSide?> EditAsync(Guid setId, Guid cardId, bool front, CardSide current,
        CancellationToken cancellationToken);
}

/// <summary>Must persist personal review evidence through the current caller's
/// canonical review owner; Study linking must use its existing policy. The
/// expected revision comes from the revealed card, never a refreshed read.</summary>
public interface ICardCuiReviewOwner
{
    Task<CardReviewWriteReceipt> RateCurrentAsync(Guid setId, Guid cardId,
        int expectedCardRevision, CardReviewRating rating, CancellationToken cancellationToken);

    bool HasPendingReview => false;

    Task<CardReviewWriteReceipt> CheckPendingAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new CardReviewWriteReceipt(false, "ReviewNotPending"));
}

public sealed record CardReviewWriteReceipt(
    bool Committed, string Code,
    CardStudyEvidenceState StudyState = CardStudyEvidenceState.StudyNotConfirmed)
{
    public CardReviewRating? Rating { get; init; }
    public DateTimeOffset? ReviewedAt { get; init; }
}

/// <summary>Personal review history seam (f.iv.6): read this learner's
/// retained reviews and correct one by superseding it with a newer record
/// (latest-per-card wins in CardReviewQueries). Host supplies the owner;
/// without it history/undo stay honestly unavailable.</summary>
public interface ICardCuiReviewHistory
{
    Task<IReadOnlyList<CardReviewRecord>> ReadAsync(Guid setId, CancellationToken cancellationToken);
    Task<CardReviewWriteReceipt> CorrectObservedAsync(CardReviewRecord observed, CardReviewRating rating, CancellationToken token) =>
        Task.FromResult(new CardReviewWriteReceipt(false, "RevisionConflict"));
    Task<CardReviewWriteReceipt> CorrectAsync(Guid setId, Guid cardId, CardReviewRating rating, CancellationToken cancellationToken);
}

/// <summary>Actual native UI owner must show a destructive impact preview and
/// collect user approval; permission is checked separately by the canonical
/// Home admission owner at dispatch and commit.</summary>
public interface ICardCuiDeleteReviewer
{
    Task<bool> ApproveAsync(CardDeletePreview preview, CancellationToken cancellationToken);
}

/// <summary>Creates both real structured sides with the existing shared editor.
/// A cancelled draft must not create an empty card or a saved artifact.</summary>
public interface ICardCuiCardCreator
{
    Task<CardDraft?> CreateAsync(Guid setId, CancellationToken cancellationToken);
}

/// <summary>One Study topic choice for the card-properties inspector
/// (f.vi.1). The Study host owns the catalogue; Cards never invents topics.</summary>
public sealed record CardTopicOption(string TopicId, string? SubjectId, string Label);

/// <summary>Study topic catalogue seam. Null in a host means the topic
/// chooser is honestly unavailable there; clearing an override still works.</summary>
public interface ICardCuiTopicCatalogue
{
    Task<IReadOnlyList<CardTopicOption>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>The Home preferences owner stores authorised per-user Cards settings.
/// This adapter MUST bind settings to the current authenticated principal and
/// canonical SetID rather than accepting an arbitrary caller-supplied identity.</summary>
public interface ICardCuiPreferencesOwner
{
    Task<CardViewPreferences?> ReadCurrentAsync(Guid setId, CancellationToken cancellationToken);
    Task<CardPreferencesWriteReceipt> SaveCurrentAsync(Guid setId,
        CardViewPreferences preferences, CancellationToken cancellationToken);
}

public sealed record CardPreferencesWriteReceipt(bool Committed, string Code);

/// <summary>
/// CUI action and binding context. The scene always reflects an observed saved
/// set and refuses to announce a write until the canonical owner acknowledges.
/// Native/app catalogue setup and real CUI rendering remain separate host work.
/// </summary>
public sealed class CardCuiWorkspace(
    ICardCuiSetSource sets,
    CardMutationGateway mutations,
    ICardCuiRichEditor? richEditor = null,
    ICardCuiReviewOwner? reviews = null,
    ICardCuiPreferencesOwner? preferences = null,
    ICardCuiCardCreator? creator = null,
    ICardCuiDeleteReviewer? deletion = null,
    ICardCuiReviewHistory? history = null,
    ICardCuiTopicCatalogue? topics = null, DecksScheduleSource? schedule = null)
    : ICuiWritableBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
{
    private readonly SemaphoreSlim _operations = new(1, 1);
    private CardSet? _set;
    private readonly CardNavigationSession _navigation = new();
    private bool _busy;
    private int _recoveryOffset;
    private int _selectedRecoveryIndex;
    private const int RecoveryPageSize = 25;
    private string _status = "Open a study set";
    private List<Guid> _reviewOrder = [];
    private int _reviewPosition = -1;
    private int _reviewRatedCount;
    private bool _reviewActive;
    private readonly HashSet<Guid> _rated = [];
    private Guid? _pendingCard;
    public CardSide? CurrentSide => _navigation.FrontVisible ? Selected?.Front : Selected?.Back;
    private bool _compact, _railOpen;
    public void SetCompact(bool compact)
    {
        if (_compact == compact) return;
        _compact = compact;
        _railOpen = false;
        Changed();
    }

    public bool IsEditing => _navigation.Mode == CardInteractionMode.Edit;
    public bool IsBusy => _busy;
    public Guid? SetId => _set?.SetId;
    private (Guid CardId, CardReviewRating Rating, DateTimeOffset? At)? _lastRated;
    private string _reviewOrderMode = "Set order";
    private IReadOnlyList<CardReviewRecord> _historyRecords = [];
    private readonly HashSet<Guid> _bulkSelected = [];
    private int _bulkBackgroundIndex;
    private string _bulkSide = "Both";
    private List<(Guid CardId, CardSide Front, CardSide Back)>? _bulkUndo;
    private string _bulkText = string.Empty;
    private string _bulkTextMode = "Replace";
    private int _selectedHistoryIndex = -1;

    // Bulk-create draft (f.vii.5): reviewable Front/Back rows retained across
    // failed attempts. The operation identity is stable for an unchanged
    // draft so a retry reconciles instead of duplicating confirmed cards.
    private sealed class BulkCreateDraftRow
    {
        public required string Front { get; init; }
        public required string Back { get; init; }
        public string? Note { get; init; }
        public string State { get; set; } = "New";
        public Guid? CardId { get; set; }
    }
    private readonly List<BulkCreateDraftRow> _bulkCreateRows = [];
    private string _bulkCreatePaste = string.Empty;
    private string _bulkCreateFront = string.Empty;
    private string _bulkCreateBack = string.Empty;
    private int _selectedBulkCreateRowIndex = -1;
    // Card-properties inspector (f.vi.1): topic link + this-side background.
    // Undo slots store the card identity because a commit reload resets the
    // navigation selection; undo reapplies the previous authored values.
    private IReadOnlyList<CardTopicOption> _topicOptions = [];
    private int _selectedTopicIndex = -1;
    private (Guid CardId, string? SubjectId, string? TopicId)? _topicUndo;
    private (Guid CardId, bool Front, string? Color)? _backgroundUndo;
    private int _inspectorBackgroundIndex;
    private bool _bulkCreateIncludeValid;
    private string? _bulkCreateOperationId;
    private string? _bulkCreateOperationSignature;
    private string? _bulkCreatePreviewSignature;
    private int _bulkCreateExcludedEmpty;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Func<CancellationToken, Task>? BackRequested;
    public string SetTitle => _set?.Title ?? "Decks";
    public string Status => _status;
    private string _titleDraft = "";
    private bool CanReorder => IsEditing && _navigation.Preferences.Grouping == CardGroupingKind.Set &&
        string.IsNullOrWhiteSpace(_navigation.SearchText) && Selected is not null;
    public string SearchText => _navigation.SearchText;
    public string ModeLabel => IsEditing ? "View" : "Edit";
    public string OrientationLabel => _navigation.Preferences.Navigation == CardNavigationDirection.Vertical
        ? "Navigation: vertical" : "Navigation: horizontal";
    public bool CanChangeOrientation => !_busy && _set is not null;
    public string GroupModeLabel => _navigation.Preferences.Grouping switch
    {
        CardGroupingKind.Subject => "Grouping: subject",
        CardGroupingKind.Topic => "Grouping: topic",
        _ => "Grouping: set",
    };
    public IReadOnlyList<string> GroupNames => _navigation.GroupNames;
    public int SelectedGroupIndex => GroupNames.ToList().FindIndex(name =>
        string.Equals(name, _navigation.SelectedGroup, StringComparison.Ordinal));
    public bool CanGroup => !_busy && _set is not null;
    public bool CanSelectGroup => CanGroup && _navigation.Preferences.Grouping != CardGroupingKind.Set && GroupNames.Count > 0;
    public string SideLabel => _navigation.FrontVisible ? "Front" : "Back";
    public bool CanOpen => !_busy && reviews?.HasPendingReview != true;
    public bool CanChangeMode => !_busy && _set is not null;
    public bool CanFlip => !_busy && _navigation.Current is not null;
    public bool CanEdit => !_busy && _navigation.Mode == CardInteractionMode.Edit
        && CurrentSide is { } side && richEditor?.CanEditSide(side) == true;
    public bool CanCreate => !_busy && _navigation.Mode == CardInteractionMode.Edit
        && _set is not null && creator is not null;
    public bool CanDuplicate => !_busy && _navigation.Mode == CardInteractionMode.Edit
        && _navigation.Current is not null;
    public bool CanDelete => !_busy && _navigation.Mode == CardInteractionMode.Edit
        && _navigation.Current is not null && deletion is not null;
    // A recovery picker is read-only; actual restoration still uses the same
    // authorised mutation gateway and observed canonical commit receipt.
    private CardRecoveryPage? RecoveryPage => _set is null ? null
        : CardRecoveryQueries.GetPage(_set, _recoveryOffset, RecoveryPageSize);
    public IReadOnlyList<string> RecoveryNames => RecoveryPage?.Items.Select(item =>
        $"{item.OriginalMembershipPosition + 1}: {item.FrontPreview}").ToArray() ?? [];
    public int SelectedRecoveryIndex => _selectedRecoveryIndex < RecoveryNames.Count
        ? _selectedRecoveryIndex : -1;
    public bool CanRestore => !_busy && _navigation.Mode == CardInteractionMode.Edit
        && RecoveryPage is { Items.Count: > 0 } && SelectedRecoveryIndex >= 0;
    public bool CanNextRecoveryPage => !_busy && RecoveryPage?.HasMore == true;
    public bool CanPreviousRecoveryPage => !_busy && _set is not null && _recoveryOffset > 0;
    public string RecoveryPosition => RecoveryPage is { } page
        ? $"Deleted cards {page.Offset + (page.Items.Count > 0 ? 1 : 0)}–{page.Offset + page.Items.Count}"
        : "No deleted cards";
    public bool CanRate => !_busy && reviews is not null
        && (!_reviewActive || Selected is { } selected && _reviewOrder.Contains(selected.CardId) && !_rated.Contains(selected.CardId))
        && !reviews.HasPendingReview && _navigation.Mode == CardInteractionMode.View
        && _navigation.HasRevealedCurrentBack;
    public bool CanCheckReview => !_busy && reviews?.HasPendingReview == true;
    public string ReviewOrderMode => _reviewOrderMode;
    public IReadOnlyList<string> ReviewOrderModes => schedule is null ? ["Set order", "Shuffle"] : ["Set order", "Shuffle", "Due for review"];
    public int SelectedReviewOrderIndex => ReviewOrderModes.ToList().IndexOf(_reviewOrderMode);
    public string ReviewSessionLabel => !_reviewActive
        ? "No review session. Prepare one to capture card scope and order."
        : _reviewPosition >= _reviewOrder.Count
            ? $"Session complete: {_reviewRatedCount} rated"
            : $"Session: {_reviewRatedCount} rated \u00b7 card {_reviewPosition + 1} of {_reviewOrder.Count}";
    public bool CanPrepareReview => !_busy && !IsEditing && reviews?.HasPendingReview != true && _set is not null && reviews is not null && _navigation.Count > 0;
    public bool CanUndoRating => !_busy && _lastRated is not null && history is not null;
    public bool CanShowHistory => !_busy && _set is not null && history is not null;
    public IReadOnlyList<string> HistoryLabels => _historyRecords.Select(record =>
        $"{Truncate(_set?.Cards.FirstOrDefault(item => item.CardId == record.CardId)?.Front.SearchText ?? "Removed card")} · {record.Rating} \u00b7 {record.ReviewedAt:yyyy-MM-dd HH:mm} \u00b7 rev {record.ReviewedCardRevision}").ToArray();
    public int SelectedHistoryIndex => _selectedHistoryIndex >= 0 && _selectedHistoryIndex < _historyRecords.Count
        ? _selectedHistoryIndex : -1;
    public bool CanCorrectHistory => !_busy && history is not null && SelectedHistoryIndex >= 0
        && _historyRecords[SelectedHistoryIndex] is { ReviewedCardRevision: not null } selected
        && _set?.Cards.Any(card => !card.IsDeleted && card.CardId == selected.CardId && card.Revision == selected.ReviewedCardRevision) == true
        && !_historyRecords.Take(SelectedHistoryIndex).Any(item => item.CardId == selected.CardId);
    // f.vii.1 bulk operations act on the rail multi-selection. Background is
    // a side-level authored property, so it can be previewed/applied through
    // the gateway without touching structured Document content.
    public static readonly IReadOnlyList<(string Name, string Color)> BulkBackgrounds =
        [("Warm paper", "#F7EFE3"), ("Sage", "#DCE8D8"), ("Lavender", "#E6E0F2"), ("White", "#FFFFFF")];
    public IReadOnlyList<string> BulkBackgroundNames => BulkBackgrounds.Select(item => item.Name).ToArray();
    public int SelectedBulkBackgroundIndex { get => _bulkBackgroundIndex; private set => _bulkBackgroundIndex = value; }
    public IReadOnlyList<string> BulkSideNames => ["Front", "Back", "Both"];
    public int SelectedBulkSideIndex => _bulkSide == "Front" ? 0 : _bulkSide == "Back" ? 1 : 2;
    public string BulkSelectionLabel => _bulkSelected.Count == 0
        ? "No cards selected for bulk edit" : $"{_bulkSelected.Count} card(s) selected for bulk edit";
    public bool CanToggleBulkSelect => !_busy && _navigation.Mode == CardInteractionMode.Edit && _navigation.Current is not null;
    public bool CanBulkApply => !_busy && _navigation.Mode == CardInteractionMode.Edit
        && _set is not null && _bulkSelected.Count > 0;
    public bool CanUndoBulk => !_busy && _navigation.Mode == CardInteractionMode.Edit && _bulkUndo is { Count: > 0 };
    public string BulkText { get => _bulkText; private set => _bulkText = value; }
    public IReadOnlyList<string> BulkTextModes => ["Replace", "Append"];
    public int SelectedBulkTextModeIndex => _bulkTextMode == "Append" ? 1 : 0;
    public bool CanBulkText => !_busy && _navigation.Mode == CardInteractionMode.Edit && _set is not null
        && _bulkSelected.Count > 0 && richEditor is not null && !string.IsNullOrWhiteSpace(_bulkText);
    public string BulkCreatePaste { get => _bulkCreatePaste; private set => _bulkCreatePaste = value; }
    public string BulkCreateFront { get => _bulkCreateFront; private set => _bulkCreateFront = value; }
    public string BulkCreateBack { get => _bulkCreateBack; private set => _bulkCreateBack = value; }
    public IReadOnlyList<string> BulkCreateRowLabels => _bulkCreateRows.Select((row, index) =>
        $"{index + 1}. \u201c{Truncate(row.Front)}\u201d / \u201c{Truncate(row.Back)}\u201d \u2014 {row.State}").ToArray();
    public int SelectedBulkCreateRowIndex { get => _selectedBulkCreateRowIndex; private set => _selectedBulkCreateRowIndex = value; }
    public string BulkCreateIncludeValidLabel => _bulkCreateIncludeValid
        ? "Include valid rows only: On" : "Include valid rows only: Off";
    public string BulkCreateSummary => _set is null
        ? "Open a set to bulk-create cards."
        : $"Bulk create into \u201c{_set.Title}\u201d: {_bulkCreateRows.Count} row(s), " +
          $"{_bulkCreateRows.Count(row => row.State == "Created")} created, " +
          $"{_bulkCreateRows.Count(row => row.State == "Failed")} failed" +
          (_bulkCreateExcludedEmpty > 0 ? $"; {_bulkCreateExcludedEmpty} empty row(s) excluded" : string.Empty) + ".";
    private bool BulkCreateEditable => !_busy && _navigation.Mode == CardInteractionMode.Edit && _set is not null;
    public bool CanAddBulkCreateRow => BulkCreateEditable
        && (!string.IsNullOrWhiteSpace(_bulkCreateFront) || !string.IsNullOrWhiteSpace(_bulkCreateBack));
    public bool CanPasteBulkCreate => BulkCreateEditable && !string.IsNullOrWhiteSpace(_bulkCreatePaste);
    public bool CanPreviewBulkCreate => BulkCreateEditable && _bulkCreateRows.Any(row => row.State != "Created");
    public bool CanCreateBulkCards => CanPreviewBulkCreate;
    public bool CanRemoveBulkCreateRow => BulkCreateEditable
        && _selectedBulkCreateRowIndex >= 0 && _selectedBulkCreateRowIndex < _bulkCreateRows.Count;
    public string CardLabelText => Selected is null ? "No card selected"
        : string.IsNullOrWhiteSpace(Selected.Front.SearchText) ? "Card (no front text)" : Truncate(Selected.Front.SearchText);
    public string TopicLinkText => Selected is null ? "Topic: \u2014"
        : Selected.TopicId is null && Selected.SubjectId is null
            ? "Topic: Unlinked \u2014 no card override (set default applies)"
            : $"Topic: {Selected.TopicId ?? "(no topic)"} \u00b7 Subject: {Selected.SubjectId ?? "\u2014"}";
    public IReadOnlyList<string> TopicOptionLabels => _topicOptions.Select(option =>
        string.IsNullOrWhiteSpace(option.SubjectId) ? option.Label : $"{option.Label} ({option.SubjectId})").ToArray();
    public int SelectedTopicIndex { get => _selectedTopicIndex; private set => _selectedTopicIndex = value; }
    public string TopicChooserHint => topics is null
        ? ""
        : _topicOptions.Count == 0 ? "No topics available from Study."
        : "Choose a topic, then Apply topic.";
    private bool InspectorEditable => !_busy && _navigation.Mode == CardInteractionMode.Edit && _set is not null;
    public bool CanApplyTopic => InspectorEditable && Selected is not null
        && _selectedTopicIndex >= 0 && _selectedTopicIndex < _topicOptions.Count;
    public bool CanClearTopic => InspectorEditable && Selected is { } card
        && (card.TopicId is not null || card.SubjectId is not null);
    public bool CanUndoTopic => InspectorEditable && _topicUndo is not null;
    public int SelectedInspectorBackgroundIndex { get => _inspectorBackgroundIndex; private set => _inspectorBackgroundIndex = value; }
    public bool CanApplyInspectorBackground => InspectorEditable && Selected is not null;
    public bool CanUndoInspectorBackground => InspectorEditable && _backgroundUndo is not null;
    public string ReviewHint => reviews?.HasPendingReview == true
        ? "A rating is pending. Check its result before submitting another rating."
        : _navigation.Current is null ? "Select a card to review."
        : _navigation.Mode != CardInteractionMode.View ? "Switch to View to review this card."
        : reviews is null ? "Personal review storage is unavailable."
        : !_navigation.HasRevealedCurrentBack ? "Reveal Back before rating this card revision."
        : "Ratings describe your own recall, not a measured examination score.";
    public bool CanPrevious => !_busy && _navigation.Index > 0;
    public bool CanNext => !_busy && _navigation.Index >= 0
        && _navigation.Index < _navigation.Count - 1;
    public Guid? SelectedCardId => _navigation.SelectedCardId;
    public string PositionLabel => _navigation.Index < 0
        ? "No cards" : $"{_navigation.Index + 1} / {_navigation.Count}";
    public string PreviousPreview => _set is null ? ""
        : _navigation.Window().Previous?.Front.SearchText ?? "";
    public string NextPreview => _set is null ? ""
        : _navigation.Window().Next?.Front.SearchText ?? "";
    public string ContentHint => CurrentSide?.SearchText ?? "No card selected";
    private CardEntry? Selected => _navigation.Current;

    /// <summary>Native keyboard/touch input must call this once the host binds its
    /// original input stream. This is deterministic presentation, not a write.</summary>
    public bool Navigate(CardNavigationInput input)
    {
        if (_busy || _set is null) return false;
        bool changed = _navigation.Navigate(input);
        if (changed) Changed();
        return changed;
    }

    public static CuiDocument LoadDocument()
    {
        const string name = "HavenOS.Apps.Cards.CUI.UI.CardsWorkspace.cui";
        using var source = typeof(CardCuiWorkspace).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("Canonical Cards CUI source is missing.");
        using var reader = new StreamReader(source);
        var parser = new CuiRichParser();
        CuiDocument document = parser.Parse(reader.ReadToEnd(), name);
        if (parser.Diagnostics.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("Invalid Cards CUI: " +
                string.Join("; ", parser.Diagnostics.Diagnostics));
        return document;
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "TitleDraft" => _titleDraft,
            "CanRename" => IsActionAvailable("9to1.Cards.Rename"),
            "CanEarlier" => CanReorder && CanPrevious,
            "CanLater" => CanReorder && CanNext,
            "CardRows" => _navigation.VisibleCards.Select((card, index) =>
                $"{index + 1}. {Truncate(card.Front.SearchText)}").ToArray(),
            "SelectedRow" => _navigation.Index,
            "ShowRows" => IsEditing && _navigation.Count > 0,
            "Compact" => _compact, "PaneLabel" => _railOpen ? "Review" : "Browse cards",
            "Columns" => !_compact ? "246 1fr" : _railOpen ? "1fr 0" : "0 1fr",
            "ShowRail" => !_compact || _railOpen, "ShowReader" => !_compact || !_railOpen,
            "CanBack" => BackRequested is not null && CanOpen,
            "Editing" => IsEditing, "Viewing" => !IsEditing,
            "HasTopics" => _topicOptions.Count != 0,
            "HasHistory" => _historyRecords.Count != 0,
            "HasTrash" => IsEditing && RecoveryPage is { Items.Count: > 0 },
            "SetTitle" => SetTitle, "Status" => Status, "SearchText" => SearchText,
            "ModeLabel" => ModeLabel, "OrientationLabel" => OrientationLabel,
            "CanChangeOrientation" => CanChangeOrientation, "GroupModeLabel" => GroupModeLabel,
            "GroupNames" => GroupNames, "SelectedGroupIndex" => SelectedGroupIndex,
            "CanGroup" => CanGroup, "CanSelectGroup" => CanSelectGroup,
            "SideLabel" => SideLabel,
            "PreviousPreview" => PreviousPreview, "NextPreview" => NextPreview,
            "ContentHint" => ContentHint, "PositionLabel" => PositionLabel,
            "CanOpen" => CanOpen, "CanChangeMode" => CanChangeMode, "CanFlip" => CanFlip,
            "CanEdit" => CanEdit, "CanCreate" => CanCreate,
            "CanDuplicate" => CanDuplicate, "CanDelete" => CanDelete,
            "CanRestore" => CanRestore, "CanNextRecoveryPage" => CanNextRecoveryPage,
            "CanPreviousRecoveryPage" => CanPreviousRecoveryPage,
            "RecoveryNames" => RecoveryNames, "SelectedRecoveryIndex" => SelectedRecoveryIndex,
            "RecoveryPosition" => RecoveryPosition, "CanRate" => CanRate,
            "ReviewHint" => ReviewHint, "CanCheckReview" => CanCheckReview,
            "ReviewOrderMode" => ReviewOrderMode, "ReviewOrderModes" => ReviewOrderModes,
            "SelectedReviewOrderIndex" => SelectedReviewOrderIndex, "ReviewSessionLabel" => ReviewSessionLabel,
            "CanPrepareReview" => CanPrepareReview, "CanUndoRating" => CanUndoRating,
            "CanShowHistory" => CanShowHistory, "HistoryLabels" => HistoryLabels,
            "SelectedHistoryIndex" => SelectedHistoryIndex, "CanCorrectHistory" => CanCorrectHistory,
            "BulkBackgroundNames" => BulkBackgroundNames, "SelectedBulkBackgroundIndex" => SelectedBulkBackgroundIndex,
            "BulkSideNames" => BulkSideNames, "SelectedBulkSideIndex" => SelectedBulkSideIndex,
            "BulkSelectionLabel" => BulkSelectionLabel, "CanToggleBulkSelect" => CanToggleBulkSelect,
            "BulkText" => BulkText, "BulkTextModes" => BulkTextModes,
            "SelectedBulkTextModeIndex" => SelectedBulkTextModeIndex, "CanBulkText" => CanBulkText,
            "BulkCreatePaste" => BulkCreatePaste, "BulkCreateFront" => BulkCreateFront,
            "BulkCreateBack" => BulkCreateBack, "BulkCreateRowLabels" => BulkCreateRowLabels,
            "SelectedBulkCreateRowIndex" => SelectedBulkCreateRowIndex,
            "BulkCreateIncludeValidLabel" => BulkCreateIncludeValidLabel,
            "BulkCreateSummary" => BulkCreateSummary, "CanAddBulkCreateRow" => CanAddBulkCreateRow,
            "CanPasteBulkCreate" => CanPasteBulkCreate, "CanPreviewBulkCreate" => CanPreviewBulkCreate,
            "CanCreateBulkCards" => CanCreateBulkCards, "CanRemoveBulkCreateRow" => CanRemoveBulkCreateRow,
            "CardLabelText" => CardLabelText, "TopicLinkText" => TopicLinkText,
            "TopicOptionLabels" => TopicOptionLabels, "SelectedTopicIndex" => SelectedTopicIndex,
            "TopicChooserHint" => TopicChooserHint, "CanApplyTopic" => CanApplyTopic,
            "CanClearTopic" => CanClearTopic, "CanUndoTopic" => CanUndoTopic,
            "SelectedInspectorBackgroundIndex" => SelectedInspectorBackgroundIndex,
            "CanApplyInspectorBackground" => CanApplyInspectorBackground,
            "CanUndoInspectorBackground" => CanUndoInspectorBackground,
            "CanBulkApply" => CanBulkApply, "CanUndoBulk" => CanUndoBulk,
            "CanPrevious" => CanPrevious,
            "CanNext" => CanNext,
            _ => null,
        };
        return value is not null;
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_busy) return false;
        if (path == "SelectedRow" && IsEditing && value is int row && row >= 0 && row < _navigation.Count)
        {
            if (row == _navigation.Index) return true;
            _navigation.SelectFront(_navigation.VisibleCards[row].CardId);
            _railOpen = false;
            Changed();
            return true;
        }
        if (path == "TitleDraft" && IsEditing && value is string title)
        {
            _titleDraft = title;
            Changed();
            return true;
        }
        if (path == "ReviewOrderMode" && value is string orderMode
            && (orderMode == "Set order" || orderMode == "Shuffle"))
        {
            _reviewOrderMode = orderMode;
            Changed();
            return true;
        }
        if (path == "SelectedReviewOrderIndex" && value is int orderIndex && orderIndex >= 0 && orderIndex < ReviewOrderModes.Count)
        {
            _reviewOrderMode = ReviewOrderModes[orderIndex];
            Changed();
            return true;
        }
        if (path == "SelectedTopicIndex" && value is int topicIndex
            && topicIndex >= 0 && topicIndex < _topicOptions.Count)
        {
            SelectedTopicIndex = topicIndex;
            Changed();
            return true;
        }
        if (path == "SelectedInspectorBackgroundIndex" && value is int inspectorBackgroundIndex
            && inspectorBackgroundIndex >= 0 && inspectorBackgroundIndex < BulkBackgrounds.Count)
        {
            SelectedInspectorBackgroundIndex = inspectorBackgroundIndex;
            Changed();
            return true;
        }
        if (path == "BulkCreatePaste" && value is string paste)
        {
            BulkCreatePaste = paste;
            Changed();
            return true;
        }
        if (path == "BulkCreateFront" && value is string front)
        {
            BulkCreateFront = front;
            Changed();
            return true;
        }
        if (path == "BulkCreateBack" && value is string back)
        {
            BulkCreateBack = back;
            Changed();
            return true;
        }
        if (path == "SelectedBulkCreateRowIndex" && value is int rowIndex
            && rowIndex >= 0 && rowIndex < _bulkCreateRows.Count)
        {
            SelectedBulkCreateRowIndex = rowIndex;
            Changed();
            return true;
        }
        if (path == "BulkText" && value is string bulkText)
        {
            BulkText = bulkText;
            Changed();
            return true;
        }
        if (path == "SelectedBulkTextModeIndex" && value is int textModeIndex && textModeIndex is >= 0 and <= 1)
        {
            _bulkTextMode = BulkTextModes[textModeIndex];
            Changed();
            return true;
        }
        if (path == "SelectedBulkBackgroundIndex" && value is int backgroundIndex
            && backgroundIndex >= 0 && backgroundIndex < BulkBackgrounds.Count)
        {
            SelectedBulkBackgroundIndex = backgroundIndex;
            Changed();
            return true;
        }
        if (path == "SelectedBulkSideIndex" && value is int sideIndex && sideIndex is >= 0 and <= 2)
        {
            _bulkSide = BulkSideNames[sideIndex];
            Changed();
            return true;
        }
        if (path == "SelectedHistoryIndex" && value is int historyIndex
            && historyIndex >= 0 && historyIndex < _historyRecords.Count)
        {
            _selectedHistoryIndex = historyIndex;
            Changed();
            return true;
        }
        if (path == "SelectedRecoveryIndex" && _set is not null
            && value is int selected && selected >= 0 && selected < RecoveryNames.Count)
        {
            _selectedRecoveryIndex = selected;
            Changed();
            return true;
        }
        if (path == "SelectedGroupIndex" && CanSelectGroup && value is int index
            && index >= 0 && index < GroupNames.Count)
        {
            if (!_navigation.SelectGroup(GroupNames[index])) return false;
            _reviewActive = false;
            Changed();
            return true;
        }
        if (path != "SearchText" || value is not string text)
            return false;
        if (_navigation.SearchText != text) _reviewActive = false;
        _navigation.SetSearch(text);
        Changed();
        return true;
    }

    public bool? IsActionAvailable(string action) => !_busy && (action switch
    {
        "9to1.Cards.Rename" => IsEditing && !string.IsNullOrWhiteSpace(_titleDraft) && _titleDraft.Trim() != SetTitle,
        "9to1.Cards.Earlier" => CanReorder && CanPrevious,
        "9to1.Cards.Later" => CanReorder && CanNext,
        "9to1.Cards.Pane" => _compact,
        "9to1.Cards.Back" => BackRequested is not null && CanOpen,
        "9to1.Cards.Open" => CanOpen,
        "9to1.Cards.Next" => CanNext,
        "9to1.Cards.Previous" => CanPrevious,
        "9to1.Cards.Flip" => CanFlip,
        "9to1.Cards.ToggleMode" => CanChangeMode,
        "9to1.Cards.ToggleOrientation" => CanChangeOrientation,
        "9to1.Cards.CycleGrouping" => CanGroup,
        "9to1.Cards.EditSide" => CanEdit,
        "9to1.Cards.Add" => CanCreate,
        "9to1.Cards.Duplicate" => CanDuplicate,
        "9to1.Cards.Delete" => CanDelete,
        "9to1.Cards.Restore" => CanRestore,
        "9to1.Cards.RecoveryNext" => CanNextRecoveryPage,
        "9to1.Cards.RecoveryPrevious" => CanPreviousRecoveryPage,
        "9to1.Cards.RateRed" or "9to1.Cards.RateAmber" or "9to1.Cards.RateGreen" => CanRate,
        "9to1.Cards.CheckReview" => CanCheckReview,
        "9to1.Cards.PrepareReview" => CanPrepareReview,
        "9to1.Cards.UndoRating" => CanUndoRating,
        "9to1.Cards.ShowHistory" => CanShowHistory,
        "9to1.Cards.CorrectRed" or "9to1.Cards.CorrectAmber" or "9to1.Cards.CorrectGreen" => CanCorrectHistory,
        "9to1.Cards.ToggleBulkSelect" => CanToggleBulkSelect,
        "9to1.Cards.BulkPreview" => CanBulkApply,
        "9to1.Cards.BulkApply" => CanBulkApply,
        "9to1.Cards.UndoBulk" => CanUndoBulk,
        "9to1.Cards.BulkTextPreview" => CanBulkText,
        "9to1.Cards.BulkApplyText" => CanBulkText,
        "9to1.Cards.AddBulkCreateRow" => CanAddBulkCreateRow,
        "9to1.Cards.PasteBulkCreate" => CanPasteBulkCreate,
        "9to1.Cards.PreviewBulkCreate" => CanPreviewBulkCreate,
        "9to1.Cards.CreateBulkCards" => CanCreateBulkCards,
        "9to1.Cards.RemoveBulkCreateRow" => CanRemoveBulkCreateRow,
        "9to1.Cards.ToggleBulkCreateIncludeValid" => BulkCreateEditable,
        "9to1.Cards.ApplyTopic" => CanApplyTopic,
        "9to1.Cards.ClearTopic" => CanClearTopic,
        "9to1.Cards.UndoTopic" => CanUndoTopic,
        "9to1.Cards.ApplyInspectorBackground" => CanApplyInspectorBackground,
        "9to1.Cards.UndoInspectorBackground" => CanUndoInspectorBackground,
        _ => false,
    });

    public async ValueTask DispatchAsync(string command, object? parameter,
        CancellationToken cancellationToken = default)
    {
        if (parameter is not null || IsActionAvailable(command) != true)
            throw new InvalidOperationException("The requested Cards action is unavailable.");
        await _operations.WaitAsync(cancellationToken);
        try
        {
            if (IsActionAvailable(command) != true)
                throw new InvalidOperationException("Cards action is no longer available.");
            _busy = true;
            Changed();
            try
            {
                switch (command)
                {
                    case "9to1.Cards.Rename":
                    case "9to1.Cards.Earlier":
                    case "9to1.Cards.Later":
                    {
                        var original = _set!;
                        var operation = Guid.NewGuid().ToString("D");
                        CardMutation change = command == "9to1.Cards.Rename"
                            ? new CardMutation.Rename(operation, original.SetId, original.Revision, CardInteractionMode.Edit, _titleDraft)
                            : new CardMutation.Move(operation, original.SetId, original.Revision, CardInteractionMode.Edit,
                                Selected!.CardId, _navigation.Index + (command == "9to1.Cards.Earlier" ? -1 : 1));
                        var outcome = await mutations.ExecuteAsync(change, cancellationToken);
                        await ReloadAfterCommitAsync(original, outcome, "Set updated", cancellationToken);
                        if (change is CardMutation.Rename && _set != original) _titleDraft = SetTitle;
                        break;
                    }
                    case "9to1.Cards.Pane":
                        _railOpen = !_railOpen;
                        break;
                    case "9to1.Cards.Back":
                        await BackRequested!(cancellationToken);
                        break;
                    case "9to1.Cards.Open":
                        await OpenAsync(cancellationToken);
                        break;
                    case "9to1.Cards.Next":
                    case "9to1.Cards.Previous":
                        if (!_navigation.Move(command.EndsWith("Next", StringComparison.Ordinal) ? 1 : -1))
                            throw new InvalidOperationException("The Cards focus changed before navigation.");
                        _status = PositionLabel;
                        break;
                    case "9to1.Cards.Flip":
                        if (!_navigation.Flip()) throw new InvalidOperationException("No card is focused.");
                        break;
                    case "9to1.Cards.CycleGrouping":
                        _reviewActive = false;
                        _navigation.SetGrouping(_navigation.Preferences.Grouping switch
                        {
                            CardGroupingKind.Set => CardGroupingKind.Subject,
                            CardGroupingKind.Subject => CardGroupingKind.Topic,
                            _ => CardGroupingKind.Set,
                        });
                        _status = GroupModeLabel + " for this session";
                        break;
                    case "9to1.Cards.ToggleOrientation":
                        await ToggleOrientationAsync(cancellationToken);
                        break;
                    case "9to1.Cards.ToggleMode":
                        _reviewActive = false;
                        _navigation.SetMode(_navigation.Mode == CardInteractionMode.Edit
                            ? CardInteractionMode.View : CardInteractionMode.Edit);
                        _status = _navigation.Mode == CardInteractionMode.Edit
                            ? "Editing enabled; changes require Home approval"
                            : "View mode; content editing disabled";
                        break;
                    case "9to1.Cards.EditSide":
                        await EditAsync(cancellationToken);
                        break;
                    case "9to1.Cards.Add":
                        await AddAsync(cancellationToken);
                        break;
                    case "9to1.Cards.Duplicate":
                        await DuplicateAsync(cancellationToken);
                        break;
                    case "9to1.Cards.Delete":
                        await DeleteAsync(cancellationToken);
                        break;
                    case "9to1.Cards.Restore":
                        await RestoreAsync(cancellationToken);
                        break;
                    case "9to1.Cards.RecoveryNext":
                        _recoveryOffset += RecoveryPageSize;
                        _selectedRecoveryIndex = 0;
                        _status = RecoveryPosition;
                        break;
                    case "9to1.Cards.RecoveryPrevious":
                        _recoveryOffset = Math.Max(0, _recoveryOffset - RecoveryPageSize);
                        _selectedRecoveryIndex = 0;
                        _status = RecoveryPosition;
                        break;
                    case "9to1.Cards.RateRed":
                    case "9to1.Cards.RateAmber":
                    case "9to1.Cards.RateGreen":
                        await RateAsync(command, cancellationToken);
                        break;
                    case "9to1.Cards.PrepareReview":
                        await PrepareReviewSessionAsync(cancellationToken);
                        break;
                    case "9to1.Cards.UndoRating":
                        await UndoRatingAsync(cancellationToken);
                        break;
                    case "9to1.Cards.ShowHistory":
                        await ShowHistoryAsync(cancellationToken);
                        break;
                    case "9to1.Cards.CorrectRed":
                    case "9to1.Cards.CorrectAmber":
                    case "9to1.Cards.CorrectGreen":
                        await CorrectHistoryAsync(command, cancellationToken);
                        break;
                    case "9to1.Cards.ToggleBulkSelect":
                        ToggleBulkSelect();
                        break;
                    case "9to1.Cards.BulkPreview":
                        PreviewBulkBackground();
                        break;
                    case "9to1.Cards.BulkApply":
                        await ApplyBulkBackgroundAsync(undo: false, cancellationToken);
                        break;
                    case "9to1.Cards.BulkTextPreview":
                        PreviewBulkText();
                        break;
                    case "9to1.Cards.BulkApplyText":
                        await ApplyBulkTextAsync(cancellationToken);
                        break;
                    case "9to1.Cards.AddBulkCreateRow":
                        _bulkCreateRows.Add(new BulkCreateDraftRow
                        {
                            Front = _bulkCreateFront, Back = _bulkCreateBack
                        });
                        _bulkCreatePreviewSignature = null;
                        _selectedBulkCreateRowIndex = _bulkCreateRows.Count - 1;
                        _status = $"Row {_bulkCreateRows.Count} added. Preview bulk-create rows before creating cards.";
                        break;
                    case "9to1.Cards.PasteBulkCreate":
                    {
                        var parsed = CardSetOperations.PreviewBulkCreateTsv(_bulkCreatePaste);
                        _bulkCreateRows.Clear();
                        _bulkCreateRows.AddRange(parsed.Rows.Select(row => new BulkCreateDraftRow
                        {
                            Front = row.Front, Back = row.Back, Note = row.Note
                        }));
                        _bulkCreateExcludedEmpty = parsed.ExcludedEmptyCount;
                        _bulkCreatePreviewSignature = null;
                        _bulkCreateOperationId = null;
                        _bulkCreateOperationSignature = null;
                        _selectedBulkCreateRowIndex = _bulkCreateRows.Count > 0 ? 0 : -1;
                        _status = $"Pasted {parsed.Rows.Count} reviewable row(s)"
                            + (parsed.ExcludedEmptyCount > 0 ? $"; {parsed.ExcludedEmptyCount} empty row(s) excluded" : string.Empty)
                            + $"; {parsed.ErrorRows.Count} row(s) need attention. Preview before creating cards.";
                        break;
                    }
                    case "9to1.Cards.PreviewBulkCreate":
                        _status = PreviewBulkCreateRows();
                        break;
                    case "9to1.Cards.CreateBulkCards":
                        await CreateBulkCardsAsync(cancellationToken);
                        break;
                    case "9to1.Cards.RemoveBulkCreateRow":
                    {
                        var removed = _bulkCreateRows[_selectedBulkCreateRowIndex];
                        _bulkCreateRows.RemoveAt(_selectedBulkCreateRowIndex);
                        _bulkCreatePreviewSignature = null;
                        _selectedBulkCreateRowIndex = _bulkCreateRows.Count == 0 ? -1
                            : Math.Min(_selectedBulkCreateRowIndex, _bulkCreateRows.Count - 1);
                        _status = removed.State == "Created"
                            ? "Row removed from the draft list; the created card stays in the set."
                            : "Row removed. Preview again before creating cards.";
                        break;
                    }
                    case "9to1.Cards.ToggleBulkCreateIncludeValid":
                        _bulkCreateIncludeValid = !_bulkCreateIncludeValid;
                        _status = $"Bulk create: {BulkCreateIncludeValidLabel}.";
                        break;
                    case "9to1.Cards.ApplyTopic":
                        await AssignTopicAsync(cancellationToken, undo: false);
                        break;
                    case "9to1.Cards.ClearTopic":
                        await AssignTopicAsync(cancellationToken, undo: false, clear: true);
                        break;
                    case "9to1.Cards.UndoTopic":
                        await AssignTopicAsync(cancellationToken, undo: true);
                        break;
                    case "9to1.Cards.ApplyInspectorBackground":
                        await ApplyInspectorBackgroundAsync(cancellationToken, undo: false);
                        break;
                    case "9to1.Cards.UndoInspectorBackground":
                        await ApplyInspectorBackgroundAsync(cancellationToken, undo: true);
                        break;
                    case "9to1.Cards.UndoBulk":
                        await ApplyBulkBackgroundAsync(undo: true, cancellationToken);
                        break;
                    case "9to1.Cards.CheckReview":
                        CardReviewWriteReceipt checkedReview = await reviews!.CheckPendingAsync(cancellationToken);
                        _status = DescribeReview(checkedReview, checkedReview.Rating);
                        if (checkedReview.Committed && checkedReview.Rating is { } rating && _pendingCard is { } cardId)
                            CompleteRating(cardId, rating, checkedReview.ReviewedAt);
                        if (!reviews.HasPendingReview) _pendingCard = null;
                        break;
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or CardOperationException
                or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
            {
                _status = "The action could not be confirmed. Check your access and reopen the set.";
            }
            finally
            {
                _busy = false;
                Changed();
            }
        }
        finally { _operations.Release(); }
    }

    private async Task OpenAsync(CancellationToken token)
    {
        CardSet? loaded = await sets.OpenCurrentAsync(token);
        if (loaded is null)
        {
            _status = "This set could not be opened.";
            return;
        }
        CardSetOperations.Validate(loaded);
        CardViewPreferences? savedPreferences = preferences is null ? null
            : await preferences.ReadCurrentAsync(loaded.SetId, token);
        if (savedPreferences is not null)
            _navigation.ApplyPreferences(savedPreferences);
        _set = loaded;
        _titleDraft = loaded.Title;
        _reviewActive = false;
        _lastRated = null;
        _historyRecords = [];
        _selectedHistoryIndex = -1;
        _navigation.SetMode(CardInteractionMode.View);
        _recoveryOffset = 0;
        _selectedRecoveryIndex = 0;
        _navigation.Load(loaded);
        if (topics is not null && _topicOptions.Count == 0)
        {
            _topicOptions = await topics.ListAsync(token);
            _selectedTopicIndex = _topicOptions.Count > 0 ? 0 : -1;
        }
        _status = $"Opened {loaded.Title} at revision {loaded.Revision}";
    }

    private async Task ToggleOrientationAsync(CancellationToken token)
    {
        CardSet set = _set ?? throw new InvalidOperationException("Open the set first.");
        CardNavigationDirection next = _navigation.Preferences.Navigation == CardNavigationDirection.Vertical
            ? CardNavigationDirection.Horizontal : CardNavigationDirection.Vertical;
        CardViewPreferences proposed = _navigation.Preferences with { Navigation = next };
        if (preferences is null)
        {
            _navigation.ApplyPreferences(proposed);
            _status = "Orientation changed for this session.";
            return;
        }

        CardPreferencesWriteReceipt receipt = await preferences.SaveCurrentAsync(set.SetId,
            proposed, token);
        if (!receipt.Committed)
        {
            _status = "The orientation could not be changed.";
            return;
        }
        // A signed store receipt reports the exact requested settings as committed;
        // no physical CUI orientation claim is made until the native host uses them.
        _navigation.ApplyPreferences(proposed);
        _status = "Orientation setting saved";
    }

    private async Task AddAsync(CancellationToken token)
    {
        CardSet set = _set ?? throw new InvalidOperationException("Open the set first.");
        CardDraft? draft = await creator!.CreateAsync(set.SetId, token);
        if (draft is null)
        {
            _status = "New card cancelled; nothing saved";
            return;
        }
        var request = new CardMutation.AddCards(Guid.NewGuid().ToString("D"), set.SetId,
            set.Revision, CardInteractionMode.Edit, [draft]);
        CardMutationOutcome receipt = await mutations.ExecuteAsync(request, token);
        await ReloadAfterCommitAsync(set, receipt, "Card created", token);
        SelectNewCard(set);
    }

    private async Task DuplicateAsync(CancellationToken token)
    {
        CardSet set = _set ?? throw new InvalidOperationException("Open the set first.");
        CardEntry card = Selected ?? throw new InvalidOperationException("Select a card first.");
        var request = new CardMutation.Duplicate(Guid.NewGuid().ToString("D"), set.SetId,
            set.Revision, CardInteractionMode.Edit, card.CardId);
        CardMutationOutcome receipt = await mutations.ExecuteAsync(request, token);
        await ReloadAfterCommitAsync(set, receipt, "Card duplicated", token);
        SelectNewCard(set);
    }

    private void SelectNewCard(CardSet before)
    {
        if (_set is not { } after || after.Revision == before.Revision) return;
        var previous = before.Cards.Select(entry => entry.CardId).ToHashSet();
        var added = after.Cards.FirstOrDefault(entry => !entry.IsDeleted && !previous.Contains(entry.CardId));
        if (added is null) return;
        if (!_navigation.SelectFront(added.CardId))
        {
            _navigation.SetSearch("");
            _navigation.SetGrouping(CardGroupingKind.Set);
            _navigation.SelectFront(added.CardId);
        }
        _railOpen = false;
    }

    private async Task DeleteAsync(CancellationToken token)
    {
        CardSet set = _set ?? throw new InvalidOperationException("Open the set first.");
        CardEntry card = Selected ?? throw new InvalidOperationException("Select a card first.");
        CardDeletePreview preview = CardSetOperations.PreviewDelete(set, [card.CardId]);
        bool approved = await deletion!.ApproveAsync(preview, token);
        if (!approved)
        {
            _status = "Deletion cancelled; no changes saved";
            return;
        }
        // A UI confirmation alone grants nothing. Home authorisation and a
        // compare-and-swap commit still run in the canonical mutation gateway.
        var request = new CardMutation.Delete(Guid.NewGuid().ToString("D"), set.SetId,
            preview.ExpectedSetRevision, CardInteractionMode.Edit, preview.CardIds);
        CardMutationOutcome receipt = await mutations.ExecuteAsync(request, token);
        await ReloadAfterCommitAsync(set, receipt, "Card moved to recoverable deletion",
            token);
    }

    private async Task RestoreAsync(CancellationToken token)
    {
        CardSet set = _set ?? throw new InvalidOperationException("Open the set first.");
        CardRecoveryPage page = RecoveryPage
            ?? throw new InvalidOperationException("No recovery source is available.");
        if (_selectedRecoveryIndex < 0 || _selectedRecoveryIndex >= page.Items.Count)
            throw new InvalidOperationException("Select a deleted card to restore.");
        CardRecoveryItem selected = page.Items[_selectedRecoveryIndex];
        // The revision belongs to the same source used for the recovery preview.
        // The canonical commit store must still enforce the latest revision.
        var request = new CardMutation.Restore(Guid.NewGuid().ToString("D"), set.SetId,
            page.SetRevision, CardInteractionMode.Edit, selected.CardId);
        CardMutationOutcome receipt = await mutations.ExecuteAsync(request, token);
        await ReloadAfterCommitAsync(set, receipt, "Card restored", token);
    }

    private async Task ReloadAfterCommitAsync(CardSet original, CardMutationOutcome receipt,
        string successLabel, CancellationToken token)
    {
        if (!receipt.Succeeded)
        {
            _status = "Changes could not be confirmed.";
            return;
        }
        CardSet? committed = await sets.OpenCurrentAsync(token);
        if (committed is null || committed.SetId != original.SetId
            || committed.Revision != receipt.CommittedRevision)
        {
            _status = "Save acknowledged; reopen the canonical revision to refresh";
            return;
        }
        CardSetOperations.Validate(committed);
        _set = committed;
        _navigation.Load(committed);
        // A restoration may empty the current page. Return to the nearest
        // valid page without losing the canonical recovered card identity.
        while (_recoveryOffset > 0 && CardRecoveryQueries.GetPage(
            committed, _recoveryOffset, RecoveryPageSize).Items.Count == 0)
            _recoveryOffset = Math.Max(0, _recoveryOffset - RecoveryPageSize);
        _selectedRecoveryIndex = 0;
        _status = $"{successLabel}; saved revision {committed.Revision}";
    }

    private async Task EditAsync(CancellationToken token)
    {
        CardSet set = _set ?? throw new InvalidOperationException("Open the set first.");
        CardEntry card = Selected ?? throw new InvalidOperationException("Select a card first.");
        CardSide current = _navigation.FrontVisible ? card.Front : card.Back;
        CardSide? replacement = await richEditor!.EditAsync(set.SetId, card.CardId,
            _navigation.FrontVisible, current, token);
        if (replacement is null) { _status = "Editing cancelled; no changes saved"; return; }
        var request = new CardMutation.BulkEdit(Guid.NewGuid().ToString("D"), set.SetId,
            set.Revision, CardInteractionMode.Edit,
            [new(card.CardId, card.Revision, _navigation.FrontVisible ? replacement : null,
                _navigation.FrontVisible ? null : replacement)]);
        CardMutationOutcome result = await mutations.ExecuteAsync(request, token);
        if (!result.Succeeded)
        {
            _status = "Changes could not be confirmed.";
            return;
        }
        // Never assume the rich editor's draft or an optimistic local successor
        // equals the canonical committed revision.
        CardSet? saved = await sets.OpenCurrentAsync(token);
        if (saved is null || saved.SetId != set.SetId || saved.Revision != result.CommittedRevision)
        {
            _status = "Save acknowledged; reopen the canonical revision to refresh";
            return;
        }
        CardSetOperations.Validate(saved);
        _set = saved;
        _navigation.Load(saved);
        _status = $"Saved revision {saved.Revision}";
    }

    private async Task RateAsync(string action, CancellationToken token)
    {
        CardEntry card = Selected ?? throw new InvalidOperationException("Select a card first.");
        CardReviewRating rating = action.EndsWith("Red", StringComparison.Ordinal)
            ? CardReviewRating.Red : action.EndsWith("Amber", StringComparison.Ordinal)
                ? CardReviewRating.Amber : CardReviewRating.Green;
        _pendingCard = card.CardId;
        CardReviewWriteReceipt receipt = await reviews!.RateCurrentAsync(_set!.SetId,
            card.CardId, card.Revision, rating, token);
        _status = DescribeReview(receipt, rating);
        if (receipt.Committed) CompleteRating(card.CardId, rating, receipt.ReviewedAt);
        if (!reviews.HasPendingReview) _pendingCard = null;
    }

    private void CompleteRating(Guid cardId, CardReviewRating rating, DateTimeOffset? at)
    {
        _lastRated = (cardId, rating, at);
        _historyRecords = [];
        _selectedHistoryIndex = -1;
        if (!_reviewActive)
        {
            if (_navigation.SelectedCardId == cardId && !_navigation.Move(1)) _navigation.SelectFront(cardId);
            return;
        }
        if (!_rated.Add(cardId)) return;
        _reviewRatedCount = _rated.Count;
        AdvanceReviewSession();
    }

    private async Task PrepareReviewSessionAsync(CancellationToken token)
    {
        var order = _navigation.VisibleCards.Select(card => card.CardId).ToList();
        if (_reviewOrderMode == "Due for review")
        {
            var scheduleForSet = await schedule!.ReadAsync(_set!.SetId, token);
            if (scheduleForSet.SetRevision != _set.Revision)
            {
                _status = "The set changed. Reopen it before starting a review.";
                return;
            }
            var visible = order.ToHashSet();
            order = scheduleForSet.Due.Where(item => visible.Contains(item.CardId)).Select(item => item.CardId).ToList();
        }
        _reviewOrder = order;
        _rated.Clear();
        _reviewActive = false;
        if (_reviewOrder.Count == 0)
        {
            _status = "Nothing is due in this selection.";
            return;
        }
        if (_reviewOrderMode == "Shuffle")
        {
            for (var index = _reviewOrder.Count - 1; index > 0; index--)
            {
                var swap = Random.Shared.Next(index + 1);
                (_reviewOrder[index], _reviewOrder[swap]) = (_reviewOrder[swap], _reviewOrder[index]);
            }
        }
        _reviewPosition = 0;
        _reviewRatedCount = 0;
        _reviewActive = _reviewOrder.Count > 0;
        _lastRated = null;
        SelectReviewCard(_reviewOrder[0]);
        _status = $"Review session prepared ({_reviewOrderMode}): {_reviewOrder.Count} card(s). Reveal Back, then rate.";
    }

    private void AdvanceReviewSession()
    {
        if (!_reviewActive) return;
        _reviewPosition = _reviewOrder.FindIndex(id => !_rated.Contains(id));
        if (_reviewPosition < 0) _reviewPosition = _reviewOrder.Count;
        if (_reviewPosition >= _reviewOrder.Count)
        {
            _status = $"Session complete: {_reviewRatedCount} rated. {_status}";
            return;
        }
        SelectReviewCard(_reviewOrder[_reviewPosition]);
        _status = $"{_status} Session: {_reviewRatedCount} rated.";
    }

    private void SelectReviewCard(Guid cardId)
    {
        _navigation.SelectFront(cardId);
    }

    // f.iv.5 Undo rating supersedes via a correction record restoring the
    // card's previous rating (latest-per-card wins). With no earlier rating
    // there is nothing to restore to: the rating stands and status says so.
    private async Task UndoRatingAsync(CancellationToken token)
    {
        if (_lastRated is not { } last || history is null) return;
        var records = (await history.ReadAsync(_set!.SetId, token))
            .Where(record => record.CardId == last.CardId && record.SetId == _set.SetId)
            .Reverse().OrderByDescending(record => record.ReviewedAt).ToArray();
        var prior = records.Length > 1 && records[0].ReviewedAt == last.At && records[0].Rating == last.Rating &&
            records[0].ReviewedCardRevision == records[1].ReviewedCardRevision ? records[1] : null;
        if (prior is null)
        {
            _lastRated = null;
            _status = "No earlier rating to restore; this rating stands.";
            return;
        }
        var receipt = await history.CorrectObservedAsync(records[0], prior.Rating, token);
        if (receipt.Committed)
        {
            _lastRated = null;
            _rated.Remove(last.CardId);
            _reviewRatedCount = _rated.Count;
            _reviewPosition = _reviewOrder.IndexOf(last.CardId);
            SelectReviewCard(last.CardId);
            _historyRecords = [];
            _selectedHistoryIndex = -1;
        }
        _status = receipt.Committed
            ? $"Rating undone: restored {prior.Rating} for this card."
            : $"Could not undo. Check the latest review.";
    }

    private async Task ShowHistoryAsync(CancellationToken token)
    {
        _historyRecords = (await history!.ReadAsync(_set!.SetId, token))
            .Where(record => record.SetId == _set.SetId).Reverse().OrderByDescending(record => record.ReviewedAt).ToArray();
        _selectedHistoryIndex = _historyRecords.Count > 0 ? 0 : -1;
        _status = _historyRecords.Count == 0
            ? "No personal review history for this set yet."
            : $"Review history: {_historyRecords.Count} record(s), newest first.";
    }

    private async Task CorrectHistoryAsync(string action, CancellationToken token)
    {
        var record = _historyRecords[SelectedHistoryIndex];
        var rating = action.EndsWith("Red", StringComparison.Ordinal) ? CardReviewRating.Red
            : action.EndsWith("Amber", StringComparison.Ordinal) ? CardReviewRating.Amber : CardReviewRating.Green;
        var receipt = await history!.CorrectObservedAsync(record, rating, token);
        _status = receipt.Committed
            ? $"Rating updated to {rating}."
            : $"Could not correct this rating. Refresh the history.";
        if (receipt.Committed)
        {
            await ShowHistoryAsync(token);
            _status = $"Corrected rating to {rating} for this card (superseding record saved).";
        }
    }

    private static string DescribeReview(CardReviewWriteReceipt receipt, CardReviewRating? rating) =>
        receipt.Code switch
        {
            "ReviewPending" when !receipt.Committed =>
                "Rating pending. Check result before submitting another rating.",
            "ReviewedCardChanged" when !receipt.Committed =>
                "Review not saved: the card has changed. Open the latest version and reveal Back before rating.",
            "ReviewNotPending" when !receipt.Committed => "No rating is pending.",
            _ when rating is { } value => CardReviewStatusPresentation.Describe(value,
                new CardReviewWriteSummary(receipt.Committed, receipt.Code, receipt.StudyState)),
            _ => "The review owner did not return the captured rating.",
        };


    private void ToggleBulkSelect()
    {
        var cardId = _navigation.Current!.CardId;
        if (!_bulkSelected.Add(cardId)) _bulkSelected.Remove(cardId);
        _status = BulkSelectionLabel;
    }

    private void PreviewBulkBackground()
    {
        var target = BulkBackgrounds[SelectedBulkBackgroundIndex];
        var lines = _set!.Cards.Where(card => _bulkSelected.Contains(card.CardId))
            .Select(card => $"{card.CardId:D} front {card.Front.BackgroundColor ?? "(default)"} -> {target.Color}, back {card.Back.BackgroundColor ?? "(default)"} -> {target.Color}")
            .Take(8).ToList();
        _status = $"Bulk preview ({target.Name} {_bulkSide}):\n" + string.Join("\n", lines)
            + (_bulkSelected.Count > 8 ? $"\n… and {_bulkSelected.Count - 8} more" : string.Empty);
    }

    private async Task ApplyBulkBackgroundAsync(bool undo, CancellationToken token)
    {
        var set = _set!;
        List<(Guid CardId, CardSide Front, CardSide Back)> targets;
        List<CardSideEdit> edits;
        if (undo)
        {
            targets = _bulkUndo!;
            edits = targets.Select(saved =>
            {
                var current = set.Cards.First(card => card.CardId == saved.CardId);
                return new CardSideEdit(saved.CardId, current.Revision,
                    _bulkSide is "Front" or "Both" ? saved.Front : null,
                    _bulkSide is "Back" or "Both" ? saved.Back : null);
            }).Where(edit => edit.Front is not null || edit.Back is not null).ToList();
        }
        else
        {
            var color = BulkBackgrounds[SelectedBulkBackgroundIndex].Color;
            targets = set.Cards.Where(card => _bulkSelected.Contains(card.CardId))
                .Select(card => (card.CardId, card.Front, card.Back)).ToList();
            edits = targets.Select(saved =>
            {
                var current = set.Cards.First(card => card.CardId == saved.CardId);
                return new CardSideEdit(saved.CardId, current.Revision,
                    _bulkSide is "Front" or "Both" ? current.Front with { BackgroundColor = color } : null,
                    _bulkSide is "Back" or "Both" ? current.Back with { BackgroundColor = color } : null);
            }).ToList();
        }
        if (edits.Count == 0) { _status = "No bulk changes to apply."; return; }
        var request = new CardMutation.BulkEdit(Guid.NewGuid().ToString("D"), set.SetId,
            set.Revision, CardInteractionMode.Edit, edits);
        var result = await mutations.ExecuteAsync(request, token);
        if (!result.Succeeded)
        {
            _status = $"The bulk changes could not be confirmed.";
            return;
        }
        var saved = await sets.OpenCurrentAsync(token);
        if (saved is null || saved.SetId != set.SetId || saved.Revision != result.CommittedRevision)
        {
            _status = "Bulk save acknowledged; reopen the canonical revision to refresh";
            return;
        }
        CardSetOperations.Validate(saved);
        _bulkUndo = undo ? (_bulkUndo?.Count > 0 ? _bulkUndo : null) : targets;
        if (undo) _bulkUndo = null;
        _set = saved;
        _navigation.Load(saved);
        _status = undo
            ? $"Undid bulk background for {targets.Count} card(s)."
            : $"Applied background to {targets.Count} card(s) at revision {saved.Revision}.";
    }


    // f.vi.1 topic link: apply a Study catalogue choice, clear the card
    // override back to the set default, or undo the last inspector change.
    // Every change is one gateway commit; undo reapplies captured values.
    private async Task AssignTopicAsync(CancellationToken token, bool undo, bool clear = false)
    {
        var set = _set!;
        Guid cardId;
        string? subjectId, topicId;
        (Guid CardId, string? SubjectId, string? TopicId)? previous = null;
        if (undo)
        {
            var captured = _topicUndo!.Value;
            cardId = captured.CardId;
            subjectId = captured.SubjectId;
            topicId = captured.TopicId;
        }
        else
        {
            var card = Selected!;
            cardId = card.CardId;
            previous = (card.CardId, card.SubjectId, card.TopicId);
            if (clear) { subjectId = null; topicId = null; }
            else
            {
                var option = _topicOptions[_selectedTopicIndex];
                subjectId = option.SubjectId;
                topicId = option.TopicId;
            }
        }
        var request = new CardMutation.AssignGrouping(Guid.NewGuid().ToString("D"), set.SetId,
            set.Revision, CardInteractionMode.Edit, cardId, subjectId, topicId);
        var receipt = await mutations.ExecuteAsync(request, token);
        if (receipt.Succeeded && previous is { } before) _topicUndo = before;
        else if (receipt.Succeeded && undo) _topicUndo = null;
        await ReloadAfterCommitAsync(set, receipt,
            undo ? "Topic link change undone" : clear ? "Topic override cleared" : "Topic link updated", token);
    }

    // f.vi.1 card background: one authored side property edit through the
    // gateway (same seam as bulk background), undoable with the prior color.
    private async Task ApplyInspectorBackgroundAsync(CancellationToken token, bool undo)
    {
        var set = _set!;
        Guid cardId;
        bool front;
        string? color;
        (Guid CardId, bool Front, string? Color)? previous = null;
        if (undo)
        {
            var captured = _backgroundUndo!.Value;
            cardId = captured.CardId;
            front = captured.Front;
            color = captured.Color;
        }
        else
        {
            var card = Selected!;
            cardId = card.CardId;
            front = _navigation.FrontVisible;
            previous = (card.CardId, front, front ? card.Front.BackgroundColor : card.Back.BackgroundColor);
            color = BulkBackgrounds[_inspectorBackgroundIndex].Color;
        }
        var target = set.Cards.Single(card => card.CardId == cardId);
        var edit = new CardSideEdit(cardId, target.Revision,
            front ? target.Front with { BackgroundColor = color } : null,
            front ? null : target.Back with { BackgroundColor = color });
        var request = new CardMutation.BulkEdit(Guid.NewGuid().ToString("D"), set.SetId,
            set.Revision, CardInteractionMode.Edit, [edit]);
        var receipt = await mutations.ExecuteAsync(request, token);
        if (receipt.Succeeded && previous is { } before) _backgroundUndo = before;
        else if (receipt.Succeeded && undo) _backgroundUndo = null;
        await ReloadAfterCommitAsync(set, receipt,
            undo ? "Card background change undone" : "Card background updated", token);
    }

    private string BulkCreateSignature(IEnumerable<BulkCreateDraftRow> rows) =>
        string.Join("\u001f", rows.Select(row => row.Front + "\u001e" + row.Back));

    private CardBulkCreatePreview CurrentBulkCreatePreview() =>
        CardSetOperations.PreviewBulkCreateRows(_bulkCreateRows
            .Where(row => row.State != "Created")
            .Select(row => (row.Front, row.Back, row.Note)));

    private string PreviewBulkCreateRows()
    {
        var preview = CurrentBulkCreatePreview();
        _bulkCreateExcludedEmpty = preview.ExcludedEmptyCount;
        _bulkCreatePreviewSignature = BulkCreateSignature(_bulkCreateRows.Where(row => row.State != "Created"));
        var created = _bulkCreateRows.Count(row => row.State == "Created");
        var lines = preview.Rows.Take(12).Select(row =>
            $"Row {row.RowNumber}: \u201c{Truncate(row.Front)}\u201d / \u201c{Truncate(row.Back)}\u201d \u2014 " +
            (row.Error is null ? "valid" : $"error: {row.Error}") + (row.Note is null ? string.Empty : $" ({row.Note})"));
        return $"Bulk create preview into \u201c{_set!.Title}\u201d: {preview.ValidRows.Count} valid card(s) to create, " +
            $"{preview.ErrorRows.Count} row(s) with errors" +
            (preview.ExcludedEmptyCount > 0 ? $", {preview.ExcludedEmptyCount} empty row(s) excluded" : string.Empty) +
            (created > 0 ? $"; {created} row(s) already created" : string.Empty) + ".\n" +
            string.Join("\n", lines) +
            (preview.Rows.Count > 12 ? $"\n\u2026 and {preview.Rows.Count - 12} more row(s)." : string.Empty);
    }

    // One atomic AddCards commit for the valid draft rows. The operation
    // identity is stable while the attempted rows are unchanged, so retrying
    // a failed or uncertain attempt reconciles at the mutation gateway
    // instead of duplicating cards already confirmed as created.
    private async Task CreateBulkCardsAsync(CancellationToken token)
    {
        var set = _set!;
        var attempted = _bulkCreateRows.Where(row => row.State != "Created").ToList();
        var preview = CurrentBulkCreatePreview();
        if (_bulkCreatePreviewSignature != BulkCreateSignature(attempted))
        {
            _status = "Preview the bulk-create rows first; the draft changed since the last preview.";
            return;
        }
        if (preview.ErrorRows.Count > 0 && !_bulkCreateIncludeValid)
        {
            _status = $"Bulk create blocked: {preview.ErrorRows.Count} row(s) have errors. " +
                "Correct them, or turn on Include valid rows only.";
            return;
        }
        var validRows = preview.ValidRows.ToArray();
        if (validRows.Length == 0)
        {
            _status = "No valid rows to create.";
            return;
        }
        var attemptedSignature = BulkCreateSignature(validRows.Select(row =>
            new BulkCreateDraftRow { Front = row.Front, Back = row.Back }));
        if (_bulkCreateOperationSignature != attemptedSignature)
        {
            _bulkCreateOperationId = Guid.NewGuid().ToString("D");
            _bulkCreateOperationSignature = attemptedSignature;
        }
        var drafts = validRows.Select(row => CardSetOperations.PlainTextDraft(row.Front, row.Back)).ToArray();
        var request = new CardMutation.AddCards(_bulkCreateOperationId!, set.SetId,
            set.Revision, CardInteractionMode.Edit, drafts);
        var receipt = await mutations.ExecuteAsync(request, token);
        if (!receipt.Succeeded)
        {
            foreach (var row in attempted) row.State = "Failed";
            _status = $"Bulk creation was not confirmed. {attempted.Count} row(s) retained for correction; " +
                "retrying reuses the same operation and reconciles before adding more.";
            return;
        }
        var saved = await sets.OpenCurrentAsync(token);
        if (saved is null || saved.SetId != set.SetId || saved.Revision != receipt.CommittedRevision
            || saved.Cards.Count < set.Cards.Count + validRows.Length)
        {
            foreach (var row in attempted) row.State = "Pending";
            _status = "Bulk create acknowledged; reopen the canonical revision to confirm which cards were created.";
            return;
        }
        CardSetOperations.Validate(saved);
        var createdCards = saved.Cards.Skip(set.Cards.Count).Take(validRows.Length).ToArray();
        // Valid rows were appended in draft order; error rows (only possible
        // under Include valid rows only) stay New and consume no card.
        var createdIndex = 0;
        foreach (var row in attempted)
        {
            var isValid = !string.IsNullOrWhiteSpace(row.Front) && !string.IsNullOrWhiteSpace(row.Back);
            if (!isValid) continue;
            row.State = "Created";
            row.CardId = createdCards[createdIndex++].CardId;
        }
        _set = saved;
        _navigation.Load(saved);
        _bulkCreatePreviewSignature = null;
        _status = $"Created {validRows.Length} card(s) at revision {saved.Revision}" +
            (preview.ErrorRows.Count > 0 ? $"; {preview.ErrorRows.Count} invalid row(s) excluded and retained." : ".");
    }

    private string ProposedBulkText(string currentSearchText) =>
        _bulkTextMode == "Append" ? currentSearchText + _bulkText : _bulkText;

    private void PreviewBulkText()
    {
        var lines = _set!.Cards.Where(card => _bulkSelected.Contains(card.CardId))
            .Select(card => $"{card.CardId:D} front “{Truncate(card.Front.SearchText)}” -> “{Truncate(ProposedBulkText(card.Front.SearchText))}”")
            .Take(8).ToList();
        _status = $"Bulk text preview ({_bulkTextMode}):\n" + string.Join("\n", lines)
            + (_bulkSelected.Count > 8 ? $"\n… and {_bulkSelected.Count - 8} more" : string.Empty);
    }

    private static string Truncate(string text) => text.Length <= 40 ? text : text[..37] + "…";

    // Bulk text goes through the shared rich editor per card/side: the
    // editor owns the structured Document result; cancelled cards are
    // skipped and reported, never silently overwritten from SearchText.
    private async Task ApplyBulkTextAsync(CancellationToken token)
    {
        var set = _set!;
        var edits = new List<CardSideEdit>();
        var undo = new List<(Guid CardId, CardSide Front, CardSide Back)>();
        var skipped = 0;
        foreach (var card in set.Cards.Where(item => _bulkSelected.Contains(item.CardId)))
        {
            CardSide? front = card.Front, back = card.Back;
            var cancelled = false;
            if (_bulkSide is "Front" or "Both")
            {
                front = richEditor!.CanEditSide(card.Front)
                    ? await richEditor.EditProposedAsync(set.SetId, card.CardId, true, card.Front, ProposedBulkText(card.Front.SearchText), token)
                    : null;
                if (front is null) cancelled = true;
            }
            if (!cancelled && _bulkSide is "Back" or "Both")
            {
                back = richEditor!.CanEditSide(card.Back)
                    ? await richEditor.EditProposedAsync(set.SetId, card.CardId, false, card.Back, ProposedBulkText(card.Back.SearchText), token)
                    : null;
                if (back is null) cancelled = true;
            }
            if (cancelled) { skipped++; continue; }
            undo.Add((card.CardId, card.Front, card.Back));
            edits.Add(new CardSideEdit(card.CardId, card.Revision,
                _bulkSide is "Front" or "Both" ? front : null,
                _bulkSide is "Back" or "Both" ? back : null));
        }
        if (edits.Count == 0)
        {
            _status = "No bulk text changes applied (all editor sessions cancelled).";
            return;
        }
        var result = await mutations.ExecuteAsync(new CardMutation.BulkEdit(
            Guid.NewGuid().ToString("D"), set.SetId, set.Revision, CardInteractionMode.Edit, edits), token);
        if (!result.Succeeded)
        {
            _status = $"The text changes could not be confirmed.";
            return;
        }
        var saved = await sets.OpenCurrentAsync(token);
        if (saved is null || saved.SetId != set.SetId || saved.Revision != result.CommittedRevision)
        {
            _status = "Bulk text acknowledged; reopen the canonical revision to refresh";
            return;
        }
        CardSetOperations.Validate(saved);
        _bulkUndo = undo;
        _set = saved;
        _navigation.Load(saved);
        _status = $"Applied text to {edits.Count} card(s) at revision {saved.Revision}"
            + (skipped > 0 ? $"; {skipped} cancelled in the editor and skipped." : ".");
    }

    private void Changed() => PropertyChanged?.Invoke(this,
        new PropertyChangedEventArgs(string.Empty));
}
