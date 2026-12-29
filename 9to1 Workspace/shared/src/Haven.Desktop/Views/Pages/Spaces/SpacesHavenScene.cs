using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Spaces;

internal sealed record SpaceEditorDraft(
    string Name,
    string Description,
    string? ModelName,
    string Instructions,
    SpaceThinkingMode ThinkingMode,
    IReadOnlyList<SpaceExamplePair> ExamplePairs,
    SpaceGeneratedSurface? GeneratedSurface);

internal sealed record SpaceFileRemovalRequest(Guid SpaceId, long Revision, long DraftRevision, long SelectionEpoch, string Path);
internal sealed record SpaceNavigationRequest(Guid SpaceId, long Revision, long SelectionEpoch);
internal sealed record SpaceConversationOpenRequest(SpaceNavigationRequest Space, long RowsEpoch, Conversation Row);
internal sealed record SpaceEditorSaveRequest(SpaceNavigationRequest Space, long EditorRevision, SpaceEditorDraft Draft);
internal sealed record SpaceEditorDiscardRequest(SpaceNavigationRequest Space, long EditorRevision);
internal sealed record SpaceEditorActivationRequest(SpaceNavigationRequest Space, long EditorRevision,
    long DraftRevision, long ActiveRevision);

internal sealed class SpacesHavenScene : IDisposable
{
    private static readonly IReadOnlyList<string> ThinkingChoices = ["Default", "Fast", "Balanced", "Deep"];
    private static readonly IReadOnlyList<string> SurfaceChoices = ["Standard", "Checklist", "Data grid", "Card deck", "Dashboard", "Assessment", "Workflow", "Custom"];
    private const string DeleteUnavailable = "Permanent deletion is unavailable in this host. Use Archive to keep the Space and its conversations.";
    private const string ArchivedDeleteUnavailable = "This Space is archived and its conversations are preserved. Permanent deletion is unavailable in this host.";
    private readonly List<SpaceExamplePair> _examples = [];
    private SpaceDefinition? _selected;
    private bool _editWithHavenAvailable;
    private bool _launchAvailable;
    private bool _busy;
    private bool _loadingDraft;
    private bool _activationValidatorAvailable;
    private SpaceEditorDraft? _baselineDraft;
    internal bool HasUnsavedChanges => _selected is not null && (HasConfigurationChanges || HasPendingInputs);
    private bool HasConfigurationChanges => _baselineDraft is { } baseline && !DraftMatches(ReadEditorDraft(), baseline);
    private bool HasPendingInputs => !string.IsNullOrWhiteSpace(ExampleUser.Text) ||
        !string.IsNullOrWhiteSpace(ExampleAssistant.Text) || !string.IsNullOrWhiteSpace(EditInstruction.Text);
    private bool _disposed;
    private long _draftRevision;
    internal long DraftRevision => _draftRevision;
    private long _selectionEpoch;
    internal long SelectionEpoch => _selectionEpoch;
    private long _conversationRowsEpoch;
    private readonly Action<Action>? _originalCallbackOwner;
    private readonly Action? _demandOriginalPublication;

    public SpacesHavenScene() : this(null) { }

    internal SpacesHavenScene(Action<Action>? originalCallbackOwner, Action? demandOriginalPublication = null)
    {
        _originalCallbackOwner = originalCallbackOwner;
        Root = BuildRoot();
        Header = Get<Container>("Header");
        HeaderTitle = Get<Container>("HeaderTitle");
        Body = Get<Container>("Body");
        PickerPanel = Get<Container>("PickerPanel");
        EditorPanel = Get<Container>("EditorPanel");
        EditorActions = Get<Container>("EditorActions");
        SelectedHeading = Get<Container>("SelectedHeading");
        SpaceRows = Get<Container>("SpaceRows");
        EmptyState = Get<HavenText>("EmptyState");
        Editor = Get<Container>("Editor");
        SelectedName = Get<HavenText>("SelectedName");
        SelectedMeta = Get<HavenText>("SelectedMeta");
        EditInstruction = Get<Input>("EditInstruction");
        ApplySuggestedEdit = Get<HavenButton>("ApplySuggestedEdit");
        Name = Get<Input>("Name");
        Description = Get<Input>("Description");
        Model = Get<Input>("Model");
        Instructions = Get<Input>("Instructions");
        Thinking = Get<Select>("Thinking");
        Examples = Get<Container>("Examples");
        ExampleUser = Get<Input>("ExampleUser");
        ExampleAssistant = Get<Input>("ExampleAssistant");
        SurfaceTemplate = Get<Select>("SurfaceTemplate");
        SurfaceInputs = Get<Input>("SurfaceInputs");
        GeneratedPreviewState = Get<HavenText>("GeneratedPreviewState");
        GeneratedPreview = Get<Container>("GeneratedPreview");
        FilePermission = Get<Select>("FilePermission");
        Files = Get<Container>("Files");
        Conversations = Get<Container>("Conversations");
        CreateSpace = Get<HavenButton>("CreateSpace");
        ShowArchived = Get<HavenButton>("ShowArchived");
        Save = Get<HavenButton>("Save");
        Discard = Get<HavenButton>("Discard");
        ActivateDraft = Get<HavenButton>("ActivateDraft");
        DraftState = Get<HavenText>("DraftState");
        Launch = Get<HavenButton>("Launch");
        NewConversation = Get<HavenButton>("NewConversation");
        Fork = Get<HavenButton>("Fork");
        Archive = Get<HavenButton>("Archive");
        Delete = Get<HavenButton>("Delete");
        DeleteState = Get<HavenText>("DeleteState");
        AddExample = Get<HavenButton>("AddExample");
        AddFile = Get<HavenButton>("AddFile");
        ManageLayout = Get<HavenButton>("ManageLayout");
        LayoutState = Get<HavenText>("LayoutState");
        Status = Get<HavenText>("Status");

        Thinking.Items = ThinkingChoices;
        SurfaceTemplate.Items = SurfaceChoices;
        FilePermission.Items = ["Read-only", "Read & write"];
        Thinking.SelectedIndex = 0;
        SurfaceTemplate.SelectedIndex = 0;
        FilePermission.SelectedIndex = 0;

        CreateSpace.Invoked += OnCreate;
        ShowArchived.Invoked += OnShowArchived;
        Save.Invoked += OnSave;
        Discard.Invoked += OnDiscard;
        ActivateDraft.Invoked += OnActivateDraft;
        Launch.Invoked += OnLaunch;
        NewConversation.Invoked += OnNewConversation;
        Fork.Invoked += OnFork;
        Archive.Invoked += OnArchive;
        Delete.Invoked += OnDelete;
        AddExample.Invoked += OnAddExample;
        AddFile.Invoked += OnAddFile;
        ManageLayout.Invoked += OnManageLayout;
        ApplySuggestedEdit.Invoked += OnApplySuggestedEdit;
        foreach (var input in new[] { Name, Description, Model, Instructions, SurfaceInputs, EditInstruction, ExampleUser, ExampleAssistant }) input.TextChanged += OnDraftChanged;
        Thinking.SelectionChanged += OnDraftChanged;
        SurfaceTemplate.SelectionChanged += OnDraftChanged;
        SetEditWithHavenAvailable(false);
        SetLayoutEditorAvailable(false);
        SetDeletionUnavailable(null);
        _demandOriginalPublication = demandOriginalPublication;
    }

