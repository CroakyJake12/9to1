using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Haven.Desktop.Tests;

public sealed partial class GamesNativeAuthoringTests
{
    [AvaloniaFact]
    public async Task Dense_transform_fields_keep_the_whole_value_and_own_no_stepper_column()
    {
        using var rig = new Rig();
        await using var host = new Mounted(rig, 1180);
        await host.Open(rig);
        await host.Select("Rock");

        foreach (var key in new[] { "position-x", "rotation-z", "scale-y" })
        {
            var field = host.Get<NumericUpDown>(key);
            // Dense single-line axis fields, not a control with always-on steppers.
            Assert.False(field.ShowButtonSpinner);
            field.Value = -1234.5m;
            host.Refresh();

            var spinner = field.GetVisualDescendants().OfType<ButtonSpinner>().Single();
            var input = spinner.GetVisualDescendants().OfType<TextBox>().Single();
            var increase = spinner.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "PART_IncreaseButton");
            Assert.Equal("-1234.5", input.Text);
            Assert.False(spinner.ShowButtonSpinner);
            Assert.False(increase.IsEffectivelyVisible,
                "A field the owner set to no steppers still painted an arrow column over the value.");

            // A single-line value must not grow an inner vertical scroll bar: it used
            // to take a column of the field away from the number.
            var bar = input.GetVisualDescendants().OfType<ScrollBar>()
                .Single(scrollBar => scrollBar.Name == "PART_VerticalScrollBar");
            Assert.False(bar.IsEffectivelyVisible,
                "A single-line dense value showed a vertical scroll bar inside the field.");
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            Assert.True(presenter.Bounds.Width >= 44,
                $"The value text only received {presenter.Bounds.Width:0.#} px of a {field.Bounds.Width:0.#} px field.");
            Assert.True(field.Bounds.Height <= 26,
                $"The dense transform field grew to {field.Bounds.Height:0.#} px.");

            // The template contract still works in the other direction: a field that
            // genuinely asks for steppers gets its buttons and yields width for them.
            field.ShowButtonSpinner = true;
            host.Refresh();
            Assert.True(increase.IsEffectivelyVisible);
            Assert.True(presenter.Bounds.Width < 44,
                "Turning the steppers on did not reserve an arrow column.");
            field.ShowButtonSpinner = false;
            host.Refresh();
            Assert.False(increase.IsEffectivelyVisible);
            Assert.True(presenter.Bounds.Width >= 44);
        }
    }
}
