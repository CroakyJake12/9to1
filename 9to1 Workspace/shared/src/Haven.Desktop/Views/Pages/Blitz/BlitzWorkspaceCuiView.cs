#if !ANDROID
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Views.Pages.Blitz;

/// <summary>Observe the same provider that owns the live Dulche tool session.
/// No command text, synthetic permission, document contents or credentials enter this view.</summary>
internal sealed class BlitzWorkspaceCuiView : ContentControl, IBrowseCompanionDrawer,
    ICuiBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged, IDisposable
{
    private readonly BlitzLiveEngine? _engine;
    private readonly HavenLayoutPreferences<BlitzPreferences> _preferences;
    private readonly CuiSceneHost _host;
    private bool _disposed;
    private bool _observing;

    internal BlitzWorkspaceCuiView(BlitzLiveEngine? engine, HavenLayoutPreferences<BlitzPreferences> preferences)
    {
        _engine = engine;
        _preferences = preferences;
        _host = new(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
        Content = _host;
        AttachedToVisualTree += (_, _) => Observe(true);
        DetachedFromVisualTree += (_, _) => Observe(false);
        InitializeAsync();
    }

    public event EventHandler? CloseRequested;
    public new event PropertyChangedEventHandler? PropertyChanged;

    private void Observe(bool attached)
    {
        if (_observing == attached || attached && _disposed) return;
        _observing = attached;
        if (attached)
        {
            if (_engine != null) _engine.Changed += Notify;
            _preferences.Committed += OnSettings;
            Notify();
        }
        else
        {
            if (_engine != null) _engine.Changed -= Notify;
            _preferences.Committed -= OnSettings;
        }
    }

    private void OnSettings(HavenLayoutPreferences<BlitzPreferences>.Snapshot _) => Notify();
    private void Notify()
    {
        if (!_disposed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
    public void OnDrawerOpened() => Notify();
    public void OnActiveContextChanged() => Notify();

    private async void InitializeAsync()
    {
        try
        {
            using var stream = typeof(BlitzWorkspaceCuiView).Assembly.GetManifestResourceStream("Haven.Desktop.Blitz.Workspace.cui")
                ?? throw new InvalidDataException("The Blitz view is unavailable.");
            using var reader = new StreamReader(stream);
            var document = new CuiRichParser().Parse(reader.ReadToEnd(), "BlitzWorkspace.cui");
            await _host.ShowAsync(new CuiNativeScene("blitz.workspace", "Blitz", "Blitz",
                document, this, this, ChatComposerReadiness.Instance) { IsPublicationCurrent = () => !_disposed });
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error.GetType().Name);
            if (!_disposed) CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private BlitzLiveEngine.Inspection? Current => _observing && TopLevel.GetTopLevel(this) is Window window
        ? _engine?.Inspect(_preferences, window) : null;

    public bool TryGetValue(string path, out object? value)
    {
        var live = Current;
        var policy = _preferences.Current?.Value;
        var enabled = _engine != null && policy is { Mode: "On" or "View Only" };
        value = path switch
        {
            "Mode" => _engine == null || policy == null ? "Unavailable" : policy.Mode,
            "Guide" => !enabled ? "Enable Blitz in Settings under AI & Inference, then choose it in Chat." :
                "Choose Blitz in Chat and ask it to help. To work on a document, show its tab beside Chat and attach it to your message.",
            "Policy" => policy?.Mode == "On"
                ? $"Temporary annotations · {policy.Annotations}\nVirtual keyboard · {(policy.VirtualKeyboard ? "On" : "Off")}"
                : "View Only allows observation without annotations, keyboard input or document changes.",
            "Enabled" => enabled,
            "Live" => live != null,
            "Session" => live == null ? "No active session" : $"{live.Surface} · {(live.Paused ? "Paused" : "Active")}",
            "Summary" => live?.Summary ?? "",
            "Receipt" => live?.Receipt ?? "",
            "HasReceipt" => live?.Receipt.Length > 0,
            "HasNote" => live?.HasAnnotation == true,
            "CanPause" => live is { Paused: false, Busy: false },
            "CanResume" => live is { Paused: true, Busy: false },
            "Lease" => live?.Id ?? Guid.Empty,
            _ => null
        };
        return value != null;
    }

    public bool? IsActionAvailable(string command) => !_disposed && command switch
    {
        "blitz.close" => true,
        "blitz.pause" => Current is { Paused: false, Busy: false },
        "blitz.resume" => Current is { Paused: true, Busy: false },
        "blitz.takeover" => Current != null,
        "blitz.clear" => Current is { HasAnnotation: true },
        _ => false
    };

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Dispatcher.UIThread.VerifyAccess();
        if (command == "blitz.close") CloseRequested?.Invoke(this, EventArgs.Empty);
        else if (parameter is Guid id && id != Guid.Empty && Current?.Id == id && IsActionAvailable(command) == true)
            _engine!.ControlSession(id, command);
        Notify();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Observe(false);
        _host.Dispose();
    }
}
#endif
