using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Avalonia.Platform.Storage;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Events;
using Haven.Desktop.ViewModels;

namespace Haven.Desktop.Views.Pages.ContainerSettings;

public sealed partial class ContainerSettingsPage : UserControl, ICuiActionDispatcher
{
    private ContainerDefinition _original;
    private readonly CuiControlLoader _loader = new(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
    private readonly CuiViewModel _state = new();
    private readonly Dictionary<string, Button> _actions = new();
    private readonly HavenEventBus? _bus;
    private bool _busy, _confirmed;
    private CancellationTokenSource? _holding;
    private readonly IContainerRepository _repository;
    private readonly Func<Task> _saved;
    private readonly Func<Task>? _closed;
    private string _name;
    private string _rootPath;
    private string _context;
    private string _instructions;
    private string _status = "Changes are stored locally.";
    private bool _isDeleted;
    private bool _isDeleteConfirming;

    public new event PropertyChangedEventHandler? PropertyChanged;

    public ContainerSettingsPage(
        HavenEventBus? bus,
        ContainerItemViewModel item,
        IContainerRepository repository,
        Func<Task> saved,
        Func<Task>? closed = null)
    {
        _original = item.Definition;
        _bus = bus;
        _repository = repository;
        _saved = saved;
        _closed = closed;
        _name = item.Definition.Name;
        _rootPath = item.Definition.RootPath ?? string.Empty;
        _context = item.Definition.Context;
        _instructions = item.Definition.Instructions;
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsDeleted && !string.IsNullOrWhiteSpace(Name));
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => !IsDeleted && IsDeleteConfirming && _confirmed);
        ArchiveCommand = new AsyncRelayCommand(ArchiveAsync, () => !IsDeleted);
        RequestDeleteCommand = new RelayCommand(() => IsDeleteConfirming = true);
        CancelDeleteCommand = new RelayCommand(() => IsDeleteConfirming = false);
        DiscardChangesCommand = new AsyncRelayCommand(DiscardChangesAsync);
        _state.OnInput("Title", text => { if (text is string title) Name = title; });
        _state.OnInput("Folder", text => { if (text is string path) RootPath = path; });
        _state.OnInput("Context", text => { if (text is string context) Context = context; });
        _state.OnInput("Instructions", text => { if (text is string instructions) Instructions = instructions; });
        PropertyChanged += (_, args) =>
        {
            if (!_busy && args.PropertyName is nameof(Name) or nameof(RootPath) or nameof(Context) or nameof(Instructions))
                Status = "Unsaved changes";
            Publish();
        };
        Publish();
        _loader.SetBindingContext(_state);
        _loader.SetActionDispatcher(this);
        var (root, diagnostics) = _loader.LoadMarkup(Markup, "ContainerSettings.cui");
        if (root == null || diagnostics.Any(entry => entry.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("Could not open the settings editor.");
        _loader.WireBindings(root);
        Content = root;
        var controls = root.GetLogicalDescendants().OfType<Button>().ToArray();
        foreach (var key in new[] { "Save", "Discard", "Archive", "Delete", "CancelDelete", "ConfirmDelete" })
        {
            var button = controls.Single(control => control.Name == "Container" + key);
            _actions.Add(key, button);
            var path = EventPath(key);
            bus?.RegisterElement(path, button);
            bus?.WirePointerEvents(path, button);
        }
        BindConfirmation(_actions["ConfirmDelete"]);
        DetachedFromVisualTree += (_, _) => StopHolding();
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    public string Eyebrow => _original.Mode switch { HavenMode.Chat => "CHAT GROUP SETTINGS", HavenMode.Study => "SUBJECT SETTINGS", HavenMode.Tasks => "TASK GROUP SETTINGS", _ => "PROJECT SETTINGS" };
    public string ItemLabel => _original.Mode switch { HavenMode.Chat => "chat group", HavenMode.Study => "subject", HavenMode.Tasks => "task group", _ => "project" };
    public string ArchiveLabel => "Archive " + ItemLabel;
    public string DeleteLabel => "Delete " + ItemLabel;
    public new string Name { get => _name; set { if (SetProperty(ref _name, value)) SaveCommand.RaiseCanExecuteChanged(); } }
    public string RootPath { get => _rootPath; set => SetProperty(ref _rootPath, value); }
    public string Context { get => _context; set => SetProperty(ref _context, value); }
    public string Instructions { get => _instructions; set => SetProperty(ref _instructions, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsDeleted { get => _isDeleted; private set { if (!SetProperty(ref _isDeleted, value)) return; SaveCommand.RaiseCanExecuteChanged(); DeleteCommand.RaiseCanExecuteChanged(); ArchiveCommand.RaiseCanExecuteChanged(); } }
    public bool IsDeleteConfirming { get => _isDeleteConfirming; private set => SetProperty(ref _isDeleteConfirming, value); }
    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public AsyncRelayCommand ArchiveCommand { get; }
    public RelayCommand RequestDeleteCommand { get; }
    public RelayCommand CancelDeleteCommand { get; }
    public AsyncRelayCommand DiscardChangesCommand { get; }

    public void SetRootPath(string path) => RootPath = path;

    private async Task SaveAsync()
    {
        try
        {
            var definition = _original with
            {
                Name = Name.Trim(),
                RootPath = string.IsNullOrWhiteSpace(RootPath) ? null : Path.GetFullPath(RootPath.Trim()),
                Context = Context.Trim(),
                Instructions = Instructions.Trim(),
                UpdatedAt = DateTimeOffset.UtcNow
            };
            await _repository.UpsertAsync(definition, CancellationToken.None);
            _original = definition;
            Name = definition.Name;
            RootPath = definition.RootPath ?? "";
            Context = definition.Context;
            Instructions = definition.Instructions;
            await _saved();
            Status = "Settings saved.";
            if (_closed is not null) await _closed();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status = "Could not finish saving. Check the folder and reopen settings to review changes.";
        }
    }

    private async Task DiscardChangesAsync()
    {
        Name = _original.Name;
        RootPath = _original.RootPath ?? string.Empty;
        Context = _original.Context;
        Instructions = _original.Instructions;
        Status = "Changes discarded.";
        if (_closed is not null) await _closed();
    }

    private async Task DeleteAsync()
    {
        try
        {
            await _repository.DeleteAsync(_original.Id, CancellationToken.None);
            IsDeleted = true;
            await _saved();
            Status = "Deleted. Saved conversations remain in history.";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status = IsDeleted ? "Deleted. Reopen the list to refresh it." : $"Could not delete this {ItemLabel}.";
        }
    }

    private async Task ArchiveAsync()
    {
        try
        {
            await _repository.UpsertAsync(_original with { IsArchived = true, UpdatedAt = DateTimeOffset.UtcNow }, CancellationToken.None);
            IsDeleted = true;
            await _saved();
            Status = $"{string.Concat(char.ToUpperInvariant(ItemLabel[0]), ItemLabel[1..])} archived. Restore it from Archive when needed.";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Status = IsDeleted ? "Archived. Reopen the list to refresh it." : $"Could not archive this {ItemLabel}."; }
    }

    public IReadOnlyDictionary<string, Button> GetActionButtons() => _actions;

    private static string EventPath(string key) => "ContainerSettings.Actions." + (key switch
    {
        "Delete" => "RequestDelete", "ConfirmDelete" => "Delete", _ => key
    });

    private void Publish()
    {
        _state.Set("Heading", Eyebrow);
        _state.Set("Title", Name);
        _state.Set("Folder", RootPath);
        _state.Set("Context", Context);
        _state.Set("Instructions", Instructions);
        _state.Set("Status", _busy ? "Working…" : Status);
        _state.Set("ArchiveLabel", ArchiveLabel);
        _state.Set("DeleteLabel", DeleteLabel);
        _state.Set("Question", $"Permanently delete this {ItemLabel}? Saved conversations remain in history.");
        _state.Set("CanEdit", !IsDeleted && !_busy && !IsDeleteConfirming);
        _state.Set("CanSave", !IsDeleted && !_busy && !string.IsNullOrWhiteSpace(Name) && !IsDeleteConfirming);
        _state.Set("Confirming", !IsDeleted && IsDeleteConfirming && !_busy);
        if (_holding == null) _state.Set("Hold", "Hold to delete · 5 s");
    }

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_busy || IsDeleted || !IsEffectivelyVisible ||
            IsDeleteConfirming && command != "CancelDelete" && !(command == "ConfirmDelete" && _confirmed)) return;
        if (command == "ConfirmDelete" && (!_confirmed || !IsDeleteConfirming)) return;
        _busy = true;
        try
        {
            Publish();
            if (_actions.ContainsKey(command)) _bus?.Fire(EventPath(command));
            switch (command)
            {
                case "Browse":
                    if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
                    { Status = "Folder selection is unavailable."; break; }
                    var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    { Title = "Choose workspace folder", AllowMultiple = false });
                    using (var folder = folders.FirstOrDefault())
                    {
                        if (folder == null || !IsEffectivelyVisible || cancellationToken.IsCancellationRequested) return;
                        if (folder.TryGetLocalPath() is { } path) SetRootPath(path);
                        else Status = "Select a local folder.";
                    }
                    break;
                case "Save" when SaveCommand.CanExecute(null): await SaveCommand.ExecuteAsync(); break;
                case "Discard": await DiscardChangesCommand.ExecuteAsync(); break;
                case "Archive": await ArchiveCommand.ExecuteAsync(); break;
                case "Delete": RequestDeleteCommand.Execute(null); break;
                case "CancelDelete": StopHolding(); CancelDeleteCommand.Execute(null); break;
                case "ConfirmDelete" when DeleteCommand.CanExecute(null): await DeleteCommand.ExecuteAsync(); break;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status = "Could not finish this action. Reopen settings and check the current values.";
        }
        finally { _busy = false; Publish(); }
    }

    private void BindConfirmation(Button confirm)
    {
        confirm.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (!args.GetCurrentPoint(confirm).Properties.IsLeftButtonPressed) return;
            args.Handled = true;
            args.Pointer.Capture(confirm);
            BeginHold(confirm, args.Pointer, null);
        }, RoutingStrategies.Tunnel);
        confirm.AddHandler(PointerReleasedEvent, (_, args) =>
        {
            StopHolding();
            if (args.Pointer.Captured == confirm) args.Pointer.Capture(null);
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        confirm.PointerCaptureLost += (_, _) => StopHolding();
        confirm.PointerExited += (_, _) => StopHolding();
        confirm.LostFocus += (_, _) => StopHolding();
        confirm.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key is not (Key.Enter or Key.Space) || args.KeyModifiers != KeyModifiers.None)
            { StopHolding(); return; }
            args.Handled = true;
            BeginHold(confirm, null, args.Key);
        }, RoutingStrategies.Tunnel);
        confirm.AddHandler(KeyUpEvent, (_, _) => StopHolding(), RoutingStrategies.Tunnel);
    }

    private void StopHolding()
    {
        _holding?.Cancel();
        _holding = null;
        _state.Set("Hold", "Hold to delete · 5 s");
    }

    private async void BeginHold(Button button, IPointer? pointer, Key? key)
    {
        if (_holding != null || _busy || !IsDeleteConfirming || IsDeleted) return;
        using var lifetime = _holding = new CancellationTokenSource();
        try
        {
            var start = System.Diagnostics.Stopwatch.StartNew();
            while (start.Elapsed < CuiMotion.HoldToConfirm)
            {
                _state.Set("Hold", $"Hold to delete · {Math.Ceiling((CuiMotion.HoldToConfirm - start.Elapsed).TotalSeconds)} s");
                await Task.Delay(100, lifetime.Token);
            }
            if (lifetime.IsCancellationRequested || !button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                TopLevel.GetTopLevel(button) is not Window { IsActive: true } ||
                (key == null ? pointer?.Captured != button || !button.IsPointerOver : !button.IsFocused)) return;
            _confirmed = true;
            await DispatchAsync("ConfirmDelete", null);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            _confirmed = false;
            if (ReferenceEquals(lifetime, _holding)) StopHolding();
            if (pointer != null && pointer.Captured == button) pointer.Capture(null);
        }
    }

    private const string Markup = """
        <Cui id="container.settings" version="1">
          <Page AccessibleName="Workspace settings">
            <Container Type="Vertical Stack" VerticalScrolling="True" HorizontalScrolling="False" MaxWidth="920" FollowContentWidth="True" Padding="20" CellGap="16">
              <Text Text="{Binding Heading}" FontRole="PageTitle" FontSize="22" />
              <Container Type="Vertical Stack" CellGap="12" Padding="18" CornerRadius="14" Background="{Resource CuiPanelBrush}" BorderColor="{Resource CuiLineBrush}" BorderWidth="1" IsEnabled="{Binding CanEdit}">
                <Text Text="Name" FontWeight="SemiBold" />
                <Input Type="Text" AccessibleName="Name" Value="{Binding Title, Mode=TwoWay}" />
                <Text Text="Workspace folder" FontWeight="SemiBold" />
                <Container Type="Grid" ColumnSizes="1fr Auto" CellGap="8">
                  <Input Type="Text" AccessibleName="Workspace folder" Value="{Binding Folder, Mode=TwoWay}" PlaceholderText="Choose a local folder" />
                  <Button Action="Browse" Column="1" Content="Browse…" />
                </Container>
                <Text Text="Shared context" FontWeight="SemiBold" />
                <Input Type="Long" AccessibleName="Shared context" Value="{Binding Context, Mode=TwoWay}" MinHeight="110" />
                <Text Text="Instructions" FontWeight="SemiBold" />
                <Input Type="Long" AccessibleName="Instructions" Value="{Binding Instructions, Mode=TwoWay}" MinHeight="110" />
                <Container Type="Wrap" CellGap="8">
                  <Button id="ContainerSave" Action="Save" Content="Save changes" AccentRole="Primary" IsEnabled="{Binding CanSave}" />
                  <Button id="ContainerDiscard" Action="Discard" Content="Discard changes" />
                </Container>
              </Container>
              <Text Text="{Binding Status}" TextWrapping="Wrap" Role="status" />
              <Container Type="Wrap" CellGap="8" IsVisible="{Binding CanEdit}">
                <Button id="ContainerArchive" Action="Archive" Content="{Binding ArchiveLabel}" />
                <Button id="ContainerDelete" Action="Delete" Content="{Binding DeleteLabel}" AccentRole="Negative" />
              </Container>
              <Container Type="Vertical Stack" CellGap="10" Padding="16" CornerRadius="14" Background="{Resource CuiPanelBrush}" IsVisible="{Binding Confirming}">
                <Text Text="{Binding Question}" TextWrapping="Wrap" />
                <Container Type="Wrap" CellGap="8">
                  <Button id="ContainerCancelDelete" Action="CancelDelete" Content="Cancel" />
                  <Button id="ContainerConfirmDelete" Content="{Binding Hold}" AccentRole="Negative" AccessibleName="Hold for five seconds to delete permanently" />
                </Container>
              </Container>
            </Container>
          </Page>
        </Cui>
        """;
}
