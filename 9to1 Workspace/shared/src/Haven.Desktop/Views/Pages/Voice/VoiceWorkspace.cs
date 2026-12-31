#if !ANDROID
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Home;
using SkiaSharp;

namespace Haven.Desktop.Views.Pages.Voice;

internal sealed class VoiceWorkspace : UserControl, ILocalWorkspaceContent
{
    private sealed record Option(string Text, object? Value)
    {
        public override string ToString() => Text;
    }
    private sealed record Line(Guid Id, bool User, string Text);

    private readonly IProviderModelClient _models;
    private readonly ICallCoordinator _call;
    private readonly ISpeechModelManager _speechModels;
    private readonly WorkspaceAction _run;
    private readonly CuiControlLoader _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
    private readonly CuiViewModel _bindings = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ComboBox _model = new(), _input = new(), _output = new(), _recognition = new();
    private readonly Image _preview = new();
    private readonly ChatComposerCuiView _composer;
    private readonly List<Line> _lines = [];
    private readonly DispatcherTimer _updates = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private string _status = "", _draft = "", _imageName = "";
    private bool _captions = true, _recording, _controlsBusy, _sending, _ready, _active, _disposed;
    private bool _renderTurns, _ending, _catalogueCurrent;
    private long _startedAt;
    private int _elapsed;
    private double _level;
    private double _lastLevel = -1;
    private CallState _lastState;
    private Guid? _owned;
    private ModelDescriptor? _selected;
    private CallInputMode? _liveInput;
    private CancellationTokenSource? _download;
    private Bitmap? _thumbnail;
    private byte[]? _image;
    private bool Live => _owned is { } id && id != Guid.Empty &&
        _call.CurrentSession is { Status: CallSessionStatus.Active } session && session.Id == id && _call.IsActive;
    private bool CanAttach => Live && _selected?.Supports(ToolCapability.Vision) == true && _call is ICallImageInput;
    private static bool Eligible(ModelDescriptor model) =>
        model.ProviderIdentity is { IsLocal: true } identity && !string.IsNullOrWhiteSpace(model.Name)
        && !string.IsNullOrWhiteSpace(identity.ProviderId) && !string.IsNullOrWhiteSpace(identity.ModelId);
    private bool Paused => Live && _call.State == CallState.Paused;
    private bool Mic => Live ? _liveInput != null : Selected(_input) is CallInputMode;
    private bool CanType => _active && Live && !Paused && !_recording && !_sending && !_ending;
    private static object? Selected(ComboBox box) => (box.SelectedItem as Option)?.Value;

