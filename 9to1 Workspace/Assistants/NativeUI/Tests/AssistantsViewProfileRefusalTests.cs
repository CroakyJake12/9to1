using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Assistants.Core;
using Xunit;

namespace HavenOS.Apps.Assistants.NativeUI.Tests;

public sealed class AssistantsViewProfileRefusalTests
{
    private static AssistantDefinitionSnapshot CreateDefinition() => new(
        new("personal", "personal", "assistant-view-profile"),
        1,
        ConfiguredIdentityKind.Assistant,
        new() { Name = "9-Gineer", Description = "Helper", Enabled = true, Archived = false },
        []);

    [Fact]
    public async Task ViewProfile_is_disabled_and_completes_without_fault_while_streaming()
    {
        var dispatched = new List<string>();
        var bindings = new AssistantsCuiBindings(
            (command, _, _) => { dispatched.Add(command); return ValueTask.CompletedTask; },
            action => action(),
            () => true);
        var definition = CreateDefinition();
        bindings.ApplySnapshot(AssistantsWorkspaceSnapshot.Empty with
        {
            Revision = 1,
            SelectedAssistant = definition,
            Assistants = [definition]
        });

        AssistantsCuiBindings.AssistantRow CurrentRow()
        {
            Assert.True(bindings.TryGetValue("Assistants", out var value));
            return Assert.IsType<AssistantsCuiBindings.AssistantRow>(Assert.Single((AssistantsCuiBindings.AssistantRow[])value!));
        }

        var idleRow = CurrentRow();
        Assert.True(idleRow.CanOpen);
        Assert.True(idleRow.CanViewProfile);
        Assert.True(bindings.TryGetItemValue(idleRow, "CanViewProfile", out var idleCanView));
        Assert.Equal(true, idleCanView);

        bindings.SetStreaming(true);

        var streamingRow = CurrentRow();
        Assert.True(streamingRow.CanOpen);
        Assert.False(streamingRow.CanViewProfile);
        Assert.True(bindings.TryGetItemValue(streamingRow, "CanViewProfile", out var streamingCanView));
        Assert.Equal(false, streamingCanView);

        // Pre-effect UI unavailability must never return a faulted ValueTask that
        // CuiControlLoader retains and poisons close/tab retirement.
        await bindings.DispatchAsync("assistants.profile.open", streamingRow);
        await bindings.DispatchAsync("assistants.profile.current", null);

        Assert.Empty(dispatched);
        Assert.True(bindings.TryGetValue("ConversationStatus", out var status));
        Assert.Contains("reply", Assert.IsType<string>(status), StringComparison.OrdinalIgnoreCase);

        bindings.SetStreaming(false);
        Assert.True(CurrentRow().CanViewProfile);
    }

    [Fact]
    public async Task Unavailable_action_does_not_fault_when_busy()
    {
        var dispatched = new List<string>();
        var bindings = new AssistantsCuiBindings(
            (command, _, _) => { dispatched.Add(command); return ValueTask.CompletedTask; },
            action => action(),
            () => true);
        var definition = CreateDefinition();
        bindings.ApplySnapshot(AssistantsWorkspaceSnapshot.Empty with
        {
            Revision = 1,
            SelectedAssistant = definition,
            Assistants = [definition],
            IsLoading = true
        });

        Assert.True(bindings.TryGetValue("Assistants", out var value));
        var row = Assert.IsType<AssistantsCuiBindings.AssistantRow>(Assert.Single((AssistantsCuiBindings.AssistantRow[])value!));
        Assert.False(row.CanOpen);
        Assert.False(row.CanViewProfile);

        await bindings.DispatchAsync("assistants.profile.open", row);

        Assert.Empty(dispatched);
        Assert.True(bindings.TryGetValue("ConversationStatus", out var status));
        Assert.Contains("unavailable", Assert.IsType<string>(status), StringComparison.OrdinalIgnoreCase);
    }
}
