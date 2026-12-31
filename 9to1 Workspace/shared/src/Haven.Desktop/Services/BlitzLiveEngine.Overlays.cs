#if !ANDROID
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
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
            var requested = action switch
            {
                "blitz.stop" => "blitz.takeover",
                "blitz.toggle" when !_busy => session.Paused ? "blitz.resume" : "blitz.pause",
                _ => null
            };
            if (requested is null || _current != session) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_current == session) ControlSession(session.Id, requested);
            });
        });
        _bannerBinding.SetControls(session.Paused, !_busy);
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
            point.Answer == null ? null : SensitiveTextRedactor.Redact(point.Answer, 4000),
            point.Drawing == null ? null : DrawMark(session.Surface, point.Drawing));
        var markup = point.Drawing != null ? Markup : point.Answer == null ? Feedback : AnswerCard;
        var annotation = await MountAsync(session, target, markup, note, point.At, token);
        ClearAnnotation();
        _annotation = annotation;
    }

    private IImage DrawMark(Control surface, Command.Mark mark)
    {
        IBrush? Brush(string key) => _banner?.Brush(key) ??
            (surface.TryFindResource(key, out var resource) ? resource as IBrush : null);
        if (Brush("CuiAccentBrush") is not { } ink || Brush("CuiPanelBrush") is not { } outline)
            throw new InvalidOperationException("The annotation colours are unavailable on this surface.");
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            void Paint(Pen pen)
            {
                var a = mark.Start;
                var b = mark.End;
                switch (mark.Shape)
                {
                    case Command.Shape.Circle:
                        context.DrawEllipse(null, pen, a, mark.Radius, mark.Radius);
                        break;
                    case Command.Shape.Highlight:
                        context.DrawRectangle(null, pen, new Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                            Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)), 4, 4);
                        break;
                    case Command.Shape.Arrow:
                        var dx = b.X - a.X;
                        var dy = b.Y - a.Y;
                        var length = Math.Sqrt(dx * dx + dy * dy);
                        var scale = Math.Min(16, length * 0.45) / length;
                        var tail = new Point(b.X - dx * scale, b.Y - dy * scale);
                        var offset = new Vector(dy * scale * 0.5, -dx * scale * 0.5);
                        context.DrawLine(pen, a, b);
                        context.DrawLine(pen, tail + offset, b);
                        context.DrawLine(pen, tail - offset, b);
                        break;
                }
            }
            Paint(new Pen(outline, 6));
            Paint(new Pen(ink, 3));
        }
        return new DrawingImage(drawing) { Viewbox = new Rect(surface.Bounds.Size) };
    }

    private async Task<Overlay> MountAsync(Session session, string target, string markup, Binding binding,
        Point? at, CancellationToken token)
    {
        var surface = session.Surface;
        var layer = AdornerLayer.GetAdornerLayer(surface) ?? throw new InvalidOperationException("No overlay layer.");
        var host = new CuiSceneHost
        {
            IsHitTestVisible = binding.Interactive,
            // Even an explicitly positioned teaching card cannot cover Stop.
            ZIndex = markup == Banner ? 2 : markup == Ask ? 1 : 0,
            HorizontalAlignment = at is null ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = markup == Ask ? VerticalAlignment.Center : VerticalAlignment.Top,
            MaxWidth = Math.Min(360, Math.Max(1, surface.Bounds.Width - 16)),
            MaxHeight = Math.Max(1, surface.Bounds.Height - 16),
            Margin = markup == Banner && surface is (NewChatPage or ChatSpacePage)
                ? new Thickness(8, 58, 8, 8)
                : markup == Feedback || markup == AnswerCard
                    ? new Thickness(8, (_banner?.Bottom ?? 56) + 8, 8, 8) : new Thickness(8)
        };
        if (markup == Markup)
        {
            host.HorizontalAlignment = HorizontalAlignment.Stretch;
            host.VerticalAlignment = VerticalAlignment.Stretch;
            host.MaxWidth = host.MaxHeight = double.PositiveInfinity;
            host.Margin = default;
            host.ClipToBounds = true;
        }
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
        internal double Bottom => host.Margin.Top + Math.Max(46, host.Bounds.Height);
        internal IBrush? Brush(string key) => host.TryFindResource(key, out var resource) ? resource as IBrush : null;

        public void Dispose()
        {
            layer.Children.Remove(host);
            AdornerLayer.SetAdornedElement(host, null);
            host.Dispose();
        }
    }

    private sealed class Binding(string text, Action<string>? onAction, string? hint = null, string? answer = null, IImage? image = null)
        : ICuiBindingContext, ICuiActionDispatcher, INotifyPropertyChanged
    {
        private bool _hintVisible, _answerVisible, _paused, _canToggle;

        internal void SetControls(bool? paused, bool available)
        {
            _paused = paused == true;
            _canToggle = available && paused.HasValue;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToggleLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("CanToggle"));
        }

        private string ToggleLabel => _paused ? "Resume" : "Pause";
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
                "ToggleLabel" => ToggleLabel,
                "CanToggle" => _canToggle,
                "Mark" => image,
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
          <Actions>
            <Action name="Toggle" command="blitz.toggle" />
            <Action name="Stop" command="blitz.stop" />
          </Actions>
          <Page id="blitz-status" AccessibleName="Active Blitz session">
            <Container Type="Wrap" Background="{Resource CuiPanelBrush}" Padding="10 6" CornerRadius="12" CellGap="8">
              <Text Text="{Binding Feedback}" VerticalAlignment="Center" FontWeight="650" />
              <Button Content="{Binding ToggleLabel}" action="Toggle" Interactive="{Binding CanToggle}" MinHeight="34" Padding="10 4" />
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

    private const string Markup = """
        <Cui id="blitz.drawing" version="1">
          <Page id="blitz-drawing-root" AccessibleName="Temporary Blitz annotation" OwnsBackdrop="False">
            <Image Source="{Binding Mark}" Stretch="Fill" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" />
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
