#if !ANDROID
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private readonly SemaphoreSlim _saveReviewGate = new(1, 1);

        private sealed class SaveDecision : ICuiActionDispatcher
        {
            public readonly TaskCompletionSource<bool> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default)
            {
                Answer.TrySetResult(command == "save" && !token.IsCancellationRequested);
                return ValueTask.CompletedTask;
            }
        }

        private async Task<bool> ReviewUnsavedAsync(string title, bool failed, CancellationToken token)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var life = CancellationTokenSource.CreateLinkedTokenSource(token, _windowLifetime, _appLifetime);
            await _saveReviewGate.WaitAsync(life.Token);
            try
            {
                if (!IsCurrent || _homeTheme == null || Content is not Control root ||
                    FindNamedContainer(root, SharedSceneHostId) is not { } frame ||
                    _shellBindings is { HasOpenPanel: true }) return false;
                var decision = new SaveDecision();
                var bindings = new CuiViewModel();
                bindings.Set("Question", failed ? "Your changes are still open" : "Save changes before closing?");
                bindings.Set("Document", title);
                bindings.Set("CanSave", !failed);
                bindings.Set("Advice", failed ? "Check the document and try saving again." :
                    "Keep editing to return without closing this tab.");
                using var loader = new CuiControlLoader(new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true });
                loader.SetThemePreferenceContext(_homeTheme.Context);
                loader.SetBindingContext(bindings);
                loader.SetActionDispatcher(decision);
                var dialog = new CuiRichParser().Parse("""
                    <Cui>
                      <Actions>
                        <Action name="save" command="save" />
                        <Action name="stay" command="stay" />
                      </Actions>
                      <Theme Name="user_preference">
                        <Container Type="Overlay" Background="#55000000" HorizontalAlignment="Stretch" VerticalAlignment="Stretch">
                          <Container Type="Vertical Stack" VerticalAlignment="Center" HorizontalAlignment="Center"
                              MaxWidth="420" Margin="16" Padding="22" CellGap="12" CornerRadius="22"
                              Background="{Resource CuiPanelBrush}" BorderWidth="1" BorderColor="{Resource CuiLineBrush}">
                            <Text Text="{Binding Question}" FontWeight="750" FontSize="19" TextWrapping="Wrap" />
                            <Text Text="{Binding Document}" FontWeight="600" FontSize="14" TextTrimming="CharacterEllipsis" />
                            <Text Text="{Binding Advice}" FontSize="13" TextWrapping="Wrap" />
                            <Container Type="Wrap" CellGap="8" HorizontalAlignment="Right">
                              <Button id="stay-open" Action="stay" Content="Keep editing" CornerRadius="18" Padding="15 8" />
                              <Button Action="save" Content="Save and close" AccentRole="Primary" CornerRadius="18" Padding="15 8" IsVisible="{Binding CanSave}" />
                            </Container>
                          </Container>
                        </Container>
                      </Theme>
                    </Cui>
                    """, "SaveBeforeClose.cui");
                var loaded = loader.TryLoad(dialog);
                if (loaded.Root is not { } view) return false;
                loader.WireBindings(view);
                void Cancel(object? sender, KeyEventArgs e)
                {
                    if (e.Key != Key.Escape) return;
                    e.Handled = true;
                    decision.Answer.TrySetResult(false);
                }
                var prior = _actualWindow.FocusManager?.GetFocusedElement();
                frame.AddChild(view);
                _actualWindow.AddHandler(KeyDownEvent, Cancel, RoutingStrategies.Tunnel);
                using var registration = life.Token.Register(() => decision.Answer.TrySetResult(false));
                try
                {
                    view.Focusable = true;
                    view.Focus();
                    var save = await decision.Answer.Task;
                    await loader.WhenActionsIdleAsync();
                    return !failed && save && !life.IsCancellationRequested;
                }
                finally
                {
                    _actualWindow.RemoveHandler(KeyDownEvent, Cancel);
                    frame.RemoveChild(view);
                    if (prior is Control { IsEffectivelyVisible: true } control) control.Focus();
                }
            }
            finally { _saveReviewGate.Release(); }
        }
    }
}
#endif
