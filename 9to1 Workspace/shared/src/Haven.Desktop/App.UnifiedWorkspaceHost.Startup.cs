#if !ANDROID
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Views.Pages.Home;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private CuiViewModel? _startupPresentation;
        private UnifiedWindowControls? _startupCaption;
        private Control? _startupRoot;

        // The opening state is part of the same authored Haven window. Window actions
        // remain real; app routes are mounted only after their original owners are ready.
        private const string StartupHarnessMarkup = """
            <Cui>
              <Theme Name="user_preference">
                <Page id="HavenStartupHarness" AccessibleName="9to1 workspace" OwnsBackdrop="True">
                  <Container Type="Grid" RowSizes="52 52 1fr" Background="{Resource CuiWorkspaceBrush}">
                    <Container id="HavenStartupTitlebar" Type="Grid" ColumnSizes="Auto 1fr Auto" Padding="14 6 8 6" Background="{Resource CuiChromeMaterial}">
                      <Container Type="Horizontal Stack" CellGap="10" VerticalAlignment="Center" IsHitTestVisible="False">
                        <Image Source="avares://HavenOS.Apps.Browse.NativeUI/Assets/9to1-logo.png" Width="24" Height="24" />
                        <Text Text="9to1" FontSize="14" FontWeight="750" Foreground="{Resource CuiTextBrush}" />
                      </Container>
                      <Container Type="Horizontal Stack" Column="2" CellGap="0" VerticalAlignment="Center">
                        <Button id="HavenStartupMinimize" action="startup-minimize" AccessibleName="Minimize window" Width="36" Height="36" MinHeight="36" MinWidth="36" Padding="4" BorderWidth="0" Background="Transparent" CornerRadius="6">−</Button>
                        <Button id="HavenStartupMaximize" action="startup-maximize" AccessibleName="Maximize or restore window" Width="36" Height="36" MinHeight="36" MinWidth="36" Padding="4" BorderWidth="0" Background="Transparent" CornerRadius="6">□</Button>
                        <Button id="HavenStartupClose" action="startup-close" AccessibleName="Close window" Width="36" Height="36" MinHeight="36" MinWidth="36" Padding="4" BorderWidth="0" Background="Transparent" CornerRadius="6">×</Button>
                      </Container>
                    </Container>
                    <Container Type="Grid" Row="1" ColumnSizes="1fr" Padding="16 8" Background="{Resource CuiChromeMaterial}">
                      <Container Type="Overlay" Height="36" Background="{Resource CuiInputSurfaceBrush}" CornerRadius="18" Padding="14 6">
                        <Text Text="Restoring your workspace" FontSize="12" FontWeight="600" Foreground="{Resource CuiTextSoftBrush}" />
                      </Container>
                    </Container>
                    <Container Type="Vertical Stack" Row="2" CellGap="12" MaxWidth="480" Margin="32" HorizontalAlignment="Center" VerticalAlignment="Center">
                      <Text Text="Opening your workspace" FontSize="24" FontWeight="750" Foreground="{Resource CuiTextBrush}" />
                      <Text id="HavenStartupPhase" Text="{Binding Status}" FontSize="14" FontWeight="600" TextWrapping="Wrap" Foreground="{Resource CuiTextSoftBrush}" />
                    </Container>
                  </Container>
                </Page>
              </Theme>
            </Cui>
            """;

        private void ShowStartupLoading()
        {
            Dispatcher.UIThread.VerifyAccess();
            if (Content is not null) return;
            var application = Avalonia.Application.Current;
            if (application is not null && !application.Resources.TryGetResource("CuiBackgroundBrush", application.ActualThemeVariant, out _))
                CuiNativeHost.InitialisePrimitiveTheme(application, "Home", CakeOS.Cui.Themes.CuiAppearance.Dark);
            var model = _startupPresentation = new CuiViewModel();
            model.Set("Status", "Preparing your saved workspace…");
            var caption = _startupCaption ??= new UnifiedWindowControls(this);
            model.On("startup-minimize", _ => caption.Minimize());
            model.On("startup-maximize", _ => caption.ToggleMaximize());
            model.On("startup-close", _ => caption.RequestClose());
            var registry = new CuiControlRegistry();
            registry.RegisterImageSourceResolver((source, _) =>
                source == HavenTabLogo && HomeAppBrandingIcons.PackagedBitmap.TryResolve(source, out var logo) ? logo : null);
            var loader = new CuiControlLoader(registry);
            loader.SetBindingContext(model);
            loader.SetActionDispatcher(model);
            var (root, diagnostics) = loader.LoadMarkup(StartupHarnessMarkup, "StartupHarness.cui");
            if (root is null || diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            {
                loader.Dispose();
                throw new InvalidDataException("The Haven opening state could not be displayed: " + string.Join("; ", diagnostics));
            }
            loader.WireBindings(root);
            _startupLoadingLoader = loader;
            _startupRoot = root;
            root.AttachedToVisualTree += OnStartupHarnessAttached;
            root.AddHandler(PointerPressedEvent, OnStartupHarnessPointer, Avalonia.Interactivity.RoutingStrategies.Bubble);
            Content = root;
        }

        private void OnStartupHarnessAttached(object? sender, VisualTreeAttachmentEventArgs args)
        {
            if (ReferenceEquals(sender, _startupRoot) && ReferenceEquals(args.RootVisual, _actualWindow))
                _startupCaption?.SetCaptionReady(true);
        }

        private void OnStartupHarnessPointer(object? sender, PointerPressedEventArgs args)
        {
            if (args.Handled || args.Source is not Control source || _startupRoot is not { } root) return;
            var path = source.GetSelfAndVisualAncestors().OfType<Control>().TakeWhile(item => !ReferenceEquals(item, root)).ToArray();
            if (!path.Any(item => AutomationProperties.GetAutomationId(item) == "HavenStartupTitlebar") || path.Any(item => item is Button)) return;
            if (!args.GetCurrentPoint(root).Properties.IsLeftButtonPressed) return;
            if (args.ClickCount == 2) _startupCaption?.ToggleMaximize();
            else _startupCaption?.BeginMoveDrag(args);
            args.Handled = true;
        }

        internal void PublishStartupStage(string message)
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_closed || _startupRetirement || _startupLoadingLoader is null) return;
            _startupPresentation?.Set("Status", message);
        }

        private void ReleaseStartupHarness(bool restoreWindowCaption = false)
        {
            if (_startupRoot is { } root)
            {
                root.AttachedToVisualTree -= OnStartupHarnessAttached;
                root.RemoveHandler(PointerPressedEvent, OnStartupHarnessPointer);
            }
            _startupRoot = null;
            _startupPresentation = null;
            _startupLoadingLoader?.Dispose();
            _startupLoadingLoader = null;
            if (restoreWindowCaption) _startupCaption?.SetCaptionReady(false);
        }
    }
}
#endif
