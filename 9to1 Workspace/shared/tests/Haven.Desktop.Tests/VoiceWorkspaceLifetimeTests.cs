using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Voice;

namespace Haven.Desktop.Tests;

public sealed class VoiceWorkspaceLifetimeTests
{
    [AvaloniaFact]
    public async Task Only_identified_local_models_in_a_current_catalogue_can_start_a_typed_session()
    {
        await using var view = new View();
        view.Models.Items = [Model("shared", false), Model(" ", true)];
        await view.ShowAsync();
        Assert.False(view.Button("start").IsEffectivelyEnabled);
        Assert.False(view.Flag("Ready"));
        view.Models.Items = [Model("local", true)];
        await view.ClickAsync("refresh");
        Assert.True(view.Flag("Ready"));

        view.Models.Fail = true;
        await view.ClickAsync("refresh");
        Assert.False(view.Flag("Ready"));
        Assert.False(view.Button("start").IsEffectivelyEnabled);
        Assert.Contains("refresh", view.Status);
        Assert.Null(view.Call.Options);

        view.Models.Fail = false;
        await view.ClickAsync("refresh");
        await view.ClickAsync("start");
        var options = Assert.IsType<CallStartOptions>(view.Call.Options);
        Assert.True(options.RequireLocalModel);
        Assert.False(options.EnableSpeechInput);
        Assert.False(options.EnableSpeechOutput);
        Assert.False(options.KeepTranscript);
        Assert.False(options.WarmOnStart);
        Assert.True(view.Flag("Live"));
        Assert.False(view.Flag("CanShare"));
        Assert.False(view.Page.CanLeave);
        await view.ClickAsync("pause");
        Assert.Equal(CallState.Paused, view.Call.State);
        await view.ClickAsync("pause");
        Assert.Equal(CallState.Listening, view.Call.State);
        await view.ClickAsync("end");
        Assert.False(view.Flag("Live"));
        Assert.True(view.Flag("Ready"));
        Assert.Equal("Session ended.", view.Status);
    }

