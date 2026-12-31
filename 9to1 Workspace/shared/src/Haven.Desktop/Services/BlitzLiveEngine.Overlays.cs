#if !ANDROID
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Desktop.Views.Pages.Chat;
using Command = Haven.Desktop.Services.Freefall.Command;

namespace Haven.Desktop.Services;

internal sealed partial class BlitzLiveEngine
{
    private Overlay? _banner;
    private Overlay? _annotation;

    private void ClearAnnotation()
    {
        _annotation?.Dispose();
        _annotation = null;
    }

    private async Task ShowBannerAsync(Session session, CancellationToken token)
    {
        _bannerBinding = new(BannerTitle(session), action =>
        {
            if (action == "blitz.stop" && _current == session) Dispatcher.UIThread.Post(() =>
            {
                if (_current == session) ControlSession(session.Id, "blitz.takeover");
            });
        });
        _banner = await MountAsync(session, session.Target, Banner, _bannerBinding, null, token);
    }

    private async Task<bool> AskAsync(Session session, CancellationToken token)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var prompt = await MountAsync(session, session.Target, Ask,
            new("Allow one temporary Blitz annotation?", action => answer.TrySetResult(action == "blitz.allow")), null, token);
        return await answer.Task.WaitAsync(token);
    }

    private async Task ShowAnnotationAsync(Session session, string target, Command.PointAt point, CancellationToken token)
    {
        var note = new Binding(SensitiveTextRedactor.Redact(point.Label, 600), null,
            point.Hint == null ? null : SensitiveTextRedactor.Redact(point.Hint, 600),
            point.Answer == null ? null : SensitiveTextRedactor.Redact(point.Answer, 4000));
        var annotation = await MountAsync(session, target, point.Answer == null ? Feedback : AnswerCard, note, point.At, token);
        ClearAnnotation();
        _annotation = annotation;
    }

    private async Task<Overlay> MountAsync(Session session, string target, string markup, Binding binding,
        Point? at, CancellationToken token)
    {
        var surface = session.Surface;
        var layer = AdornerLayer.GetAdornerLayer(surface) ?? throw new InvalidOperationException("No overlay layer.");
        var host = new CuiSceneHost
        {
            IsHitTestVisible = binding.Interactive,
            HorizontalAlignment = at is null ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = markup == Ask ? VerticalAlignment.Center : VerticalAlignment.Top,
            MaxWidth = Math.Min(360, Math.Max(1, surface.Bounds.Width - 16)),
            MaxHeight = Math.Max(1, surface.Bounds.Height - 16),
            Margin = markup == Feedback || markup == AnswerCard ? new Thickness(8, 64, 8, 8) : new Thickness(8)
        };
        var overlay = new Overlay(layer, host);
        try
        {
            var scene = new CuiNativeScene("blitz.feedback", "Blitz", "Chat",
                new CuiRichParser().Parse(markup, "BlitzFeedback.cui"), binding, binding, ChatSpacePage.ImmediateReadinessInstance);
            var state = await host.ShowAsync(scene, token);
            if (state.State != CuiSceneAvailabilityState.Ready) throw new InvalidOperationException("Cannot display Blitz controls.");
            DemandFrame(session, target, token);
            if (at is Point position)
            {
                host.Margin = default;
                host.Measure(surface.Bounds.Size);
                host.Margin = new Thickness(
                    Math.Clamp(position.X, 0, Math.Max(0, surface.Bounds.Width - host.DesiredSize.Width)),
                    Math.Clamp(position.Y, 0, Math.Max(0, surface.Bounds.Height - host.DesiredSize.Height)), 0, 0);
            }
            AdornerLayer.SetAdornedElement(host, surface);
            layer.Children.Add(host);
            return overlay;
        }
        catch { overlay.Dispose(); throw; }
    }

    private sealed class Overlay(AdornerLayer layer, CuiSceneHost host) : IDisposable
    {
        public void Dispose()
        {
            layer.Children.Remove(host);
            AdornerLayer.SetAdornedElement(host, null);
            host.Dispose();
        }
    }

    private sealed class Binding(string text, Action<string>? onAction, string? hint = null, string? answer = null)
        : ICuiBindingContext, ICuiActionDispatcher, INotifyPropertyChanged
    {
        private bool _hintVisible, _answerVisible;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void SetTitle(string title)
        {
            text = title;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Feedback"));
        }
        internal bool Interactive => onAction is not null || answer != null;
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch
            {
                "Feedback" => text,
                "HasHint" => hint != null,
                "Hint" => _hintVisible ? hint ?? "" : "",
                "Answer" => _answerVisible ? answer ?? "" : "",
                "HintVisible" => _hintVisible,
                "AnswerVisible" => _answerVisible,
                "HintButton" => _hintVisible ? "Hide hint" : "Show hint",
                "AnswerButton" => _answerVisible ? "Hide answer" : "Show answer",
                _ => null
            };
            return value is not null;
        }

        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (command == "blitz.hint" && hint != null) _hintVisible = !_hintVisible;
            else if (command == "blitz.answer" && answer != null) _answerVisible = !_answerVisible;
            else { onAction?.Invoke(command); return ValueTask.CompletedTask; }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return ValueTask.CompletedTask;
        }
    }

    private const string Banner = """
        <Cui id="blitz.banner" version="1">
          <Actions><Action name="Stop" command="blitz.stop" /></Actions>
          <Page id="blitz-status" AccessibleName="Active Blitz session">
            <Container Type="Wrap" Background="{Resource CuiPanelBrush}" Padding="10 6" CornerRadius="12" CellGap="8">
              <Text Text="{Binding Feedback}" VerticalAlignment="Center" FontWeight="650" />
              <Button Content="Stop" action="Stop" MinHeight="34" Padding="10 4" />
            </Container>
          </Page>
        </Cui>
        """;

    private const string Ask = """
        <Cui id="blitz.ask" version="1">
          <Actions>
            <Action name="Allow" command="blitz.allow" />
            <Action name="Decline" command="blitz.decline" />
          </Actions>
          <Page id="blitz-annotation-review" AccessibleName="Temporary annotation request">
            <Container Type="Vertical Stack" Background="{Resource CuiPanelBrush}" Padding="14" CornerRadius="12" CellGap="10">
              <Text Text="{Binding Feedback}" FontWeight="650" TextWrapping="Wrap" />
              <Container Type="Wrap" CellGap="8">
                <Button Content="Decline" action="Decline" MinHeight="38" Padding="12 6" />
                <Button Content="Allow once" action="Allow" AccentRole="Primary" MinHeight="38" Padding="12 6" />
              </Container>
            </Container>
          </Page>
        </Cui>
        """;

    private const string AnswerCard = """
        <Cui id="blitz.answer" version="1">
          <Actions>
            <Action name="Hint" command="blitz.hint" />
            <Action name="Answer" command="blitz.answer" />
          </Actions>
          <Page id="blitz-answer-card" AccessibleName="Blitz practice">
            <Container Type="Vertical Stack" Background="{Resource CuiPanelBrush}" Padding="16" CornerRadius="14"
                       CellGap="10" VerticalScrolling="True" HorizontalScrolling="False" MaxHeight="360">
              <Text Text="Practice" FontWeight="650" />
              <Text Text="{Binding Feedback}" TextWrapping="Wrap" />
              <Container Type="Wrap" CellGap="8">
                <Button Content="{Binding HintButton}" IsVisible="{Binding HasHint}" action="Hint" MinHeight="36" />
                <Button Content="{Binding AnswerButton}" action="Answer" MinHeight="36" />
              </Container>
              <Text Text="{Binding Hint}" IsVisible="{Binding HintVisible}" TextWrapping="Wrap" />
              <Text Text="{Binding Answer}" IsVisible="{Binding AnswerVisible}" TextWrapping="Wrap" />
            </Container>
          </Page>
        </Cui>
        """;

    private const string Feedback = """
        <Cui id="blitz.feedback" version="1">
          <Page id="blitz-feedback-root" AccessibleName="Blitz feedback">
            <Container Type="Vertical Stack" Background="{Resource CuiPanelBrush}" Padding="14" CornerRadius="12" CellGap="4">
              <Text Text="Blitz" FontWeight="650" />
              <Text Text="{Binding Feedback}" TextWrapping="Wrap" />
            </Container>
          </Page>
        </Cui>
        """;
}
#endif
