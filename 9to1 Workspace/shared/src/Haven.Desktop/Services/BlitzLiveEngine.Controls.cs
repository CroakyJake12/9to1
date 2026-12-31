#if !ANDROID
using Avalonia.Controls;
using Avalonia.Threading;

namespace Haven.Desktop.Services;

internal sealed partial class BlitzLiveEngine
{
    internal sealed record Inspection(Guid Id, string Surface, bool Paused, bool Busy,
        bool HasAnnotation, string Summary, string Receipt);
    internal event Action? Changed;
    private sealed record Withdrawal(CancellationToken Token);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Withdrawal> _withdrawn = new();

    private void DenyRestart(Session session) =>
        _withdrawn.AddOrUpdate(session.Owner, new(session.Turn));

    private CancellationTokenRegistration _turnRegistration;
    private Binding? _bannerBinding;

    private static string Title(Session session) => char.ToUpperInvariant(session.Name[0]) + session.Name[1..];
    private static string BannerTitle(Session session) =>
        $"Blitz · {Title(session)} · {(session.Paused ? "Paused" : session.Policy.Mode)}";

    internal Inspection? Inspect(HavenLayoutPreferences<BlitzPreferences> preferences, Window window)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_owners.GetValueOrDefault(window) != preferences || _current is not { } session || session.Window != window ||
            preferences.Current?.Value != session.Policy || !StillVisible(session)) return null;
        var bounds = session.Surface.Bounds;
        var summary = $"{bounds.Width:0} × {bounds.Height:0} · In-app surface";
        return new(session.Id, Title(session), session.Paused, _busy, _annotation != null, summary, session.Receipt);
    }

    internal void ControlSession(Guid id, string command)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_current is not { } session || session.Id != id) return;
        if (!StillVisible(session)) { Retire(); return; }
        switch (command)
        {
            case "blitz.takeover":
                // A fresh model call in the stopped turn cannot reacquire the target.
                DenyRestart(session);
                Retire();
                return;
            case "blitz.clear":
                ClearAnnotation();
                break;
            case "blitz.pause" when !_busy && !session.Paused:
                session.SetPaused(true);
                ClearAnnotation();
                break;
            case "blitz.resume" when !_busy && session.Paused:
                session.SetPaused(false);
                break;
            default: return;
        }
        _bannerBinding?.SetTitle(BannerTitle(session));
        _bannerBinding?.SetControls(session.Paused, !_busy);
        Changed?.Invoke();
    }
}
#endif
