using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

public sealed class CuiSelectPopupLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Outside_action_closes_choices_and_receives_the_same_pointer_gesture(bool editable)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var fixture = new Fixture(editable: editable);
            fixture.OpenWithKeyboard();
            Click(fixture.Window, fixture.Outside);
            fixture.Pump();

            Assert.False(fixture.Select.IsDropDownOpen);
            Assert.Equal(1, fixture.OutsideClicks);
            Assert.True(fixture.Outside.IsFocused);
            Assert.Equal(0, fixture.Select.SelectedIndex);
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData("hidden-owner")]
    [InlineData("hidden-ancestor")]
    public async Task Hiding_an_editable_selector_closes_choices_without_focusing_its_invisible_editor(string change)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var fixture = new Fixture(editable: true);
            fixture.OpenWithKeyboard();
            var editor = Assert.Single(fixture.Select.GetVisualDescendants().OfType<TextBox>());
            Assert.True(editor.IsFocused);
            // The editable ComboBox redirects bubbled choice focus into this editor.
            // Model focus being cleared while popup content is retired: closing after
            // Hidden must not restore that now-invisible editor from empty focus.
            var focusManager = fixture.Window.FocusManager!;
            focusManager.Focus(null);
            // A first clear can restore the focus scope's remembered control.
            focusManager.Focus(null);
            fixture.Pump();
            Assert.Null(focusManager.GetFocusedElement());
            Assert.True(fixture.Select.IsDropDownOpen);
            Assert.True(fixture.Popup.IsOpen);

            fixture.SetAvailability(change, false);
            fixture.Pump();

            Assert.False(fixture.Select.IsDropDownOpen);
            Assert.False(fixture.Popup.IsOpen);
            Assert.Equal(0d, change == "hidden-owner" ? fixture.Select.Opacity : fixture.Group.Opacity);
            var focused = focusManager.GetFocusedElement() as Control;
            Assert.NotSame(fixture.Select, focused);
            Assert.False(editor.IsKeyboardFocusWithin);
            Assert.False(focused is not null && fixture.Select.IsVisualAncestorOf(focused));
            Assert.Equal(0, fixture.Select.SelectedIndex);
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false, "invisible-owner")]
    [InlineData(true, "invisible-owner")]
    [InlineData(false, "invisible-ancestor")]
    [InlineData(true, "invisible-ancestor")]
    [InlineData(false, "hidden-owner")]
    [InlineData(true, "hidden-owner")]
    [InlineData(false, "hidden-ancestor")]
    [InlineData(true, "hidden-ancestor")]
    [InlineData(false, "inactive-owner")]
    [InlineData(true, "inactive-owner")]
    [InlineData(false, "disabled-owner")]
    [InlineData(true, "disabled-owner")]
    [InlineData(false, "disabled-ancestor")]
    [InlineData(true, "disabled-ancestor")]
    [InlineData(false, "minimized-window")]
    [InlineData(true, "minimized-window")]
    public async Task Unavailable_opener_retires_choices_and_restoring_it_does_not_reopen_them(bool native, string change)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var fixture = new Fixture(native: native);
            fixture.Open();
            fixture.SetAvailability(change, false);
            fixture.Pump();
            Assert.False(fixture.Select.IsDropDownOpen);
            Assert.False(fixture.Popup.IsOpen);
            Assert.Equal(0, fixture.Select.SelectedIndex);
            Assert.Equal(0, fixture.OutsideClicks);

            fixture.SetAvailability(change, true);
            fixture.Pump();
            Assert.False(fixture.Select.IsDropDownOpen);
            fixture.Open();
            fixture.Select.IsDropDownOpen = false;
            fixture.Pump();
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false, "hidden-owner")]
    [InlineData(true, "hidden-owner")]
    [InlineData(false, "disabled-owner")]
    [InlineData(true, "disabled-owner")]
    [InlineData(false, "minimized-window")]
    [InlineData(true, "minimized-window")]
    public async Task Initially_unavailable_open_finishes_closed_without_a_later_open_notification(bool native, string change)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var fixture = new Fixture(native: native);
            var events = new List<string>();
            fixture.Select.DropDownOpened += (_, _) => events.Add("opened");
            fixture.Select.DropDownClosed += (_, _) => events.Add("closed");
            fixture.SetAvailability(change, false);
            fixture.Select.IsDropDownOpen = true;
            fixture.Pump();

            Assert.False(fixture.Select.IsDropDownOpen);
            Assert.False(fixture.Popup.IsOpen);
            Assert.Equal(0, fixture.Select.SelectedIndex);
            Assert.NotEmpty(events);
            Assert.Equal("closed", events[^1]);

            fixture.SetAvailability(change, true);
            fixture.Pump();
            Assert.False(fixture.Select.IsDropDownOpen);
            fixture.Open();
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detaching_and_reparenting_retires_old_choices_and_previous_ancestor_callbacks(bool native)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var fixture = new Fixture(native: native);
            fixture.Open();
            var oldAncestor = fixture.Group;
            oldAncestor.Child = null;
            fixture.Pump();
            Assert.False(fixture.Select.IsDropDownOpen);
            Assert.False(fixture.Popup.IsOpen);

            fixture.Reparent();
            fixture.Open();
            Assert.True(CuiPropertyPresentation.Set(oldAncestor, "IsVisible", false, CuiPropertyLevel.Instance, "retired ancestor visibility"));
            Assert.True(CuiPropertyPresentation.Set(oldAncestor, "IsEnabled", false, CuiPropertyLevel.Instance, "retired ancestor input"));
            Assert.True(CuiPropertyPresentation.Set(oldAncestor, "Hidden", true, CuiPropertyLevel.Instance, "retired ancestor hidden gate"));
            fixture.Pump();
            Assert.True(fixture.Select.IsDropDownOpen);
            Assert.True(fixture.Popup.IsOpen);
            Assert.Equal(0, fixture.Select.SelectedIndex);
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retemplating_retires_old_popup_and_the_replacement_can_open_and_close(bool native)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var fixture = new Fixture(native: native);
            fixture.Open();
            var oldPopup = fixture.Popup;
            var template = fixture.Select.Template;
            Assert.True(CuiPropertyPresentation.Set(fixture.Select, "Template", null, CuiPropertyLevel.Instance, "test template replacement"));
            fixture.Pump();
            Assert.False(oldPopup.IsOpen);
            Assert.False(fixture.Select.IsDropDownOpen);

            Assert.True(CuiPropertyPresentation.Set(fixture.Select, "Template", template, CuiPropertyLevel.Instance, "test template replacement"));
            fixture.Pump();
            Assert.NotSame(oldPopup, fixture.Popup);
            fixture.Popup.ShouldUseOverlayLayer = !native;
            fixture.Open();
            fixture.SetAvailability("disabled-owner", false);
            fixture.Pump();
            Assert.False(fixture.Select.IsDropDownOpen);
            Assert.False(fixture.Popup.IsOpen);
            Assert.Equal(0, fixture.Select.SelectedIndex);
        }, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Escape_returns_focus_to_select_and_preserves_selection(bool editable)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var fixture = new Fixture(editable: editable);
            fixture.OpenWithKeyboard();
            fixture.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            fixture.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            fixture.Pump();
            Assert.False(fixture.Select.IsDropDownOpen);
            var focused = fixture.Window.FocusManager?.GetFocusedElement() as Control;
            Assert.True(ReferenceEquals(focused, fixture.Select)
                || focused is not null && fixture.Select.IsVisualAncestorOf(focused));
            Assert.Equal(0, fixture.Select.SelectedIndex);
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Choosing_an_item_does_not_activate_a_button_covered_by_that_item()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            using var fixture = new Fixture();
            fixture.OpenWithKeyboard();
            var item = Assert.IsAssignableFrom<Control>(fixture.Select.ContainerFromIndex(1));
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), fixture.Window)!.Value;
            Canvas.SetLeft(fixture.UnderChoices, point.X - fixture.UnderChoices.Width / 2);
            Canvas.SetTop(fixture.UnderChoices, point.Y - fixture.UnderChoices.Height / 2);
            fixture.Pump();
            var hit = fixture.Window.InputHitTest(point) as Visual;
            Assert.True(ReferenceEquals(hit, item) || hit?.GetVisualAncestors().Contains(item) == true);

            fixture.Window.MouseMove(point);
            fixture.Window.MouseDown(point, MouseButton.Left);
            fixture.Window.MouseUp(point, MouseButton.Left);
            fixture.Pump();
            Assert.False(fixture.Select.IsDropDownOpen);
            Assert.Equal(1, fixture.Select.SelectedIndex);
            Assert.Equal(0, fixture.CoveredClicks);
            Assert.Equal(0, fixture.OutsideClicks);

            // Prove that the same location really contains a live covered action,
            // rather than merely checking an unrelated button elsewhere in the window.
            hit = fixture.Window.InputHitTest(point) as Visual;
            Assert.True(ReferenceEquals(hit, fixture.UnderChoices)
                || hit?.GetVisualAncestors().Contains(fixture.UnderChoices) == true);
            fixture.Window.MouseDown(point, MouseButton.Left);
            fixture.Window.MouseUp(point, MouseButton.Left);
            fixture.Pump();
            Assert.Equal(1, fixture.CoveredClicks);
        }, CancellationToken.None);
    }

    private static void Click(TopLevel window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly CuiControlLoader _loader = new();
        private readonly CuiViewModel _model = new();
        private readonly Canvas _canvas;
        private readonly bool _native;
        private readonly List<Border> _groups = [];
        public ComboBox Select { get; }
        public Border Group { get; private set; }
        public Button Outside { get; }
        public Button UnderChoices { get; }
        public Window Window { get; }
        public int OutsideClicks { get; private set; }
        public int CoveredClicks { get; private set; }
        public Popup Popup => Assert.Single(Select.GetVisualDescendants().OfType<Popup>());

        public Fixture(bool native = false, bool editable = false)
        {
            _native = native;
            _model.Set("Choices", new[] { "Alpha", "Beta" });
            _model.Set("Selection", 0);
            _loader.SetBindingContext(_model);
            var loaded = _loader.LoadMarkup("""
                <Cui><Input Type="Select" ItemsSource="{Binding Choices}"
                    SelectedIndex="{Binding Selection, Mode=TwoWay}" /></Cui>
                """);
            Assert.Empty(loaded.Diagnostics);
            Select = Assert.IsType<ComboBox>(loaded.Root);
            _loader.WireBindings(Select);
            // Editable mode is a backend capability of the shared template, not an
            // authored Input property in the current canonical registry.
            Assert.True(CuiPropertyPresentation.Set(Select, nameof(ComboBox.IsEditable), editable,
                CuiPropertyLevel.Instance, "test editable selector backend"));
            Group = NewGroup();
            Outside = new Button { Content = "Other action", Width = 140, Height = 36 };
            Outside.Click += (_, _) => OutsideClicks++;
            UnderChoices = new Button { Content = "Covered action", Width = 160, Height = 28 };
            UnderChoices.Click += (_, _) => CoveredClicks++;
            Canvas.SetLeft(UnderChoices, 20);
            Canvas.SetTop(UnderChoices, 180);
            Canvas.SetLeft(Outside, 330);
            Canvas.SetTop(Outside, 260);
            _canvas = new Canvas { Children = { UnderChoices, Group, Outside } };
            Window = native ? CuiNativePopupFixture.New(_canvas, 500, 320)
                : new Window { Width = 500, Height = 320, Content = _canvas };
            Window.Show();
            Pump();
            Popup.ShouldUseOverlayLayer = !native;
            Assert.Equal(0, Select.SelectedIndex);
            Assert.Equal("Alpha", Select.SelectedItem);
            Assert.Equal(editable, Select.IsEditable);
        }

        public void Open()
        {
            Select.IsDropDownOpen = true;
            AssertOpen();
        }

        public void OpenWithKeyboard()
        {
            Assert.False(_native); // Actual headless input targets the overlay-backed window.
            Select.Focus();
            // Editable selectors redirect focus to their inner editor, so the outer
            // Focus() return value does not describe whether this input owns focus.
            var focused = Window.FocusManager?.GetFocusedElement() as Control;
            Assert.True(ReferenceEquals(focused, Select)
                || focused is not null && Select.IsVisualAncestorOf(focused));
            Window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.None, null);
            Window.KeyRelease(Key.F4, RawInputModifiers.None, PhysicalKey.None, null);
            AssertOpen();
        }

        private void AssertOpen()
        {
            Pump();
            Assert.True(Select.IsDropDownOpen);
            Assert.True(Popup.IsOpen);
            var ancestors = Popup.Child!.GetVisualAncestors().ToArray();
            if (_native) Assert.Single(ancestors.OfType<PopupRoot>());
            else Assert.Single(ancestors.OfType<OverlayPopupHost>());
        }

        public void Pump()
        {
            Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            // The native fixture wraps the platform, so the headless CaptureRenderedFrame
            // extension's IHeadlessWindow cast applies only to the ordinary overlay window.
            if (!_native)
            {
                using var frame = Window.CaptureRenderedFrame();
                Assert.NotNull(frame);
            }
        }

        private Border NewGroup()
        {
            var group = new Border { Width = 220, Height = 48, Child = Select };
            CuiLifecycleProperties.Attach(group);
            _groups.Add(group);
            Canvas.SetLeft(group, 20);
            Canvas.SetTop(group, 20);
            return group;
        }

        public void Reparent()
        {
            _canvas.Children.Remove(Group);
            Group = NewGroup();
            _canvas.Children.Add(Group);
            Pump();
        }

        public void SetAvailability(string change, bool available)
        {
            switch (change)
            {
                case "invisible-owner":
                    Assert.True(CuiPropertyPresentation.Set(Select, "IsVisible", available, CuiPropertyLevel.Instance, "test opener visibility"));
                    break;
                case "disabled-owner":
                    Assert.True(CuiPropertyPresentation.Set(Select, "IsEnabled", available, CuiPropertyLevel.Instance, "test opener availability"));
                    break;
                case "invisible-ancestor":
                    Assert.True(CuiPropertyPresentation.Set(Group, "IsVisible", available, CuiPropertyLevel.Instance, "test ancestor visibility"));
                    break;
                case "hidden-owner":
                    Assert.True(CuiPropertyPresentation.Set(Select, "Hidden", !available, CuiPropertyLevel.Instance, "test authored hidden gate"));
                    break;
                case "hidden-ancestor":
                    Assert.True(CuiPropertyPresentation.Set(Group, "Hidden", !available, CuiPropertyLevel.Instance, "test ancestor hidden gate"));
                    break;
                case "inactive-owner":
                    Assert.True(CuiPropertyPresentation.Set(Select, "Active", available, CuiPropertyLevel.Instance, "test authored active gate"));
                    break;
                case "disabled-ancestor":
                    Assert.True(CuiPropertyPresentation.Set(Group, "IsEnabled", available, CuiPropertyLevel.Instance, "test ancestor availability"));
                    break;
                case "minimized-window": Window.WindowState = available ? WindowState.Normal : WindowState.Minimized; break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
        }

        public void Dispose()
        {
            Window.Close();
            foreach (var group in _groups) CuiLifecycleProperties.Detach(group);
            _loader.Dispose();
        }
    }
}