    [AvaloniaFact]
    public async Task Failed_submission_and_unconfirmed_end_retain_the_owned_draft_until_a_confirmed_result()
    {
        await using var view = new View();
        await view.ShowAsync();
        await view.ClickAsync("start");
        view.Call.Transcript("check with me", draft: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("check with me", view.Draft);
        view.Call.RejectText = true;
        await view.SendAsync();
        Assert.Empty(view.Call.Messages);
        Assert.Equal("check with me", view.Draft);
        Assert.Contains("draft", view.Status);
        view.Call.IgnoreEnd = true;
        await view.ClickAsync("end");
        Assert.True(view.Flag("Live"));
        Assert.Contains("confirm", view.Status);
        Assert.Equal("check with me", view.Draft);
        Assert.False(view.Page.CanLeave);

        view.Call.RejectText = false;
        await view.SendAsync();
        Assert.Equal("check with me", Assert.Single(view.Call.Messages));
        Assert.Empty(view.Draft);
        view.Call.IgnoreEnd = false;
        await view.ClickAsync("end");
        Assert.Equal(2, view.Call.Ends);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Losing_the_session_clears_private_state_and_never_ends_a_replacement_call(bool replace)
    {
        await using var view = new View();
        await view.ShowAsync();
        await view.ClickAsync("start");
        Assert.True(view.Button("end").IsEffectivelyVisible);
        view.Call.Level(.4);
        view.Call.Level(double.NaN);
        Assert.Equal(.4, view.Field<double>("_level"));
        view.Call.Transcript("private turn");
        view.Call.Transcript("private draft", draft: true);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEmpty(view.Draft);
        view.Call.Transcript("queued just before the switch", draft: true);
        view.Call.ChangeOwner(replace);
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.Flag("Empty"));
        Assert.False(view.Flag("Live"));
        Assert.Equal(!replace, view.Flag("Ready"));
        Assert.DoesNotContain(view.Page.GetVisualDescendants().OfType<Button>(),
            button => button.Name == "voice-end" && button.IsEffectivelyVisible);
        Assert.Empty(view.Draft);
        Assert.Equal(0, view.Field<double>("_level"));
        Assert.Empty(view.Field<System.Collections.IEnumerable>("_lines"));
        view.Call.Transcript("another workspace", draft: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(view.Draft);
        await view.CloseAsync();
        Assert.Equal(0, view.Call.Ends);
        Assert.Equal(replace, view.Call.IsActive);
    }

    [AvaloniaFact]
    public async Task A_start_receipt_for_another_session_never_enables_live_controls()
    {
        await using var view = new View();
        view.Call.MismatchedStart = true;
        await view.ShowAsync();
        await view.ClickAsync("start");
        Assert.False(view.Flag("Live"));
        Assert.False(view.Flag("Ready"));
        Assert.True(view.Call.IsActive);
        Assert.Contains("other call", view.Status);
        Assert.Equal(0, view.Call.Ends);
    }

    private static ModelDescriptor Model(string provider, bool local) =>
        new("local-model", 8192, "fixture", "1B", "Q4", new HashSet<ToolCapability> { ToolCapability.Text },
            DateTimeOffset.UnixEpoch) { ProviderIdentity = new ModelProviderIdentity(provider, "local-model", local) };

    private sealed class View : IAsyncDisposable
    {
        internal readonly Catalogue Models = new();
        internal readonly Calls Call = new();
        internal readonly VoiceWorkspace Page;
        private readonly Window _window;
        private Task _command = Task.CompletedTask;
        private bool _finished;
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        internal View()
        {
            Page = new VoiceWorkspace(Models, Call, new Speech(), action => _command = action());
            _window = new Window { Width = 1100, Height = 760, Content = Page };
        }

        internal T Field<T>(string name) => (T)typeof(VoiceWorkspace).GetField(name, Private)!.GetValue(Page)!;
        internal bool Flag(string name) => Assert.IsType<bool>(Field<CuiViewModel>("_bindings").Get("Voice." + name));
        internal string Status => Assert.IsType<string>(Field<CuiViewModel>("_bindings").Get("Voice.Status"));
        internal string Draft => Field<string>("_draft");
        internal Button Button(string key) =>
            Assert.Single(Page.GetVisualDescendants().OfType<Button>(), control => control.Name == "voice-" + key);

        internal async Task ShowAsync()
        {
            _window.Show();
            await Page.ActivateAsync(TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
        }

        internal async Task ClickAsync(string key)
        {
            var button = Button(key);
            Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, key);
            button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await _command;
            Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
        }

        internal async Task SendAsync()
        {
            await (Task)typeof(VoiceWorkspace).GetMethod("RunUserActionAsync", Private)!
                .Invoke(Page, ["send", TestContext.Current.CancellationToken])!;
            Dispatcher.UIThread.RunJobs();
        }

        internal async Task CloseAsync()
        {
            if (_finished) return;
            Page.Deactivate();
            await Page.FinishAsync();
            _finished = true;
        }

        public async ValueTask DisposeAsync()
        {
            Call.IgnoreEnd = false;
            try { await CloseAsync(); }
            finally { _window.Close(); Page.Dispose(); }
        }
    }

    private sealed class Calls : ICallCoordinator
    {
        internal bool IgnoreEnd, RejectText, MismatchedStart;
        internal int Ends;
        internal readonly List<string> Messages = [];
        internal CallStartOptions? Options;
        public CallState State { get; private set; }
        public CallSession? CurrentSession { get; private set; }
        public Conversation? CurrentConversation => null;
        public bool IsActive => CurrentSession?.Status == CallSessionStatus.Active;
        public bool IsMuted => false;
        public bool IsScreenSharing => false;
        public CallCapabilities Capabilities { get; } = new(false, false, false, null, null, null, [], [], []);
        public event EventHandler<CallStateChangedEventArgs>? StateChanged;
        public event EventHandler<CallTranscriptEventArgs>? TranscriptChanged;
        public event EventHandler<CallAudioLevelEventArgs>? AudioLevelChanged;
        public event EventHandler<ScreenShareSnapshotEventArgs>? ScreenPreviewChanged { add { } remove { } }

        internal void Transcript(string text, bool draft = false) =>
            TranscriptChanged?.Invoke(this, new(Guid.NewGuid(), MessageRole.User, text, false, true) { IsDraft = draft });
        internal void Level(double level) => AudioLevelChanged?.Invoke(this, new(level));

        private Task StateAsync(CallState state)
        {
            State = state;
            StateChanged?.Invoke(this, new(state, ""));
            return Task.CompletedTask;
        }

        internal void ChangeOwner(bool replace)
        {
            CurrentSession = replace ? CurrentSession! with { Id = Guid.NewGuid() } : null;
            _ = StateAsync(replace ? CallState.Listening : CallState.Idle);
        }

        public Task<CallSession> StartAsync(CallStartOptions options, SpeechModelInfo? model, CancellationToken token)
        {
            Options = options;
            CurrentSession = new(Guid.NewGuid(), Guid.NewGuid(), options.Model.Name, null, null, null,
                CallInputMode.PushToTalk, false, CallSessionStatus.Active, DateTimeOffset.UtcNow);
            _ = StateAsync(CallState.Listening);
            return Task.FromResult(MismatchedStart ? CurrentSession with { Id = Guid.NewGuid() } : CurrentSession);
        }

        public Task SubmitTextAsync(string text, CancellationToken token)
        {
            if (RejectText) throw new IOException("Offline");
            Messages.Add(text);
            return Task.CompletedTask;
        }

        public Task EndAsync(CancellationToken token)
        {
            Ends++;
            if (IgnoreEnd) return Task.CompletedTask;
            CurrentSession = CurrentSession! with { Status = CallSessionStatus.Completed };
            return StateAsync(CallState.Idle);
        }

        public Task PauseAsync(CancellationToken token) => StateAsync(CallState.Paused);
        public Task ResumeAsync(CancellationToken token) => StateAsync(CallState.Listening);
        public Task BeginPushToTalkAsync(CancellationToken token) => throw new NotSupportedException();
        public Task EndPushToTalkAsync(CancellationToken token) => throw new NotSupportedException();
        public Task SetMutedAsync(bool muted, CancellationToken token) => throw new NotSupportedException();
        public Task StartScreenShareAsync(CancellationToken token) => throw new NotSupportedException();
        public Task StopScreenShareAsync(CancellationToken token) => throw new NotSupportedException();
        public Task InterruptAsync(CancellationToken token) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Speech : ISpeechModelManager
    {
        public Task<IReadOnlyList<SpeechModelInfo>> GetModelsAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<SpeechModelInfo>>([]);
        public Task<SpeechModelInfo> DownloadAsync(SpeechModelSize size, IProgress<double>? progress, CancellationToken token) =>
            throw new NotSupportedException();
        public Task DeleteAsync(SpeechModelSize size, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class Catalogue : IProviderModelClient
    {
        internal bool Fail;
        internal ModelDescriptor[] Items = [Model("local", true)];
        public Task<IReadOnlyList<ModelDescriptor>> GetModelsAsync(CancellationToken token) =>
            Fail ? throw new IOException("Offline") : Task.FromResult<IReadOnlyList<ModelDescriptor>>(Items);
        public Task<bool> IsAvailableAsync(CancellationToken token) => Task.FromResult(!Fail);
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken token) => throw new NotSupportedException();
        public async IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request,
            [EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            yield break;
        }
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
