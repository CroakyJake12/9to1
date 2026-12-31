using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Pages.WorkspaceEditor;

public sealed partial class WorkspaceEditorPage : ICuiWritableBindingContext, ICuiActionDispatcher
{
    private readonly CuiControlLoader _loader = new();
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy, _ready, _languageAvailable, _disposed, _narrow;
    private string _pane = "History";
    private long _navigationId;
    private CuiTextSelection? _selection;
    private readonly Dictionary<string, AsyncRelayCommand> _commands = [];
    private readonly Dictionary<string, AsyncRelayCommand> _results = [];

    private void MountEditor()
    {
        _commands["save"] = SaveCommand;
        _commands["undo"] = UndoCommand;
        _commands["redo"] = RedoCommand;
        _commands["rollback"] = RollbackCommand;
        _commands["forward"] = RollforwardCommand;
        _commands["branch"] = BranchAfterRollbackCommand;
        _commands["reload"] = ReloadCommand;
        _commands["comment"] = AddCommentCommand;
        _commands["definition"] = GoToDefinitionCommand;
        _commands["references"] = FindReferencesCommand;
        _commands["complete"] = LoadCompletionsCommand;
        _commands["actions"] = LoadCodeActionsCommand;
        _commands["rename"] = RenameSymbolCommand;
        _commands["tokens"] = RefreshSemanticTokensCommand;
        _loader.SetBindingContext(this);
        _loader.SetActionDispatcher(this);
        var parser = new CuiRichParser();
        var document = parser.Parse(EditorMarkup, "WorkspaceEditor.cui");
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The workspace editor could not be opened.");
        var root = _loader.TryLoad(document).Root ?? throw new InvalidDataException("The workspace editor could not be loaded.");
        base.Content = root;
        _loader.WireBindings(root);
        NavigationRequested += (_, _) => ApplyNavigation();
        SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 760;
            if (_narrow == narrow) return;
            _narrow = narrow;
            RefreshSurface();
        };
        void OnEditorLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
        {
            Loaded -= OnEditorLoaded;
            if (this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(input =>
                AutomationProperties.GetAutomationId(input) == "workspace-source") is { } editor)
            {
                editor.AcceptsTab = true;
                editor.PropertyChanged += (_, change) =>
                {
                    if (change.Property == TextBox.CaretIndexProperty || change.Property == TextBox.SelectionEndProperty ||
                        change.Property == TextBox.SelectionStartProperty)
                        SetEditorSelection(editor.SelectedText ?? "", editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd);
                };
            }
            ApplyNavigation();
        }
        Loaded += OnEditorLoaded;
        KeyDown += async (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Control || e.Key != Key.S || !Available("save")) return;
            e.Handled = true;
            await DispatchAsync("save", null);
        };
    }

    private void ApplyNavigation()
    {
        if (!_ready || TakeRequestedNavigation() is not { } range) return;
        try
        {
            var start = OffsetAt(Content, range.Start);
            var end = OffsetAt(Content, range.End);
            _selection = CuiTextSelection.ForText(++_navigationId, Content, start, Math.Max(0, end - start));
            RaisePropertyChanged("EditorSelection");
        }
        catch (InvalidOperationException) { Status = "This location is outside the current file."; }
    }

    private void RefreshSurface()
    {
        if (!_disposed) PropertyChanged?.Invoke(this, new(null));
    }

    private async Task CheckLanguageAvailabilityAsync()
    {
        if (RuntimeSafetyState.IsSafeMode || App.Services?.GetService<ICodeIntelligenceService>() is not { } service ||
            AdvancedCode is null) return;
        try
        {
            var status = await service.GetStatusAsync(_file.Root, RelativePath, _lifetime.Token);
            _languageAvailable = status.LanguageServer is { IsConfigured: true, IsExecutableAvailable: true };
            RefreshSurface();
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _languageAvailable = false;
            RefreshSurface();
        }
    }

    private bool Available(string action)
    {
        if (_disposed || _busy) return false;
        if (action == "reload") return !IsDirty && !RequiresBranchAfterRollback;
        if (!_ready) return false;
        if (IsDirty && action is ("undo" or "redo" or "rollback" or "forward" or "rename" or "actions")) return false;
        if (RequiresBranchAfterRollback && action is not ("forward" or "branch" or "comment")) return false;
        if (action == "connect") return _languageAvailable && !RuntimeSafetyState.IsSafeMode;
        return _commands.TryGetValue(action, out var command) && command.CanExecute(null);
    }

    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Title" => Title, "Breadcrumb" => ProjectName + " / " + RelativePath,
            "Content" => Content, "EditorSelection" => _selection, "CanEdit" => CanEdit && !_busy,
            "Status" => Status, "DirtyLabel" => DirtyLabel, "CaretLocation" => CaretLocation,
            "Columns" => _narrow ? "1fr" : "1fr 310", "Rows" => _narrow ? "2fr 1fr" : "1fr",
            "SideColumn" => _narrow ? 0 : 1, "SideRow" => _narrow ? 1 : 0,
            "History" => _pane == "History", "Discussion" => _pane == "Discussion",
            "Code" => _pane == "Code", "Tools" => _languageAvailable && !RequiresBranchAfterRollback,
            "Versions" => Versions.Select(item => new Dictionary<string, object?>
            {
                ["Key"] = item.Definition.Id.ToString("D"), ["Label"] = item.Label + "  " + item.Changes,
                ["Selected"] = item == SelectedVersion
            }).ToArray(),
            "Comments" => string.Join("\n\n", Comments.Select(item => $"{item.Time} · {item.Selection}\n{item.Prompt}")),
            "Changes" => string.Join("\n", Changelog.Take(100)), "CommentPrompt" => CommentPrompt,
            "SelectedSnippet" => Truncate(SelectedSnippet, 180), "ShowDiff" => ShowDiff, "DiffText" => DiffText,
            "LanguageFeatureStatus" => LanguageFeatureStatus, "RenameDraft" => RenameDraft,
            "Rename" => _languageCapabilities.Rename && !IsDirty,
            "Results" => _results.Select(pair => new Dictionary<string, object?>
            {
                ["Key"] = pair.Key, ["Label"] = _resultLabels[pair.Key]
            }).ToArray(),
            "Tokens" => string.Join("\n", SemanticTokens.Take(100).Select(token => token.Display)),
            _ when path.StartsWith("Offer", StringComparison.Ordinal) => Available(path[5..].ToLowerInvariant()),
            _ => null
        };
        return value is not null || path == "EditorSelection";
    }

    private readonly Dictionary<string, string> _resultLabels = [];
    private void ClearResults()
    {
        _results.Clear();
        _resultLabels.Clear();
        RaisePropertyChanged("Results");
    }

    public bool TrySetValue(string path, object? value)
    {
        if (_busy || _disposed || value is not string text) return false;
        switch (path)
        {
            case "Content" when CanEdit:
                if (Content == text) return true;
                Content = text;
                _selection = null;
                break;
            case "CommentPrompt": CommentPrompt = text; RaisePropertyChanged("OfferComment"); break;
            case "RenameDraft": RenameDraft = text; RaisePropertyChanged("OfferRename"); break;
            default: return false;
        }
        return true;
    }

    public async ValueTask DispatchAsync(string action, object? parameter, CancellationToken token = default)
    {
        if (_busy || _disposed || token.IsCancellationRequested) return;
        if (action is "History" or "Discussion" or "Code")
        {
            _pane = action;
            RefreshSurface();
            return;
        }
        if (action == "select" && parameter is string key)
        {
            SelectedVersion = Versions.FirstOrDefault(item => item.Definition.Id.ToString("D") == key);
            RefreshSurface();
            return;
        }
        if (action == "compare") { ToggleDiff(); return; }
        if (action == "interrupt") { InterruptCommand.Execute(null); return; }
        AsyncRelayCommand? run = null;
        if (action == "result")
        {
            if (!CanEdit || parameter is not string id || !_results.TryGetValue(id, out run) || !run.CanExecute(null)) return;
        }
        else if (!Available(action)) return;
        else if (action != "connect") run = _commands[action];
        _busy = true;
        try
        {
            RefreshSurface();
            if (action == "complete") Completions.Clear();
            if (action is "actions" or "rename") CodeActions.Clear();
            if (action == "definition") Definitions.Clear();
            if (action == "references") References.Clear();
            if (action == "connect") await RefreshAdvancedLanguageFeaturesAsync();
            else await run!.ExecuteAsync();
            ClearResults();
            void Add(string label, AsyncRelayCommand command)
            {
                if (!command.CanExecute(null)) return;
                var id = Guid.NewGuid().ToString("N");
                _results[id] = command;
                _resultLabels[id] = label;
            }
            if (action == "complete") foreach (var item in Completions) Add(item.Label + " · " + item.Detail, item.ApplyCommand);
            if (action is "actions" or "rename") foreach (var item in CodeActions) Add(item.Title + " · " + item.Detail, item.ApplyCommand);
            if (action == "definition") foreach (var item in Definitions) Add(item.Location, item.OpenCommand);
            if (action == "references") foreach (var item in References) Add(item.Location, item.OpenCommand);
        }
        catch (Exception error) { Status = "Could not complete this action. " + error.Message; }
        finally { _busy = false; RefreshSurface(); }
    }

    private const string EditorMarkup = """
        <Cui id="workspace.editor" version="1">
          <Actions>
            <Action name="select" command="select" parameter="{Binding version.Key}" />
            <Action name="result" command="result" parameter="{Binding result.Key}" />
          </Actions>
          <Page OwnsBackdrop="True" Background="{Resource CuiWorkspaceBrush}">
            <Container Type="Grid" RowSizes="Auto 1fr Auto Auto" CellGap="10" Padding="14">
              <Container Type="Wrap" CellGap="7">
                <Text Text="{Binding Title}" FontSize="19" FontWeight="700" VerticalAlignment="Center" />
                <Text Text="{Binding DirtyLabel}" VerticalAlignment="Center" />
                <Button Content="Save" Action="save" AccentRole="Primary" IsVisible="{Binding OfferSave}" />
                <Button Content="Undo" Action="undo" IsVisible="{Binding OfferUndo}" />
                <Button Content="Redo" Action="redo" IsVisible="{Binding OfferRedo}" />
                <Button Content="Compare" Action="compare" Selected="{Binding ShowDiff}" />
                <Button Content="Reload" Action="reload" IsVisible="{Binding OfferReload}" />
                <Button Content="History" Action="History" Selected="{Binding History}" />
                <Button Content="Comments" Action="Discussion" Selected="{Binding Discussion}" />
                <Button Content="Code tools" Action="Code" Selected="{Binding Code}" IsVisible="{Binding Tools}" />
                <Button Content="Roll forward" Action="forward" IsVisible="{Binding OfferForward}" />
                <Button Content="Branch and continue" Action="branch" IsVisible="{Binding OfferBranch}" />
              </Container>
              <Container Row="1" Type="Grid" ColumnSizes="{Binding Columns}" RowSizes="{Binding Rows}" CellGap="12">
                <Input id="workspace-source" Type="Text" Value="{Binding Content}" TextSelection="{Binding EditorSelection}" AccessibleName="Source" Multiline="True" TextWrapping="NoWrap" FontFamily="monospace" FontSize="14" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" Interactive="{Binding CanEdit}" MinWidth="0" MinHeight="0" />
                <Container Type="Vertical Stack" VerticalScrolling="True" Column="{Binding SideColumn}" Row="{Binding SideRow}" CellGap="10" Padding="14" CornerRadius="14" Background="{Resource CuiPanelBrush}">
                  <Text Text="{Binding Breadcrumb}" TextWrapping="Wrap" FontSize="12" Foreground="{Resource CuiTextSoftBrush}" />
                  <Container Type="Vertical Stack" CellGap="8" IsVisible="{Binding History}">
                    <Text Text="Version history" FontSize="17" FontWeight="700" />
                    <Button Content="Roll back to before selection" Action="rollback" IsVisible="{Binding OfferRollback}" />
                    <Repeat id="versions" Source="{Binding Versions}" As="version" Key="{Binding version.Key}">
                      <Button Content="{Binding version.Label}" Action="select" Selected="{Binding version.Selected}" SelectionRole="Navigation" HorizontalContentAlignment="Left" />
                    </Repeat>
                    <Text Text="{Binding Changes}" TextWrapping="Wrap" />
                  </Container>
                  <Container Type="Vertical Stack" CellGap="8" IsVisible="{Binding Discussion}">
                    <Text Text="Comments" FontSize="17" FontWeight="700" />
                    <Text Text="{Binding SelectedSnippet}" TextWrapping="Wrap" />
                    <Input Type="Text" Value="{Binding CommentPrompt}" Multiline="True" MinHeight="70" PlaceholderText="Add a comment" AccessibleName="Comment on selection or file" />
                    <Button Content="Add comment" Action="comment" IsVisible="{Binding OfferComment}" />
                    <Button Content="Interrupt" Action="interrupt" />
                    <Text Text="{Binding Comments}" TextWrapping="Wrap" />
                  </Container>
                  <Container Type="Vertical Stack" CellGap="8" IsVisible="{Binding Code}">
                    <Text Text="Language server" FontSize="17" FontWeight="700" />
                    <Button Content="Check server" Action="connect" IsVisible="{Binding OfferConnect}" />
                    <Text Text="{Binding LanguageFeatureStatus}" TextWrapping="Wrap" Role="status" />
                    <Container Type="Wrap" CellGap="6">
                      <Button Content="Definition" Action="definition" IsVisible="{Binding OfferDefinition}" />
                      <Button Content="References" Action="references" IsVisible="{Binding OfferReferences}" />
                      <Button Content="Complete" Action="complete" IsVisible="{Binding OfferComplete}" />
                      <Button Content="Code actions" Action="actions" IsVisible="{Binding OfferActions}" />
                      <Button Content="Tokens" Action="tokens" IsVisible="{Binding OfferTokens}" />
                    </Container>
                    <Input Type="Text" Value="{Binding RenameDraft}" PlaceholderText="New symbol name" AccessibleName="New symbol name" IsVisible="{Binding Rename}" />
                    <Button Content="Review rename" Action="rename" IsVisible="{Binding OfferRename}" />
                    <Repeat id="language-results" Source="{Binding Results}" As="result" Key="{Binding result.Key}">
                      <Button Action="result" HorizontalContentAlignment="Left">
                        <Text Text="{Binding result.Label}" TextWrapping="Wrap" />
                      </Button>
                    </Repeat>
                    <Text Text="{Binding Tokens}" TextWrapping="Wrap" />
                  </Container>
                </Container>
              </Container>
              <Container Row="2" Type="Vertical Stack" MaxHeight="180" VerticalScrolling="True" IsVisible="{Binding ShowDiff}">
                <Text Text="{Binding DiffText}" TextWrapping="Wrap" FontFamily="monospace" />
              </Container>
              <Container Row="3" Type="Wrap" CellGap="12">
                <Text Text="{Binding CaretLocation}" FontWeight="650" />
                <Text Text="{Binding Status}" Role="status" TextWrapping="Wrap" />
              </Container>
            </Container>
          </Page>
        </Cui>
        """;
}