    public Page Root { get; }
    public Container Header { get; }
    public Container HeaderTitle { get; }
    public Container Body { get; }
    public Container PickerPanel { get; }
    public Container EditorPanel { get; }
    public Container EditorActions { get; }
    public Container SelectedHeading { get; }
    public Container SpaceRows { get; }
    public HavenText EmptyState { get; }
    public Container Editor { get; }
    public HavenText SelectedName { get; }
    public HavenText SelectedMeta { get; }
    public Input EditInstruction { get; }
    public HavenButton ApplySuggestedEdit { get; }
    public Input Name { get; }
    public Input Description { get; }
    public Input Model { get; }
    public Input Instructions { get; }
    public Select Thinking { get; }
    public Container Examples { get; }
    public Input ExampleUser { get; }
    public Input ExampleAssistant { get; }
    public Select SurfaceTemplate { get; }
    public Input SurfaceInputs { get; }
    public HavenText GeneratedPreviewState { get; }
    public Container GeneratedPreview { get; }
    public Select FilePermission { get; }
    public Container Files { get; }
    public Container Conversations { get; }
    public HavenButton CreateSpace { get; }
    public HavenButton ShowArchived { get; }
    public HavenButton Save { get; }
    public HavenButton Discard { get; }
    public HavenButton ActivateDraft { get; }
    public HavenText DraftState { get; }
    public HavenButton Launch { get; }
    public HavenButton NewConversation { get; }
    public HavenButton Fork { get; }
    public HavenButton Archive { get; }
    public HavenButton Delete { get; }
    public HavenText DeleteState { get; }
    public HavenButton AddExample { get; }
    public HavenButton AddFile { get; }
    public HavenButton ManageLayout { get; }
    public HavenText LayoutState { get; }
    public HavenText Status { get; }

    public event EventHandler? CreateRequested;
    public event EventHandler<bool>? ArchivedVisibilityChanged;
    public event EventHandler<Guid>? SpaceSelected;
    // Source-compatible draft projection notification. No production mutation
    // subscriber; the actual page admits only the exact revisioned request.
    public event EventHandler<SpaceEditorDraft>? SaveRequested;
    internal event EventHandler<SpaceEditorSaveRequest>? SaveObservedRequested;
    public event EventHandler<SpaceEditorDiscardRequest>? DiscardRequested;
    public event EventHandler<SpaceEditorActivationRequest>? ActivateRequested;
    public event EventHandler<SpaceNavigationRequest>? LaunchRequested;
    public event EventHandler<SpaceConversationOpenRequest>? ConversationSelected;
    public event EventHandler<SpaceNavigationRequest>? NewConversationRequested;
    public event EventHandler<Guid>? ForkRequested;
    public event EventHandler<Guid>? ArchiveRequested;
    // Source compatibility for prior internal consumers only. This retired
    // bare-ID event is never raised. A future guarded owner must receive an
    // exact revisioned request and acknowledge its durable detach receipt.
    public event EventHandler<Guid>? DeleteRequested
    {
        add { } // Retired compatibility notification; deliberately no subscription or dispatch.
        remove { }
    }
    public event EventHandler<SpaceFilePermission>? AddFileRequested;
    public event EventHandler<SpaceFileRemovalRequest>? RemoveFileRequested;
    public event EventHandler<SpaceNavigationRequest>? ManageLayoutRequested;
    public event EventHandler<string>? EditWithHavenRequested;

    public bool IncludeArchived { get; private set; }
    public bool IsCompactLayout { get; private set; }

    public void SetCompactLayout(bool compact)
    {
        Write(() => IsCompactLayout = compact);

        Write(() => Header.Columns = compact ? "1fr 1fr" : "1fr Auto Auto");
        Write(() => Header.Rows = compact ? "Auto Auto" : "Auto");
        Write(() => HeaderTitle.SetValue(HavenProperties.Column, 0));
        Write(() => HeaderTitle.SetValue(HavenProperties.Row, 0));
        Write(() => HeaderTitle.SetValue(HavenProperties.ColumnSpan, compact ? 2 : 1));
        Write(() => ShowArchived.SetValue(HavenProperties.Column, compact ? 0 : 1));
        Write(() => ShowArchived.SetValue(HavenProperties.Row, compact ? 1 : 0));
        Write(() => CreateSpace.SetValue(HavenProperties.Column, compact ? 1 : 2));
        Write(() => CreateSpace.SetValue(HavenProperties.Row, compact ? 1 : 0));

        Write(() => Body.Columns = compact ? "1fr" : "280px 1fr");
        Write(() => Body.Rows = compact ? "220px 1fr" : "1fr");
        Write(() => PickerPanel.SetValue(HavenProperties.Column, 0));
        Write(() => PickerPanel.SetValue(HavenProperties.Row, 0));
        Write(() => EditorPanel.SetValue(HavenProperties.Column, compact ? 0 : 1));
        Write(() => EditorPanel.SetValue(HavenProperties.Row, compact ? 1 : 0));

        Write(() => EditorActions.Columns = compact ? "1fr 1fr" : "1fr Auto Auto Auto");
        Write(() => EditorActions.Rows = compact ? "Auto Auto Auto" : "Auto");
        Write(() => SelectedHeading.SetValue(HavenProperties.Column, 0));
        Write(() => SelectedHeading.SetValue(HavenProperties.Row, 0));
        Write(() => SelectedHeading.SetValue(HavenProperties.ColumnSpan, compact ? 2 : 1));
        Write(() => Launch.SetValue(HavenProperties.Column, compact ? 0 : 1));
        Write(() => Launch.SetValue(HavenProperties.Row, compact ? 1 : 0));
        Write(() => Fork.SetValue(HavenProperties.Column, compact ? 1 : 2));
        Write(() => Fork.SetValue(HavenProperties.Row, compact ? 1 : 0));
        Write(() => Archive.SetValue(HavenProperties.Column, compact ? 0 : 3));
        Write(() => Archive.SetValue(HavenProperties.Row, compact ? 2 : 0));
        Write(() => Archive.SetValue(HavenProperties.ColumnSpan, compact ? 2 : 1));
    }

