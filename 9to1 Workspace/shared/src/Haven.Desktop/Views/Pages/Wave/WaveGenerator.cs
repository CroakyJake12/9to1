#if !ANDROID
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core.Media;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Home;
using Haven.Infrastructure.Media;
using HavenOS.Apps.Wave;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Wave;

internal sealed partial class WaveGenerator : UserControl, ILocalWorkspaceContent, ICuiActionDispatcher
{
    private const int Rate = WaveSoundDesign.SampleRate;
    private static readonly float[] Speeds = [.8f, .9f, 1, 1.1f, 1.25f];
    private readonly WorkspaceAction _run;
    private readonly HomeNativeWindowsComposition _home;
    private readonly AuthenticatedResourceActor _actor;
    private readonly HomeNativeApprovalWindowOwner _approvals;
    private readonly DulcheMediaPackages _packages;
    private readonly DulcheKokoro _voice;
    private readonly GStreamerMediaEngine _engine;
    private readonly WaveGeneratedProjects _store;
    private readonly CuiControlLoader _loader;
    private readonly CuiViewModel _vm = new();
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _work;
    private WaveEditSession? _session;
    private IReadOnlyList<WaveProject> _projects = [];
    private string _panel = "effects";
    private Guid _selected;
    private bool _busy, _ready, _active, _disposed;
    private bool _mixChanged;
    private string[] _baseline = [];
    private string[] MixValues() => [Field("gain"), Field("offset"), Field("fadein"), Field("fadeout")];
    private void ChangedMix(bool changed)
    {
        _mixChanged = changed;
        Set("changed", changed);
        UpdateHeading();
    }
    private WaveTrack? Selected => _shown?.Tracks.SingleOrDefault(t => t.TrackId == _selected);
    private void Set(string key, object value) => _vm.Set(key, value);
    private string Field(string key) => _vm.Get(key)?.ToString()?.Trim() ?? "";
    private int Choice(string key, int max) => _vm.Get(key) is int n && n >= 0 && n < max ? n :
        throw new InvalidOperationException("Select a valid " + key + ".");
    private double Number(string key, string name, double min, double max) =>
        double.TryParse(Field(key), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var result) &&
        double.IsFinite(result) && result >= min && result <= max ? result :
            throw new ArgumentException($"{name} must be between {min} and {max}.");

