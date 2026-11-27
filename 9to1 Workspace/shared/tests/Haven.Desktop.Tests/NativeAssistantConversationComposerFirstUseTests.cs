#if !ANDROID
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Desktop.Views.Pages.Assistants;
using Haven.Desktop.Views.Pages.Spaces;
using HavenOS.Apps.Spaces;
using Haven.Core;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Assistants.NativeUI;
using Xunit;

namespace HavenOS.Apps.Assistants.Memory.Tests;

public sealed partial class AssistantOriginalMemoryTests
{
    [AvaloniaFact]
    public Task New_conversation_shows_real_composer_without_a_model_and_preserves_its_draft_after_reopen() => RunAsync(async rig =>
    {
        const string draft = "Fictional saved draft awaiting model access.";
        AssistantIdentity? identity = null; Guid conversationId = Guid.Empty;
        await WithActualMemorySurface(rig, async (window, surface, controller, _) =>
        {
            window.Width = 1320; window.Height = 960;
            await ClickCanonicalCaptureControl(rig, window, surface, "assistant-create", () => surface.Bindings.Draft is not null);
            var name = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), value =>
                AutomationProperties.GetName(value) == "Assistant name");
            name.Text = "Fictional composer helper";
            await ClickCanonicalCaptureControl(rig, window, surface, "assistant-save", () =>
                controller.Snapshot.SelectedAssistant is not null && surface.Bindings.Draft?.IsDirty == false &&
                // The acknowledged definition precedes the same save's conversation/model setup.
                surface.Bindings.IsActionAvailable("assistants.configuration.back") == true &&
                OriginalComposerButton(window, "configuration-back").IsEffectivelyEnabled);
            identity = controller.Snapshot.SelectedAssistant!.Identity;
            await ClickCanonicalCaptureControl(rig, window, surface, "configuration-back", () =>
                surface.Bindings.TryGetValue("ShowWork", out var shown) && shown is true);
            await ClickCanonicalCaptureControl(rig, window, surface, "new-conversation", () =>
                controller.Snapshot.ConversationBinding is not null && !controller.Snapshot.IsLoading);
            conversationId = controller.Snapshot.ConversationBinding!.Conversation.Id;
            await FlushNativeMemoryUi(window);
            var input = AssertOriginalComposer(window);
            var top = input.TranslatePoint(new Point(0, 0), window)
                ?? throw new InvalidOperationException("The actual composer is not attached to its shown window.");
            Assert.True(top.Y >= 0 && top.Y + input.Bounds.Height <= window.ClientSize.Height,
                "The actual message composer must be visible in the initial desktop viewport before management controls.");
            var actualConversation = controller.Snapshot.Conversation!;
            Assert.Empty(controller.Snapshot.Models); Assert.Empty(actualConversation.Messages);
            Assert.Null(actualConversation.CanonicalTask);
            Assert.False(OriginalComposerButton(window, "assistant-send").IsEnabled);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), value =>
                value.IsEffectivelyVisible && AutomationProperties.GetName(value) == "Model availability help" &&
                value.Text != null && value.Text.Contains("save a draft", StringComparison.Ordinal));
            var revision = controller.Snapshot.Revision;
            await ClickCanonicalCaptureControl(rig, window, surface, "conversation-refresh-models", () =>
                controller.Snapshot.Revision > revision && !controller.Snapshot.IsLoading);
            Assert.Empty(controller.Snapshot.Models); Assert.False(OriginalComposerButton(window, "assistant-send").IsEnabled);
            input.Text = draft; Assert.Equal(draft, surface.Bindings.Prompt);
            await ClickCanonicalCaptureControl(rig, window, surface, "assistant-save-draft", () => !surface.HasUnsavedChanges);
            var actual = await rig.Bridge.ReadConversationAsync(controller.Snapshot.ConversationBinding!, rig.OriginalTestCancellation);
            Assert.Equal(draft, actual.Draft!.Content); Assert.Empty(actual.Messages);
            await ClickCanonicalCaptureControl(rig, window, surface, "conversation-model-settings", () =>
                surface.Bindings.TryGetValue("ShowConfiguration", out var shown) && shown is true);
            Assert.Equal(identity, surface.Bindings.Draft!.Identity);
            await ClickCanonicalCaptureControl(rig, window, surface, "configuration-back", () =>
                surface.Bindings.TryGetValue("ShowWork", out var shown) && shown is true);
        });
        await rig.ReopenAsync();
        await WithActualMemorySurface(rig, async (window, surface, controller, _) =>
        {
            window.Width = 1320; window.Height = 960;
            await OpenActualSavedMemoryConversation(rig, surface, identity!, conversationId, window);
            Assert.Equal(draft, AssertOriginalComposer(window).Text);
            Assert.Equal(conversationId, controller.Snapshot.ConversationBinding!.Conversation.Id);
            Assert.Empty(controller.Snapshot.Models); Assert.Empty(controller.Snapshot.Conversation!.Messages);
            Assert.False(OriginalComposerButton(window, "assistant-send").IsEnabled);
            Assert.True(OriginalComposerButton(window, "conversation-refresh-models").IsEnabled);
            Assert.False(surface.HasUnsavedChanges);
        });
    });

    [AvaloniaFact]
    public Task Actual_task_conversation_keeps_task_composer_controls_without_inventing_a_task_or_model() => RunAsync(async rig =>
    {
        var binding = await rig.CreateAsync(new AssistantConfiguration { Name = "Fictional task composer" });
        await WithActualMemorySurface(rig, async (window, surface, controller, _) =>
        {
            window.Width = 1320; window.Height = 960;
            await OpenActualSavedMemoryConversation(rig, surface, binding.Definition.Identity, binding.Conversation.Id, window);
            // Opening the Assistant acquires its protected Main before this helper reopens the seeded Chat.
            var before = controller.Snapshot.Conversations.ToArray();
            var seeded = Assert.Single(before, row => row.ConversationId == binding.Conversation.Id);
            Assert.False(seeded.IsMain); Assert.True(seeded.IsOrdinarySecondary); Assert.False(seeded.IsArchived);
            var main = Assert.Single(before, row => row.IsMain);
            Assert.NotEqual(binding.Conversation.Id, main.ConversationId);
            Assert.False(main.IsArchived); Assert.False(main.IsOrdinarySecondary); Assert.Null(main.CanonicalTask);
            var beforeIds = before.Select(row => row.ConversationId).ToHashSet();
            Assert.Equal(new[] { binding.Conversation.Id, main.ConversationId }.OrderBy(id => id),
                before.Select(row => row.ConversationId).OrderBy(id => id));
            Assert.Equal(binding.Conversation.Id, controller.Snapshot.ConversationBinding!.Conversation.Id);
            await ClickCanonicalCaptureControl(rig, window, surface, "assistant-new-task", () =>
                controller.Snapshot.Conversation?.Conversation.Kind == ConversationKind.Task && !controller.Snapshot.IsLoading);
            Assert.True(AssertOriginalComposer(window).IsEnabled);
            Assert.False(OriginalComposerButton(window, "assistant-start-task").IsEnabled);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), value =>
                value.IsEffectivelyVisible && HasComposerId(value, "assistant-send"));
            var actualConversation = controller.Snapshot.Conversation!;
            Assert.Null(actualConversation.CanonicalTask);
            Assert.Empty(controller.Snapshot.Models); Assert.Empty(actualConversation.Messages);
            var after = controller.Snapshot.Conversations.ToArray();
            var added = Assert.Single(after, row => !beforeIds.Contains(row.ConversationId));
            Assert.Equal(actualConversation.Conversation.Id, added.ConversationId);
            Assert.Equal(added.ConversationId, controller.Snapshot.ConversationBinding!.Conversation.Id);
            Assert.Equal(binding.Definition.Identity, controller.Snapshot.ConversationBinding.Definition.Identity);
            Assert.False(added.IsMain); Assert.False(added.IsOrdinarySecondary); Assert.False(added.IsArchived); Assert.Null(added.CanonicalTask);
            Assert.Equal(beforeIds.Append(added.ConversationId).OrderBy(id => id), after.Select(row => row.ConversationId).OrderBy(id => id));
            var retainedMain = Assert.Single(after, row => row.IsMain);
            Assert.Equal(main.ConversationId, retainedMain.ConversationId); Assert.False(retainedMain.IsArchived); Assert.False(retainedMain.IsOrdinarySecondary);
            var retainedSeed = Assert.Single(after, row => row.ConversationId == binding.Conversation.Id);
            Assert.False(retainedSeed.IsMain); Assert.True(retainedSeed.IsOrdinarySecondary); Assert.False(retainedSeed.IsArchived);
            var input = AssertOriginalComposer(window);
            var draft = "Keep this viewport task draft\n" + string.Join("\n", Enumerable.Repeat("A long Task instruction remains editable and saved.", 30));
            input.Text = draft; Assert.True(input.Focus());
            input.CaretIndex = 18; input.SelectionStart = 10; input.SelectionEnd = 18;
            foreach (var size in new[] { new Size(940, 660), new Size(500, 650), new Size(360, 640) })
            {
                window.Width = size.Width; window.Height = size.Height;
                await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                AssertOriginalViewportChrome(window, task: true);
                Assert.Same(input, AssertOriginalComposer(window)); Assert.Equal(draft, input.Text);
                Assert.Equal("viewport", input.SelectedText); Assert.True(input.Bounds.Height <= 112);
                var transcript = Assert.IsType<CuiContainerControl>(OriginalViewportControl(window, "assistant-transcript-scroll"));
                var scroll = Assert.Single(transcript.GetVisualDescendants().OfType<ScrollViewer>(), value =>
                    ReferenceEquals(value.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault(), transcript));
                Assert.True(double.IsFinite(scroll.Viewport.Height) && scroll.Viewport.Height > 0,
                    "The real Task composer must leave visible transcript space with a long draft.");
                Assert.Null(controller.Snapshot.Conversation!.CanonicalTask); Assert.Empty(controller.Snapshot.Models);
            }
            await ClickCanonicalCaptureControl(rig, window, surface, "assistant-save-draft", () => !surface.HasUnsavedChanges);
            var saved = await rig.Bridge.ReadConversationAsync(controller.Snapshot.ConversationBinding!, rig.OriginalTestCancellation);
            Assert.Equal(draft, saved.Draft!.Content); Assert.Empty(saved.Messages); Assert.Null(saved.CanonicalTask);
        });
    });

    [AvaloniaFact]
    public Task Actual_assistant_composer_stays_in_view_while_saved_history_scrolls_and_workspace_resizes() => RunAsync(async rig =>
    {
        var original = await rig.CreateAsync(new AssistantConfiguration { Name = "Viewport helper" });
        var created = DateTimeOffset.UtcNow;
        var messages = new List<ChatMessage>();
        for (var index = 0; index < 30; index++)
        {
            var message = new ChatMessage(Guid.NewGuid(), original.Conversation.Id, MessageRole.User,
                $"Saved viewport entry {index}. " + string.Join(" ", Enumerable.Repeat("Retain this actual conversation history.", 12)),
                null, null, null, created.AddSeconds(index));
            messages.Add(message);
            var write = rig.OriginalConversations.AddMessageAsync(message, rig.OriginalTestCancellation); rig.Retain(write); await write;
        }
        const string draft = "Keep this viewport draft while I review saved history.";
        await WithActualMemorySurface(rig, async (window, surface, controller, _) =>
        {
            window.Width = 1320; window.Height = 960;
            await OpenActualSavedMemoryConversation(rig, surface, original.Definition.Identity, original.Conversation.Id, window);
            var actualBinding = controller.Snapshot.ConversationBinding;
            var input = AssertOriginalComposer(window);
            input.Text = draft;
            Assert.True(input.Focus());
            input.CaretIndex = 18; input.SelectionStart = 10; input.SelectionEnd = 18;
            Assert.Equal("viewport", input.SelectedText);
            var originalCaret = input.CaretIndex;
            var footer = OriginalViewportControl(window, "assistant-composer-footer");
            var transcript = Assert.IsType<CuiContainerControl>(OriginalViewportControl(window, "assistant-transcript-scroll"));
            var scroll = Assert.Single(transcript.GetVisualDescendants().OfType<ScrollViewer>(), value =>
                ReferenceEquals(value.GetVisualAncestors().OfType<CuiContainerControl>().FirstOrDefault(), transcript));
            bool WorkspaceOpen() => surface.Bindings.TryGetValue("ShowAssistantWorkspace", out var visible) && visible is true;
            Assert.False(WorkspaceOpen());

            foreach (var size in new[] { new Size(1320, 960), new Size(940, 660), new Size(500, 650), new Size(360, 640) })
            {
                window.Width = size.Width; window.Height = size.Height;
                await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                AssertOriginalViewportChrome(window);
                Assert.True(double.IsFinite(scroll.Viewport.Height) && scroll.Viewport.Height > 0,
                    "The actual transcript must receive a finite, positive part of the viewport.");
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height + 100,
                    "The regression requires actual saved history beyond the visible transcript.");
                AssertOriginalNavigationLane(window, surface);
                var pinnedFooter = OriginalViewportBounds(window, footer);
                var pinnedInput = OriginalViewportBounds(window, input);
                var transcriptBounds = OriginalViewportBounds(window, transcript);
                Assert.True(transcriptBounds.Bottom <= pinnedFooter.Top + 1,
                    "The transcript must end above the separate composer row.");
                Assert.DoesNotContain(footer.GetVisualAncestors(), value => value is ScrollViewer);

                scroll.ScrollToHome(); await FlushNativeMemoryUi(window);
                Assert.Equal(0, scroll.Offset.Y);
                scroll.ScrollToEnd(); await FlushNativeMemoryUi(window);
                Assert.True(scroll.Offset.Y > 0);
                Assert.Equal(pinnedFooter, OriginalViewportBounds(window, footer));
                Assert.Equal(pinnedInput, OriginalViewportBounds(window, input));
                AssertOriginalViewportChrome(window);
                AssertRetainedDraft();

                // Reach Workspace through the actual keyboard order from the retained draft.
                Assert.True(input.Focus());
                var toggle = OriginalComposerButton(window, "assistant-workspace-toggle");
                for (var count = 0; count < 40 && !toggle.IsFocused; count++)
                {
                    window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                    window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                    await FlushNativeMemoryUi(window);
                }
                Assert.True(toggle.IsFocused, "Workspace must remain keyboard-reachable for first-use model selection.");
                var toggleBounds = OriginalViewportBounds(window, toggle);
                var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(toggleBounds.Center));
                Assert.Contains(toggle, hit.GetSelfAndVisualAncestors());
                await ClickCanonicalCaptureControl(rig, window, surface, "assistant-workspace-toggle", WorkspaceOpen);
                await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                AssertOriginalViewportControl(window, OriginalComposerButton(window, "assistant-workspace-close"));
                Assert.Same(input, AssertOriginalComposer(window)); AssertRetainedDraft();
                await ClickCanonicalCaptureControl(rig, window, surface, "assistant-workspace-close", () => !WorkspaceOpen());
                await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                AssertOriginalViewportChrome(window); AssertRetainedDraft();
                Assert.Equal(pinnedFooter, OriginalViewportBounds(window, footer));
            }

            await ClickCanonicalCaptureControl(rig, window, surface, "assistant-save-draft", () => !surface.HasUnsavedChanges);
            var saved = await rig.Bridge.ReadConversationAsync(controller.Snapshot.ConversationBinding!, rig.OriginalTestCancellation);
            Assert.Equal(draft, saved.Draft!.Content);
            Assert.Equal(messages.Select(message => message.Id), saved.Messages.Select(message => message.Id));
            Assert.Empty(controller.Snapshot.Models); Assert.Null(controller.Snapshot.Conversation!.CanonicalTask);

            void AssertRetainedDraft()
            {
                Assert.Same(input, AssertOriginalComposer(window)); Assert.Same(actualBinding, controller.Snapshot.ConversationBinding);
                Assert.Equal(draft, input.Text); Assert.Equal(draft, surface.Bindings.Prompt);
                Assert.Equal(10, input.SelectionStart); Assert.Equal(18, input.SelectionEnd);
                Assert.Equal(originalCaret, input.CaretIndex); Assert.Equal("viewport", input.SelectedText);
                Assert.Equal(messages.Count, controller.Snapshot.Conversation!.Messages.Count);
            }
        });
        await rig.ReopenAsync();
        await WithActualMemorySurface(rig, async (window, surface, controller, _) =>
        {
            window.Width = 500; window.Height = 650;
            await OpenActualSavedMemoryConversation(rig, surface, original.Definition.Identity, original.Conversation.Id, window);
            await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
            AssertOriginalViewportChrome(window);
            Assert.Equal(draft, AssertOriginalComposer(window).Text);
            Assert.Equal(messages.Select(message => message.Id), controller.Snapshot.Conversation!.Messages.Select(message => message.Id));
            Assert.False(surface.HasUnsavedChanges);
        });
    });

    [AvaloniaFact]
    public async Task Assistant_shared_sidebar_keeps_original_routes_drafts_and_workspace_at_each_viewport()
    {
        var priorTheme = CuiSurfacePaletteCatalog.ActiveTheme;
        var priorAppearance = CuiThemeScopeApplier.DetectAppearance();
        var priorAccessibility = CuiThemeResourceApplier.PublishedAccessibility;
        try
        {
            CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Professional,
                accessibility: new CuiAccessibilitySettings { DisplayScale = 1 }, appearanceOverride: CuiAppearance.Dark);
            await RunAsync(async rig =>
            {
                var original = await rig.CreateAsync(new AssistantConfiguration
                { Name = "A deliberately long Assistant identity whose complete name stays available" });
                await rig.CreateAsync(new AssistantConfiguration { Name = "Another retained identity" });
                await WithActualMemorySurface(rig, async (window, surface, controller, _) =>
                {
                    window.Width = 1440; window.Height = 960;
                    await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                    var sidebar = OriginalViewportControl(window, "assistant-navigation");
                    AssertOriginalNavigationLane(window, surface);
                    Assert.Equal("Assistant", ChromeText(window, "assistant-space-home-name").Text);
                    Assert.Equal("space-assistant", ChromeText(window, "assistant-space-home-icon").Text);
                    Assert.Equal(900, (int)ChromeText(window, "assistant-space-home-name").FontWeight);

                    await OpenActualSavedMemoryConversation(rig, surface, original.Definition.Identity, original.Conversation.Id, window);
                    var binding = Assert.IsType<AssistantConversationBinding>(controller.Snapshot.ConversationBinding);
                    var input = AssertOriginalComposer(window);
                    const string draft = "Preserve this original Assistant draft during navigation.";
                    input.Text = draft; input.SelectionStart = 9; input.SelectionEnd = 13;
                    var selection = input.SelectedText;
                    var errors = new List<Exception>();
                    try
                    {
                        var selected = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), control =>
                            HasComposerId(control, "assistant-navigation-name") && control.Text == original.Definition.Configuration.Name);
                        Assert.Equal(800, (int)selected.FontWeight);
                        Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, selected.TextTrimming);
                        var other = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), control =>
                            HasComposerId(control, "assistant-navigation-name") && control.Text == "Another retained identity");
                        Assert.Equal(700, (int)other.FontWeight);

                        foreach (var width in new[] { 1440, 1000, 999, 760, 759, 400 })
                        {
                            window.Width = width;
                            await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                            AssertOriginalNavigationLane(window, surface);
                            AssertOriginalViewportChrome(window);
                            AssertRetained();
                            if (width >= 760)
                            {
                                Assert.Same(sidebar, OriginalViewportControl(window, "assistant-navigation"));
                                Assert.Equal(66d, OriginalViewportControl(window, "assistant-space-heading").Bounds.Height);
                                continue;
                            }
                            AssertNavigationClosed();
                            await ClickAssistantChromePointer(window, "assistant-navigation-toggle");
                            Assert.True(surface.Bindings.TryGetValue("ShowAssistantNavigation", out var opened) && opened is true);
                            Assert.Same(sidebar, OriginalViewportControl(window, "assistant-navigation"));
                            Assert.Same(window, TopLevel.GetTopLevel(sidebar));
                            Assert.True(sidebar.IsEffectivelyVisible);
                            var navigationClose = OriginalComposerButton(window, "assistant-navigation-close");
                            Assert.True(navigationClose.IsFocused);
                            Assert.True(ToolTip.GetIsOpen(navigationClose),
                                "Escape must close the drawer even while its focused close button owns a keyboard tooltip.");
                            Assert.False(ChromeFlag(surface, "ShowAssistantWorkspace"));
                            AssertOriginalViewportControl(window, sidebar);
                            AssertRetained();
                            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                            await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                            AssertNavigationClosed();
                            Assert.False(ToolTip.GetIsOpen(navigationClose));
                            Assert.True(OriginalComposerButton(window, "assistant-navigation-toggle").IsFocused);
                            await ClickAssistantChromePointer(window, "assistant-workspace-toggle");
                            Assert.True(ChromeFlag(surface, "ShowAssistantWorkspace"));
                            AssertNavigationClosed();
                            AssertRetained();
                            await ClickAssistantChromePointer(window, "assistant-workspace-close");
                            Assert.False(ChromeFlag(surface, "ShowAssistantWorkspace"));
                        }

                        window.Width = 1440;
                        await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                        await ClickAssistantChromePointer(window, "assistant-workspace-toggle");
                        Assert.True(ChromeFlag(surface, "ShowAssistantWorkspace"));
                        var retainedSidebar = OriginalViewportControl(window, "assistant-navigation");
                        await ClickCanonicalCaptureControl(rig, window, surface, "work-home", () => ChromeFlag(surface, "ShowHome"));
                        Assert.Same(retainedSidebar, OriginalViewportControl(window, "assistant-navigation"));
                        Assert.Same(binding, controller.Snapshot.ConversationBinding);
                        await ClickCanonicalCaptureControl(rig, window, surface, "assistant-navigation-create", () => ChromeFlag(surface, "ShowConfiguration"));
                        Assert.Same(retainedSidebar, OriginalViewportControl(window, "assistant-navigation"));
                        await ClickCanonicalCaptureControl(rig, window, surface, "configuration-back", () => ChromeFlag(surface, "ShowWork"));
                        Assert.True(ChromeFlag(surface, "ShowAssistantWorkspace"));
                        AssertRetained();
                        await ClickAssistantChromePointer(window, "assistant-workspace-close");

                        // Actual global accessibility publication, at unchanged physical width.
                        var shell = OriginalViewportControl(window, "assistant-shell-layout");
                        var fixedWidth = shell.Bounds.Width;
                        CuiThemeScopeApplier.ApplyGlobalTheme(CuiTheme.Professional,
                            accessibility: new CuiAccessibilitySettings { DisplayScale = 1.5 }, appearanceOverride: CuiAppearance.Dark);
                        await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                        Assert.Equal(fixedWidth, shell.Bounds.Width);
                        Assert.Equal(1.5d, CuiInterfaceScale.For(shell));
                        Assert.Equal(348d, retainedSidebar.Bounds.Width);
                        Assert.Equal(99d, OriginalViewportControl(window, "assistant-space-heading").Bounds.Height);
                        var scaledIcon = ChromeText(window, "assistant-space-home-icon");
                        Assert.Equal(37.5d, scaledIcon.Width);
                        Assert.Equal(37.5d, scaledIcon.Height);
                        Assert.True(scaledIcon.UseLayoutRounding);
                        var nativeIconSize = Avalonia.Layout.LayoutHelper.RoundLayoutSizeUp(
                            new Size(scaledIcon.Width, scaledIcon.Height), Avalonia.Layout.LayoutHelper.GetLayoutScale(scaledIcon));
                        Assert.Equal(nativeIconSize, scaledIcon.Bounds.Size);
                        Assert.Same(retainedSidebar, OriginalViewportControl(window, "assistant-navigation"));
                        AssertRetained();
                        Assert.Empty(controller.Snapshot.Models);
                        Assert.Null(controller.Snapshot.Conversation!.CanonicalTask);
                    }
                    catch (Exception error) { errors.Add(error); }
                    await SaveOriginalAssistantChromeDraftAsync(rig, window, surface, binding, input, draft, errors);
                    if (errors.Count != 0)
                        throw new AggregateException("Assistant chrome assertions and original draft save failures remain retained.", errors);

                    void AssertNavigationClosed()
                    {
                        Assert.True(surface.Bindings.TryGetValue("ShowAssistantNavigation", out var shown));
                        Assert.False(Assert.IsType<bool>(shown),
                            $"The source still publishes the drawer open; retained visibility={sidebar.IsVisible}, effective={sidebar.IsEffectivelyVisible}.");
                        // The authored sidebar is retained after its cell leaves native layout.
                        // Its detached native flag is not evidence of a rendered drawer.
                        Assert.Null(TopLevel.GetTopLevel(sidebar));
                        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Control>(), control =>
                            control.IsEffectivelyVisible && HasComposerId(control, "assistant-navigation"));
                    }

                    void AssertRetained()
                    {
                        Assert.Same(binding, controller.Snapshot.ConversationBinding);
                        Assert.Same(input, AssertOriginalComposer(window));
                        Assert.Equal(draft, input.Text); Assert.Equal(draft, surface.Bindings.Prompt);
                        Assert.Equal(selection, input.SelectedText);
                        Assert.Equal(original.Conversation.Id, controller.Snapshot.Conversation!.Conversation.Id);
                    }
                });
            });
        }
        finally
        {
            CuiThemeScopeApplier.ApplyGlobalTheme(priorTheme, accessibility: priorAccessibility, appearanceOverride: priorAppearance);
        }
    }

    [AvaloniaFact]
    public Task Assistant_production_bridge_uses_exact_Spaces_host_width_and_withdraws_stale_browse_targets() => RunAsync(async rig =>
    {
        var original = await rig.CreateAsync(new AssistantConfiguration { Name = "Mounted bridge identity" });
        await WithActualMemorySurface(rig, async (window, surface, controller, _) =>
        {
            var publicationToken = rig.OriginalTestCancellation;
            window.Width = 1000; window.Height = 960;
            await OpenActualSavedMemoryConversation(rig, surface, original.Definition.Identity, original.Conversation.Id, window);
            var binding = Assert.IsType<AssistantConversationBinding>(controller.Snapshot.ConversationBinding);
            var input = AssertOriginalComposer(window);
            input.Text = "Keep the exact mounted Assistant conversation draft.";
            var draft = input.Text;
            var hostActions = new AssistantChromeActionHost();
            var registry = new SpaceRegistry(new AssistantChromeSettings());
            var configured = await registry.CreateAsync("My Assistant space", cancellationToken: rig.OriginalTestCancellation);
            configured = await registry.UpdateAsync(configured with { IconKey = "space-shopping" }, configured.Revision, rig.OriginalTestCancellation);
            await registry.SetCurrentSpaceIdAsync(configured.Id, rig.OriginalTestCancellation);
            var spaces = new SpacesHomePage(registry, hostActions, SpacesHomePage.ImmediateReadinessInstance);
            var owner = new ContentControl();
            var replacement = new Border();
            var current = true;
            using var bridge = new AssistantSpacesChromeBridge(owner, surface, () => current);
            var errors = new List<Exception>();
            async Task AwaitNativeManagerPresentationAsync(bool managing, Func<Task> action)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void ObserveOriginalPresentation()
                {
                    try
                    {
                        if (surface.IsRetiring || !ReferenceEquals(spaces.SpaceWorkspaceContent, owner))
                        {
                            published.TrySetException(new InvalidOperationException("The original Assistant workspace owner changed during manager navigation."));
                            return;
                        }
                        var composerVisible = ReferenceEquals(TopLevel.GetTopLevel(input), window) && input.IsEffectivelyVisible;
                        var returnVisible = window.GetVisualDescendants().OfType<Button>().Any(button =>
                            button.IsEffectivelyVisible && HasComposerId(button, "manage-return"));
                        if (spaces.Controller.State.IsManaging == managing &&
                            (managing ? returnVisible && !composerVisible : !returnVisible && composerVisible))
                            published.TrySetResult();
                    }
                    catch (Exception failure) { published.TrySetException(failure); }
                }
                void OnNativeLayout(object? sender, EventArgs args) => ObserveOriginalPresentation();
                void OnOriginalInputAttachment(object? sender, VisualTreeAttachmentEventArgs args) => ObserveOriginalPresentation();

                // The command's controller receipt precedes the retained page observer.
                // Wait for the same input's real presentation, including attached-but-hidden entry.
                window.LayoutUpdated += OnNativeLayout;
                input.AttachedToVisualTree += OnOriginalInputAttachment;
                input.DetachedFromVisualTree += OnOriginalInputAttachment;
                try
                {
                    ObserveOriginalPresentation();
                    publicationToken.ThrowIfCancellationRequested();
                    await action();
                    ObserveOriginalPresentation();
                    var remaining = TimeSpan.FromSeconds(15) - timer.Elapsed;
                    if (remaining <= TimeSpan.Zero) throw new TimeoutException("The original Space manager presentation did not settle.");
                    await published.Task.WaitAsync(remaining, publicationToken);
                }
                finally
                {
                    window.LayoutUpdated -= OnNativeLayout;
                    input.AttachedToVisualTree -= OnOriginalInputAttachment;
                    input.DetachedFromVisualTree -= OnOriginalInputAttachment;
                }
            }
            try
            {
                window.Content = null; owner.Content = surface;
                window.Content = spaces;
                await spaces.ActivateAsync(rig.OriginalTestCancellation);
                // The fixture explicitly collapses the generic sidebar through its owner.
                // Production uses NativeAssistantsDesktopPage's existing owned-sidebar rule.
                if (ChromeFlag(spaces, "spaces.sidebarExpanded"))
                    await spaces.DispatchAsync("spaces.toggle-sidebar", null, rig.OriginalTestCancellation);
                bridge.Attach();
                Assert.True(spaces.TryMountSpaceWorkspace(owner));
                await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                Assert.True(surface.Bindings.TryGetValue("SpaceNavigationTarget", out var firstTarget));
                Assert.NotNull(firstTarget);
                Assert.Equal(configured.Name, ChromeText(window, "assistant-space-browse-name").Text);
                Assert.Equal(configured.IconKey, ChromeText(window, "assistant-space-browse-icon").Text);
                Assert.Equal(configured.Name + " · Browse Spaces", AutomationProperties.GetName(OriginalComposerButton(window, "assistant-space-browse")));

                foreach (var width in new[] { 1000, 999, 760, 759, 400, 1440 })
                {
                    window.Width = width;
                    await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                    Assert.Equal((double)width, spaces.Bounds.Width);
                    var shell = Assert.IsType<CuiContainerControl>(OriginalViewportControl(window, "assistant-shell-layout"));
                    var grid = Assert.IsType<Grid>(shell.Layout);
                    var expected = width < 760 ? 0 : width < 1000 ? 210 : 232;
                    Assert.Equal(expected * CuiInterfaceScale.For(shell), grid.ColumnDefinitions[0].ActualWidth);
                    Assert.True(shell.Bounds.Width < spaces.Bounds.Width,
                        "The bridge regression requires a real rail outside the Assistant layout.");
                    Assert.Same(binding, controller.Snapshot.ConversationBinding);
                    Assert.Equal(draft, input.Text);
                }

                // The real host publisher refreshes configured presentation without replacing
                // this exact Assistant surface, conversation or mounted chrome lease.
                configured = await registry.UpdateAsync(configured with { Name = "Renamed Assistant workspace", IconKey = "space-roleplay" }, configured.Revision, rig.OriginalTestCancellation);
                var acknowledgedSpace = configured;
                var metadataPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void ObserveCurrentSpaceHeading()
                {
                    if (surface.Bindings.TryGetValue("SpaceHeadingName", out var publishedName) &&
                        Equals(acknowledgedSpace.Name, publishedName) &&
                        surface.Bindings.TryGetValue("SpaceHeadingIcon", out var publishedIcon) &&
                        Equals(acknowledgedSpace.IconKey, publishedIcon))
                        metadataPublished.TrySetResult();
                }
                void ObserveActualSpaceHeading(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (ReferenceEquals(sender, surface.Bindings)) ObserveCurrentSpaceHeading();
                }
                // The controller read owns its snapshot; the retained page observer owns
                // the later native publication. Observe that publication before asserting it.
                surface.Bindings.PropertyChanged += ObserveActualSpaceHeading;
                try
                {
                    ObserveCurrentSpaceHeading();
                    await spaces.Controller.LoadAsync(publicationToken);
                    await metadataPublished.Task.WaitAsync(TimeSpan.FromSeconds(15), publicationToken);
                }
                finally { surface.Bindings.PropertyChanged -= ObserveActualSpaceHeading; }
                await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                Assert.Equal(configured.Name, ChromeText(window, "assistant-space-browse-name").Text);
                Assert.Equal(configured.IconKey, ChromeText(window, "assistant-space-browse-icon").Text);
                Assert.True(surface.Bindings.TryGetValue("SpaceNavigationTarget", out var refreshedTarget));
                Assert.Same(firstTarget, refreshedTarget);
                Assert.Same(binding, controller.Snapshot.ConversationBinding);
                Assert.Equal(draft, input.Text);

                await AwaitNativeManagerPresentationAsync(true, () => ClickAssistantChromePointer(window, "assistant-space-browse"));
                Assert.True(spaces.Controller.State.IsManaging);
                Assert.Same(owner, spaces.SpaceWorkspaceContent);
                Assert.Equal(configured.Id, Assert.Single(spaces.Controller.State.CustomSpaces).Id);
                await AwaitNativeManagerPresentationAsync(false, () =>
                    spaces.DispatchAsync("spaces.manage", null, rig.OriginalTestCancellation).AsTask());
                await FlushNativeMemoryUi(window);
                Assert.False(spaces.Controller.State.IsManaging);
                Assert.Same(owner, spaces.SpaceWorkspaceContent);
                Assert.Same(input, AssertOriginalComposer(window));

                Assert.True(spaces.TryMountSpaceWorkspace(replacement));
                await FlushNativeMemoryUi(window);
                Assert.False(ChromeFlag(surface, "HasSpaceNavigation"));
                await surface.Bindings.DispatchAsync("assistants.spaces.browse", firstTarget, rig.OriginalTestCancellation);
                Assert.False(spaces.Controller.State.IsManaging);
                window.Width = 999;
                await FlushNativeMemoryUi(window);
                Assert.False(ChromeFlag(surface, "HasSpaceNavigation"));
                Assert.True(spaces.TryMountSpaceWorkspace(owner));
                await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                Assert.True(surface.Bindings.TryGetValue("SpaceNavigationTarget", out var nextTarget));
                Assert.NotNull(nextTarget); Assert.NotSame(firstTarget, nextTarget);
                await surface.Bindings.DispatchAsync("assistants.spaces.browse", firstTarget, rig.OriginalTestCancellation);
                Assert.False(spaces.Controller.State.IsManaging);

                current = false;
                await surface.Bindings.DispatchAsync("assistants.spaces.browse", nextTarget, rig.OriginalTestCancellation);
                Assert.False(spaces.Controller.State.IsManaging);
                bridge.Dispose();
                configured = await registry.UpdateAsync(configured with { Name = "Detached metadata" }, configured.Revision, rig.OriginalTestCancellation);
                await spaces.Controller.LoadAsync(rig.OriginalTestCancellation);
                window.Width = 1100;
                await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
                Assert.False(ChromeFlag(surface, "HasSpaceNavigation"));
                Assert.Equal("Assistant", ChromeText(window, "assistant-space-home-name").Text);
                Assert.Equal("space-assistant", ChromeText(window, "assistant-space-home-icon").Text);
                Assert.True(surface.Bindings.TryGetValue("SpaceHeadingName", out var detachedName));
                Assert.Equal("Assistant", detachedName);
                Assert.Same(binding, controller.Snapshot.ConversationBinding);
                Assert.Equal(draft, input.Text);
                Assert.Equal(0, hostActions.Calls);
            }
            catch (Exception error) { errors.Add(error); }
            finally
            {
                try
                {
                    bridge.Dispose();
                    if (ReferenceEquals(spaces.SpaceWorkspaceContent, owner)) spaces.ClearSpaceWorkspace(owner);
                    else if (ReferenceEquals(spaces.SpaceWorkspaceContent, replacement)) spaces.ClearSpaceWorkspace(replacement);
                    window.Content = null; owner.Content = null; window.Content = surface;
                }
                catch (Exception error) { errors.Add(error); }
                try { await spaces.CloseAndDrainAsync(); }
                catch (Exception error) { errors.Add(error); }
            }
            await SaveOriginalAssistantChromeDraftAsync(rig, window, surface, binding, input, draft, errors);
            if (errors.Count != 0) throw new AggregateException("Assistant host bridge and original cleanup failures.", errors);
        });
    });

    private static bool ChromeFlag(AssistantsNativeCuiSurface surface, string key) =>
        surface.Bindings.TryGetValue(key, out var value) && value is true;
    private static bool ChromeFlag(SpacesHomePage page, string key) =>
        page.TryGetValue(key, out var value) && value is true;
    private static TextBlock ChromeText(Window window, string id) => Assert.Single(
        window.GetVisualDescendants().OfType<TextBlock>(), control => control.IsEffectivelyVisible && HasComposerId(control, id));

    private static async Task SaveOriginalAssistantChromeDraftAsync(Rig rig, Window window,
        AssistantsNativeCuiSurface surface, AssistantConversationBinding binding, TextBox input,
        string expectedDraft, List<Exception> failures)
    {
        try
        {
            var selection = (input.CaretIndex, input.SelectionStart, input.SelectionEnd);
            Assert.Same(binding, surface.OriginalController.Snapshot.ConversationBinding);
            Assert.Equal(expectedDraft, input.Text);
            Assert.Equal(expectedDraft, surface.Bindings.Prompt);
            // Use the actual save owner even after a UI assertion fails. Never clear
            // the unsent buffer or replace an earlier failure with a cleanup outcome.
            Assert.True(await surface.PrepareToCloseAsync(rig.OriginalTestCancellation));
            var saved = await rig.Bridge.ReadConversationAsync(binding, rig.OriginalTestCancellation);
            Assert.Equal(binding.Conversation.Id, saved.Conversation.Id);
            Assert.Equal(expectedDraft, saved.Draft?.Content);
            await FlushNativeMemoryUi(window);
            Assert.Same(binding, surface.OriginalController.Snapshot.ConversationBinding);
            Assert.Same(input, AssertOriginalComposer(window));
            Assert.Equal(expectedDraft, input.Text);
            Assert.Equal(selection, (input.CaretIndex, input.SelectionStart, input.SelectionEnd));
            Assert.False(surface.HasUnsavedChanges);
        }
        catch (Exception failure) { failures.Add(failure); }
    }

    private static async Task ClickAssistantChromePointer(Window window, string id)
    {
        var button = OriginalComposerButton(window, id);
        Assert.True(button.IsEffectivelyEnabled);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("The actual Assistant chrome control is detached.");
        // The real headless pointer entry commits queued layout/render work before
        // querying the compositor hit tree; UpdateLayout alone does not commit it.
        window.MouseMove(point);
        var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(point));
        Assert.Contains(button, hit.GetSelfAndVisualAncestors());
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
        await FlushNativeMemoryUi(window); await FlushNativeMemoryUi(window);
    }

    private sealed class AssistantChromeSettings : IVersionedSettingsStore
    {
        private readonly Dictionary<string, object> _values = [];
        public Task<T?> GetAsync<T>(string key, CancellationToken token) where T : class =>
            Task.FromResult(_values.TryGetValue(key, out var value) ? value as T : null);
        public Task SetAsync<T>(string key, T value, CancellationToken token) where T : class
        { _values[key] = value; return Task.CompletedTask; }
        public Task RemoveAsync(string key, CancellationToken token)
        { _values.Remove(key); return Task.CompletedTask; }
        public Task<SettingsExportManifest> ExportAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<SettingsImportResult> ImportAsync(SettingsExportManifest manifest, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class AssistantChromeActionHost : ISpacesActionHost
    {
        internal int Calls { get; private set; }
        public Task ExecuteAsync(SpacesAction action, CancellationToken cancellationToken = default)
        { Calls++; throw new InvalidOperationException("Chrome cannot invent a second Assistant route or resource action."); }
    }

    private static void AssertOriginalNavigationLane(Window window, AssistantsNativeCuiSurface surface)
    {
        var layout = Assert.IsType<CuiContainerControl>(OriginalViewportControl(window, "assistant-shell-layout"));
        var grid = Assert.IsType<Grid>(layout.Layout);
        var expected = (layout.Bounds.Width < 760 ? 0d : layout.Bounds.Width < 1000 ? 210d : 232d) * CuiInterfaceScale.For(layout);
        object? Field(object? owner, string name) => owner?.GetType().GetField(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(owner);
        var keyboard = Field(surface, "_workspaceKeyboard");
        var ownedLayout = Field(keyboard, "_shellLayout") as Control;
        var work = Field(keyboard, "_work") as ContentControl;
        var stored = CuiPropertyPresentation.TryGetExisting(layout, out var properties)
            ? properties!.Resolve("ColumnSizes") : null;
        string Value(string name) => surface.Bindings.TryGetValue(name, out var value) ? value?.ToString() ?? "null" : "missing";
        var detail = $"Initial native navigation lane: expected={expected}, actual={grid.ColumnDefinitions[0].ActualWidth}, " +
            $"definition={grid.ColumnDefinitions[0].Width}, layout={layout.Bounds}, Name={layout.Name}, " +
            $"ColumnSizes={stored?.Value}, level={stored?.Level}, source={stored?.Source}, " +
            $"keyboard={keyboard?.GetType().Name ?? "null"}, sameLayout={ReferenceEquals(layout, ownedLayout)}, " +
            $"ownedLayout={ownedLayout?.Name ?? "null"}/{ownedLayout?.Bounds}, workContent={work?.Content?.GetType().Name ?? "null"}, " +
            $"ShowWork={Value("ShowWork")}, ShowNavigation={Value("ShowAssistantNavigation")}, " +
            $"Workspace={Value("ShowAssistantWorkspace")}, identity={Value("WorkspaceAssistantIdentity")}.";
        Assert.True(ReferenceEquals(layout, ownedLayout) && stored?.Level == CuiPropertyLevel.Overlay &&
            grid.ColumnDefinitions[0].Width.Value == expected && grid.ColumnDefinitions[0].ActualWidth == expected, detail);
    }

    private static Control OriginalViewportControl(Window window, string id) => Assert.Single(
        window.GetVisualDescendants().OfType<CuiContainerControl>(), value => value.IsEffectivelyVisible && HasComposerId(value, id));

    private static Rect OriginalViewportBounds(Window window, Control control) => new(
        control.TranslatePoint(default, window) ?? throw new InvalidOperationException("The original viewport control is detached."), control.Bounds.Size);

    private static void AssertOriginalViewportControl(Window window, Control control)
    {
        Assert.True(control.IsEffectivelyVisible);
        var bounds = OriginalViewportBounds(window, control);
        Assert.True(bounds.Width > 0 && bounds.Height > 0);
        Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= window.ClientSize.Width + 1 && bounds.Bottom <= window.ClientSize.Height + 1,
            $"{CuiRuntimeIdentity.GetStableId(control) ?? control.GetType().Name} must fit inside the initial {window.ClientSize} viewport; actual bounds {bounds}.");
    }

    private static void AssertOriginalViewportChrome(Window window, bool task = false)
    {
        // Geometry is asserted before any BringIntoView, so a whole-page scroller cannot satisfy this test accidentally.
        AssertOriginalViewportControl(window, AssertOriginalComposer(window));
        AssertOriginalViewportControl(window, OriginalViewportControl(window, "assistant-composer-footer"));
        foreach (var id in new[] { "new-conversation", "assistant-workspace-toggle", "conversation-attach-file",
            "assistant-save-draft", "conversation-refresh-models", "conversation-model-settings" })
            AssertOriginalViewportControl(window, OriginalComposerButton(window, id));
        foreach (var id in task ? new[] { "assistant-start-task", "assistant-steer", "assistant-queue", "assistant-stop" } : new[] { "assistant-send" })
            AssertOriginalViewportControl(window, OriginalComposerButton(window, id));
        foreach (var name in new[] { "Selected model", "Model availability help" })
            AssertOriginalViewportControl(window, Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), value =>
                value.IsEffectivelyVisible && AutomationProperties.GetName(value) == name));
    }

    private static TextBox AssertOriginalComposer(Window window) => Assert.Single(
        window.GetVisualDescendants().OfType<TextBox>(), value => value.IsEffectivelyVisible &&
        AutomationProperties.GetName(value) == "Message to your Assistant");
    private static Button OriginalComposerButton(Window window, string id) => Assert.Single(
        window.GetVisualDescendants().OfType<Button>(), value => value.IsEffectivelyVisible && HasComposerId(value, id));
    private static bool HasComposerId(Control value, string id) => CuiRuntimeIdentity.GetStableId(value) is { } actual &&
        (actual == "id:" + id || actual.EndsWith("/id:" + id, StringComparison.Ordinal));
}
#endif
