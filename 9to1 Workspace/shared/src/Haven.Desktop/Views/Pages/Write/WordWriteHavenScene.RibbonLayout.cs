using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Write;

internal sealed partial class WordWriteHavenScene
{
    private static void StyleRibbonTab(HavenButton button, bool selected)
    {
        button.Variant = ButtonVariant.Text;
        button.SetValue(HavenProperties.Background, selected ? "AccentMuted" : "Transparent");
        button.SetValue(HavenProperties.Foreground, selected ? "ButtonTextPrimary" : "ButtonTextSecondary");
        button.SetValue(HavenProperties.FontSize, 13d);
        button.SetValue(HavenProperties.FontWeight, selected ? 700 : 500);
        button.SetValue(HavenProperties.Padding, HavenThickness.Parse("6px 12px"));
        button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(15)));
        button.SetValue(HavenProperties.MinHeight, HavenLength.Px(30));
    }


}
