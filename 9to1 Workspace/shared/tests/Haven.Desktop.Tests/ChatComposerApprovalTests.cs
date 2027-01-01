using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatComposerOptionsAtlasTests
{
    // Approval rows are repeated 9UI controls. The accessible name identifies
    // the permission, while the authored control ID is shared by every row.
    internal static Button ApprovalChoice(Control panel, ConversationApprovalLevel level)
    {
        var title = ConversationApprovalPolicyService.Label(level) + (level switch
        {
            ConversationApprovalLevel.AlwaysAsk => " (Default)",
            ConversationApprovalLevel.AllowAllActions => " (Not Recommended)",
            _ => ""
        });
        return Assert.Single(Find<Control>(panel, "approval-menu").GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetName(button) == title);
    }

    private static OptionsSource ApprovalSource(ConversationApprovalLevel level = ConversationApprovalLevel.AlwaysAsk)
    {
        var source = new OptionsSource();
        source.Owner!.State = source.Owner.State with
        {
            SupportsApprovalPolicy = true,
            CanChangeApprovalPolicy = true,
            ApprovalPolicy = new(Guid.NewGuid(), level, 3)
        };
        return source;
    }

    [AvaloniaTheory]
    [InlineData("Glow", 400)]
    [InlineData("Glow", 1440)]
    [InlineData("Professional", 400)]
    [InlineData("Professional", 1440)]
    public async Task Atlas_approval_rows_change_the_exact_conversation_policy_without_changing_action_scope(string theme, int width)
    {
        var source = ApprovalSource();
        await using var rig = await OptionsRig.CreateAsync(theme, width, 760, _token, source);
        try
        {
            rig.View.Bindings.SetFloatingOptionsEntryPoint(true);
            await rig.SettleAsync();
            var originalDraft = source.Draft;
            var chip = Assert.Single(source.Chips);
            var button = Find<Button>(rig.View, "permissions-button");
            Assert.Equal("Permissions: Always Ask", AutomationProperties.GetName(button));
            await rig.ClickAsync(button);
            var panel = rig.Panel;
            Assert.Same(button, rig.View.OptionsPopup!.PlacementTarget);
            Assert.InRange(panel.Bounds.Width, 1, Math.Min(390, width - 24) + 1);
            Assert.False(Find<Control>(panel, "options-scroll-body").IsEffectivelyVisible);
            Assert.False(Find<Control>(panel, "options-footer").IsEffectivelyVisible);
            var levels = new[]
            {
                ConversationApprovalLevel.BlockAllActions, ConversationApprovalLevel.AlwaysAsk,
                ConversationApprovalLevel.AllowBasicCommands, ConversationApprovalLevel.AutoReview,
                ConversationApprovalLevel.TrustedAccess, ConversationApprovalLevel.AllowAllActions
            };
            Assert.Equal(levels, Enum.GetValues<ConversationApprovalLevel>());
            var rows = levels.Select(level => ApprovalChoice(panel, level)).ToArray();
            Assert.Equal(rows, Find<Control>(panel, "approval-menu").GetVisualDescendants()
                .OfType<Button>().Where(rows.Contains));
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Permission saved for this chat.");
            for (var i = 0; i < rows.Length; ++i)
            {
                var row = rows[i];
                row.BringIntoView();
                await rig.SettleAsync();
                AssertReachable(panel, row);
                Assert.True(row.Bounds.Height >= 52);
                var labels = row.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
                Assert.Contains(ConversationApprovalPolicyService.Description(levels[i]), labels);
                Assert.Equal(levels[i] == ConversationApprovalLevel.AlwaysAsk, labels.Contains("✓"));
                var vector = Assert.IsType<DrawingImage>(Assert.Single(row.GetVisualDescendants().OfType<Image>()).Source);
                var drawings = Assert.IsType<DrawingGroup>(vector.Drawing).Children.OfType<GeometryDrawing>().ToArray();
                Assert.NotEmpty(drawings);
                Assert.All(drawings, drawing => Assert.Same(row.Foreground, drawing.Brush));
            }
            await rig.ClickAsync(ApprovalChoice(panel, ConversationApprovalLevel.AllowBasicCommands));
            Assert.Null(rig.View.OptionsPopup);
            Assert.Equal(1, source.Owner!.ApprovalCalls);
            Assert.Equal(ConversationApprovalLevel.AllowBasicCommands, source.Owner.State.ApprovalPolicy!.Level);
            Assert.Equal(4, source.Owner.State.ApprovalPolicy.Revision);
            Assert.Equal("Permissions: Allow Basic Commands", AutomationProperties.GetName(button));
            Assert.Equal(0, source.ActionModeWrites);
            Assert.Equal(ChatActionMode.AllowBasicActions, source.ActionMode);
            Assert.Equal(originalDraft, source.Draft);
            Assert.Same(chip, Assert.Single(source.Chips));
            await rig.ClickAsync(button);
            Assert.Contains(ApprovalChoice(rig.Panel, ConversationApprovalLevel.AllowBasicCommands).GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "✓");
            Assert.DoesNotContain(ApprovalChoice(rig.Panel, ConversationApprovalLevel.AlwaysAsk).GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "✓");
            await rig.DismissOptionsAsync();
            Assert.Equal(1, source.Owner.ApprovalCalls);
        }
        catch (Exception error) { rig.TestFailure = error; throw; }
    }

    [AvaloniaFact]
    public async Task A_stale_rendered_policy_revision_refuses_before_the_original_writer_is_called()
    {
        var source = ApprovalSource();
        await using var rig = await OptionsRig.CreateAsync("Glow", 720, 760, _token, source);
        try
        {
            rig.View.Bindings.SetFloatingOptionsEntryPoint(true);
            await rig.SettleAsync();
            await rig.ClickAsync(Find<Button>(rig.View, "permissions-button"));
            var current = source.Owner!.State.ApprovalPolicy!;
            source.Owner.State = source.Owner.State with { ApprovalPolicy = current with { Revision = current.Revision + 1 } };
            Assert.False(rig.View.Bindings.IsActionAvailable("composer.set-approval-policy"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                rig.View.Bindings.DispatchAsync("composer.set-approval-policy", "TrustedAccess", _token).AsTask());
            Assert.Equal(0, source.Owner.ApprovalCalls);
            Assert.Equal(ConversationApprovalLevel.AlwaysAsk, source.Owner.State.ApprovalPolicy!.Level);
            rig.View.RefreshSurface();
            await rig.SettleAsync();
            Assert.Null(rig.View.OptionsPopup);
        }
        catch (Exception error) { rig.TestFailure = error; throw; }
    }

    [AvaloniaFact]
    public async Task A_late_original_write_updates_its_own_conversation_and_never_relabels_a_replacement()
    {
        var source = ApprovalSource();
        var old = source.Owner!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        old.ApprovalWrite = (_, _) => { entered.TrySetResult(); return new(held.Task); };
        await using var rig = await OptionsRig.CreateAsync("Professional", 720, 760, _token, source);
        rig.Release = () => held.TrySetResult();
        try
        {
            rig.View.Bindings.SetFloatingOptionsEntryPoint(true);
            await rig.SettleAsync();
            await rig.ClickAsync(Find<Button>(rig.View, "permissions-button"));
            ApprovalChoice(rig.Panel, ConversationApprovalLevel.TrustedAccess).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var actual = rig.View.CaptureOriginalActionSettlement();
            rig.AdditionalOriginals.Add(actual);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), _token);
            Assert.False(actual.IsCompleted);
            source.Owner = ApprovalSource().Owner;
            source.ActionIdentity = Guid.NewGuid();
            rig.View.RefreshSurface();
            held.SetResult();
            await actual.WaitAsync(TimeSpan.FromSeconds(5), _token);
            await rig.SettleAsync();
            Assert.Equal(ConversationApprovalLevel.TrustedAccess, old.State.ApprovalPolicy!.Level);
            Assert.Equal(ConversationApprovalLevel.AlwaysAsk, source.Owner!.State.ApprovalPolicy!.Level);
            Assert.Equal(0, source.Owner.ApprovalCalls);
            Assert.Equal("Permissions: Always Ask", AutomationProperties.GetName(Find<Button>(rig.View, "permissions-button")));
            Assert.Equal(0, source.ActionModeWrites);
        }
        catch (Exception error) { rig.TestFailure = error; throw; }
    }

    [AvaloniaFact]
    public async Task Safety_withdrawal_blocks_even_a_synthetic_approval_choice_from_the_open_menu()
    {
        var source = ApprovalSource();
        await using var rig = await OptionsRig.CreateAsync("Glow", 720, 760, _token, source);
        try
        {
            rig.View.Bindings.SetFloatingOptionsEntryPoint(true);
            await rig.SettleAsync();
            await rig.ClickAsync(Find<Button>(rig.View, "permissions-button"));
            source.IsSafetyLocked = true;
            Assert.False(rig.View.Bindings.IsActionAvailable("composer.set-approval-policy"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                rig.View.Bindings.DispatchAsync("composer.set-approval-policy", "TrustedAccess", _token).AsTask());
            Assert.Equal(0, source.Owner!.ApprovalCalls);
            Assert.Equal("Keep the exact pending draft.", source.Draft);
        }
        catch (Exception error) { rig.TestFailure = error; throw; }
    }
}
