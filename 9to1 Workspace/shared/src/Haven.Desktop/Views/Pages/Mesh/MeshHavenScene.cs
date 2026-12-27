using Avalonia.Threading;
using Haven.Desktop.ViewModels;
using Haven.UI;
using Haven.UI.Components;
using Container = Haven.UI.Components.Container;
using HavenButton = Haven.UI.Components.Button;
using HavenIcon = Haven.UI.Components.Icon;
using HavenText = Haven.UI.Components.Text;

namespace Haven.Desktop.Views.Pages.Mesh;

/// <summary>Native Mesh surface: pair and manage trusted devices, then share with them naturally.</summary>
internal sealed partial class MeshHavenScene : IDisposable
{
    private readonly MeshPageViewModel _viewModel;
    private bool _disposed;
    private readonly Func<Func<CancellationToken, Task>, Task>? _runOriginal;

    public MeshHavenScene(MeshPageViewModel viewModel, Func<Func<CancellationToken, Task>, Task>? runOriginal = null)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _runOriginal = runOriginal;
        _viewModel.PresentationChanged += OnViewModelPresentationChanged;
        Root = new Page { Name = "Mesh.Root", Layout = HavenLayout.Grid, Columns = "1fr", Rows = "auto auto 1fr" };
        Set(Root, HavenProperties.Padding, HavenThickness.Parse("22px 32px 30px 32px"));
        Set(Root, HavenProperties.Gap, HavenLength.Px(12));
        Set(Root, HavenProperties.Background, "Transparent");

