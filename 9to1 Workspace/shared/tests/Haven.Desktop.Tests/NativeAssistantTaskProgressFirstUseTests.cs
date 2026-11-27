#if !ANDROID
using System.Runtime.ExceptionServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Assistants.NativeUI;
using Xunit;

namespace HavenOS.Apps.Assistants.Memory.Tests;

public sealed partial class AssistantOriginalMemoryTests
{
    private static readonly List<object[]> FailedTaskProgressOwners = [];
    [AvaloniaFact]
    public async Task Task_without_live_original_refuses_follow_ups_and_preserves_the_saved_draft_on_reopen()
    {
        TaskProgressGraph? graph = null;
        var rig = new Rig(configuredTaskFactory: actual => (graph = new(actual)).Tasks,
            closeConfiguredTasks: () => graph?.CloseAsync() ?? Task.CompletedTask);
        var failures = new List<Exception>();
        try
        {
            await rig.InitializeAsync(true);
            var definition = await rig.Bridge.CreateAsync(ConfiguredIdentityKind.Assistant,
                new() { Name = "Fictional progress helper" }, Guid.NewGuid(), Token);
            var binding = await rig.Bridge.CreateConversationAsync(definition.Identity, definition.Revision,
                Guid.NewGuid(), "Fictional planned work", Guid.NewGuid(), Token, AssistantConversationKind.Task);
            var begin = graph!.Tasks.BeginAuthorizedAsync(binding.Conversation.Id, Guid.NewGuid(),
                "Review a fictional draft when a model becomes available", TaskExecutionDurability.PersistedPlan, [], Token);
            rig.Retain(begin); var begun = await begin;
            Assert.NotNull(begun.OwnerBinding); Assert.Empty(begun.Attempts); Assert.Empty(begun.Plan);
            Assert.Equal((await rig.Profiles.GetCurrentAsync(Token))!.ActorId, begun.OwnerBinding!.ActorId);
            const string unavailable = "The live original task input owner is unavailable; the draft has not been submitted.";
            await WithActualMemorySurface(rig, async (window, surface, controller, management) =>
            {
                window.Width = 1320; window.Height = 960;
                await OpenActualSavedMemoryConversation(surface, definition.Identity, binding.Conversation.Id, window);
                AssertTaskText(window, begun.PromptSummary); AssertTaskText(window, "No model attempt has started.");
                AssertTaskText(window, "No recovery checkpoint has been saved.");
                var input = AssertOriginalComposer(window);
                input.Text = "First review the introduction.";
                await ClickCanonicalCaptureControl(window, surface, "assistant-steer", () =>
                    controller.Snapshot.Error == unavailable && !controller.Snapshot.IsLoading &&
                    surface.Bindings.IsActionAvailable("assistants.task.queue") == true);
                await FlushNativeMemoryUi(window);
                AssertTaskText(window, unavailable);
                Assert.Equal("First review the introduction.", input.Text);
                Assert.Empty(controller.Snapshot.Work!.CanonicalTask!.Steers);
                Assert.Equal(begun.PersistenceRevision, controller.Snapshot.Work.CanonicalTask.PersistenceRevision);
                var beforeQueue = controller.Snapshot.Revision;
                input.Text = "Then review the conclusion.";
                await ClickCanonicalCaptureControl(window, surface, "assistant-queue", () =>
                    controller.Snapshot.Revision > beforeQueue && controller.Snapshot.Error == unavailable &&
                    !controller.Snapshot.IsLoading && surface.Bindings.IsActionAvailable("assistants.task.steer") == true);
                await FlushNativeMemoryUi(window);
                AssertTaskText(window, unavailable);
                Assert.Equal("Then review the conclusion.", input.Text);
                Assert.Empty(controller.Snapshot.Work.CanonicalTask.Queue);
                Assert.Empty(controller.Snapshot.Work.CanonicalTask.Attempts);
                Assert.Equal(begun.PersistenceRevision, controller.Snapshot.Work.CanonicalTask.PersistenceRevision);
                await ClickCanonicalCaptureControl(window, surface, "assistant-save-draft", () => !surface.HasUnsavedChanges);
                await ClickCanonicalCaptureControl(window, surface, "new-conversation", () =>
                    controller.Snapshot.ConversationBinding is { } opened && opened.Conversation.Id != binding.Conversation.Id &&
                    surface.Bindings.TryGetValue("HasTaskProgress", out var shown) && shown is false &&
                    surface.Bindings.IsActionAvailable("assistants.open") == true);
                Assert.True(surface.Bindings.TryGetValue("HasTaskProgress", out var progress)); Assert.False(Assert.IsType<bool>(progress));
                // Reopen the saved conversation in the SAME actual authenticated
                // Home session. A fresh process actor needs canonical renewal;
                // this UI control does not forge that separate recovery proof.
                await OpenActualSavedMemoryConversation(surface, definition.Identity, binding.Conversation.Id, window);
                var current = controller.Snapshot.Work!.CanonicalTask!;
                Assert.Equal(begun.TaskId, current.TaskId); Assert.Equal(begun.ExecutionId, current.ExecutionId);
                Assert.Empty(current.Steers); Assert.Empty(current.Queue);
                Assert.Equal(begun.PersistenceRevision, current.PersistenceRevision);
                AssertTaskText(window, begun.PromptSummary);
                Assert.Empty(current.Attempts); Assert.Null(current.CheckpointId);
                Assert.Empty(controller.Snapshot.Conversation!.Messages);
                Assert.Equal("Then review the conclusion.", AssertOriginalComposer(window).Text);
            });
        }
        catch (Exception cause) { failures.Add(cause); }
        Task? close = null;
        try { close = rig.CloseAsync(); rig.Retain(close); await close; }
        catch (Exception cause) { failures.Add(close?.Exception ?? cause); }
        if (failures.Count != 0)
            lock (FailedTaskProgressOwners) FailedTaskProgressOwners.Add([rig, graph!, failures]);
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count != 0) throw new AggregateException("Actual Task progress fixture and sources remain retained.", failures);
    }

    private static void AssertTaskText(Window window, string text) => Assert.Contains(
        window.GetVisualDescendants().OfType<TextBlock>(), value => value.IsEffectivelyVisible && value.Text == text);

    // The production authority issues the real Task owner from the SAME current
    // Home actor. No provider, attempt, tool result or permission is invented.
    private sealed class TaskProgressGraph
    {
        internal TaskExecutionCoordinator Tasks { get; }
        private readonly TaskRunPermissionAuthority _authority;
        private readonly ExecutionEventHub _events;
        private readonly ModelProviderRegistry _registry = new([]);
        private readonly ProviderConfigurationStore _providers;
        private readonly List<Task> _originals = [];
        private Task? _close;
        internal TaskProgressGraph(Rig rig, IAuthenticatedResourceActorSource? actualTaskActors = null)
        {
            var paths = new Paths(rig.Root);
            _providers = new(paths);
            _authority = new(actualTaskActors ?? rig.Profiles, _registry, _providers, new PrivacyPreferenceStore(paths),
                new ModelPermissionEvaluator(new VersionedModelPermissionStore(new VersionedAtomicSettingsStore(paths))));
            _events = new(new ExecutionEventRepository(rig.Database));
            Tasks = new(new TaskExecutionRepository(rig.Database), _events, admissionAuthority: _authority);
        }
        internal Task CloseAsync() => _close ??= CloseBody();
        private async Task CloseBody()
        {
            // Seal new admission even when an existing producer's join fails.
            // Unknown producers retain their dependent event/registry owners.
            _authority.RequestOriginalAdmissionSeal();
            await Join(Tasks.CloseAndSuspendOriginalProducersAsync);
            await Join(() => _events.DisposeAsync().AsTask());
            await Join(_registry.CloseOriginalCataloguesAndDrainAsync);
            _providers.Dispose();
        }
        private async Task Join(Func<Task> acquire)
        {
            var actual = acquire(); _originals.Add(actual);
            try { await actual; }
            catch (Exception cause) { ExceptionDispatchInfo.Capture(actual.Exception ?? cause).Throw(); throw; }
        }
    }
}
#endif