    internal WaveGenerator(IServiceProvider services, HomeNativeWindowsComposition home, AuthenticatedResourceActor actor, WorkspaceAction run)
    {
        _home = home; _actor = actor; _run = run;
        _approvals = services.GetRequiredService<HomeNativeApprovalWindowOwner>();
        _packages = services.GetRequiredService<DulcheMediaPackages>();
        _voice = services.GetRequiredService<DulcheKokoro>();
        _engine = services.GetRequiredService<GStreamerMediaEngine>();
        _store = new WaveGeneratedProjects(services.GetRequiredService<IAppPaths>().DataDirectory, actor.ProfileId);
        var registry = HomeAppsCuiDocument.CreateControlRegistry();
        registry.RegisterObjectRenderer("wave.timeline", _ => new WaveTimelineControl(this));
        _loader = new CuiControlLoader(registry);
        _loader.SetSurface("Wave");
        _loader.SetAppearance(CuiThemeScopeApplier.DetectAppearance());
        _loader.SetBindingContext(_vm); _loader.SetActionDispatcher(this);
        Set("script", ""); Set("voices", DulcheKokoro.Voices.Select(v => v.Name).ToArray()); Set("voice", 0);
        Set("sounds", WaveSoundDesign.Effects.ToArray()); Set("effect", 0);
        Set("rates", Speeds.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture) + "×").ToArray()); Set("speed", 2);
        Set("placements", new[] { "After the last clip", "Mix from the start" }); Set("placement", 0);
        Set("length", "5");
        Adapt(); Status(""); Mixer(); Present();
        using var stream = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.WaveGenerator.cui")
            ?? throw new InvalidDataException("Missing Wave view.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var view = _loader.TryLoad(parser.Parse(reader.ReadToEnd(), "WaveGenerator.cui"));
        var errors = parser.Diagnostics.Diagnostics.Concat(view.Diagnostics)
            .Where(d => d.Severity == CuiDiagnosticSeverity.Error).ToArray();
        if (view.Root is null || errors.Length > 0)
        {
            foreach (var error in errors.Take(5)) Console.Error.WriteLine("[Wave CUI] " + error);
            _loader.Dispose();
            throw new InvalidDataException("Couldn’t open Wave.");
        }
        _loader.WireBindings(view.Root);
        _vm.PropertyChanged += (_, args) =>
        {
            if (!_busy && args.PropertyName is "voice" or "script" or "effect" or "speed" or "length" or "placement")
                Status("");
            if (!_busy && args.PropertyName is "gain" or "offset" or "fadein" or "fadeout")
                ChangedMix(!MixValues().SequenceEqual(_baseline));
        };
        Content = view.Root;
        SizeChanged += (_, _) => Adapt();
        _poll.Tick += Tick;
    }

    private void Adapt()
    {
        if (_disposed) return;
        var narrow = Bounds.Width is > 0 and < 830;
        Set("columns", narrow ? "1fr" : "1fr 335"); Set("rows", narrow ? "1fr 1fr" : "1fr");
        Set("right", narrow ? 0 : 1); Set("lower", narrow ? 1 : 0);
    }

    private void Status(string message)
    {
        if (_disposed) return;
        Set("message", message); Set("showMessage", message.Length > 0);
    }

    private void Mixer()
    {
        static string Seconds(long frames) => (frames / (double)Rate).ToString("0.#####", CultureInfo.InvariantCulture);
        var track = Selected;
        var clip = track?.Clips.Single();
        Set("gain", ((track?.Gain ?? 1) * 100).ToString("0.##", CultureInfo.InvariantCulture));
        Set("offset", Seconds(clip?.TimelineStartFrame ?? 0));
        Set("fadein", Seconds(clip?.FadeInFrames ?? 0));
        Set("fadeout", Seconds(clip?.FadeOutFrames ?? 0));
        _baseline = MixValues(); ChangedMix(false);
        Set("selected", track is null ? "" : "Mix · " + track.Name);
        Set("mixNote", clip?.Generated is { } g && g.Kind == "speech"
            ? $"{DulcheKokoro.Voices.FirstOrDefault(s => s.Key == g.Voice).Name ?? g.Voice} · {g.Speed:0.##}×   {g.Text}" : "Use Apply mix to save the values. The source recording stays unchanged.");
    }

    private void UpdateHeading()
    {
        Set("heading", _shown is null ? "New audio" : _shown.Tracks[0].Name +
            (_session?.IsDirty == true || _mixChanged ? " · Unsaved mix" : $" · Saved v{_shown.Revision}"));
    }

    private void Present()
    {
        if (_disposed) return;
        var speech = _panel == "speech";
        var history = _panel == "recent";
        var dirty = _session?.IsDirty == true;
        UpdateHeading();
        Set("speech", speech); Set("effects", _panel == "effects"); Set("recent", history);
        Set("idle", !_busy && !dirty); Set("transport", !_busy && !dirty && _shown is not null);
        Set("empty", _shown is null); Set("hasProject", _shown is not null);
        Set("canUndo", _session?.CanUndo == true); Set("canRedo", _session?.CanRedo == true);
        Set("package", !OperatingSystem.IsLinux() ? "Speech generation requires the Linux speech adapter." :
            _ready ? "Kokoro · Local · Up to 800 characters. Your script stays on this device." :
            "Optional Kokoro English voices · 94 MB from onnx-community on Hugging Face. Apache 2.0. Requires system eSpeak NG.");
        Set("install", OperatingSystem.IsLinux() && !_ready);
        Set("generating", !history && (!speech || _ready && OperatingSystem.IsLinux()));
        Set("renderLabel", speech ? "Generate speech" : "Generate sound");
        Set("cancel", _work is { IsCancellationRequested: false });
        Set("reload", dirty && !_busy);
        Set("playLabel", _playing ? "Pause" : "Play");
        Set("timelineHeight", Math.Max(60, (_shown?.Tracks.Count ?? 0) * 46 + 6));
        Set("tracks", _shown?.Tracks.Select(track =>
        {
            var clip = track.Clips.Single();
            return new Row
            {
                ["id"] = track.TrackId, ["selected"] = _selected == track.TrackId, ["title"] = track.Name,
                ["meta"] = $"{Time(clip.TimelineStartFrame)} – {Time(clip.TimelineStartFrame + clip.FrameCount)}  ·  {track.Gain:P0}",
                ["muted"] = track.Mute, ["solo"] = track.Solo,
                ["muteLabel"] = (track.Mute ? "Unmute " : "Mute ") + track.Name,
                ["soloLabel"] = (track.Solo ? "Stop solo " : "Solo ") + track.Name
            };
        }).ToArray() ?? []);
        Set("projects", _projects.Select(project => new Row
        {
            ["id"] = project.ProjectId, ["active"] = project.ProjectId == _shown?.ProjectId,
            ["title"] = project.Tracks[0].Name,
            ["date"] = $"{project.ModifiedAt.ToLocalTime():d MMM, HH:mm}  ·  {project.Tracks.Count} " +
                (project.Tracks.Count == 1 ? "track" : "tracks")
        }).ToArray());
        Set("noRecent", _projects.Count == 0);
        InvalidateTimeline();
    }

    private async Task DemandAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_active || await _home.Profiles.GetCurrentAsync(token) != _actor) throw new UnauthorizedAccessException();
    }

    public async Task ActivateAsync(CancellationToken token)
    {
        _active = true;
        await ObserveAsync(async () =>
        {
            _projects = await _store.RecentAsync(token);
            if (_projects.Count > 0) await OpenAsync(_projects[0].ProjectId, token);
            if (_packages.Present(DulcheKokoro.Package)) _ready = await _packages.VerifyAsync(DulcheKokoro.Package, token);
        });
    }

    private async Task ObserveAsync(Func<Task> action)
    {
        if (_busy || !_active) return;
        _busy = true;
        try
        {
            Present(); Status("");
            await action();
        }
        catch (OperationCanceledException) { Status("Cancelled."); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            try { await StopAsync(); }
            catch (Exception) { Status("Wave could not confirm playback stopped."); return; }
            Status(error switch
            {
                DllNotFoundException or EntryPointNotFoundException => "The system speech library is unavailable.",
                ArgumentException or InvalidDataException or InvalidOperationException or NotSupportedException or
                    HuggingFaceModelException => error.Message,
                IOException => "Couldn’t read or write the audio file. Check the location and try again.",
                UnauthorizedAccessException => "Check the current profile and file permissions.",
                _ => "Wave could not finish this action. Your saved project is still available."
            });
            Console.Error.WriteLine("[Wave action] " + error.GetType().Name);
        }
        finally { _busy = false; Present(); }
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (!_active || !command.StartsWith("wave.", StringComparison.Ordinal)) return ValueTask.CompletedTask;
        if (command == "wave.Cancel")
        {
            if (_work is { } op) { op.Cancel(); Status("Stopping…"); Present(); }
            return ValueTask.CompletedTask;
        }
        if (_busy) return ValueTask.CompletedTask;
        return new(_run(() => ObserveAsync(async () =>
        {
            using var source = CancellationTokenSource.CreateLinkedTokenSource(_life.Token, cancellationToken);
            var token = source.Token;
            await DemandAsync(token);
            var action = command[5..];
            if (_session?.IsDirty == true && action != "Reload")
                throw new InvalidOperationException("Reload the last saved mix before continuing.");
            if (_mixChanged && action is not ("Apply" or "Discard" or "Stop" or "Beginning"))
            {
                Status("Apply or discard the mixer edits before continuing.");
                return;
            }
            switch (action)
            {
                case "Discard": Mixer(); break;
                case "Speech": _panel = "speech"; break;
                case "Effects": _panel = "effects"; break;
                case "Recent": _projects = await _store.RecentAsync(token); _panel = "recent"; break;
                case "New":
                    Set("script", ""); Set("placement", 0);
                    await StopAsync(); _session = null; _shown = null; _selected = Guid.Empty; _peaks.Clear();
                    _panel = "effects"; Mixer(); break;
                case "Open" when parameter is Guid id && _projects.Any(p => p.ProjectId == id):
                    await OpenAsync(id, token); _panel = "effects"; break;
                case "Reload" when _session is not null: await OpenAsync(_session.Project.ProjectId, token); break;
                case "Install" or "Render":
                    await StopAsync();
                    _work = source; Present();
                    try { await ProduceAsync(action == "Install", token); }
                    finally { _work = null; }
                    break;
                case "Play": await PlayPauseAsync(token); break;
                case "Stop": await StopAsync(); break;
                case "Beginning": await SeekAsync(0, token); break;
                case "Choose" when parameter is Guid track:
                    if (_shown?.Tracks.Any(x => x.TrackId == track) == true) { _selected = track; Mixer(); }
                    break;
                case "Mute" or "Solo" or "Apply" or "Undo" or "Redo":
                    await StopAsync();
                    await EditAsync(action, parameter, token); break;
                case "Export": await ExportAsync(token); break;
            }
        })));
    }

    bool ILocalWorkspaceContent.CanLeave => !_busy && !_mixChanged && _session?.IsDirty != true && _loader.WhenActionsIdleAsync().IsCompletedSuccessfully;
    public void Deactivate()
    {
        _active = false;
        _poll.Stop();
        _work?.Cancel();
    }
    async Task ILocalWorkspaceContent.FinishAsync()
    {
        await _loader.WhenActionsIdleAsync();
        if (_originalPosition is { } pending) await pending;
        await StopAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Deactivate();
        _life.Cancel(); _life.Dispose();
        _poll.Tick -= Tick;
        _loader.Dispose(); Content = null;
    }
}
#endif