        var header = new Container { Name = "Mesh.Header", Layout = HavenLayout.Grid, Columns = "1fr Auto Auto", Rows = "auto" };
        Set(header, HavenProperties.Gap, HavenLength.Px(12));
        Set(header, HavenProperties.Width, HavenLength.Percent(100));
        Set(header, HavenProperties.MaxWidth, HavenLength.Px(1120));
        Set(header, HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        var titleStack = new Container { Layout = HavenLayout.Vertical };
        titleStack.Add(Caption("YOUR DEVICES"));
        Set(titleStack, HavenProperties.Gap, HavenLength.Px(2));
        var title = Heading("Mesh & devices", TextLevel.H1);
        title.Name = "Mesh.Title";
        titleStack.Add(title);
        var subtitle = Caption("Continue work across your authorised devices.");
        Set(subtitle, HavenProperties.FontSize, 12.5d);
        titleStack.Add(subtitle);
        header.Add(titleStack);
        RefreshButton = IconButton("Mesh.Refresh", "refresh", "Refresh Mesh");
        var pair = Button("Mesh.Pairing.Toggle", "Pair device", ButtonVariant.Primary, "plus");
        Set(pair, HavenProperties.Column, 2);
        Set(pair, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        pair.Invoked += (_, _) =>
        {
            _pairing = !_pairing;
            _details = null;
            _pendingRevokeDeviceId = null;
            pair.Content = _pairing ? "Close" : "Pair device";
            pair.IconKey = _pairing ? "close" : "plus";
            pair.Accessibility.AccessibleName = _pairing ? "Close pairing" : "Pair device";
            Render();
        };
        header.Add(pair);
        RefreshButton.Accessibility.AccessibleName = "Refresh Mesh";
        Set(RefreshButton, HavenProperties.Column, 1);
        Set(RefreshButton, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        RefreshButton.Invoked += async (_, _) => await RunAndRenderAsync(token => _viewModel.RefreshAsync(token));
        header.Add(RefreshButton);
        Root.Add(header);

        StatusText = Caption(_viewModel.Status);
        StatusText.Name = "Mesh.Status";
        StatusText.Accessibility.AccessibleName = "Mesh status";
        Set(StatusText, HavenProperties.Row, 1);
        Set(StatusText, HavenProperties.Width, HavenLength.Percent(100));
        Set(StatusText, HavenProperties.MaxWidth, HavenLength.Px(1120));
        Set(StatusText, HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        Root.Add(StatusText);

        ContentPanel = new Container { Name = "Mesh.Content", Layout = HavenLayout.Vertical };
        Set(ContentPanel, HavenProperties.Row, 2);
        Set(ContentPanel, HavenProperties.Width, HavenLength.Percent(100));
        Set(ContentPanel, HavenProperties.Height, HavenLength.Percent(100));
        Set(ContentPanel, HavenProperties.MaxWidth, HavenLength.Px(1120));
        Set(ContentPanel, HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        Set(ContentPanel, HavenProperties.Gap, HavenLength.Px(14));
        Set(ContentPanel, HavenProperties.Overflow, HavenOverflow.Scroll);
        Set(ContentPanel, HavenProperties.Padding, HavenThickness.Parse("0px 2px 12px 2px"));
        Root.Add(ContentPanel);
        Render();
    }

    public Page Root { get; }
    internal Container ContentPanel { get; }
    internal HavenText StatusText { get; }
    internal HavenButton RefreshButton { get; }

    internal async Task InitialiseAsync()
    {
        await RunAndRenderAsync(token => _viewModel.InitialiseAsync(token));
    }

    private void Render()
    {
        StatusText.Content = _viewModel.Status;
        Set(StatusText, HavenProperties.Visibility, _viewModel.HasError || !_viewModel.ShowingSummary
            ? HavenVisibility.Visible : HavenVisibility.Collapsed);
        Set(StatusText, HavenProperties.Foreground, _viewModel.HasError ? "Danger" : "TextSecondary");
        foreach (var child in ContentPanel.Children.ToArray()) ContentPanel.Remove(child);
        if (_viewModel.HasError) BuildErrorCard(ContentPanel);
        if (_viewModel.HasError && !_viewModel.HasLocalDevice)
            ContentPanel.Add(Muted("Pairing and trusted devices will appear here after Mesh starts successfully."));
        else BuildDevicesContent(ContentPanel);
    }

    private void BuildErrorCard(Container parent)
    {
        var card = Card("Mesh.Error");
        Set(card, HavenProperties.BorderColor, "Danger");
        var header = Row();
        header.Add(IconTile("warning", 32, "Danger", "TextOnDanger"));
        var copy = new Container { Layout = HavenLayout.Vertical };
        Set(copy, HavenProperties.Column, 1);
        Set(copy, HavenProperties.Gap, HavenLength.Px(3));
        copy.Add(Heading("Mesh needs attention", TextLevel.H3));
        copy.Add(Muted(string.IsNullOrWhiteSpace(_viewModel.ErrorMessage) ? "The last Mesh action did not complete." : _viewModel.ErrorMessage));
        header.Add(copy);
        card.Add(header);
        card.Add(Muted(_viewModel.HasLocalDevice
            ? "Existing device status remains available below. Retry to refresh the latest state."
            : "No Mesh state has loaded yet. Retry to start Mesh and load this device."));
        var retry = Button("Mesh.Error.Retry", "Try again", ButtonVariant.Primary, "refresh");
        retry.Accessibility.AccessibleName = "Try starting or refreshing Mesh again";
        retry.Invoked += async (_, _) => await RunAndRenderAsync(token => _viewModel.RetryAsync(token));
        card.Add(ActionRow("Mesh.Error.Actions", retry));
        parent.Add(card);
    }

    private void OnViewModelPresentationChanged()
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) Render();
        else Dispatcher.UIThread.Post(() => { if (!_disposed) Render(); });
    }

    private async Task RunAndRenderAsync(Func<CancellationToken, Task> operation)
    {
        if (_disposed) return;
        async Task Run(CancellationToken token)
        {
            try { await operation(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                if (!_disposed) _viewModel.SetStatus("Mesh action failed: " + ex.Message, isError: true);
            }
            finally { if (!_disposed) Render(); }
        }
        try
        {
            if (_runOriginal is { } run) await run(Run);
            else await Run(CancellationToken.None); // Direct scene fixtures have no native owner.
        }
        catch { /* Native page owner retains canceled or refused original work. */ }
    }

    internal static Container Card(string name)
    {
        var card = new Container { Name = name, Layout = HavenLayout.Vertical };
        Set(card, HavenProperties.Width, HavenLength.Percent(100));
        Set(card, HavenProperties.Background, "SurfaceRaised");
        Set(card, HavenProperties.BorderColor, "Border");
        Set(card, HavenProperties.BorderWidth, HavenLength.Px(0));
        Set(card, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(20)));
        Set(card, HavenProperties.Padding, HavenThickness.Parse("22px 22px"));
        Set(card, HavenProperties.Gap, HavenLength.Px(8));
        return card;
    }

    internal static Container Row(string columns = "Auto 1fr")
    {
        var row = new Container { Layout = HavenLayout.Grid, Columns = columns, Rows = "auto" };
        Set(row, HavenProperties.Gap, HavenLength.Px(8));
        return row;
    }

    internal static HavenText Heading(string content, TextLevel level = TextLevel.H3)
    {
        var text = new HavenText(content) { Level = level };
        var (size, weight) = level switch
        {
            TextLevel.H1 => (30d, 800),
            TextLevel.H2 => (16d, 700),
            TextLevel.H3 => (14d, 700),
            TextLevel.H4 => (12.5d, 650),
            _ => (12.5d, 600)
        };
        Set(text, HavenProperties.FontSize, size);
        Set(text, HavenProperties.FontWeight, weight);
        return text;
    }

    internal static HavenText Muted(string content)
    {
        var text = new HavenText(content) { Level = TextLevel.Paragraph };
        Set(text, HavenProperties.FontSize, 12.5d);
        Set(text, HavenProperties.FontWeight, 500);
        Set(text, HavenProperties.Foreground, "TextSecondary");
        return text;
    }

    internal static HavenText Caption(string content)
    {
        var text = new HavenText(content) { Level = TextLevel.Caption };
        Set(text, HavenProperties.FontSize, 11.5d);
        Set(text, HavenProperties.FontWeight, 550);
        Set(text, HavenProperties.Foreground, "TextSecondary");
        return text;
    }

    internal static Input InputField(string name, string placeholder, bool multiline = false)
    {
        var input = new Input { Name = name, Placeholder = placeholder, SubmitOnEnter = !multiline, Multiline = multiline };
        input.Accessibility.AccessibleName = placeholder;
        Set(input, HavenProperties.Width, HavenLength.Percent(100));
        Set(input, HavenProperties.MinHeight, HavenLength.Px(multiline ? 64 : 32));
        Set(input, HavenProperties.FontSize, 12.5d);
        Set(input, HavenProperties.Padding, HavenThickness.Parse("9px 10px"));
        Set(input, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8)));
        if (multiline)
        {
            Set(input, HavenProperties.MinHeight, HavenLength.Px(64));
            Set(input, HavenProperties.MaxHeight, HavenLength.Px(112));
        }
        return input;
    }