    internal VoiceWorkspace(IProviderModelClient models, ICallCoordinator call, ISpeechModelManager speechModels,
        WorkspaceAction run)
    {
        _models = models;
        _call = call;
        _speechModels = speechModels;
        _run = run;
        _composer = ChatComposerCuiView.CreateDeferred(new CallComposer(this));
        _loader.SetSurface("Voice & Vision");
        _loader.SetAppearance(CuiThemeScopeApplier.DetectAppearance());
        using var stream = GetType().Assembly.GetManifestResourceStream("Haven.Desktop.VoiceWorkspace.cui")
            ?? throw new InvalidDataException("Voice & Vision is missing from this installation.");
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), "VoiceWorkspace.cui");
        Mount("model", _model);
        Mount("input", _input);
        Mount("output", _output);
        Mount("recognition", _recognition);
        Mount("preview", _preview);
        Mount("composer", _composer);
        foreach (var key in "refresh start end pause speak mute captions screen image remove-image install cancel-install".Split(' '))
        {
            var button = new Button();
            Mount(key, button);
            button.Click += async (_, _) => await ActionAsync(key);
        }
        _bindings.Set("Voice.Keep", false);
        _bindings.Set("Voice.Review", false);
        Level(0);
        Set("Lines", Array.Empty<Dictionary<string, object?>>());
        Set("Empty", true);
        Set("EmptyLabel", "Your conversation will appear here.");
        LayoutCards();
        Render();
        _loader.SetBindingContext(_bindings);
        var view = _loader.TryLoad(document);
        var issues = parser.Diagnostics.Diagnostics.Concat(view.Diagnostics)
            .Where(d => d.Severity == CuiDiagnosticSeverity.Error).ToArray();
        if (view.Root == null || issues.Length != 0)
        {
            foreach (var issue in issues.Take(6)) Console.Error.WriteLine($"[Voice CUI] {issue.Code} {issue.Span.Start.Line} {issue.Message}");
            Dispose();
            throw new InvalidDataException("Voice & Vision couldn’t open.");
        }
        _loader.WireBindings(view.Root);
        Content = view.Root;
        SizeChanged += (_, _) => LayoutCards();
        _updates.Tick += OnRenderTick;
        _input.SelectionChanged += SelectionChanged;
        _model.SelectionChanged += SelectionChanged;
        _output.SelectionChanged += SelectionChanged;
        _recognition.SelectionChanged += SelectionChanged;
        DetachedFromVisualTree += OnDetached;
    }

    private void Mount(string key, Control control) => _loader.BindAuthoredControl("voice-" + key, _ => control);
    private void Set(string name, object value) => _bindings.Set("Voice." + name, value);

    private void LayoutCards()
    {
        var width = Bounds.Width > 0 ? Bounds.Width : 960;
        var narrow = width < 775;
        Set("Columns", narrow ? "1fr" : "1fr 1fr");
        Set("Rows", narrow ? "Auto Auto" : "Auto");
        Set("SecondColumn", narrow ? 0 : 1);
        Set("SecondRow", narrow ? 1 : 0);
        Set("Padding", narrow ? "14" : "26");
        Set("TurnWidth", Math.Clamp(width - 76, 180, 744));
    }

    private void SelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!_active || _disposed || _controlsBusy) return;
        _status = "";
        Render();
    }

    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (_active || _disposed) return;
        _active = true;
        await _composer.InitializeAsync(cancellationToken);
        _ready = true;
        _call.StateChanged += OnStateChanged;
        _call.TranscriptChanged += OnTranscript;
        _call.AudioLevelChanged += OnLevel;
        _updates.Start();
        await RunUserActionAsync("refresh", cancellationToken);
    }

    private static string ModelTitle(ModelDescriptor? model) => model is null ? "Model" :
        HavenOS.Home.HomeModelLabels.Name(model.Label, model.ProviderIdentity?.ModelId ?? model.Name);

    private async Task RefreshAsync(CancellationToken token)
    {
        _catalogueCurrent = false;
        var previous = (Selected(_model) as ModelDescriptor)?.ProviderIdentity;
        var caps = _call.Capabilities;
        var inputs = new List<Option> { new("Type · microphone off", null) };
        if (caps.HasSpeechInput)
        {
            inputs.Add(new("Push to talk", CallInputMode.PushToTalk));
            if (OperatingSystem.IsWindows()) inputs.Add(new("Hands free", CallInputMode.HandsFree));
        }
        Choices(_input, inputs.ToArray(), Selected(_input));
        var voices = new List<Option> { new("Text only", null) };
        if (caps.HasSpeechOutput)
            voices.AddRange(caps.Voices.Select(v => new Option(v.Name, v)));
        Choices(_output, voices.ToArray(), Selected(_output));
        var transcribers = await _speechModels.GetModelsAsync(token);
        token.ThrowIfCancellationRequested();
        Choices(_recognition, transcribers.Select(m => new Option(m.DisplayName + (m.IsInstalled ? " · installed" : ""), m)).ToArray(),
            transcribers.FirstOrDefault(m => m.Size == (Selected(_recognition) as SpeechModelInfo)?.Size) ??
            transcribers.FirstOrDefault(m => m.IsInstalled) ?? transcribers.FirstOrDefault(m => m.Size == SpeechModelSize.Base));
        var models = (await _models.GetModelsAsync(token)).Where(Eligible).ToArray();
        token.ThrowIfCancellationRequested();
        Choices(_model, models.Length == 0 ? [new("No local models available", null)] :
            models.Select(m => new Option(ModelTitle(m), m)).ToArray(), models.FirstOrDefault(m => m.ProviderIdentity == previous));
        _catalogueCurrent = true;
        _status = models.Length == 0 ? "Set up a local model in Home → Models, then refresh here." : "";
    }

    private static void Choices(ComboBox box, Option[] choices, object? selected)
    {
        box.ItemsSource = choices;
        box.SelectedItem = choices.FirstOrDefault(item => Equals(item.Value, selected)) ?? choices.FirstOrDefault();
    }

    private async Task StartAsync(CancellationToken token)
    {
        if (_call.IsActive) throw new InvalidOperationException("A session is already running.");
        if (!_catalogueCurrent || Selected(_model) is not ModelDescriptor model || !Eligible(model))
            throw new InvalidOperationException("Refresh the local models before starting.");
        var voice = Selected(_output) as CallVoice;
        var mode = Selected(_input) as CallInputMode?;
        var recognition = mode is null ? null : Selected(_recognition) as SpeechModelInfo;
        if (mode != null && recognition is not { IsInstalled: true }) return;
        var settings = new CallStartOptions(model, mode ?? CallInputMode.PushToTalk,
            VoiceName: voice?.Id, EnableSpeechOutput: voice != null)
        {
            EnableSpeechInput = mode.HasValue,
            ReviewSpeech = mode == CallInputMode.PushToTalk && _bindings.Get("Voice.Review") is true,
            KeepTranscript = _bindings.Get("Voice.Keep") is true,
            RequireLocalModel = true,
            WarmOnStart = false
        };
        var session = await _call.StartAsync(settings, recognition, token);
        if (session.Id == Guid.Empty || session.Status != CallSessionStatus.Active ||
            _call.CurrentSession is not { Status: CallSessionStatus.Active } current ||
            current.Id != session.Id || !_call.IsActive)
            throw new InvalidOperationException("The call owner did not confirm the requested session.");
        ClearSession();
        _selected = model;
        _liveInput = mode;
        _owned = session.Id;
        if (!_active || !this.IsAttachedToVisualTree())
        {
            await EndAsync();
            return;
        }
        _captions = true;
        if (mode != null && _call is IVoiceInputStatusSource input &&
            input.InputStatus.State is VoiceInputState.Unavailable or VoiceInputState.Error or VoiceInputState.PermissionDenied)
            _status = "Microphone input is unavailable. You can still type.";
    }

    private Task ActionAsync(string key) => _run(() => RunUserActionAsync(key, _lifetime.Token));

    private async Task RunUserActionAsync(string key, CancellationToken token)
    {
        if (!_active || _disposed || _ending) return;
        ReconcileSession();
        if (key == "cancel-install") { _download?.Cancel(); return; }
        if (key == "captions" && Live)
        {
            _captions = !_captions;
            _renderTurns = true;
            Render();
            return;
        }
        if (_controlsBusy && key is not ("stop" or "end" or "pause" or "mute")) return;
        if (key != "refresh" && key != "start" && key != "install" && !Live) return;
        var ownBusy = key is not ("stop" or "end" or "send" or "pause" or "mute");
        if (ownBusy) _controlsBusy = true;
        _status = "";
        try
        {
            Render();
            switch (key)
            {
                case "refresh" when !Live: await RefreshAsync(token); break;
                case "start" when !Live: await StartAsync(token); break;
                case "end" when Live: await EndAsync(); break;
                case "pause" when Paused: await _call.ResumeAsync(token); break;
                case "pause":
                    _recording = false;
                    await _call.PauseAsync(token);
                    break;
                case "stop": await _call.InterruptAsync(token); break;
                case "mute" when Mic:
                    _recording = false;
                    await _call.SetMutedAsync(!_call.IsMuted, token);
                    break;
                case "speak" when !Paused && !_call.IsMuted && _liveInput == CallInputMode.PushToTalk:
                    if (_recording)
                    {
                        _recording = false;
                        _elapsed = 0;
                        _startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                        Render();
                        await _call.EndPushToTalkAsync(token);
                    }
                    else
                    {
                        await _call.BeginPushToTalkAsync(token);
                        _recording = !_call.IsMuted && !Paused && Live;
                        _elapsed = 0;
                        _startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    }
                    break;
                case "screen" when _call.IsScreenSharing:
                    await _call.StopScreenShareAsync(token);
                    break;
                case "screen" when !Paused && _image == null && _selected?.Supports(ToolCapability.Vision) == true &&
                    _call.Capabilities.CanShareScreen:
                    await _call.StartScreenShareAsync(token);
                    break;
                case "image" when CanType && !_call.IsScreenSharing: await ChooseImageAsync(token); break;
                case "remove-image" when !_sending: RemoveImage(); break;
                case "send" when CanType && !_controlsBusy && !string.IsNullOrWhiteSpace(_draft):
                    await SendAsync(token);
                    break;
                case "install" when !Live && Selected(_recognition) is SpeechModelInfo { IsInstalled: false } info:
                    using (var download = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        _download = download;
                        Render();
                        try
                        {
                            var progress = new Progress<double>(p =>
                            {
                                if (_download != download || !_active) return;
                                Set("InstallLabel", $"Downloading · {p:P0}");
                            });
                            await _speechModels.DownloadAsync(info.Size, progress, download.Token);
                            await RefreshAsync(token);
                        }
                        finally { _download = null; }
                    }
                    break;
            }
        }
        catch (OperationCanceledException) { _status = "The action was cancelled."; }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[Voice] {key} failed ({failure.GetType().Name})");
            _status = key switch
            {
                "refresh" => "Couldn’t reach the local model service. Check it and refresh.",
                "install" => "The transcription download couldn’t be verified. Try again.",
                "image" => "Choose a readable JPEG, PNG or WebP image up to 8 MB.",
                "end" => "Couldn’t confirm the end of this session. Check the call controls before leaving.",
                "start" when _call.IsActive => "End the other call before starting a session.",
                "start" => "Couldn’t start this session. Refresh your local models and try again.",
                "screen" => "Screen sharing didn’t start. Select a window or attach an image.",
                "speak" => "Couldn’t transcribe that recording. Check your microphone and try again.",
                "send" => "The local model couldn’t reply. Your draft is still here.",
                _ => "This action couldn’t finish. Try again."
            };
        }
        finally
        {
            if (ownBusy) _controlsBusy = false;
            if (!_disposed) Render();
        }
    }

    private async Task ChooseImageAsync(CancellationToken token)
    {
        if (_selected?.Supports(ToolCapability.Vision) != true || _call is not ICallImageInput)
        {
            _status = "Start a session with a vision model to attach an image.";
            return;
        }
        var identity = _owned;
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider?.CanOpen != true) throw new NotSupportedException();
        var files = await provider.OpenFilePickerAsync(new()
        {
            Title = "Attach an image to your next turn",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Image") { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp"] }]
        });
        if (files.Count == 0) return;
        using var file = files[0];
        token.ThrowIfCancellationRequested();
        if (!CanType || !CanAttach || _owned != identity || _call.IsScreenSharing) return;
        await using var input = await file.OpenReadAsync();
        if (!input.CanSeek || input.Length is <= 0 or > 8388608) throw new InvalidDataException();
        var bytes = new byte[(int)input.Length];
        byte[]? prepared = null;
        try
        {
            await input.ReadExactlyAsync(bytes, token);
            prepared = await Task.Run(() =>
            {
                using var source = new MemoryStream(bytes, false);
                using var codec = SKCodec.Create(source) ?? throw new InvalidDataException();
                if (codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp) ||
                    (long)codec.Info.Width * codec.Info.Height is <= 0 or > 20_000_000) throw new InvalidDataException();
                using var pixels = SKBitmap.Decode(codec) ?? throw new InvalidDataException();
                using var picture = SKImage.FromBitmap(pixels);
                using var jpeg = picture.Encode(SKEncodedImageFormat.Jpeg, 92);
                return jpeg.Size is > 0 and <= 8388608 ? jpeg.ToArray() : throw new InvalidDataException();
            }, token);
            token.ThrowIfCancellationRequested();
            if (!CanType || !CanAttach || _owned != identity || _call.IsScreenSharing) return;
            using var thumb = new MemoryStream(prepared, false);
            var thumbnail = Bitmap.DecodeToWidth(thumb, 112);
            RemoveImage();
            _thumbnail = thumbnail;
            _preview.Source = _thumbnail;
            _imageName = file.Name;
            _image = prepared;
            prepared = null; // The workspace now owns this buffer.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (prepared is not null) CryptographicOperations.ZeroMemory(prepared);
        }
    }

    private void RemoveImage()
    {
        _preview.Source = null;
        _thumbnail?.Dispose();
        _thumbnail = null;
        if (_image != null) CryptographicOperations.ZeroMemory(_image);
        _image = null;
        _imageName = "";
    }

    private async Task SendAsync(CancellationToken token)
    {
        var text = _draft;
        var session = _owned;
        _sending = true;
        Render();
        try
        {
            if (_image != null)
            {
                if (!CanAttach || _call.IsScreenSharing || session is not { } id || _call is not ICallImageInput vision)
                    throw new InvalidOperationException("Review this attachment before sending.");
                await vision.SubmitImageAsync(id, text.Trim(), _image, token);
            }
            else await _call.SubmitTextAsync(text.Trim(), token);
            if (_owned != session || !Live) return;
            if (_draft == text) _draft = "";
            RemoveImage();
        }
        finally { _sending = false; }
    }

    private void ClearSession()
    {
        _owned = null;
        _selected = null;
        _liveInput = null;
        _recording = false;
        _elapsed = 0;
        _draft = "";
        RemoveImage();
        _lines.Clear();
        _renderTurns = true;
        Interlocked.Exchange(ref _level, 0);
        if (!_disposed)
        {
            Set("Lines", Array.Empty<Dictionary<string, object?>>());
            Set("Empty", true);
            Level(0);
        }
    }

    private void ReconcileSession()
    {
        if (_owned is null || _ending || Live) return;
        ClearSession();
        _status = _call.IsActive ? "Another call is active. End it before starting here."
            : "This session is no longer active.";
    }

    private async Task EndAsync()
    {
        if (_ending || !Live) return;
        var id = _owned;
        _ending = true;
        try
        {
            await _call.EndAsync(CancellationToken.None);
            if (_owned != id) return;
            if (_call.IsActive && _call.CurrentSession?.Id == id)
                throw new InvalidOperationException("The call remains active.");
            ClearSession();
            _status = _call.CurrentSession is { } ended && ended.Id == id && ended.Status == CallSessionStatus.Completed
                ? "Session ended." : "This session is no longer active.";
        }
        finally { _ending = false; }
    }

    private void OnDetached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (!_active || _disposed || !Live || Paused) return;
        if (Mic || _call.IsScreenSharing) _ = ActionAsync("pause");
    }

    private void OnStateChanged(object? sender, CallStateChangedEventArgs args)
    {
        if (_disposed) return;
        // The coordinator can finish or replace a call outside this surface.
        // Re-read the owner on the UI thread even when it just became idle.
        Dispatcher.UIThread.Post(() => { if (_active && !_disposed) Render(); });
    }

    private void OnTranscript(object? sender, CallTranscriptEventArgs args)
    {
        var session = _call.CurrentSession?.Id;
        if (_disposed || session == null || session != _owned) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_active || _disposed || session != _owned || !Live) return;
            if (args.IsDraft)
            {
                _draft = string.IsNullOrWhiteSpace(_draft) ? args.Text : _draft.TrimEnd() + " " + args.Text;
                _status = "Check the transcript, then send when ready.";
                Render();
                return;
            }
            int index = _lines.FindIndex(line => line.Id == args.MessageId);
            var text = !args.IsDelta || index < 0 ? args.Text : _lines[index].Text + args.Text;
            var line = new Line(args.MessageId, args.Role == MessageRole.User, text);
            if (index >= 0) _lines[index] = line; else _lines.Add(line);
            if (_lines.Count > 100) _lines.RemoveAt(0);
            _renderTurns = true;
        });
    }

    private void OnLevel(object? sender, CallAudioLevelEventArgs args)
    {
        if (!_disposed && double.IsFinite(args.Level) && Live) Volatile.Write(ref _level, Math.Clamp(args.Level, 0, 1));
    }

    private void Level(double level)
    {
        var strength = Math.Round(Math.Sqrt(level) * 16);
        if (_lastLevel == strength) return;
        _lastLevel = strength;
        Set("BarEdge", 8d + strength * 0.5);
        Set("BarMiddle", 18d + strength);
        Set("BarCenter", 27d + strength * 1.5);
    }

    private void OnRenderTick(object? sender, EventArgs args)
    {
        if (!_active) return;
        if (_owned is not null && !Live && !_ending) Render();
        var meter = Live && Mic && !_call.IsMuted && !Paused && (_recording || _liveInput == CallInputMode.HandsFree);
        Level(meter ? Interlocked.Exchange(ref _level, 0) : 0);
        if (Live && (_recording || _call.State is CallState.Thinking or CallState.Transcribing))
        {
            var elapsed = (int)System.Diagnostics.Stopwatch.GetElapsedTime(_startedAt).TotalSeconds;
            if (_elapsed != elapsed)
            {
                _elapsed = elapsed;
                ShowCurrentState();
            }
        }
        if (!_renderTurns) return;
        _renderTurns = false;
        Set("Lines", _lines.Where(_ => _captions).Select(line => new Dictionary<string, object?>
        {
            ["Key"] = line.Id.ToString("N"), ["Text"] = line.Text, ["Side"] = line.User ? "Right" : "Left",
            ["Name"] = line.User ? "You" : ModelTitle(_selected)
        }).ToArray());
        Set("Empty", !_captions || _lines.Count == 0);
        Set("EmptyLabel", _captions ? "Your conversation will appear here." : "Captions are hidden.");
        if (_captions && _lines.Count > 0 && this.IsAttachedToVisualTree())
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                this.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(v => v.IsEffectivelyVisible &&
                    v.GetVisualAncestors().OfType<Control>().Any(a => a.Name == "voice-transcript"))?.ScrollToEnd();
            }, DispatcherPriority.Background);
    }

    private void Render()
    {
        ReconcileSession();
        var live = Live;
        var mode = Mic;
        var chosen = live ? _selected : Selected(_model) as ModelDescriptor;
        var visual = chosen?.Supports(ToolCapability.Vision) == true && _call is ICallImageInput;
        var speech = Selected(_recognition) as SpeechModelInfo;
        Set("Title", live ? "A live conversation" : "Voice & Vision");
        Set("Detail", live ? ModelTitle(chosen) + " · " + (_bindings.Get("Voice.Keep") is true ? "Transcript on" : "Transcript off")
            : "Your model runs on this device.");
        Set("Live", live);
        Set("Setup", !live);
        Set("Ready", _active && _catalogueCurrent && !_call.IsActive && !_controlsBusy && !_sending &&
            !_ending && chosen != null && Eligible(chosen) && (!mode || speech?.IsInstalled == true));
        Set("Mic", mode);
        Set("Ptt", live && _liveInput == CallInputMode.PushToTalk);
        Set("CanReview", Selected(_input) is CallInputMode.PushToTalk);
        Set("Capability", chosen == null ? "Choose a model to get started." :
            visual ? "Text and image input" : "Text input · choose a vision model for images");
        Set("SourceInfo", !mode ? "Microphone off. Your screen and camera stay private." :
            Selected(_input) is CallInputMode.PushToTalk ? "Only records while you use Push to talk, up to 45 seconds." :
            "The microphone starts with the session. Pause or mute to stop it.");
        Set("Install", mode && speech is { IsInstalled: false });
        Set("InstallLabel", _download != null ? "Downloading…" : $"{speech?.ApproximateSizeBytes / 1048576d:0} MiB");
        Set("Downloading", _download != null);
        Set("HasVision", visual);
        Set("HasImage", _image != null);
        Set("ImageName", _imageName);
        Set("Screen", _call.IsScreenSharing ? "Stop sharing" : "Share screen");
        Set("CanShare", live && !_ending && !_controlsBusy && (_call.IsScreenSharing ||
            visual && !Paused && !_sending && _image is null && _call.Capabilities.CanShareScreen));
        if (_lastState != _call.State)
        {
            _lastState = _call.State;
            _startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            _elapsed = 0;
        }
        ShowCurrentState();
        Set("Mute", _call.IsMuted ? "Unmute" : "Mute");
        Set("CanRecord", live && !_call.IsMuted && !Paused && !_sending && !_controlsBusy);
        Set("Speak", _recording ? "Finish speaking" : "Push to talk");
        Set("Pause", Paused ? "Resume" : "Pause");
        Set("Captions", _captions);
        Set("Status", _status);
        Set("HasStatus", _status.Length > 0);
        if (_ready) _composer.RefreshSurface();
    }

    private void ShowCurrentState()
    {
        var seconds = _elapsed > 0 ? $" · {_elapsed}s" : "…";
        Set("State", !Live ? "No active session" : Paused ? "Paused" : _recording ? "Recording" + seconds :
            _call.State switch
            {
                CallState.Thinking => "Thinking" + seconds, CallState.Speaking => "Speaking",
                CallState.Transcribing => "Transcribing" + seconds, CallState.Error => "Call unavailable",
                _ when Mic && _call.IsMuted => "Muted", _ when Mic && _liveInput == CallInputMode.HandsFree => "Listening",
                _ => "Ready"
            });
        Set("StateNote", _recording ? "Finish speaking to send this recording for local transcription." :
            _call.IsScreenSharing && Live ? "Sharing your selected screen." :
            Paused ? "Resume when you’re ready." :
            _call.State == CallState.Thinking ? (_elapsed >= 12 ? "Still waiting for " + ModelTitle(_selected) + ". Use Stop to interrupt." : "Waiting for " + ModelTitle(_selected) + ".") :
            _call.State == CallState.Transcribing ? "Recognising your words on this device." :
            Mic && _liveInput == CallInputMode.PushToTalk ? "Choose Push to talk when you’re ready." :
            "Type a message below.");
    }

    public bool CanLeave => !Live && !_controlsBusy && !_sending && !_ending &&
        _loader.WhenActionsIdleAsync().IsCompletedSuccessfully;
    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        _updates.Stop();
        _lifetime.Cancel();
        _call.StateChanged -= OnStateChanged;
        _call.TranscriptChanged -= OnTranscript;
        _call.AudioLevelChanged -= OnLevel;
    }

    public async Task FinishAsync()
    {
        if (Live) await EndAsync();
        await _composer.CloseAsync();
        await _loader.WhenActionsIdleAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Deactivate();
        _disposed = true;
        ClearSession();
        _composer.Dispose();
        _loader.Dispose();
        _lifetime.Dispose();
        Content = null;
    }

    private sealed class CallComposer(VoiceWorkspace view) : IChatComposerSource
    {
        public object? ActionIdentity => view._owned;
        public string Draft { get => view._draft; set => view._draft = value; }
        public string Placeholder => view.Paused ? "Resume to continue" : "Ask anything";
        public bool IsSending => view._sending || (view.Live && view._call.State is CallState.Thinking or CallState.Speaking);
        public bool CanStop => IsSending;
        public bool IsSafetyLocked => !view.Live || view.Paused || view._ending;
        public bool CanSend => view.CanType && !string.IsNullOrWhiteSpace(Draft);
        public bool HasAdd => view.CanAttach && !view._call.IsScreenSharing;
        public bool HasFormatting => false;
        public bool HasSettings => false;
        public bool HasQueueAction => false;
        public bool IsEditing => false;
        public IReadOnlyList<ChatComposerChip> Chips => [];
        public ValueTask Send() => new(view.ActionAsync("send"));
        public ValueTask Stop() => new(view.ActionAsync("stop"));
        public ValueTask Add() => new(view.ActionAsync("image"));
        public ValueTask OpenSettings() => ValueTask.CompletedTask;
        public ValueTask CloseSettings() => ValueTask.CompletedTask;
        public ValueTask SetActionMode(string mode) => ValueTask.CompletedTask;
        public ValueTask SetResponseMode(string mode) => ValueTask.CompletedTask;
        public ValueTask InvokeChip(string id) => ValueTask.CompletedTask;
        public ValueTask RemoveChip(string id) => ValueTask.CompletedTask;
        public ValueTask FormatSelection(string command) => ValueTask.CompletedTask;
        public ValueTask InsertEmoji(string emoji) => ValueTask.CompletedTask;
        public ValueTask CancelEdit() => ValueTask.CompletedTask;
    }
}
#endif
