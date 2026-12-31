#if !ANDROID
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Avalonia.Controls;
using Haven.Desktop.Views.Pages.Create;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Desktop.Services;
using CreateSourceAsset = NineToOne.V10.Contracts.CreateSourceAsset;
using Haven.Desktop.Views.Pages.Home;
using Haven.Infrastructure.Media;
using HavenOS.Apps.Motion;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;
using Row = System.Collections.Generic.Dictionary<string, object?>;

namespace Haven.Desktop.Views.Pages.Motion;

internal sealed partial class MotionGenerator : UserControl, ILocalWorkspaceContent, ICreateBriefSource, ICuiActionDispatcher, IMotionTimelineSource
{
    private static readonly string[] Palettes = ["Aurora", "Ember", "Iris"];
    private static readonly string[] Motions = ["Gentle", "Expressive", "Loop"];
    private static readonly int[] FrameCounts = [12, 20, 32];
    private static readonly int[] TitleLengths = [2, 3, 4, 6];
    private readonly WorkspaceAction _run;
    private readonly CreativeBriefHost _brief;
    private readonly HomeNativeWindowsComposition _home;
    private readonly AuthenticatedResourceActor _actor;
    private readonly HomeNativeApprovalWindowOwner _approvals;
    private readonly DulcheMediaPackages _packages;
    private readonly DulcheSdxs _model;
    private readonly MotionGeneratedProjects _projects;
    private readonly GStreamerMediaEngine _video;
    private readonly CuiControlLoader _loader;
    private readonly CuiViewModel _vm = new();
    private readonly Image _viewer;
    private readonly CreateMediaEncoder _encoder;
    private string[] _formats = [];
    private bool _fit = true;
    private readonly DispatcherTimer _clock = new();
    private readonly MotionSequence _empty = new(Guid.NewGuid(), 960, 540, 24, 1, []);
    private IReadOnlyList<MotionProject> _recent = [];
    private MotionEditSession? _session;
    private byte[][] _original = [];
    private Bitmap? _bitmap;
    private CancellationTokenSource? _job;
    private bool _active, _ready, _busy, _playing, _disposed;
    private int _index, _first, _last, _atStart;
    private long _start;
    private string _panel = "Titles";
    private event PropertyChangedEventHandler? Changed;
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => Changed += value;
        remove => Changed -= value;
    }

    public MotionSequence Sequence => _session?.Project.Sequences.Single() ?? _empty;
    private MotionElement? Element => Sequence.VideoTracks.SingleOrDefault()?.Elements.SingleOrDefault();
    public Guid? SelectedElementId => Element?.ElementId;
    private int Count => (int)(Element?.Duration ?? 0);
    private int Offset => (int)(Element?.SourceIn ?? 0);
    private int Rate => Sequence.FrameRateNumerator;
    public long Playhead => _index;
    string IMotionTimelineSource.ClipLabel(MotionElement clip) => clip.Duration == 1 ? "1" : $"1–{clip.Duration}";
    public long SnapTimelineFrame(long frame, long toleranceFrames) => Math.Clamp(frame, 0, Math.Max(Count - 1, 0));
    public void Select(Guid? elementId, long frame)
    {
        if (!_active || _busy || Count == 0) return;
        if (_playing) Stop();
        var index = (int)SnapTimelineFrame(frame, 0);
        if (_index != index) Display(index);
    }

    private void Set(string key, object value) => _vm.Set(key, value);
    private string Field(string key) => _vm.Get(key)?.ToString()?.Trim() ?? "";
    private T Choice<T>(string key, T[] items) => _vm.Get(key) is int i && i >= 0 && i < items.Length ?
        items[i] : throw new ArgumentException("Choose " + key + ".");
    private void Status(string message)
    {
        if (_disposed) return;
        Set("status", message);
        Set("hasStatus", message.Length > 0);
    }

    internal MotionGenerator(IServiceProvider services, HomeNativeWindowsComposition home, AuthenticatedResourceActor actor, WorkspaceAction run, CuiThemePreferenceContext theme,
        CreativeBriefHost brief)
    {
        _home = home; _actor = actor; _run = run;
        _brief = brief;
        _approvals = services.GetRequiredService<HomeNativeApprovalWindowOwner>();
        _packages = services.GetRequiredService<DulcheMediaPackages>();
        _model = services.GetRequiredService<DulcheSdxs>();
        _projects = new MotionGeneratedProjects(services.GetRequiredService<IAppPaths>().DataDirectory, actor.ProfileId);
        _encoder = new(services.GetRequiredService<ILocalMediaToolLocator>());
        _video = services.GetRequiredService<GStreamerMediaEngine>();
        var registry = HomeAppsCuiDocument.CreateControlRegistry();
        registry.RegisterObjectRenderer("motion.timeline", _ => new MotionTimelineControl(this));
        _loader = new CuiControlLoader(registry);
        _loader.SetSurface("Motion");
        _loader.SetThemePreferenceContext(theme);
        // The viewer starts hidden until content is available. Capture the
        // authored image at creation, before the visual tree is mounted.
        Image? viewer = null;
        _loader.ObserveAuthoredControl<Image>("motion-viewer", image => viewer = image);
        _loader.SetBindingContext(_vm); _loader.SetActionDispatcher(this);
        Set("search", ""); Set("format", 0); Set("formats", _formats);
        Set("importRates", ImportRates.Select(rate => $"{rate} fps").ToArray());
        Set("importRate", 2);
        Set("styles", Palettes); Set("style", 0);
        Set("movements", Motions); Set("movement", 0);
        Set("lengths", FrameCounts.Select(x => $"{x / 8.0:0.#} s · {x} frames").ToArray()); Set("length", 0);
        Set("durations", TitleLengths.Select(x => $"{x} seconds").ToArray()); Set("duration", 1);
        ClearInputs(); Status(""); Adapt(); Present();
        using var resource = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.MotionGenerator.cui")
            ?? throw new InvalidDataException("The Motion workspace is missing.");
        using var stream = new StreamReader(resource);
        var parser = new CuiRichParser();
        var document = parser.Parse(stream.ReadToEnd(), "MotionGenerator.cui");
        var view = _loader.TryLoad(document);
        var errors = parser.Diagnostics.Diagnostics.Concat(view.Diagnostics).Where(x => x.Severity == CuiDiagnosticSeverity.Error).ToArray();
        if (view.Root is null || viewer is null || errors.Length != 0)
        {
            foreach (var error in errors.Take(5)) Console.Error.WriteLine("[Motion CUI] " + error);
            _loader.Dispose();
            throw new InvalidDataException("Could not render Motion.");
        }
        _viewer = viewer;
        _loader.WireBindings(view.Root);
        Content = view.Root;
        _clock.Tick += Tick;
        SizeChanged += (_, _) => Adapt();
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == "search") ShowProjects();
            if (!_busy && args.PropertyName is "heading" or "prompt" or "subtitle" or "ending" or "seed" or "format")
                Status("");
        };
    }

    private void ClearInputs()
    {
        foreach (var key in new[] { "heading", "subtitle", "prompt", "ending", "seed" }) Set(key, "");
    }

    private void Adapt()
    {
        if (_disposed) return;
        var compact = Bounds.Width is > 0 and < 820;
        Set("columns", compact ? "1fr" : "1fr 339"); Set("rows", compact ? "3fr 2fr" : "1fr");
        Set("right", compact ? 0 : 1); Set("lower", compact ? 1 : 0);
    }

    private static string SequenceName(MotionGeneratedSource source)
    {
        var value = string.Join(' ', source.Prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (value.Length <= 43) return value;
        return value[..(char.IsHighSurrogate(value[40]) ? 40 : 41)] + "…";
    }

    private void Present()
    {
        if (_disposed) return;
        var title = _panel == "Titles";
        var prompts = _panel == "Prompts";
        Set("importing", _panel == "Import");
        Set("titles", title); Set("prompts", prompts); Set("recent", _panel == "Recent");
        Set("builder", title || prompts && _ready);
        Set("install", !_ready);
        Set("modelNote", _ready ?
            "Dulche generates every frame on this CPU with SDXS. Similar prompts give smoother transitions. This may take a few minutes." :
            "Uses Frame’s optional SDXS model. Download 981 MB from Hugging Face · CreativeML Open RAIL++-M. Generation runs locally.");
        Set("available", Count > 0); Set("empty", Count == 0);
        Set("idle", !_busy); Set("cancellable", _job is { IsCancellationRequested: false });
        Set("title", _session?.Project.Generated is { } source ? $"{SequenceName(source)}  ·  Saved v{_session.Project.Revision + 1}" : "New sequence");
        Set("canUndo", _session?.CanUndo == true); Set("canRedo", _session?.CanRedo == true);
        Set("range", Count > 0 ? $"{_first + 1} – {_last + 1}" : "");
        Set("canTrim", Count > 1 && _last >= _first && (_first != 0 || _last != Count - 1));
        Set("canReset", Count > 0 && Count != _original.Length);
        Set("info", $"{Sequence.Width} × {Sequence.Height}  ·  {Rate} fps  ·  {Count} frames  ·  {(double)Count / Rate:0.00} s");
        Set("fit", _fit);
        Set("actual", !_fit);
        Set("viewerLimit", _fit ? 16384d : Sequence.Width / (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
        Set("canDeliver", Count > 0 && _formats.Length > 0);
        Set("deliver", _panel == "Deliver" && Count > 0);
        Set("review", $"Frames {_first + 1}–{_last + 1} · {(_last - _first + 1d) / Rate:0.000} s · {Sequence.Width} × {Sequence.Height} · {Rate} fps · No audio");
        ShowProjects();
        Position();
    }

    private void ShowProjects()
    {
        var filter = Field("search");
        var rows = _recent.Where(p => p.Generated is { } source &&
            (source.Prompt.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
             source.Style.Contains(filter, StringComparison.CurrentCultureIgnoreCase))).Select(p => new Row
        {
            ["id"] = p.ProjectId, ["selected"] = p.ProjectId == _session?.Project.ProjectId,
            ["repair"] = p.ProjectId == _missing?.ProjectId,
            ["repairLabel"] = _missing is null ? "" : $"Relink missing frame {_missing.Index + 1}…",
            ["name"] = SequenceName(p.Generated!), ["meta"] = $"{p.Generated!.Style} · {p.ModifiedAt.ToLocalTime():d MMM HH:mm}"
        }).ToArray();
        Set("projects", rows);
        Set("noRecent", rows.Length == 0);
        Set("emptyRecent", _recent.Count == 0 ? "No saved projects yet." : "No matching sequences.");
    }

    private void Position()
    {
        Set("playLabel", _playing ? "Pause" : "Play");
        Set("position", Count > 0 ? $"{_index + 1} / {Count}  ·  {_index / Rate / 3600:00}:{_index / Rate / 60 % 60:00}:{_index / Rate % 60:00}:{_index % Rate:00}" : "");
        Changed?.Invoke(this, new(null));
    }

    private void Display(int index)
    {
        if (Count == 0) return;
        index = Math.Clamp(index, 0, Count - 1);
        using var input = new MemoryStream(_original[Offset + index], false);
        var bitmap = new Bitmap(input);
        var old = _bitmap;
        _viewer.Source = _bitmap = bitmap;
        old?.Dispose();
        _index = index;
        Position();
    }

    private void Stop()
    {
        _playing = false;
        _clock.Stop();
        if (!_disposed) Position();
    }

    private void Play()
    {
        if (_playing) { Stop(); return; }
        if (Count < 1) return;
        if (_index >= Count - 1) Display(0);
        _atStart = _index;
        _start = Stopwatch.GetTimestamp();
        _clock.Interval = TimeSpan.FromSeconds(.5 / Rate);
        _playing = true;
        Position(); _clock.Start();
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (!_playing || !_active) return;
        var frame = _atStart + (int)(Stopwatch.GetElapsedTime(_start).TotalSeconds * Rate);
        try
        {
            if (frame >= Count) { if (_index != Count - 1) Display(Count - 1); Stop(); }
            else if (frame != _index) Display(frame);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { Stop(); Status("The preview could not read a frame. Reopen this sequence."); }
    }

    private async Task DemandAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_active || await _home.Profiles.GetCurrentAsync(token) != _actor)
            throw new UnauthorizedAccessException();
    }

    public async Task ActivateAsync(CancellationToken token)
    {
        _active = true;
        await ObserveAsync(async () =>
        {
            await DemandAsync(token);
            await _encoder.DiscoverAsync(token);
            token.ThrowIfCancellationRequested();
            _formats = new[] { "mp4", "webm", "mkv" }
                .Where(x => x == "mp4" ? _video.CanExportFrames : _encoder.Supports(x)).ToArray();
            Set("formats", _formats.Select(x => x == "mp4" ? "MP4 · H.264" : x.ToUpperInvariant() + " · VP9").ToArray());
            Set("format", 0);
            _recent = await Task.Run(() => _projects.Recent(token), token);
            _ready = _packages.Present(DulcheSdxs.Package) && await _packages.VerifyAsync(DulcheSdxs.Package, token);
            if (_recent.FirstOrDefault() is { } latest) await OpenAsync(latest.ProjectId, token);
        });
    }

    private async Task ObserveAsync(Func<Task> action)
    {
        if (_busy || !_active) return;
        _busy = true;
        try { Status(""); Present(); await action(); }
        catch (MotionMissingFrameException error)
        {
            _missing = error;
            _panel = "Recent";
            Set("search", "");
            Status($"Frame {error.Index + 1} is missing. Choose its original PNG from Recent.");
        }
        catch (OperationCanceledException) { Status("Cancelled. Your last saved sequence is still available."); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status(error switch
            {
                UnauthorizedAccessException => "Review profile and file permissions before continuing.",
                ArgumentException or InvalidOperationException or InvalidDataException or NotSupportedException or HuggingFaceModelException => error.Message,
                IOException => "Check the source and choose a new destination with enough free space.",
                _ => "This operation could not finish. Check the project and try again."
            });
            Console.Error.WriteLine("[Motion action] " + error.GetType().Name);
        }
        finally { _busy = false; _job = null; Present(); _brief.ProjectChanged(this); }
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (!_active || !command.StartsWith("motion.", StringComparison.Ordinal)) return ValueTask.CompletedTask;
        if (command == "motion.Cancel")
        {
            if (_job is { } job) { job.Cancel(); Status("Stopping…"); Present(); }
            return ValueTask.CompletedTask;
        }
        if (_busy) return ValueTask.CompletedTask;
        if (command == "motion.Brief") return CreativeBrief.Open(this, _run, _brief, Status, cancellationToken);
        return new(_run(() => ObserveAsync(async () =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var token = cancellation.Token;
            await DemandAsync(token);
            var name = command[7..];
            if (name != "Play") Stop();
            switch (name)
            {
                case "Fit" or "Actual": _fit = name == "Fit"; break;
                case "Deliver" when Count > 0 && _formats.Length > 0: _panel = name; break;
                case "ImportFrames" when _panel == "Import":
                    _job = cancellation;
                    Present();
                    await ImportFramesAsync(token);
                    break;
                case "Repair" when parameter is Guid repairId && _missing is { } missing && missing.ProjectId == repairId:
                    await RepairAsync(missing, token);
                    break;
                case "Titles" or "Prompts" or "Import": _panel = name; break;
                case "Recent":
                    _recent = await Task.Run(() => _projects.Recent(token), token);
                    _panel = name; break;
                case "New":
                    _session = null; _original = []; _index = _first = _last = 0;
                    _viewer.Source = null; _bitmap?.Dispose(); _bitmap = null;
                    ClearInputs(); _panel = "Titles"; break;
                case "Open" when parameter is Guid id && _recent.Any(p => p.ProjectId == id):
                    await OpenAsync(id, token);
                    break;
                case "Randomise": Set("seed", RandomNumberGenerator.GetInt32(int.MaxValue).ToString(CultureInfo.InvariantCulture)); break;
                case "Play": Play(); break;
                case "Start": Display(0); break;
                case "Previous": Display(_index - 1); break;
                case "Next": Display(_index + 1); break;
                case "SetFirst": _first = _index; _last = Math.Max(_first, _last); break;
                case "SetLast": _last = _index; _first = Math.Min(_last, _first); break;
                case "Undo" or "Redo" or "Trim" or "Reset": await EditAsync(name, token); break;
                case "Create" or "Install" or "Render":
                    _job = cancellation;
                    Present();
                    await WorkAsync(name, cancellation, cancellationToken);
                    break;
            }
        })));
    }

    private async Task EditAsync(string name, CancellationToken token)
    {
        if (_session is not { } session) return;
        var from = Offset + _first;
        var to = Offset + _last + 1;
        await Task.Run(() =>
        {
            switch (name)
            {
                case "Undo": session.Undo(); break;
                case "Redo": session.Redo(); break;
                case "Trim": _projects.Trim(session, from, to); break;
                case "Reset": _projects.Trim(session, 0, _original.Length); break;
            }
        }, token);
        _first = 0; _last = Count - 1;
        Display(0);
        Status("Range saved. The source frames are unchanged.");
    }

    private async Task OpenAsync(Guid id, CancellationToken token)
    {
        var (session, frames) = await Task.Run(() => _projects.OpenAsync(id, token), token);
        await DemandAsync(token);
        Bind(session, frames);
    }

    private void Bind(MotionEditSession session, byte[][] frames)
    {
        if (_missing?.ProjectId == session.Project.ProjectId) _missing = null;
        _session = session; _original = frames;
        var source = session.Project.Generated!;
        ClearInputs();
        if (source.Kind == "title")
        {
            Set("heading", source.Prompt); Set("subtitle", source.Ending);
            Set("style", Array.IndexOf(Palettes, source.Style));
            Set("duration", Array.IndexOf(TitleLengths, frames.Length / Rate));
            _panel = "Titles";
        }
        else if (source.Kind == "sequence")
        {
            _panel = "Import";
            Set("importRate", Math.Max(0, Array.IndexOf(ImportRates, Rate)));
        }
        else
        {
            Set("prompt", source.Prompt); Set("ending", source.Ending);
            Set("movement", Array.IndexOf(Motions, source.Style));
            Set("length", Array.IndexOf(FrameCounts, frames.Length));
            _panel = "Prompts";
        }
        Set("seed", source.Seed.ToString(CultureInfo.InvariantCulture));
        _first = 0; _last = Count - 1;
        Display(Count / 2);
    }

    private async Task WorkAsync(string command, CancellationTokenSource job, CancellationToken lifetime)
    {
        var token = job.Token;
        void Update(string message)
        {
            if (_active && ReferenceEquals(job, _job) && !job.IsCancellationRequested) Status(message);
        }
        var progress = new Progress<string>(Update);
        Update(command == "Render" ? "Choose a destination for the video." : "Preparing…");
        if (command == "Install")
        {
            if (_ready || TopLevel.GetTopLevel(this) is not Window window) { Status(""); return; }
            await _packages.InstallAsync(DulcheSdxs.Package, window, _actor, _home, _approvals,
                new Progress<HuggingFaceInstallProgress>(x => Update(x.Phase == HuggingFaceInstallPhase.Importing ?
                    "Verifying in Dulche…" : $"Downloading {x.ReceivedBytes / 1_000_000d:N0} of {x.TotalBytes / 1_000_000d:N0} MB")), token);
            _ready = true; Status("The local model is ready.");
            return;
        }
        if (command == "Render")
        {
            if (_session is null || Count == 0) return;
            var picker = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (picker?.CanSave != true) throw new InvalidOperationException("No save picker is available.");
            var project = _session.Project;
            var extension = Choice("format", _formats);
            var start = Offset + _first;
            var source = _original.AsSpan(start, _last - _first + 1).ToArray();
            var frameRate = Rate;
            var renderWidth = Sequence.Width;
            var renderHeight = Sequence.Height;
            using var movies = await picker.TryGetWellKnownFolderAsync(WellKnownFolder.Videos);
            using var fallback = Directory.Exists(movies?.TryGetLocalPath()) ? null :
                await picker.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var videoTitle = project.Generated is { Kind: "title" } named
                ? SelectedLocalOutput.SuggestedStem(SequenceName(named)) : "Motion sequence";
            using var file = await picker.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedStartLocation = fallback ?? movies,
                Title = "Render Motion sequence", DefaultExtension = extension,
                SuggestedFileName = $"{videoTitle} v{project.Revision + 1}.{extension}",
                FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant() + " video") { Patterns = ["*." + extension] }]
            });
            if (file is null) { Status("Render cancelled. No video was saved."); return; }
            token.ThrowIfCancellationRequested();
            var path = file.TryGetLocalPath() ?? throw new ArgumentException("Choose a local destination.");
            await DemandAsync(token);
            using var output = new SelectedLocalOutput(path, extension);
            Update("Checking the selected frames…");
            await Task.Run(() => _projects.VerifyDeliveryAsync(project, start, source, token), token);
            await DemandAsync(token);
            Update($"Rendering {source.Length} frames…");
            if (extension == "mp4")
            {
                await _video.ExportFramesAsync(source, frameRate, output.Pending, progress, token);
                output.AcceptRenderedFile();
            }
            else
            {
                await using var stream = output.Open();
                await _encoder.VideoAsync(source, extension, frameRate, stream, token);
                Update("Checking the encoded sequence…");
                await stream.FlushAsync(token);
                await _encoder.VerifyAsync(stream, extension, frameRate, renderWidth, renderHeight, source.Length, token);
            }
            Update("Finalising video…");
            await Task.Run(() => _projects.VerifyDeliveryAsync(project, start, source, token), token);
            await DemandAsync(token);
            output.Publish(token);
            _job = null;
            Status($"Rendered {extension.ToUpperInvariant()} · {source.Length} frames · {renderWidth} × {renderHeight} · {frameRate} fps · {source.Length / (double)frameRate:0.000} s · Silent · {path}");
            return;
        }

        var seed = RandomNumberGenerator.GetInt32(int.MaxValue);
        if (Field("seed") != "" && !int.TryParse(Field("seed"), NumberStyles.None, CultureInfo.InvariantCulture, out seed))
            throw new ArgumentException("Enter a seed between 0 and 2147483647.");
        MotionGeneratedSource metadata;
        byte[][] frames;
        int width, height, fps;
        if (_panel == "Titles")
        {
            var title = Field("heading"); var sub = Field("subtitle");
            var style = Choice("style", Palettes);
            metadata = new(Guid.NewGuid(), "title", title, sub, style, seed, "motion-ribbons", "1", []);
            fps = MotionTitles.Rate; width = MotionTitles.Width; height = MotionTitles.Height;
            var count = fps * Choice("duration", TitleLengths);
            frames = await Task.Run(() => MotionTitles.Draw(title, sub, style, seed, count, progress, token), token);
        }
        else if (_panel == "Prompts")
        {
            if (!_ready) throw new InvalidOperationException("Install the local model first.");
            var prompt = Field("prompt"); var end = Field("ending");
            var movement = Choice("movement", Motions);
            metadata = new(Guid.NewGuid(), "prompt", prompt, end, movement, seed, DulcheSdxs.Package.Id, DulcheSdxs.Package.Revision, []);
            width = height = 512; fps = 8;
            Update("Waiting for Dulche");
            frames = await _model.AnimateAsync(prompt, end, seed, Choice("length", FrameCounts), movement, progress, token);
        }
        else return;
        Update("Saving original frames");
        await DemandAsync(token);
        var session = await Task.Run(() => _projects.PublishAsync(metadata, width, height, fps, frames, token), token);
        await DemandAsync(lifetime);
        Bind(session, frames);
        Status("Sequence saved. Use Play to preview it.");
    }

    CreateWorkspaceTarget? ICreateBriefSource.CaptureBriefTarget()
    {
        if (!_active || _busy || _session?.Project is not { Generated: { } source } project) return null;
        var revision = project.Revision.ToString(CultureInfo.InvariantCulture);
        return new(project.ProjectId.ToString("N"), revision, "Motion", SequenceName(source),
            [new CreateSourceAsset(source.AssetId.ToString("N"), "video", revision)]);
    }

    bool ILocalWorkspaceContent.CanLeave => !_busy && _loader.WhenActionsIdleAsync().IsCompletedSuccessfully;
    Task ILocalWorkspaceContent.FinishAsync() => _loader.WhenActionsIdleAsync();
    public void Deactivate() { _active = false; Stop(); _job?.Cancel(); }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Deactivate(); _clock.Tick -= Tick;
        _viewer.Source = null; _bitmap?.Dispose(); _loader.Dispose(); Content = null;
    }
}
#endif
