using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.ViewModels;
using HavenOS.Apps.Spaces.Chat.Presentation;

namespace Haven.Desktop.Views.Pages.Chat;

// The compatibility host retains its existing conversation, model and lesson
// owners. It shares the actual Spaces transcript and composer with native Chat.
public sealed partial class ChatPage
{
    private ClassicPresentation? _presentation;
    private bool _presentationDetached;
    private void BindPresentation()
    {
        AttachedToVisualTree += async (_, _) =>
        {
            if (_presentationDetached)
            {
                PropertyChanged += OnSelfPropertyChanged;
                ConversationChanged += OnConversationChangedHandler;
                Attachments.CollectionChanged += OnAttachmentCollectionChanged;
                _presentationDetached = false;
            }
            if (_presentation == null)
            {
                _presentation = new(this);
                Content = _presentation.Root;
                try { await _presentation.ShowAsync(); }
                catch (Exception error)
                {
                    System.Diagnostics.Debug.WriteLine(error.GetType().Name);
                    Status = "Couldn’t open this conversation. Reopen the tab to try again.";
                    _presentation.PublishStatus();
                    return;
                }
            }
            _presentation.Refresh();
        };
    }

    private sealed class ClassicPresentation : ICuiWritableBindingContext, ICuiActionDispatcher, INotifyPropertyChanged,
        IChatComposerSource
    {
        private readonly ChatPage _page;
        private readonly ChatComposerCuiView _composerView;
        private readonly ChatTranscriptCuiView _transcript;
        private readonly Haven.Desktop.Services.AvaloniaTopLevelClipboardService _clipboard;
        private readonly Dictionary<MessageBubbleViewModel, PropertyChangedEventHandler> _subscriptions = [];
        private readonly ConditionalWeakTable<object, Identity> _ids = new();
        private sealed class Identity { public Guid Id { get; } = Guid.NewGuid(); }
        private Guid IdFor(object item) => _ids.GetValue(item, _ => new()).Id;
        private bool _ready, _refreshPending;
        internal CuiSceneHost Root { get; }
        internal IChatComposerInputPort Editor => _composerView.Input;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal ClassicPresentation(ChatPage page)
        {
            _page = page;
            _clipboard = new(page, null);
            _composerView = new(this);
            _transcript = new(DispatchTranscriptAsync);
            _transcript.CodeActionRequested += async (_, request) =>
            {
                if (request.Request.Action == CuiMarkdownCodeAction.Copy) await CopyAsync(request.Request.Code);
            };
            var registry = new CuiControlRegistry();
            registry.BindAuthoredControl("classic-transcript", _ => _transcript);
            registry.BindAuthoredControl("classic-composer", _ => _composerView);
            Root = new(registry);
            page.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(Composer))
                {
                    if (_ready && Dispatcher.UIThread.CheckAccess()) _composerView.RefreshSurface();
                    else ScheduleRefresh();
                }
                else ScheduleRefresh();
            };
            page.ConversationChanged += (_, _) => ScheduleRefresh();
            page.Messages.CollectionChanged += Changed;
            page.Attachments.CollectionChanged += Changed;
            page.Models.CollectionChanged += Changed;
            page.Containers.CollectionChanged += Changed;
            page.Lessons.CollectionChanged += Changed;
        }

        internal async Task ShowAsync()
        {
            var scene = new CuiNativeScene("spaces.chat.compatibility", "Conversation", "Chat",
                new CuiRichParser().Parse(ConversationMarkup, "Conversation.cui"), this, this, ChatSpacePage.ImmediateReadinessInstance);
            var view = await Root.ShowAsync(scene);
            var transcript = await _transcript.InitializeAsync();
            await _composerView.InitializeAsync();
            if (view.State != CuiSceneAvailabilityState.Ready || transcript.State != CuiSceneAvailabilityState.Ready)
                throw new InvalidOperationException("The conversation view could not open.");
            _ready = true;
        }

        internal void PublishStatus() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Status"));

        private async Task CopyAsync(string text)
        {
            try { await _clipboard.SetClipboardTextAsync(text, CancellationToken.None); }
            catch (Exception error) when (error is InvalidOperationException or IOException or NotSupportedException)
            { _page.Status = "Couldn’t copy the selection."; }
        }

        private ValueTask DispatchTranscriptAsync(ChatTranscriptActionRequest request)
        {
            var message = _page.Messages.FirstOrDefault(item => item.Id == request.MessageId);
            return request.Action == ChatTranscriptAction.Copy && message != null
                ? new ValueTask(CopyAsync(message.Content)) : ValueTask.CompletedTask;
        }

        private void Changed(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleRefresh();
        private void ScheduleRefresh()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(ScheduleRefresh); return; }
            if (_refreshPending || !_ready) return;
            _refreshPending = true;
            Dispatcher.UIThread.Post(Refresh);
        }

        internal void Refresh()
        {
            _refreshPending = false;
            if (!_ready) return;
            var live = _page.Messages.ToHashSet();
            foreach (var old in _subscriptions.Keys.Where(item => !live.Contains(item)).ToArray())
            {
                old.PropertyChanged -= _subscriptions[old];
                old.Activities.CollectionChanged -= Changed;
                _subscriptions.Remove(old);
            }
            foreach (var item in live)
            {
                if (_subscriptions.ContainsKey(item)) continue;
                PropertyChangedEventHandler handler = (_, _) => ScheduleRefresh();
                item.PropertyChanged += handler;
                item.Activities.CollectionChanged += Changed;
                _subscriptions.Add(item, handler);
            }
            _transcript.SetMessages(_page.Messages.Select(message =>
            {
                var copy = !string.IsNullOrWhiteSpace(message.Content);
                return new ChatTranscriptMessage(message.Id, message.Role, message.Content, message.DisplayName,
                    message.ModelName, false, null, _page.IsSending && message.Role == MessageRole.Assistant && message.HasState,
                    null, null, message.State, null, [], [],
                    message.Activities.Select(activity => new ChatTranscriptToolActivity(IdFor(activity),
                        activity.Succeeded ? "Completed" : "Failed", activity.Title, activity.Duration,
                        activity.Detail, activity.Succeeded, false)).ToArray(), false,
                    ShowCopy: copy, CanCopy: copy, ShowEdit: false, CanEdit: false, ShowReadAloud: false, CanReadAloud: false,
                    ReadAloudTooltip: null, ShowRegenerate: false, CanRegenerate: false, ShowBranch: false, CanBranch: false,
                    ShowSources: false, CanSources: false, ShowDelete: false, CanDelete: false, ShowForget: false, CanForget: false);
            }).ToArray());
            _composerView.RefreshSurface();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }

        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "Title" => _page.ConversationTitle,
                "New" => _page.NewChatTitle,
                "Status" => _page.Status,
                "Idle" => !IsSending,
                "Models" => _page.Models.Select(item => item.Label).ToArray(),
                "HasModels" => _page.Models.Count > 0,
                "ModelIndex" => _page.SelectedModel == null ? -1 : _page.Models.IndexOf(_page.SelectedModel),
                "Effort" => _page.EffortLevels.Select(level => level.ToString()).ToArray(),
                "EffortIndex" => Array.IndexOf(_page.EffortLevels.ToArray(), _page.SelectedEffort),
                "Groups" => _page.Containers.Select(item => item.Name).ToArray(),
                "HasGroups" => _page.HasAnyContainers,
                "GroupIndex" => _page.SelectedContainer == null ? -1 : _page.Containers.IndexOf(_page.SelectedContainer),
                "Lessons" => _page.Lessons.Select(item => item.Name).ToArray(),
                "HasLessons" => _page.HasLessons,
                "LessonIndex" => _page.SelectedLesson == null ? -1 : _page.Lessons.IndexOf(_page.SelectedLesson),
                "Resolve" => _page.HasErrorsToResolve,
                _ => null
            };
            return value != null;
        }

        public bool TrySetValue(string path, object? value)
        {
            if (!_ready || IsSending || value is not int index || index < 0) return false;
            switch (path)
            {
                case "ModelIndex" when index < _page.Models.Count: _page.SelectedModel = _page.Models[index]; break;
                case "EffortIndex" when index < _page.EffortLevels.Count: _page.SelectedEffort = _page.EffortLevels[index]; break;
                case "GroupIndex" when index < _page.Containers.Count: _page.SelectedContainer = _page.Containers[index]; break;
                case "LessonIndex" when index < _page.Lessons.Count: _page.SelectedLesson = _page.Lessons[index]; break;
                default: return false;
            }
            return true;
        }

        public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsSending || !_ready) return;
            switch (command)
            {
                case "chat.new": _page.NewChat(); break;
                case "chat.resolve" when _page.HasErrorsToResolve: await _page.ResolveErrorsCommand.ExecuteAsync(); break;
                default: throw new InvalidOperationException("This conversation action is unavailable.");
            }
        }

        public object ActionIdentity => (_page.ConversationId, _page.SelectedModel, _page.IsSending);
        public string Draft { get => _page.Composer; set => _page.Composer = value; }
        public string Placeholder => _page.EmptyTitle;
        public bool IsSending => _page.IsSending;
        public bool IsSafetyLocked => RuntimeSafetyState.IsSafeMode;
        public bool HasAdd => !IsSending && TopLevel.GetTopLevel(_page)?.StorageProvider.CanOpen == true;
        public string AddAccessibleName => "Attach files";
        public string AddTooltip => "Attach files";
        public bool HasSettings => false;
        public bool HasQueueAction => false;
        public bool CanQueue => false;
        public bool CanSend => _ready && !IsSafetyLocked && _page.SendCommand.CanExecute(null);
        public bool IsEditing => false;
        public IReadOnlyList<ChatComposerChip> Chips => _page.Attachments.Select(item =>
            new ChatComposerChip($"attachment:{IdFor(item):D}", item.Name, false, "file")).ToArray();

        public ValueTask Send()
        {
            if (!CanSend) return ValueTask.CompletedTask;
            _page._bus.Fire("Chat.Composer.SendClick");
            return new(_page.SendCommand.ExecuteAsync());
        }
        public ValueTask Stop()
        {
            _page._bus.Fire("Chat.Composer.StopClick");
            _page.Stop();
            return ValueTask.CompletedTask;
        }
        public ValueTask Add()
        {
            if (!HasAdd) return ValueTask.CompletedTask;
            _page._bus.Fire("Chat.Composer.AttachClick");
            return new(_page.AttachFilesAsync());
        }
        public ValueTask RemoveChip(string id)
        {
            if (!IsSending && _page.Attachments.FirstOrDefault(item => $"attachment:{IdFor(item):D}" == id) is { } attachment)
                _page.RemoveAttachment(attachment);
            return ValueTask.CompletedTask;
        }
        public ValueTask FormatSelection(string command) { Editor.Format(command); return ValueTask.CompletedTask; }
        public ValueTask InsertEmoji(string emoji) { Editor.InsertEmoji(emoji); return ValueTask.CompletedTask; }
        public ValueTask OpenSettings() => Unavailable();
        public ValueTask CloseSettings() => ValueTask.CompletedTask;
        public ValueTask SetActionMode(string mode) => Unavailable();
        public ValueTask SetResponseMode(string mode) => Unavailable();
        public ValueTask InvokeChip(string id) => Unavailable();
        public ValueTask CancelEdit() => Unavailable();
        private static ValueTask Unavailable() => ValueTask.FromException(new InvalidOperationException("This conversation action is unavailable."));
    }

    private const string ConversationMarkup = """
        <Cui id="spaces.chat.compatibility" version="1">
          <Page id="classic-conversation" AccessibleName="Conversation">
            <Container Type="Grid" RowSizes="Auto 1fr Auto Auto" CellGap="10" Padding="16 12" Background="{Resource CuiPageCanvasBrush}">
              <Container Type="Vertical Stack" CellGap="8" IsEnabled="{Binding Idle}">
                <Text Text="{Binding Title}" FontRole="SectionTitle" FontSize="20" TextTrimming="CharacterEllipsis" />
                <Container Type="Wrap" CellGap="8">
                  <Button Content="{Binding New}" Action="chat.new" />
                  <Input Type="Select" AccessibleName="Model" Width="190" IsVisible="{Binding HasModels}"
                         ItemsSource="{Binding Models}" SelectedIndex="{Binding ModelIndex, mode=TwoWay, type=int}" />
                  <Input Type="Select" AccessibleName="Reasoning" Width="126" IsVisible="{Binding HasModels}"
                         ItemsSource="{Binding Effort}" SelectedIndex="{Binding EffortIndex, mode=TwoWay, type=int}" />
                  <Input Type="Select" AccessibleName="Group or subject" Width="175" IsVisible="{Binding HasGroups}"
                         ItemsSource="{Binding Groups}" SelectedIndex="{Binding GroupIndex, mode=TwoWay, type=int}" />
                  <Input Type="Select" AccessibleName="Lesson" Width="175" IsVisible="{Binding HasLessons}"
                         ItemsSource="{Binding Lessons}" SelectedIndex="{Binding LessonIndex, mode=TwoWay, type=int}" />
                  <Button Content="Resolve problems" IsVisible="{Binding Resolve}" Action="chat.resolve" />
                </Container>
              </Container>
              <Container Type="Overlay" Row="1" id="classic-transcript" />
              <Text Row="2" Text="{Binding Status}" TextWrapping="Wrap" Foreground="{Resource CuiTextSoftBrush}" />
              <Container Type="Overlay" Row="3" id="classic-composer" />
            </Container>
          </Page>
        </Cui>
        """;
}