    internal static HavenButton Button(string name, string content, ButtonVariant variant, string iconKey = "")
    {
        var button = new HavenButton { Name = name, Content = content, Variant = variant, IconKey = iconKey };
        button.Accessibility.AccessibleName = string.IsNullOrWhiteSpace(content) ? iconKey : content;
        Set(button, HavenProperties.MinHeight, HavenLength.Px(30));
        Set(button, HavenProperties.Padding, HavenThickness.Parse(string.IsNullOrWhiteSpace(content) ? "6px" : "9px 16px"));
        Set(button, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(19)));
        Set(button, HavenProperties.FontSize, 12d);
        Set(button, HavenProperties.FontWeight, 650);
        return button;
    }

    internal static HavenButton IconButton(string name, string iconKey, string accessibleName, ButtonVariant variant = ButtonVariant.Ghost)
    {
        var button = Button(name, string.Empty, variant, iconKey);
        button.Accessibility.AccessibleName = accessibleName;
        Set(button, HavenProperties.Width, HavenLength.Px(30));
        Set(button, HavenProperties.Height, HavenLength.Px(30));
        Set(button, HavenProperties.MinWidth, HavenLength.Px(0));
        Set(button, HavenProperties.Padding, HavenThickness.Parse("6px"));
        Set(button, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(9)));
        return button;
    }

    internal static Container IconTile(string iconKey, double size, string background, string foreground)
    {
        var tile = new Container { Layout = HavenLayout.Overlay };
        Set(tile, HavenProperties.Width, HavenLength.Px(size));
        Set(tile, HavenProperties.Height, HavenLength.Px(size));
        Set(tile, HavenProperties.Background, background);
        Set(tile, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(Math.Round(size / 3d))));
        Set(tile, HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        Set(tile, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        var icon = new HavenIcon { Key = iconKey };
        Set(icon, HavenProperties.Width, HavenLength.Px(Math.Round(size * .5d)));
        Set(icon, HavenProperties.Height, HavenLength.Px(Math.Round(size * .5d)));
        Set(icon, HavenProperties.Foreground, foreground);
        Set(icon, HavenProperties.HorizontalAlignment, HavenHorizontalAlignment.Center);
        Set(icon, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        tile.Add(icon);
        return tile;
    }

    internal static Container Pill(string text, string iconKey, string foreground)
    {
        var pill = new Container { Layout = HavenLayout.Horizontal };
        Set(pill, HavenProperties.Gap, HavenLength.Px(5));
        Set(pill, HavenProperties.Padding, HavenThickness.Parse("7px 5px"));
        Set(pill, HavenProperties.Background, "Surface");
        Set(pill, HavenProperties.BorderColor, "Border");
        Set(pill, HavenProperties.BorderWidth, HavenLength.Px(1));
        Set(pill, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(14)));
        Set(pill, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        var icon = new HavenIcon { Key = iconKey };
        Set(icon, HavenProperties.Width, HavenLength.Px(12));
        Set(icon, HavenProperties.Height, HavenLength.Px(12));
        Set(icon, HavenProperties.Foreground, foreground);
        Set(icon, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        pill.Add(icon);
        var label = new HavenText(text) { Level = TextLevel.Caption };
        Set(label, HavenProperties.FontSize, 11d);
        Set(label, HavenProperties.FontWeight, 650);
        Set(label, HavenProperties.Foreground, foreground);
        Set(label, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        pill.Add(label);
        return pill;
    }

    internal static Container Chip(string text)
    {
        var chip = new Container { Layout = HavenLayout.Horizontal };
        Set(chip, HavenProperties.Padding, HavenThickness.Parse("7px 5px"));
        Set(chip, HavenProperties.Background, "Surface");
        Set(chip, HavenProperties.BorderColor, "Border");
        Set(chip, HavenProperties.BorderWidth, HavenLength.Px(1));
        Set(chip, HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(8)));
        var label = new HavenText(text) { Level = TextLevel.Caption };
        Set(label, HavenProperties.FontSize, 11d);
        Set(label, HavenProperties.FontWeight, 600);
        Set(label, HavenProperties.Foreground, "TextSecondary");
        chip.Add(label);
        return chip;
    }

    internal static Container SectionHeader(string iconKey, string title, string trailing)
    {
        var row = new Container { Layout = HavenLayout.Grid, Columns = "Auto 1fr Auto", Rows = "auto" };
        Set(row, HavenProperties.Gap, HavenLength.Px(8));
        row.Add(IconTile(iconKey, 26, "Surface", "AccentSecondary"));
        var heading = Heading(title, TextLevel.H2);
        Set(heading, HavenProperties.Column, 1);
        Set(heading, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        row.Add(heading);
        var caption = Caption(trailing);
        Set(caption, HavenProperties.Column, 2);
        Set(caption, HavenProperties.VerticalAlignment, HavenVerticalAlignment.Center);
        row.Add(caption);
        return row;
    }

    internal static Container ActionRow(string name, params HavenButton[] buttons)
    {
        var row = new Container { Name = name, Layout = HavenLayout.Wrap };
        Set(row, HavenProperties.Gap, HavenLength.Px(6));
        foreach (var button in buttons) row.Add(button);
        return row;
    }

    internal static void Set<T>(HavenElement element, HavenProperty<T> property, T value) => element.SetValue(property, value);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _viewModel.PresentationChanged -= OnViewModelPresentationChanged;
        _viewModel.Dispose();
        foreach (var child in Root.Children.ToArray()) Root.Remove(child);
    }
}
