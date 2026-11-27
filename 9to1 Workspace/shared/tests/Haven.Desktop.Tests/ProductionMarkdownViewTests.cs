/*
 * FILE DOCUMENTATION
 * Where: tests/Haven.Desktop.Tests/ProductionMarkdownViewTests.cs, in the automated test suite, where executable examples protect behavior against regressions.
 * What: This file owns ProductionMarkdownViewTests. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The test is intentionally close to the public behavior it protects, making failures describe a user-visible or architectural contract.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using System.Reflection;
using Avalonia.Data;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Haven.Desktop.Controls;

namespace Haven.Desktop.Tests;

/// <summary>
/// Represents production markdown view tests and keeps its related state and behavior together.
/// </summary>
public sealed class ProductionMarkdownViewTests
{
    /// <summary>
    /// Performs the renders headings lists tables code and math without web content step owned by this component.
    /// </summary>
    [AvaloniaFact]
    public void RendersHeadingsListsTablesCodeAndMathWithoutWebContent()
    {
        var view = new ProductionMarkdownView
        {
            Text = """
                # Heading

                - bullet
                - [x] complete

                | Name | Value |
                | --- | --- |
                | A | 1 |

                Inline $\\alpha + \\beta$.

                $$
                \\frac{1}{2} \\leq 1
                $$

                ```csharp
                Console.WriteLine("Hello");
                ```
                """
        };

        var controls = Descendants(view).ToArray();
        Assert.Contains(controls.OfType<TextBlock>(), item => item.Text == "Heading");
        Assert.Contains(controls.OfType<CheckBox>(), item => item.IsChecked == true && item.IsEnabled == false);
        Assert.Contains(controls.OfType<Button>(), item => Equals(item.Content, "Copy"));
        Assert.Contains(controls.OfType<Button>(), item => Equals(item.Content, "Ask to run"));
        Assert.Contains(controls.OfType<Button>(), item => Equals(item.Content, "Ask to apply"));
        Assert.Contains(controls.OfType<SelectableTextBlock>(), item => item.Text?.Contains('½') == true || item.Text?.Contains('⁄') == true);
        Assert.DoesNotContain(controls, item => item.GetType().Name.Contains("WebView", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Performs the ask to run raises explicit action instead of executing code step owned by this component.
    /// </summary>
    [AvaloniaFact]
    public void AskToRunRaisesExplicitActionInsteadOfExecutingCode()
    {
        var view = new ProductionMarkdownView { Text = "```powershell\nWrite-Output test\n```" };
        MarkdownCodeActionRequest? request = null;
        view.CodeActionRequested += value => request = value;
        var button = Descendants(view).OfType<Button>().Single(item => Equals(item.Content, "Ask to run"));

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.NotNull(request);
        Assert.Equal(MarkdownCodeAction.AskToRun, request!.Action);
        Assert.Equal("powershell", request.Language);
        Assert.Contains("Write-Output test", request.Code);
    }

    [AvaloniaFact]
    public async Task Owned_legacy_renderer_keeps_declared_binding_parent_links_and_math_across_window_layouts()
    {
        // Exercise the retained public CLR name as an external/dynamic caller could.
        // The owned Markdown binding must not be replaced with DataContext.Content.
        var type = typeof(ProductionMarkdownView).Assembly.GetType("Haven.Desktop.Controls.MarkdownView", throwOnError: true)!;
        var legacy = Assert.IsType<MarkdownView>(Activator.CreateInstance(type));
        var document = new LegacyDocument
        {
            Markdown = "# Original heading\n\n[Docs](https://example.invalid/docs)\n\n$$\\frac{1}{2}$$",
            Content = "Unrelated Content must not replace the declared Markdown binding."
        };
        legacy.DataContext = document;
        using var binding = legacy.Bind(MarkdownView.MarkdownProperty, new Binding(nameof(LegacyDocument.Markdown)));
        var noise = new TextBlock { Text = "Unrelated layout" };
        var parent = new StackPanel(); parent.Children.Add(legacy); parent.Children.Add(noise);
        var window = new Window { Width = 720, Height = 480, Content = parent };
        try
        {
            window.Show();
            // Headless setup has already sealed ApplicationLifetime. On a counterfactual
            // build retaining the old scanner, attach its real window hook directly:
            // this avoids startup-timer ordering while exercising the actual upgrader.
            // The passing path does not require a bootstrap or mutate the application.
            var oldBootstrap = type.Assembly.GetType("Haven.Desktop.Controls.VisualBootstrapHost");
            if (oldBootstrap is not null)
            {
                var install = oldBootstrap.GetMethod("InstallWindow", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.NotNull(install);
                install.Invoke(null, [window]);
            }
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Assert.Same(legacy, parent.Children[0]);
            Assert.Same(parent, legacy.Parent);
            Assert.Equal(document.Markdown, legacy.Markdown);
            var initial = legacy.GetVisualDescendants().OfType<Control>().ToArray();
            // Legacy headings are authored as Run inlines, not TextBlock.Text.
            Assert.Contains(initial.OfType<TextBlock>(), text =>
                text.Inlines?.OfType<Run>().SingleOrDefault()?.Text == "Original heading");
            Assert.Contains(initial.OfType<HyperlinkButton>(), link => link.NavigateUri == new Uri("https://example.invalid/docs"));
            Assert.Contains(initial.OfType<SelectableTextBlock>(), text => text.Text?.Contains('⁄') == true);
            var content = legacy.Content;

            for (var index = 0; index < 12; index++)
            {
                window.Width = 680 + index * 5;
                noise.Text = $"Unrelated layout {index}";
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Assert.Same(legacy, parent.Children[0]);
                Assert.Same(content, legacy.Content);
                Assert.Equal(document.Markdown, legacy.Markdown);
            }
            document.Markdown = "# Updated through the same binding";
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Assert.Same(legacy, parent.Children[0]);
            Assert.Equal(document.Markdown, legacy.Markdown);
            Assert.Contains(Descendants(legacy).OfType<TextBlock>(), text =>
                text.Inlines?.OfType<Run>().SingleOrDefault()?.Text == "Updated through the same binding");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Maintained_renderer_keeps_authored_text_and_code_actions_across_unrelated_layout()
    {
        var view = new ProductionMarkdownView
        {
            Text = "```text\nOriginal code\n```",
            DataContext = new LegacyDocument { Content = "Unrelated data context" }
        };
        var parent = new StackPanel(); parent.Children.Add(view);
        var window = new Window { Width = 720, Height = 480, Content = parent };
        var requests = new List<MarkdownCodeActionRequest>();
        view.CodeActionRequested += requests.Add;
        try
        {
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var action = Descendants(view).OfType<Button>().Single(button => Equals(button.Content, "Ask to run"));
            for (var index = 0; index < 12; index++)
            {
                window.Width = 680 + index * 5;
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Assert.Same(view, parent.Children[0]);
                Assert.Same(action, Descendants(view).OfType<Button>().Single(button => Equals(button.Content, "Ask to run")));
                Assert.Equal("```text\nOriginal code\n```", view.Text);
            }
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Original code", Assert.Single(requests).Code);
            view.Text = "```text\nChanged code\n```";
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(requests); // A detached code action cannot target new text.
            var next = Descendants(view).OfType<Button>().Single(button => Equals(button.Content, "Ask to run"));
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, requests.Count);
            Assert.Equal("Changed code", requests[1].Code);
        }
        finally { window.Close(); }
    }

    private sealed class LegacyDocument : INotifyPropertyChanged
    {
        private string? _markdown;
        public string? Markdown
        {
            get => _markdown;
            set { _markdown = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Markdown))); }
        }
        public string Content { get; init; } = "";
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>
    /// Performs the descendants step owned by this component.
    /// </summary>
    private static IEnumerable<Control> Descendants(Control root)
    {
        yield return root;
        switch (root)
        {
            case Panel panel:
                foreach (var child in panel.Children)
                    foreach (var descendant in Descendants(child)) yield return descendant;
                break;
            case ContentControl { Content: Control child }:
                foreach (var descendant in Descendants(child)) yield return descendant;
                break;
            case Decorator { Child: { } child }:
                foreach (var descendant in Descendants(child)) yield return descendant;
                break;
        }
    }
}