    public void SetSpaces(IReadOnlyList<SpaceDefinition> spaces, Guid? selectedId)
    {
        foreach (var child in SpaceRows.Children.ToArray()) Write(() => SpaceRows.Remove(child));
        if (spaces.Count == 0)
        {
            var empty = Muted("No Spaces yet. Create one to get started.");
            Write(() => SpaceRows.Add(empty));
            return;
        }

        foreach (var space in spaces)
        {
            var selected = space.Id == selectedId;
            var card = new Container { Layout = HavenLayout.Vertical };
            Write(() => card.SetValue(HavenProperties.Width, HavenLength.Percent(100)));
            Write(() => card.SetValue(HavenProperties.Padding, HavenThickness.Uniform(HavenLength.Px(8))));
            Write(() => card.SetValue(HavenProperties.Gap, HavenLength.Px(3)));
            Write(() => card.SetValue(HavenProperties.Background, selected ? "AccentSoft" : "SurfaceRaised"));
            Write(() => card.SetValue(HavenProperties.BorderColor, selected ? "AccentSecondary" : "Border"));
            Write(() => card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1)));
            Write(() => card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14))));

            var open = new HavenButton
            {
                Content = space.Name,
                IconKey = string.IsNullOrWhiteSpace(space.IconKey) ? "sparkles" : space.IconKey,
                Variant = ButtonVariant.Navigation
            };
            Write(() => open.SetValue(HavenProperties.Width, HavenLength.Percent(100)));
            Write(() => open.SetValue(HavenProperties.MinHeight, HavenLength.Px(38)));
            open.Accessibility.AccessibleName = $"Open Space {space.Name}";
            var id = space.Id;
            open.Invoked += (_, _) => OwnOriginalCallback(() => SpaceSelected?.Invoke(this, id));
            Write(() => card.Add(open));

            var flags = new List<string>();
            if (space.IsBuiltIn) flags.Add("Built-in");
            if (space.IsArchived) flags.Add("Archived");
            Write(() => flags.Add(space.Kind.ToString()));
            Write(() => card.Add(Muted(string.Join(" · ", flags))));
            Write(() => SpaceRows.Add(card));
        }
    }

    internal SpaceNavigationRequest? CaptureNavigation() => _selected is { } space
        ? new SpaceNavigationRequest(space.Id, space.Revision, SelectionEpoch) : null;

    internal bool IsNavigationCurrent(SpaceNavigationRequest request) => CaptureNavigation() == request;

    internal bool IsConversationCurrent(SpaceConversationOpenRequest request) =>
        IsNavigationCurrent(request.Space) && _conversationRowsEpoch == request.RowsEpoch;

    internal long BeginConversationRefresh()
    {
        var selection = CaptureNavigation();
        long rowsEpoch = 0;
        Write(() => rowsEpoch = ++_conversationRowsEpoch);
        bool IsCurrent() => CaptureNavigation() == selection && _conversationRowsEpoch == rowsEpoch;
        foreach (var child in Conversations.Children.ToArray())
        {
            if (!IsCurrent()) return rowsEpoch;
            Write(() => Conversations.Remove(child));
        }
        if (selection is not null && IsCurrent()) Write(() => Conversations.Add(Muted("Loading chats…")));
        return rowsEpoch;
    }

    internal bool IsConversationRefreshCurrent(SpaceNavigationRequest selection, long rowsEpoch) =>
        IsNavigationCurrent(selection) && _conversationRowsEpoch == rowsEpoch;

    public void SetConversations(IReadOnlyList<Conversation> rows)
    {
        var selection = CaptureNavigation();
        long rowsEpoch = 0;
        Write(() => rowsEpoch = ++_conversationRowsEpoch);
        bool IsCurrent() => CaptureNavigation() == selection && _conversationRowsEpoch == rowsEpoch;
        foreach (var child in Conversations.Children.ToArray())
        {
            if (!IsCurrent()) return;
            Write(() => Conversations.Remove(child));
        }
        if (selection is null || !IsCurrent()) return;
        var ownedRows = rows.Where(row => row.SpaceId == selection.SpaceId && !row.IsTemporary && !row.IsArchived).ToArray();
        if (ownedRows.Length == 0)
        {
            if (IsCurrent()) Write(() => Conversations.Add(Muted("No chats in this Space yet.")));
            return;
        }
        foreach (var row in ownedRows)
        {
            if (!IsCurrent()) return;
            var request = new SpaceConversationOpenRequest(selection, rowsEpoch, row);
            var open = new HavenButton { Content = row.Title, IconKey = "chat", Variant = ButtonVariant.Navigation };
            open.SetValue(HavenProperties.Width, HavenLength.Percent(100));
            open.SetValue(HavenProperties.MinHeight, HavenLength.Px(38));
            open.Accessibility.AccessibleName = $"Open chat {row.Title}";
            open.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                if (IsConversationCurrent(request)) ConversationSelected?.Invoke(this, request);
            });
            if (IsCurrent()) Write(() => Conversations.Add(open));
        }
    }

    public void SetSpace(SpaceDefinition? space)
    {
        Write(() => _loadingDraft = true);
        try
        {
            SetSpaceCore(space);
            Write(() => _baselineDraft = space is null ? null : ReadEditorDraft());
        }
        finally
        {
            Write(() => _loadingDraft = false);
            RefreshDraftControls();
        }
    }

    private void SetSpaceCore(SpaceDefinition? space)
    {
        Write(() => { ++_draftRevision; ++_selectionEpoch; });
        Write(() => ExampleUser.Text = string.Empty);
        Write(() => ExampleAssistant.Text = string.Empty);
        Write(() => EditInstruction.Text = string.Empty);
        Write(() => _selected = space);
        // A previous Space's rows are never shown as the new selection's history.
        BeginConversationRefresh();
        if (space is null)
        {
            Write(() => EmptyState.SetValue(HavenProperties.Visibility, HavenVisibility.Visible));
            Write(() => Editor.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed));
            SetLaunchAvailable(_launchAvailable);
            SetDeletionUnavailable(null);
            SetConversations([]);
            return;
        }

        Write(() => EmptyState.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed));
        Write(() => Editor.SetValue(HavenProperties.Visibility, HavenVisibility.Visible));
        Write(() => SelectedName.Content = space.Name);
        Write(() => SelectedMeta.Content = $"{space.Kind} Space{(space.IsBuiltIn ? " · Built-in" : string.Empty)}{(space.IsArchived ? " · Archived" : string.Empty)}");
        var projected = ProjectEditorDraft(space);
        Write(() => Name.Text = projected.Name);
        Write(() => Description.Text = projected.Description);
        Write(() => Model.Text = projected.ModelName ?? string.Empty);
        Write(() => Instructions.Text = projected.Instructions);
        Write(() => Thinking.SelectedIndex = Math.Clamp((int)projected.ThinkingMode, 0, ThinkingChoices.Count - 1));
        Write(() => _examples.Clear());
        Write(() => _examples.AddRange(projected.ExamplePairs));
        RenderExamples();
        Write(() => SurfaceTemplate.SelectedIndex = SurfaceIndex(projected.GeneratedSurface?.TemplateKey));
        Write(() => SurfaceInputs.Text = projected.GeneratedSurface?.InputsJson ?? "{}");
        RenderFiles(space);
        SetLaunchAvailable(_launchAvailable);
        Write(() => Archive.Content = space.IsArchived ? "Restore" : "Archive");
        SetDeletionUnavailable(space);
        SetEditWithHavenAvailable(_editWithHavenAvailable);
    }

    internal bool IsEditorRequestCurrent(SpaceNavigationRequest selection, long editorRevision) =>
        IsNavigationCurrent(selection) && DraftRevision == editorRevision;

    internal bool AcceptSavedEditor(SpaceNavigationRequest selection, long editorRevision, SpaceDefinition saved)
    {
        if (!IsNavigationCurrent(selection) || saved.Id != selection.SpaceId) return false;
        if (DraftRevision == editorRevision)
        {
            SetSpace(saved);
            return true;
        }
        // Another local edit arrived during the original save. Advance only
        // the baseline/registry receipt, keeping every newer input intact.
        Write(() => { _selected = saved; ++_selectionEpoch; });
        Write(() => _baselineDraft = ProjectEditorDraft(saved));
        Write(() => SelectedName.Content = saved.Name);
        Write(() => SelectedMeta.Content = $"{saved.Kind} Space{(saved.IsBuiltIn ? " · Built-in" : string.Empty)}{(saved.IsArchived ? " · Archived" : string.Empty)}");
        RenderFiles(saved);
        BeginConversationRefresh();
        RefreshDraftControls();
        return false;
    }

    internal static SpaceEditorDraft ProjectEditorDraft(SpaceDefinition space)
    {
        var configuration = space.DraftConfiguration ?? SpaceConfigurationDocument.From(space);
        // Canonical editable details show their own model policy, so editing
        // an unrelated field cannot silently replace a Builder's model choice.
        var model = UsesLegacyEditor(space, configuration.GeneratedSurface)
            ? configuration.ModelName : configuration.ModelPolicy is { } policy ? policy.DefaultModelId : configuration.ModelName;
        return new(configuration.Name.Trim(), configuration.Description.Trim(),
            string.IsNullOrWhiteSpace(model) ? null : model.Trim(), configuration.Instructions.Trim(),
            configuration.ThinkingMode, configuration.ExamplePairs.ToArray(), configuration.GeneratedSurface);
    }

    internal static bool UsesLegacyEditor(SpaceDefinition space, SpaceGeneratedSurface? generated) =>
        space.DraftConfiguration is null && (space.IsBuiltIn || space.GeneratedSurface is not null || generated is not null);

    internal void SetActivationValidatorAvailable(bool available)
    {
        Write(() => _activationValidatorAvailable = available);
        RefreshDraftControls();
    }

    private string? ActivationRefusal()
    {
        if (_selected is not { IsBuiltIn: false, IsArchived: false, DraftConfiguration: { } draft } space)
            return "Save a Space draft before activation.";
        if (space.DraftBaseActiveRevision != space.ActiveConfigurationRevision)
            return "The active Space changed. Reconcile the saved draft in Space Builder.";
        if (draft.Shares.Count != 0 || draft.GeneratedSurface is not null)
            return "Activation requires the owning share or generated-surface validator; the saved draft is kept.";
        if (!_activationValidatorAvailable && (draft.CapabilityBindings.Count != 0 ||
            !string.IsNullOrWhiteSpace(draft.ModelPolicy?.DefaultModelId) ||
            !string.IsNullOrWhiteSpace(draft.ModelPolicy?.ProviderConstraint) ||
            draft.ModelPolicy?.RequiredCapabilities?.Count > 0 || space.ParentSpaceId is not null))
            return "Activation requires the configured model and capability owners; the saved draft is kept.";
        return null;
    }

    private SpaceEditorDraft ReadEditorDraft()
    {
        var key = SurfaceKey(SurfaceTemplate.SelectedItem);
        var generated = key is null ? null : new SpaceGeneratedSurface(key,
            string.IsNullOrWhiteSpace(SurfaceInputs.Text) ? "{}" : SurfaceInputs.Text.Trim());
        return new(Name.Text.Trim(), Description.Text.Trim(), string.IsNullOrWhiteSpace(Model.Text) ? null : Model.Text.Trim(),
            Instructions.Text.Trim(), (SpaceThinkingMode)Math.Max(0, Thinking.SelectedIndex), _examples.ToArray(), generated);
    }

    private static bool DraftMatches(SpaceEditorDraft left, SpaceEditorDraft right) =>
        left.Name == right.Name && left.Description == right.Description && left.ModelName == right.ModelName &&
        left.Instructions == right.Instructions && left.ThinkingMode == right.ThinkingMode &&
        left.GeneratedSurface == right.GeneratedSurface && left.ExamplePairs.SequenceEqual(right.ExamplePairs);

    private void RefreshDraftControls()
    {
        if (_loadingDraft) return;
        var selected = _selected;
        var legacy = selected is not null && UsesLegacyEditor(selected, ReadEditorDraft().GeneratedSurface);
        var refusal = ActivationRefusal();
        var saveAvailable = selected is { IsArchived: false } && !(legacy && selected.Shares?.Count > 0) &&
            !(selected.IsBuiltIn && !legacy) && selected.DraftBaseActiveRevision == selected.ActiveConfigurationRevision;
        Write(() => Save.Content = legacy ? "Save active legacy configuration" : "Save draft");
        Write(() => Save.SetValue(HavenProperties.Enabled, !_busy && saveAvailable && HasConfigurationChanges && !HasPendingInputs));
        Write(() => Discard.SetValue(HavenProperties.Enabled, !_busy && HasUnsavedChanges));
        var canChangeActiveSources = !_busy && !HasUnsavedChanges && selected is { IsArchived: false, DraftConfiguration: null };
        Write(() => AddFile.SetValue(HavenProperties.Enabled, canChangeActiveSources));
        Write(() => FilePermission.SetValue(HavenProperties.Enabled, canChangeActiveSources));
        foreach (var remove in Files.DescendantsAndSelf().OfType<HavenButton>().ToArray())
            Write(() => remove.SetValue(HavenProperties.Enabled, canChangeActiveSources));
        Write(() => ActivateDraft.SetValue(HavenProperties.Visibility, legacy ? HavenVisibility.Collapsed : HavenVisibility.Visible));
        Write(() => ActivateDraft.SetValue(HavenProperties.Enabled, !_busy && !HasUnsavedChanges && refusal is null));
        var state = selected is null ? string.Empty
            : selected.IsArchived ? "Restore this Space before editing."
            : !saveAvailable ? "Reconcile the current active and saved configuration in Space Builder; no draft is overwritten."
            : HasPendingInputs ? "Finish the pending example or suggestion, or discard local edits."
            : legacy ? "Legacy built-in / generated-surface editor. Saving updates the active configuration; the canonical draft owner does not yet activate these surfaces."
            : selected.DraftConfiguration is null ? "Save draft keeps the active configuration unchanged. Activate publishes a saved, validated version."
            : refusal ?? $"Saved draft {selected.DraftConfigurationRevision}. Active revision {selected.ActiveConfigurationRevision} remains in use until Activate.";
        Write(() => DraftState.Content = state);
    }

    private void SetDeletionUnavailable(SpaceDefinition? space)
    {
        // Do not present an operational destructive action without the real
        // guarded registry, conversation-store commit and retained-page owner.
        Write(() => Delete.SetValue(HavenProperties.Enabled, false));
        Write(() => Delete.Content = space?.IsBuiltIn == true ? "Built-in Space" : "Delete unavailable");
        Write(() => DeleteState.Content = space?.IsArchived == true ? ArchivedDeleteUnavailable : DeleteUnavailable);
        Write(() => DeleteState.SetValue(HavenProperties.Visibility,
            space is { IsBuiltIn: false } ? HavenVisibility.Visible : HavenVisibility.Collapsed));
        Write(() => Delete.Accessibility.Description = space?.IsBuiltIn == true
            ? "Built-in Spaces cannot be deleted."
            : space?.IsArchived == true ? ArchivedDeleteUnavailable : DeleteUnavailable);
    }

    public void SetGeneratedPreview(HavenElement? preview, string? status)
    {
        foreach (var child in GeneratedPreview.Children.ToArray()) Write(() => GeneratedPreview.Remove(child));
        if (preview is not null)
        {
            Write(() => preview.SetValue(HavenProperties.Width, HavenLength.Percent(100)));
            Write(() => GeneratedPreview.Add(preview));
            Write(() => GeneratedPreview.SetValue(HavenProperties.Visibility, HavenVisibility.Visible));
        }
        else
        {
            Write(() => GeneratedPreview.SetValue(HavenProperties.Visibility, HavenVisibility.Collapsed));
        }

        Write(() => GeneratedPreviewState.Content = status ?? string.Empty);
        Write(() => GeneratedPreviewState.SetValue(HavenProperties.Visibility, string.IsNullOrWhiteSpace(status) ? HavenVisibility.Collapsed : HavenVisibility.Visible));
    }

    public void SetLaunchAvailable(bool available)
    {
        Write(() => _launchAvailable = available);
        var canLaunch = available && _selected is { IsArchived: false };
        Write(() => Launch.SetValue(HavenProperties.Enabled, canLaunch));
        Write(() => NewConversation.SetValue(HavenProperties.Enabled, canLaunch));
        Write(() => Launch.Content = !available ? "Opening will be available when Spaces is connected to the shell"
            : _selected?.IsArchived == true ? "Restore to open"
            : _selected?.Kind == SpaceKind.Study ? "Open Study" : "Open Space");
    }

    public void SetLayoutEditorAvailable(bool available)
    {
        Write(() => ManageLayout.SetValue(HavenProperties.Enabled, available));
        Write(() => ManageLayout.Content = available ? "Manage Layout / Additional Logic" : "Manage Layout / Additional Logic · waiting for shared editor");
        Write(() => LayoutState.Content = available
            ? "Uses 9to1's shared node editor."
            : "The shared Space flow editor is not available yet; Spaces will use the shared editor rather than create a second one.");
    }

    public void SetEditWithHavenAvailable(bool available)
    {
        Write(() => _editWithHavenAvailable = available);
        Write(() => ApplySuggestedEdit.SetValue(HavenProperties.Enabled, available && _selected is not null));
        Write(() => ApplySuggestedEdit.Content = available ? "Suggest changes" : "Suggest changes · model unavailable");
    }

    internal void ApplyEditPatch(SpaceEditPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (patch.Name is not null) Write(() => Name.Text = patch.Name);
        if (patch.Description is not null) Write(() => Description.Text = patch.Description);
        if (patch.ModelName is not null) Write(() => Model.Text = patch.ModelName);
        if (patch.Instructions is not null) Write(() => Instructions.Text = patch.Instructions);
        if (patch.ThinkingMode is { } thinking) Write(() => Thinking.SelectedIndex = Math.Clamp((int)thinking, 0, ThinkingChoices.Count - 1));
        if (patch.SurfaceTemplate is not null) Write(() => SurfaceTemplate.SelectedIndex = SurfaceIndex(patch.SurfaceTemplate == "standard" ? null : patch.SurfaceTemplate));
        if (patch.SurfaceInputsJson is not null) Write(() => SurfaceInputs.Text = patch.SurfaceInputsJson);
        Write(() => EditInstruction.Text = string.Empty);
        SetStatus("Suggested changes are in the draft. Review them, then choose Save Space to persist them.");
    }

    public void SetBusy(bool busy)
    {
        Write(() => _busy = busy);
        Write(() => CreateSpace.SetValue(HavenProperties.Enabled, !busy));
        RefreshDraftControls();
        Write(() => Fork.SetValue(HavenProperties.Enabled, !busy && _selected is not null));
        Write(() => Archive.SetValue(HavenProperties.Enabled, !busy && _selected is not null));
        Write(() => AddExample.SetValue(HavenProperties.Enabled, !busy && _selected is not null));
        Write(() => ApplySuggestedEdit.SetValue(HavenProperties.Enabled, !busy && _editWithHavenAvailable && _selected is not null));
        // Busy recovery must never re-enable an unadmitted permanent deletion.
        Write(() => Delete.SetValue(HavenProperties.Enabled, false));
    }

    public void SetStatus(string? value)
    {
        Write(() => Status.Content = value ?? string.Empty);
        Write(() => Status.SetValue(HavenProperties.Visibility, string.IsNullOrWhiteSpace(value) ? HavenVisibility.Collapsed : HavenVisibility.Visible));
    }

    private void RenderExamples()
    {
        foreach (var child in Examples.Children.ToArray()) Write(() => Examples.Remove(child));
        if (_examples.Count == 0) Write(() => Examples.Add(Muted("No example pairs yet.")));
        for (var index = 0; index < _examples.Count; index++)
        {
            var pair = _examples[index];
            var row = Card();
            Write(() => row.Add(new HavenText { Content = $"You: {pair.User}" }));
            Write(() => row.Add(Muted($"9to1: {pair.Assistant}")));
            var remove = new HavenButton { Content = "Remove example", Variant = ButtonVariant.Text };
            remove.Accessibility.AccessibleName = $"Remove example {index + 1}";
            var removeIndex = index;
            var selectionEpoch = SelectionEpoch;
            remove.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                if (SelectionEpoch != selectionEpoch || removeIndex >= _examples.Count ||
                    !ReferenceEquals(_examples[removeIndex], pair)) return;
                Write(() => { _examples.RemoveAt(removeIndex); ++_draftRevision; });
                RenderExamples();
                RefreshDraftControls();
            });
            Write(() => row.Add(remove));
            Write(() => Examples.Add(row));
        }
    }

    private void RenderFiles(SpaceDefinition space)
    {
        var files = space.Files;
        var selectionEpoch = SelectionEpoch;
        foreach (var child in Files.Children.ToArray()) Write(() => Files.Remove(child));
        if (files.Count == 0)
        {
            Write(() => Files.Add(Muted("No files connected to this Space.")));
            return;
        }
        foreach (var file in files)
        {
            var row = Card();
            Write(() => row.Add(new HavenText { Content = file.DisplayName }));
            Write(() => row.Add(Muted(file.Permission == SpaceFilePermission.ReadWrite ? "Read & write" : "Read-only")));
            var remove = new HavenButton { Content = "Remove", Variant = ButtonVariant.Text };
            remove.Accessibility.AccessibleName = $"Remove {file.DisplayName} from Space";
            var request = new SpaceFileRemovalRequest(space.Id, space.Revision, space.DraftConfigurationRevision, selectionEpoch, file.Path);
            remove.Invoked += (_, _) => OwnOriginalCallback(() =>
            {
                if (_selected is not { } selected || selected.Id != request.SpaceId ||
                    selected.Revision != request.Revision || selected.DraftConfigurationRevision != request.DraftRevision ||
                    SelectionEpoch != request.SelectionEpoch)
                    return; // The old rendered file row cannot act on a replacement selection.
                RemoveFileRequested?.Invoke(this, request);
            });
            Write(() => row.Add(remove));
            Write(() => Files.Add(row));
        }
    }

    private void OnCreate(object? sender, EventArgs e) => OwnOriginalCallback(() => CreateRequested?.Invoke(this, EventArgs.Empty));

    private void OnShowArchived(object? sender, EventArgs e) => OwnOriginalCallback(() =>
    {
        if (HasUnsavedChanges)
        {
            SetStatus("Save or discard your local Space changes before changing the catalogue.");
            return;
        }
        Write(() => IncludeArchived = !IncludeArchived);
        Write(() => ShowArchived.Content = IncludeArchived ? "Hide archived" : "Show archived");
        ArchivedVisibilityChanged?.Invoke(this, IncludeArchived);
    });

    private void OnSave(object? sender, EventArgs e) => OwnOriginalCallback(SaveCurrentDraft);

    internal void SaveCurrentDraft()
    {
        if (CaptureNavigation() is not { } selection || _busy) return;
        if (HasPendingInputs)
        {
            SetStatus("Finish adding the example or applying the suggestion, or discard local edits before saving.");
            return;
        }
        if (string.IsNullOrWhiteSpace(Name.Text))
        {
            SetStatus("Give this Space a name before saving.");
            return;
        }
        if (!Save.GetValue(HavenProperties.Enabled)) return;
        var request = new SpaceEditorSaveRequest(selection, DraftRevision, ReadEditorDraft());
        OwnOriginalCallback(() =>
        {
            if (!IsEditorRequestCurrent(selection, request.EditorRevision)) return;
            SaveObservedRequested?.Invoke(this, request);
            SaveRequested?.Invoke(this, request.Draft);
        });
    }

    private void OnDiscard(object? sender, EventArgs e)
    {
        if (CaptureNavigation() is not { } selection || _busy || !HasUnsavedChanges) return;
        var request = new SpaceEditorDiscardRequest(selection, DraftRevision);
        OwnOriginalCallback(() =>
        {
            if (IsEditorRequestCurrent(selection, request.EditorRevision)) DiscardRequested?.Invoke(this, request);
        });
    }

    private void OnActivateDraft(object? sender, EventArgs e)
    {
        if (_busy || HasUnsavedChanges || ActivationRefusal() is not null ||
            CaptureNavigation() is not { } selection || _selected is not { } space) return;
        var request = new SpaceEditorActivationRequest(selection, DraftRevision, space.DraftConfigurationRevision,
            space.ActiveConfigurationRevision);
        OwnOriginalCallback(() =>
        {
            if (IsEditorRequestCurrent(selection, request.EditorRevision)) ActivateRequested?.Invoke(this, request);
        });
    }

    private void OnNewConversation(object? sender, EventArgs e)
    {
        if (CaptureNavigation() is { } request) OwnOriginalCallback(() =>
        { if (IsNavigationCurrent(request)) NewConversationRequested?.Invoke(this, request); });
    }

    private void OnLaunch(object? sender, EventArgs e)
    {
        if (CaptureNavigation() is { } request) OwnOriginalCallback(() =>
        { if (IsNavigationCurrent(request)) LaunchRequested?.Invoke(this, request); });
    }

    private void OnFork(object? sender, EventArgs e)
    {
        if (_selected is not null) OwnOriginalCallback(() => ForkRequested?.Invoke(this, _selected.Id));
    }

    private void OnArchive(object? sender, EventArgs e)
    {
        if (_selected is not null) OwnOriginalCallback(() => ArchiveRequested?.Invoke(this, _selected.Id));
    }

    private void OnDelete(object? sender, EventArgs e) => OwnOriginalCallback(ShowDeleteConfirmation);

    internal void ShowDeleteConfirmation()
    {
        if (_selected is { IsBuiltIn: false } space)
            SetStatus(space.IsArchived ? ArchivedDeleteUnavailable : DeleteUnavailable);
    }

    // A delayed or programmatic callback is also a refusal, not permission
    // to detach a row. In particular a stale ID cannot act on another Space.
    internal void ConfirmDelete(Guid id) => OwnOriginalCallback(() =>
    {
        if (_selected is { IsBuiltIn: false } space && space.Id == id)
            SetStatus(space.IsArchived ? ArchivedDeleteUnavailable : DeleteUnavailable);
    });

    private void OnAddExample(object? sender, EventArgs e) => OwnOriginalCallback(AddExampleFromInputs);

    internal void AddExampleFromInputs()
    {
        var user = ExampleUser.Text.Trim();
        var assistant = ExampleAssistant.Text.Trim();
        if (user.Length == 0 || assistant.Length == 0)
        {
            SetStatus("Example pairs need both a user message and a 9to1 response.");
            return;
        }
        Write(() => { _examples.Add(new SpaceExamplePair(user, assistant)); ++_draftRevision; });
        Write(() => ExampleUser.Text = string.Empty);
        Write(() => ExampleAssistant.Text = string.Empty);
        RenderExamples();
        SetStatus(null);
    }

    private void OnAddFile(object? sender, EventArgs e)
    {
        if (_selected is null) return;
        OwnOriginalCallback(() => AddFileRequested?.Invoke(this, FilePermission.SelectedIndex == 1 ? SpaceFilePermission.ReadWrite : SpaceFilePermission.ReadOnly));
    }

    private void OnApplySuggestedEdit(object? sender, EventArgs e)
    {
        if (_selected is null || !_editWithHavenAvailable) return;
        var instruction = EditInstruction.Text.Trim();
        if (instruction.Length == 0)
        {
            SetStatus("Describe the Space change you want first.");
            return;
        }
        OwnOriginalCallback(() => EditWithHavenRequested?.Invoke(this, instruction));
    }

    private void OnManageLayout(object? sender, EventArgs e)
    {
        if (CaptureNavigation() is { } request && ManageLayout.GetValue(HavenProperties.Enabled)) OwnOriginalCallback(() =>
        { if (IsNavigationCurrent(request)) ManageLayoutRequested?.Invoke(this, request); });
    }

    private void Write(Action effect)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _demandOriginalPublication?.Invoke();
        effect();
    }

    private void OwnOriginalCallback(Action callback)
    {
        if (_disposed) return;
        if (_originalCallbackOwner is { } owner) owner(() => { if (!_disposed) callback(); });
        else callback();
    }

    private void OnDraftChanged(object? sender, EventArgs e) => OwnOriginalCallback(() =>
    {
        if (_loadingDraft) return;
        Write(() => ++_draftRevision);
        RefreshDraftControls();
    });

    private static int SurfaceIndex(string? key) => key?.ToLowerInvariant() switch
    {
        "checklist" => 1,
        "data-grid" => 2,
        "card-deck" => 3,
        "dashboard" => 4,
        "assessment" => 5,
        "workflow" => 6,
        "custom" => 7,
        _ => 0
    };

    private static string? SurfaceKey(string? choice) => choice switch
    {
        "Checklist" => "checklist",
        "Data grid" => "data-grid",
        "Card deck" => "card-deck",
        "Dashboard" => "dashboard",
        "Assessment" => "assessment",
        "Workflow" => "workflow",
        "Custom" => "custom",
        _ => null
    };

    private T Get<T>(string name) where T : HavenElement =>
        (T)Root.DescendantsAndSelf().Single(element => element.Name == name);

    private static HavenText Muted(string content)
    {
        var text = new HavenText { Content = content };
        text.SetValue(HavenProperties.Foreground, "TextSecondary");
        text.SetValue(HavenProperties.FontSize, 11d);
        return text;
    }

    private static Container Card()
    {
        var card = new Container { Layout = HavenLayout.Vertical };
        card.SetValue(HavenProperties.Width, HavenLength.Percent(100));
        card.SetValue(HavenProperties.Padding, HavenThickness.Uniform(HavenLength.Px(10)));
        card.SetValue(HavenProperties.Gap, HavenLength.Px(4));
        card.SetValue(HavenProperties.Background, "SurfaceRaised");
        card.SetValue(HavenProperties.BorderColor, "Border");
        card.SetValue(HavenProperties.BorderWidth, HavenLength.Px(1));
        card.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(12)));
        return card;
    }

    private static Page BuildRoot()
    {
        const string markup = """
            <Page Name="SpacesRoot" Layout="Grid" Width="100%" Height="100%" Rows="Auto 1fr Auto" Gap="14px" Padding="22px" Background="Surface">
              <Container Name="Header" Row="0" Layout="Grid" Columns="1fr Auto Auto" Width="100%" Gap="8px">
                <Container Name="HeaderTitle" Column="0" Layout="Vertical" Gap="2px">
                  <Text Content="Spaces" Level="H1" />
                  <Text Content="Reusable AI workspaces with their own context, files, model behaviour and interface." Foreground="TextSecondary" FontSize="12" />
                </Container>
                <Button Name="ShowArchived" Column="1" Variant="Tertiary" Content="Show archived" MinHeight="38px" />
                <Button Name="CreateSpace" Column="2" Variant="Primary" IconKey="plus" Content="Create Space" MinHeight="38px" />
              </Container>
              <Container Name="Body" Row="1" Layout="Grid" Columns="280px 1fr" Width="100%" Height="100%" Gap="14px">
                <Container Name="PickerPanel" Column="0" Layout="Vertical" Width="100%" Height="100%" Gap="8px" Padding="10px" Background="SurfaceRaised" BorderColor="Border" BorderWidth="1px" Radius="16px">
                  <Text Content="Your Spaces" Level="H2" />
                  <Container Name="SpaceRows" Layout="Vertical" Width="100%" Height="100%" Overflow="Scroll" Clip="true" Gap="7px" />
                </Container>
                <Container Name="EditorPanel" Column="1" Layout="Vertical" Width="100%" Height="100%" Overflow="Scroll" Clip="true" Gap="10px">
                  <Text Name="EmptyState" Content="Choose a Space to edit its configuration." Foreground="TextSecondary" FontSize="13" />
                  <Container Name="Editor" Layout="Vertical" Width="100%" Gap="12px" Visibility="Collapsed">
                    <Container Name="EditorActions" Layout="Grid" Columns="1fr Auto Auto Auto" Width="100%" Gap="7px">
                      <Container Name="SelectedHeading" Column="0" Layout="Vertical" Gap="2px"><Text Name="SelectedName" Content="Space" Level="H2" /><Text Name="SelectedMeta" Content="" Foreground="TextSecondary" FontSize="11" /></Container>
                      <Button Name="Launch" Column="1" Variant="Primary" Content="Open Space" MinHeight="36px" />
                      <Button Name="Fork" Column="2" Variant="Tertiary" Content="Fork" MinHeight="36px" />
                      <Button Name="Archive" Column="3" Variant="Tertiary" Content="Archive" MinHeight="36px" />
                    </Container>
                    <Container Layout="Vertical" Gap="6px" Width="100%"><Text Content="Conversations" Level="H2" /><Button Name="NewConversation" Variant="Tertiary" Content="New chat" MinHeight="36px" /><Container Name="Conversations" Layout="Vertical" Gap="6px" Width="100%" /></Container>
                    <Container Layout="Vertical" Gap="7px" Padding="14px" Background="SurfaceRaised" BorderColor="Border" BorderWidth="1px" Radius="16px">
                      <Text Content="Describe a Space change" Level="H2" />
                      <Text Content="Tell 9to1 what you want to change. Suggested edits are applied to this draft for review and are not saved automatically." Foreground="TextSecondary" FontSize="11" />
                      <Container Layout="Grid" Columns="1fr Auto" Width="100%" Gap="8px">
                        <Input Name="EditInstruction" Column="0" Width="100%" Placeholder="e.g. Make this a deep research Space with a checklist" />
                        <Button Name="ApplySuggestedEdit" Column="1" Variant="Tertiary" Content="Suggest changes" MinHeight="38px" />
                      </Container>
                    </Container>
                    <Container Layout="Vertical" Gap="7px" Padding="14px" Background="SurfaceRaised" BorderColor="Border" BorderWidth="1px" Radius="16px">
                      <Text Content="Identity &amp; behaviour" Level="H2" />
                      <Text Content="Name" Foreground="TextSecondary" FontSize="11" /><Input Name="Name" Width="100%" Placeholder="Space name" />
                      <Text Content="Description" Foreground="TextSecondary" FontSize="11" /><Input Name="Description" Width="100%" Multiline="true" MinHeight="64px" Placeholder="What is this Space for?" />
                      <Text Content="Model" Foreground="TextSecondary" FontSize="11" /><Input Name="Model" Width="100%" Placeholder="Default model" />
                      <Text Content="Thinking" Foreground="TextSecondary" FontSize="11" /><Select Name="Thinking" Width="100%" />
                      <Text Content="Instructions" Foreground="TextSecondary" FontSize="11" /><Input Name="Instructions" Width="100%" Multiline="true" MinHeight="100px" Placeholder="How should 9to1 behave in this Space?" />
                    </Container>
                    <Container Layout="Vertical" Gap="7px" Padding="14px" Background="SurfaceRaised" BorderColor="Border" BorderWidth="1px" Radius="16px">
                      <Text Content="Examples" Level="H2" /><Text Content="Teach the Space with small user/assistant examples." Foreground="TextSecondary" FontSize="11" />
                      <Container Name="Examples" Layout="Vertical" Width="100%" Gap="6px" />
                      <Input Name="ExampleUser" Width="100%" Placeholder="Example user message" /><Input Name="ExampleAssistant" Width="100%" Multiline="true" MinHeight="64px" Placeholder="Example 9to1 response" />
                      <Button Name="AddExample" Variant="Tertiary" Content="Add example pair" MinHeight="36px" />
                    </Container>
                    <Container Layout="Vertical" Gap="7px" Padding="14px" Background="SurfaceRaised" BorderColor="Border" BorderWidth="1px" Radius="16px">
                      <Text Content="Generated surface" Level="H2" /><Text Content="Choose a trusted 9to1 GenUI template or keep the standard Space surface." Foreground="TextSecondary" FontSize="11" />
                      <Select Name="SurfaceTemplate" Width="100%" /><Input Name="SurfaceInputs" Width="100%" Multiline="true" MinHeight="80px" Placeholder="Template inputs JSON" />
                      <Text Name="GeneratedPreviewState" Content="" Foreground="TextSecondary" FontSize="11" Visibility="Collapsed" />
                      <Container Name="GeneratedPreview" Layout="Vertical" Width="100%" MinHeight="140px" Gap="8px" Padding="12px" Background="Surface" BorderColor="Border" BorderWidth="1px" Radius="14px" Visibility="Collapsed" />
                    </Container>
                    <Container Layout="Vertical" Gap="7px" Padding="14px" Background="SurfaceRaised" BorderColor="Border" BorderWidth="1px" Radius="16px">
                      <Text Content="Manage Files" Level="H2" /><Text Content="Files are scoped to this Space and carry an explicit permission." Foreground="TextSecondary" FontSize="11" />
                      <Container Layout="Grid" Columns="1fr Auto" Width="100%" Gap="8px"><Select Name="FilePermission" Column="0" Width="100%" /><Button Name="AddFile" Column="1" Variant="Tertiary" IconKey="plus" Content="Add files" MinHeight="38px" /></Container>
                      <Container Name="Files" Layout="Vertical" Width="100%" Gap="6px" />
                    </Container>
                    <Container Layout="Vertical" Gap="7px" Padding="14px" Background="SurfaceRaised" BorderColor="Border" BorderWidth="1px" Radius="16px">
                      <Text Content="Manage Layout / Additional Logic" Level="H2" /><Text Name="LayoutState" Content="" Foreground="TextSecondary" FontSize="11" /><Button Name="ManageLayout" Variant="Tertiary" Content="Manage Layout / Additional Logic" MinHeight="38px" />
                    </Container>
                    <Container Layout="Vertical" Width="100%" Gap="8px"><Text Name="DraftState" Content="" Foreground="TextSecondary" FontSize="11" /><Container Layout="Grid" Columns="1fr Auto" Width="100%" Gap="8px"><Button Name="Save" Column="0" Variant="Primary" Content="Save draft" MinHeight="40px" /><Button Name="ActivateDraft" Column="1" Variant="Primary" Content="Activate" MinHeight="40px" /></Container><Container Layout="Grid" Columns="1fr Auto" Width="100%" Gap="8px"><Button Name="Discard" Column="0" Variant="Tertiary" Content="Discard local edits" MinHeight="40px" /><Button Name="Delete" Column="1" Variant="Tertiary" IconKey="trash" Content="Delete unavailable" MinHeight="40px" /></Container></Container>
                    <Text Name="DeleteState" Content="" Foreground="TextSecondary" FontSize="11" />
                  </Container>
                </Container>
              </Container>
              <Text Name="Status" Row="2" Content="" Foreground="TextSecondary" FontSize="11" Visibility="Collapsed" />
            </Page>
            """;
        return (Page)new HavenMarkupParser().Parse(markup, "Spaces.hui");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CreateSpace.Invoked -= OnCreate;
        ShowArchived.Invoked -= OnShowArchived;
        Save.Invoked -= OnSave;
        Discard.Invoked -= OnDiscard;
        ActivateDraft.Invoked -= OnActivateDraft;
        Launch.Invoked -= OnLaunch;
        NewConversation.Invoked -= OnNewConversation;
        Fork.Invoked -= OnFork;
        Archive.Invoked -= OnArchive;
        Delete.Invoked -= OnDelete;
        AddExample.Invoked -= OnAddExample;
        AddFile.Invoked -= OnAddFile;
        ManageLayout.Invoked -= OnManageLayout;
        ApplySuggestedEdit.Invoked -= OnApplySuggestedEdit;
        foreach (var input in new[] { Name, Description, Model, Instructions, SurfaceInputs, EditInstruction, ExampleUser, ExampleAssistant }) input.TextChanged -= OnDraftChanged;
        Thinking.SelectionChanged -= OnDraftChanged;
        SurfaceTemplate.SelectionChanged -= OnDraftChanged;
        foreach (var popup in Root.Children.OfType<PopupMenu>().ToArray()) popup.Dismiss();
    }
}
