using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using Haven.Desktop.Views.Pages.Chat;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Exercises the compiled link dialog and the actual shared input, including
/// input custody across popup focus, source changes and cancelled/invalid edits.</summary>
public sealed class ChatComposerLinkFormattingTests
{
    private readonly CancellationToken _token = TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData("Professional", 400, 600)]
    [InlineData("Glow", 960, 720)]
    public async Task Link_dialog_validates_then_edits_only_the_retained_selection(string theme, int width, int height)
    {
        await using var rig = await LinkRig.CreateAsync(theme, width, height, _token);
        var chip = Assert.Single(rig.Source.Chips);
        rig.View.Input.SetSelection(5, 14); // this page
        await rig.OpenAsync();
        Assert.Equal("this page", Find<TextBox>(rig.Panel, "link-dialog-text").Text);
        Assert.Equal("Read this page for details.", rig.Source.Draft);
        Assert.True(Find<TextBox>(rig.Panel, "link-dialog-address").IsFocused);
        Assert.Equal(5, rig.View.Input.SelectionStart);
        Assert.Equal(9, rig.View.Input.SelectionLength);
        var panel = rig.Panel;
        AssertReachable(panel, Find<Control>(panel, "link-dialog-close"));
        AssertReachable(panel, Find<Control>(panel, "link-dialog-apply"));
        var card = Find<Control>(panel, "link-dialog-card");
        Assert.InRange(card.Bounds.Width, 1, width - 23);
        Assert.InRange(card.Bounds.Height, 1, height - 23);
        Assert.True(card.TryFindResource("CuiEffectiveThemeName", out var actualTheme));
        Assert.Equal(theme, actualTheme);

        Find<TextBox>(panel, "link-dialog-address").Text = "javascript:alert(1)";
        await rig.ActivateAsync(Find<Button>(panel, "link-dialog-apply"));
        Assert.Same(panel, rig.Panel);
        Assert.True(Find<TextBlock>(panel, "link-dialog-error").IsEffectivelyVisible);
        Assert.Contains("http, https or mailto", Find<TextBlock>(panel, "link-dialog-error").Text);
        Assert.Equal("Read this page for details.", rig.Source.Draft);
        Assert.Equal(0, rig.Source.FormatCalls);
        Assert.Equal(0, rig.Source.SendCalls);
        await rig.CaptureAsync($"link-validation-{theme}-{width}");

        Find<TextBox>(panel, "link-dialog-text").Text = "project plan";
        Find<TextBox>(panel, "link-dialog-address").Text = "https://example.com/plan";
        await rig.ActivateAsync(Find<Button>(panel, "link-dialog-apply"));
        Assert.Null(rig.View.LinkFormattingPopup);
        Assert.Equal("Read [project plan](https://example.com/plan) for details.", rig.Source.Draft);
        Assert.Equal(rig.Source.Draft, rig.View.Input.Text);
        Assert.True(rig.View.Input.IsFocused);
        Assert.Equal(0, rig.View.Input.SelectionLength);
        Assert.Equal(rig.Source.Draft.IndexOf(" for details.", StringComparison.Ordinal), rig.View.Input.CaretIndex);
        Assert.Same(chip, Assert.Single(rig.Source.Chips));
        Assert.Equal(0, rig.Source.FormatCalls);
        Assert.Equal(0, rig.Source.SendCalls);
    }

    [AvaloniaFact]
    public async Task Existing_link_and_backwards_selection_edit_the_existing_link_without_nesting()
    {
        await using var rig = await LinkRig.CreateAsync("Professional", 720, 620, _token,
            "Before [old label](https://example.com/old) after.");
        var input = Find<TextBox>(rig.View, "composer-input");
        input.SelectionStart = 14; input.SelectionEnd = 9; // backwards range inside label
        await rig.OpenAsync();
        Assert.Equal("old label", Find<TextBox>(rig.Panel, "link-dialog-text").Text);
        Assert.Equal("https://example.com/old", Find<TextBox>(rig.Panel, "link-dialog-address").Text);
        Find<TextBox>(rig.Panel, "link-dialog-text").Text = "Write to us";
        Find<TextBox>(rig.Panel, "link-dialog-address").Text = "mailto:team@example.com";
        await rig.ActivateAsync(Find<Button>(rig.Panel, "link-dialog-apply"));
        Assert.Equal("Before [Write to us](mailto:team@example.com) after.", rig.Source.Draft);
        Assert.Equal(0, rig.Source.FormatCalls);
    }

    [AvaloniaFact]
    public async Task Escape_and_cancel_preserve_the_draft_selection_and_reference_objects()
    {
        await using var rig = await LinkRig.CreateAsync("Professional", 720, 620, _token);
        var chip = Assert.Single(rig.Source.Chips);
        rig.View.Input.SetSelection(5, 14);
        await rig.OpenAsync();
        Find<TextBox>(rig.Panel, "link-dialog-text").Text = "discard this";
        Find<TextBox>(rig.Panel, "link-dialog-address").Text = "https://example.com/discard";
        var top = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(rig.Panel));
        top.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        top.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await rig.SettleAsync();
        Assert.Null(rig.View.LinkFormattingPopup);
        Assert.Equal("Read this page for details.", rig.Source.Draft);
        Assert.Equal("this page", rig.View.Input.SelectedText);
        Assert.True(rig.View.Input.IsFocused);
        Assert.Same(chip, Assert.Single(rig.Source.Chips));
        await rig.OpenAsync();
        Assert.Equal("this page", Find<TextBox>(rig.Panel, "link-dialog-text").Text);
        Assert.Equal(string.Empty, Find<TextBox>(rig.Panel, "link-dialog-address").Text);
        await rig.ActivateAsync(Find<Button>(rig.Panel, "link-dialog-cancel"));
        Assert.Null(rig.View.LinkFormattingPopup);
        Assert.Equal("this page", rig.View.Input.SelectedText);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changed_draft_or_conversation_cannot_receive_a_stale_dialog_edit(bool changeConversation)
    {
        await using var rig = await LinkRig.CreateAsync("Professional", 720, 620, _token);
        rig.View.Input.SetSelection(5, 14);
        await rig.OpenAsync();
        Find<TextBox>(rig.Panel, "link-dialog-address").Text = "https://example.com/new";
        if (changeConversation) rig.Source.ActionIdentity = Guid.NewGuid();
        else rig.View.Input.Text = "The newer draft must survive.";
        await rig.SettleAsync();
        var retained = rig.Source.Draft;
        await rig.ActivateAsync(Find<Button>(rig.Panel, "link-dialog-apply"));
        Assert.Equal(retained, rig.Source.Draft);
        Assert.NotNull(rig.View.LinkFormattingPopup);
        Assert.Contains("changed", Find<TextBlock>(rig.Panel, "link-dialog-error").Text);
        await rig.ActivateAsync(Find<Button>(rig.Panel, "link-dialog-cancel"));
        Assert.Equal(retained, rig.Source.Draft);
        if (!changeConversation) Assert.True(rig.View.Input.IsFocused);
    }

    [AvaloniaFact]
    public async Task Link_dialog_refits_when_interface_scale_changes_without_resizing_the_window()
    {
        await using var rig = await LinkRig.CreateAsync("Professional", 720, 620, _token);
        rig.View.Input.SetSelection(5, 14);
        await rig.OpenAsync();
        Find<TextBox>(rig.Panel, "link-dialog-address").Text = "https://example.com/retained";
        rig.ChangeScale(1.5);
        await rig.SettleAsync();
        var card = Find<Control>(rig.Panel, "link-dialog-card");
        Assert.InRange(card.Bounds.Width, 1, 720);
        Assert.InRange(card.Bounds.Height, 1, 620);
        AssertReachable(rig.Panel, Find<Button>(rig.Panel, "link-dialog-close"));
        AssertReachable(rig.Panel, Find<Button>(rig.Panel, "link-dialog-apply"));
        Assert.Equal("https://example.com/retained", Find<TextBox>(rig.Panel, "link-dialog-address").Text);
        Assert.Equal("this page", rig.View.Input.SelectedText);
    }

    [Fact]
    public void Images_include_their_marker_and_code_examples_do_not_expand_the_edit_range()
    {
        var image = new SelectionInput("![alt](https://example.com/image)", 0, 1);
        Assert.NotNull(ChatComposerLinkSelection.Capture(image).Error);
        image.SetSelection(0, 0);
        Assert.NotNull(ChatComposerLinkSelection.Capture(image).Error);
        foreach (var text in new[] { "`[label](https://example.com)`", "```markdown\n[label](https://example.com)\n```" })
        {
            var start = text.IndexOf("label", StringComparison.Ordinal);
            var input = new SelectionInput(text, start, 3);
            var selection = ChatComposerLinkSelection.Capture(input);
            Assert.False(selection.ExistingLink);
            Assert.Equal("lab", selection.Text);
            Assert.Equal(start, selection.ReplacementStart);
            Assert.Equal(3, selection.ReplacementLength);
        }
    }

    [Fact]
    public void Linked_image_is_protected_and_an_unmatched_prefix_is_not_swallowed_as_a_link_label()
    {
        const string linkedImage = "[![alt](https://example.com/image)](https://example.com/page)";
        foreach (var (start, length) in new[] { (1, 1), (3, 3), (4, 0), (0, linkedImage.Length) })
        {
            var input = new SelectionInput(linkedImage, start, length);
            var selection = ChatComposerLinkSelection.Capture(input);
            Assert.NotNull(selection.Error);
            Assert.False(selection.TryCreateReplacement(input, "replacement", "https://example.com/new",
                out var retained, out _, out _));
            Assert.Equal(linkedImage, retained);
        }
        const string prefixed = "[prefix [label](https://example.com)";
        var label = prefixed.IndexOf("label", StringComparison.Ordinal);
        var selected = ChatComposerLinkSelection.Capture(new SelectionInput(prefixed, label, 2));
        Assert.Null(selected.Error);
        Assert.True(selected.ExistingLink);
        Assert.Equal("label", selected.Text);
        Assert.Equal(prefixed.IndexOf("[label]", StringComparison.Ordinal), selected.ReplacementStart);
    }

    [AvaloniaFact]
    public async Task Atomic_inline_marker_is_not_replaced_by_link_formatting()
    {
        await using var rig = await LinkRig.CreateAsync("Professional", 720, 620, _token, "Before \uFFFC after");
        rig.View.Input.SetSelection(7, 8);
        await rig.OpenAsync();
        Assert.Contains("references", Find<TextBlock>(rig.Panel, "link-dialog-error").Text);
        Assert.False(Find<Button>(rig.Panel, "link-dialog-apply").IsEffectivelyEnabled);
        Assert.Equal("Before \uFFFC after", rig.Source.Draft);
        await rig.ActivateAsync(Find<Button>(rig.Panel, "link-dialog-cancel"));
    }

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("http://localhost:3000/path", true)]
    [InlineData("mailto:team@example.com?subject=Hello", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,abc", false)]
    [InlineData("file:///home/user/private", false)]
    [InlineData("/relative/path", false)]
    [InlineData("mailto:", false)]
    [InlineData("https://example.com/a\nb", false)]
    public void Address_validation_uses_only_the_specified_schemes(string address, bool valid) =>
        Assert.Equal(valid, ChatComposerLinkSelection.TryValidateAddress(address, out _, out _));

    private static string? Id(Control control) => AutomationProperties.GetAutomationId(control);
    private static T Find<T>(Control root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => Id(control) == id);

    private static void AssertReachable(Control panel, Control target)
    {
        Assert.True(target.IsEffectivelyVisible && target.Bounds.Width > 0 && target.Bounds.Height > 0);
        var point = target.TranslatePoint(default, panel);
        Assert.NotNull(point);
        Assert.InRange(point.Value.X, -1, Math.Max(0, panel.Bounds.Width - target.Bounds.Width) + 1);
        Assert.InRange(point.Value.Y, -1, Math.Max(0, panel.Bounds.Height - target.Bounds.Height) + 1);
    }

    private sealed class LinkSource : IChatComposerSource
    {
        public object? ActionIdentity { get; set; } = Guid.NewGuid();
        public string Draft { get; set; } = "Read this page for details.";
        public string Placeholder => "Message";
        public bool IsSending => false;
        public bool IsSafetyLocked => false;
        public bool HasAdd => true;
        public bool CanSend => true;
        public bool IsEditing => false;
        public IReadOnlyList<ChatComposerChip> Chips { get; } = [new("retained-attachment", "Source document", false)];
        internal int FormatCalls, SendCalls;
        public ValueTask Send() { SendCalls++; return ValueTask.CompletedTask; }
        public ValueTask Stop() => ValueTask.CompletedTask;
        public ValueTask Add() => ValueTask.CompletedTask;
        public ValueTask OpenSettings() => ValueTask.CompletedTask;
        public ValueTask CloseSettings() => ValueTask.CompletedTask;
        public ValueTask SetActionMode(string mode) => ValueTask.CompletedTask;
        public ValueTask SetResponseMode(string mode) => ValueTask.CompletedTask;
        public ValueTask InvokeChip(string id) => ValueTask.CompletedTask;
        public ValueTask RemoveChip(string id) => ValueTask.CompletedTask;
        public ValueTask FormatSelection(string command) { FormatCalls++; return ValueTask.CompletedTask; }
        public ValueTask InsertEmoji(string emoji) => ValueTask.CompletedTask;
        public ValueTask CancelEdit() => ValueTask.CompletedTask;
    }

    private sealed class SelectionInput(string draft, int start, int length) : IChatComposerInputPort
    {
        public string Text { get; set; } = draft;
        public int CaretIndex => SelectionStart + SelectionLength;
        public int SelectionStart { get; private set; } = start;
        public int SelectionLength { get; private set; } = length;
        public string SelectedText => Text.Substring(SelectionStart, SelectionLength);
        public bool IsFocused => false;
        public event EventHandler? TextChanged { add { } remove { } }
        public event EventHandler? Invalidated { add { } remove { } }
        public void PlaceCaretAtEnd(bool extendSelection = false) => SetSelection(Text.Length, Text.Length);
        public void SetSelection(int anchor, int caret) { SelectionStart = Math.Min(anchor, caret); SelectionLength = Math.Abs(caret - anchor); }
        public void ClearSelection() => SetSelection(CaretIndex, CaretIndex);
        public void Focus() { }
    }

    private sealed class LinkTheme(string theme) : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; private set; } = new(theme, 1, "link-component", true,
            CuiAccessibilitySettings.Default, CuiAppearance.Dark);
        public event EventHandler? Changed;
        internal void ChangeScale(double scale)
        {
            Current = new(theme, Current.Revision + 1, "link-component", true,
                new CuiAccessibilitySettings { DisplayScale = scale }, CuiAppearance.Dark);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class LinkRig : IAsyncDisposable
    {
        internal readonly LinkSource Source;
        internal readonly ChatComposerCuiView View;
        internal readonly Window Window;
        private readonly CuiThemePreferenceContext _theme;
        private readonly LinkTheme _themeSource;
        private readonly CancellationToken _token;
        internal Control Panel => Assert.IsAssignableFrom<Control>(View.LinkFormattingPopup?.Child);
        private LinkRig(string theme, int width, int height, CancellationToken token, string? draft)
        {
            _token = token;
            Source = new(); if (draft is not null) Source.Draft = draft;
            _themeSource = new(theme); _theme = new(_themeSource);
            View = new(Source, owningAppId: "spaces", themePreference: _theme);
            var content = new Grid { RowDefinitions = new("*,Auto") };
            content.Children.Add(new Border());
            content.Children.Add(View); Grid.SetRow(View, 1);
            Window = new() { Width = width, Height = height, Content = content };
        }
        internal static async Task<LinkRig> CreateAsync(string theme, int width, int height,
            CancellationToken token, string? draft = null)
        {
            var rig = new LinkRig(theme, width, height, token, draft);
            try
            {
                rig.Window.Show(); rig.Window.Activate();
                await rig.View.InitializeAsync(token).WaitAsync(TimeSpan.FromSeconds(20), token);
                await rig.SettleAsync(); rig.View.Input.Focus(); return rig;
            }
            catch { await rig.DisposeAsync(); throw; }
        }
        internal async Task OpenAsync()
        {
            await View.Bindings.DispatchAsync("composer.format", "Link", _token);
            await SettleAsync();
            Assert.NotNull(View.LinkFormattingPopup);
        }
        internal void ChangeScale(double scale) => _themeSource.ChangeScale(scale);
        internal async Task ActivateAsync(Button button)
        {
            await SettleAsync();
            Assert.True(button.IsEffectivelyEnabled);
            button.BringIntoView();
            var top = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(button));
            top.UpdateLayout();
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR")))
            {
                var origin = button.TranslatePoint(default, top); Assert.NotNull(origin);
                var point = origin.Value + new Vector(button.Bounds.Width / 2, button.Bounds.Height / 2);
                var hit = top.InputHitTest(point) as Visual;
                Assert.True(ReferenceEquals(hit, button) || hit is not null && button.IsVisualAncestorOf(hit));
                top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
            }
            else
            {
                Assert.True(button.Focus());
                top.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                top.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            }
            await View.CaptureLinkFormattingActionSettlement().WaitAsync(TimeSpan.FromSeconds(10), _token);
            await SettleAsync();
        }
        internal async Task SettleAsync()
        {
            for (var pass = 0; pass < 3; pass++)
            {
                Dispatcher.UIThread.RunJobs(); Window.UpdateLayout();
                if (View.LinkFormattingPopup?.Child is Control panel) TopLevel.GetTopLevel(panel)?.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await Task.Delay(1, _token);
            }
        }
        internal async Task CaptureAsync(string name)
        {
            var directory = Environment.GetEnvironmentVariable("HAVEN_VISUAL_CAPTURE_DIR");
            if (string.IsNullOrWhiteSpace(directory)) return;
            await SettleAsync();
            var top = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(Panel));
            using var frame = top.CaptureRenderedFrame(); Assert.NotNull(frame);
            Directory.CreateDirectory(directory); frame.Save(Path.Combine(directory, name + ".png"));
        }
        public async ValueTask DisposeAsync()
        {
            await View.CloseAsync().WaitAsync(TimeSpan.FromSeconds(20), _token);
            Window.Content = null; Window.Close(); _theme.Dispose();
        }
    }
}
