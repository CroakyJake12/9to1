using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using HavenOS.Files.NativeHost;

namespace Haven.Desktop.Views.Pages.Files;

/// <summary>Offers the matching workspaces observed by Files, the native picker and, only when
/// no match was found, the option to start a new workspace. Files rechecks ownership on use.</summary>
internal sealed class FilesWorkspaceRecoveryPage : UserControl, ICuiActionDispatcher, ICuiActionAvailability
{
    private readonly FilesWorkspaceRootObservation _observation;
    private readonly Func<string, CancellationToken, Task> _relocate;
    private readonly Func<CancellationToken, Task> _chooseOther;
    private readonly Func<CancellationToken, Task> _createNew;
    private readonly CuiControlLoader _loader = new(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
    private readonly CuiViewModel _state = new();
    private readonly List<Task> _originalActions = [];
    private bool _busy, _retired, _settled, _configured;

    internal FilesWorkspaceRecoveryPage(FilesWorkspaceRootObservation observation,
        Func<string, CancellationToken, Task> relocate, Func<CancellationToken, Task> chooseOther,
        Func<CancellationToken, Task> createNew)
    {
        Dispatcher.UIThread.VerifyAccess();
        _observation = observation; _relocate = relocate; _chooseOther = chooseOther; _createNew = createNew;
    }

    internal void Initialize(CuiThemePreferenceContext? theme = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        using var stream = typeof(FilesWorkspaceRecoveryPage).Assembly.GetManifestResourceStream("Haven.Desktop.Files.WorkspaceRecovery.cui")
            ?? throw new InvalidDataException("The Files workspace recovery document is missing.");
        using var reader = new StreamReader(stream);
        var document = new CuiDocumentSource(reader.ReadToEnd(), "FilesWorkspaceRecovery.cui").Document;
        var roots = _observation.DiscoveredRoots;
        var location = _observation.RegisteredRoot is { Length: > 0 } previous
            ? $"Files can’t open your 9to1 folder at {previous}."
            : "Files can’t read the saved location of your 9to1 folder.";
        _state.Set("Detail", location + "\n" + (roots.Count switch
        {
            0 => "Choose the folder you moved or start a new workspace. A new workspace won’t include your old files.",
            1 => "The 9to1 folder was found again. Check the location before using it.",
            _ => "Several folders match your workspace. Choose the one you want to use."
        }));
        _state.Set("Folders", roots.Select((path, index) => new Dictionary<string, object?>
        {
            ["key"] = index, ["path"] = path, ["label"] = "Use the 9to1 folder at " + path
        }).ToArray());
        _state.Set("OfferNew", roots.Count == 0);
        _state.Set("NewLocation", "Planned location · " + _observation.DefaultRoot);
        _state.Set("NewLabel", "Create a new 9to1 folder. Planned location " + _observation.DefaultRoot);
        SetStatus("");
        UpdateAvailability();
        _loader.SetSurface("Files", "files");
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        _loader.SetBindingContext(_state);
        _loader.SetActionDispatcher(this);
        var loaded = _loader.TryLoad(document);
        if (loaded.Root is null || loaded.Diagnostics.Any(row => row.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The Files workspace recovery document could not be rendered.");
        _loader.WireBindings(loaded.Root);
        Content = loaded.Root;
    }

    internal string Status => _state.Get("Status") as string ?? string.Empty;
    internal string Detail => _state.Get("Detail") as string ?? string.Empty;
    internal Task WhenActionsIdleAsync() => _loader.WhenActionsIdleAsync();
    internal bool IsAlive => !_retired;

    public bool? IsActionAvailable(string command) => command switch
    {
        "files.recovery.use-found" => !_busy && !_retired && !_settled && !_configured && _observation.DiscoveredRoots.Count >= 1,
        "files.recovery.choose-other" => !_busy && !_retired && !_settled && !_configured,
        "files.recovery.create-new" => !_busy && !_retired && !_settled && !_configured && _observation.DiscoveredRoots.Count == 0,
        _ => null,
    };

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (IsActionAvailable(command) != true) throw new InvalidOperationException("This Files recovery action is unavailable.");
        // Retain the operation before a binding notification or native picker can re-enter close.
        _busy = true;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actual = RunAsync(start.Task, command, parameter, cancellationToken);
        _originalActions.RemoveAll(row => row.IsCompletedSuccessfully);
        _originalActions.Add(actual);
        start.SetResult();
        return new(actual);
    }

    private async Task RunAsync(Task start, string command, object? parameter, CancellationToken token)
    {
        await start;
        try
        {
            UpdateAvailability();
            token.ThrowIfCancellationRequested();
            if (_retired) return;
            switch (command)
            {
                case "files.recovery.use-found":
                    var roots = _observation.DiscoveredRoots;
                    // Older callers may omit the path only for a single unambiguous match.
                    var target = parameter is null && roots.Count == 1 ? roots[0] : parameter as string;
                    if (target is null || !roots.Contains(target, StringComparer.Ordinal))
                    {
                        SetStatus("Choose a matching 9to1 folder from the list.");
                        return;
                    }
                    SetStatus("Checking the selected folder…");
                    await _relocate(target, token);
                    break;
                case "files.recovery.choose-other":
                    await _chooseOther(token);
                    break;
                case "files.recovery.create-new":
                    SetStatus("Creating the new 9to1 folder…");
                    await _createNew(token);
                    break;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            SetStatus(_settled
                ? "Files saved your choice but couldn’t open the workspace. Close this tab and reopen Files."
                : "Files couldn’t open the folder. " + error.Message.Split('\n', 2)[0]);
        }
        finally { _busy = false; UpdateAvailability(); }
    }

    internal void SetStatus(string message)
    {
        _state.Set("Status", message);
        _state.Set("HasStatus", message.Length != 0);
    }
    internal void MarkSettled()
    {
        _settled = true;
        UpdateAvailability();
        SetStatus("Opening Files…");
    }
    private void UpdateAvailability()
    {
        _state.Set("CanUseFound", IsActionAvailable("files.recovery.use-found") == true);
        _state.Set("CanChoose", IsActionAvailable("files.recovery.choose-other") == true);
        _state.Set("CanCreate", IsActionAvailable("files.recovery.create-new") == true);
    }

    /// <summary>Keep the same presentation root while the session takes over with its configured Files view.</summary>
    internal void ShowConfigured(Control view)
    {
        Dispatcher.UIThread.VerifyAccess();
        _configured = true;
        if (!ReferenceEquals(Content, view)) Content = view;
        UpdateAvailability();
    }

    /// <summary>Retires the page and joins every recovery action it started, so closing a Files tab can
    /// never leave a re-location or new-folder write running on its own.</summary>
    internal async Task CloseAndDrainAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        Retire();
        List<Exception>? failures = null;
        try { _loader.Dispose(); }
        catch (Exception error) { (failures ??= []).Add(error); }
        foreach (var original in _originalActions.Append(WhenActionsIdleAsync()).ToArray())
            try { await original.ConfigureAwait(false); }
            catch (Exception error) { (failures ??= []).Add(error); }
        if (failures is not null) throw new AggregateException("Files workspace recovery actions did not settle cleanly.", failures);
    }

    internal void ReleaseRetiredContent()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!_retired) throw new InvalidOperationException("The Files recovery page has not retired.");
        Content = null;
    }

    internal void Retire() { _retired = true; UpdateAvailability(); }
}
