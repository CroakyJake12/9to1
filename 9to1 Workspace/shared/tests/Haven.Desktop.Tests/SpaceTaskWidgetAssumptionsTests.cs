using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Tasks;
using HavenOS.Apps.Spaces.Tasks;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Assumptions_bank_filters_confirms_corrects_and_applies_with_persistence()
    {
        var token = TestContext.Current.CancellationToken;
        await using var rig = new Rig(temporary: false);
        await rig.RunAsync(tools: false);
        var originalTask = rig.Service.CurrentCanonicalTask!;
        var spaces = new SpaceRegistry(new ObservationSettings());
        var space = await spaces.CreateAsync("Assumptions bank", cancellationToken: token);
        var conversation = rig.Conversation with
        {
            Mode = HavenMode.Tasks,
            Kind = ConversationKind.Task,
            SpaceId = space.Id,
            IsTemporary = false
        };
        rig.Conversations.Current = conversation;
        var source = new SpaceTaskWorkspaceService(spaces, rig.Conversations, rig.Tasks);

        var now = DateTimeOffset.Now;
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var store = new AssumptionsMemoryStore();
        var key = $"task-assumptions:{originalTask.TaskId:N}";
        var bank = new AssumptionBankDto
        {
            Assumptions =
            [
                new AssumptionDto
                {
                    Id = firstId,
                    Proposition = "The venue holds 200 guests",
                    Support = "Tentative",
                    Review = "Unreviewed",
                    Priority = "High",
                    Scope = "This event",
                    SourceRevision = 1,
                    Revision = 1,
                    RecordedBy = "Assistant",
                    RecordedAt = now,
                    ProjectLabel = "Spring fair",
                    Consequence = "Seating plan depends on capacity.",
                    Reversibility = "Correction is easy before invites are sent.",
                    EvidenceNote = "Venue brochure page 2.",
                    SourceAvailable = false,
                    SourceUnavailableReason = "The source message is outside this task record.",
                    DependentSteps = ["Book the venue"]
                },
                new AssumptionDto
                {
                    Id = secondId,
                    Proposition = "Budget covers catering",
                    Support = "Tentative",
                    Review = "Unreviewed",
                    Priority = "Normal",
                    Scope = "This project",
                    SourceRevision = 1,
                    Revision = 1,
                    RecordedBy = "You",
                    RecordedAt = now.AddDays(-40),
                    ProjectLabel = "Spring fair",
                    Consequence = "Menu choices stay within budget.",
                    Reversibility = "Reversible until catering is booked.",
                    EvidenceNote = "Quote from caterer.",
                    SourceAvailable = true,
                    SourceLabel = "Caterer quote",
                    DependentSteps = []
                }
            ]
        };
        await store.SetAsync(key, bank, token);

        var widget = new SpaceTaskWidgetPage(source, rig.Tasks, space.Id, conversation.Id,
            new PermissionReviewUnavailableReadiness(),
            expectedOriginalTaskId: originalTask.TaskId,
            expectedOriginalExecutionId: originalTask.ExecutionId,
            assumptionsStore: store);
        var window = new Window { Width = 960, Height = 720, Content = widget };
        try
        {
            window.Show();
            await widget.ActivateAsync(token);
            window.UpdateLayout();

            // Loaded bank: rows, count, availability.
            Assert.True(widget.TryGetValue("AssumptionsUnavailable", out var unavailable));
            Assert.Equal(false, unavailable);
            Assert.True(widget.TryGetValue("AssumptionRows", out var rowsObject));
            var rows = Assert.IsType<AssumptionRow[]>(rowsObject);
            Assert.Equal(2, rows.Length);
            Assert.True(widget.TryGetValue("AssumptionCountLabel", out var countLabel));
            Assert.Equal("2 of 2 assumptions", countLabel);

            // Search narrows without editing the bank.
            Assert.True(widget.TrySetValue("AssumptionSearch", "venue"));
            Assert.True(widget.TryGetValue("AssumptionRows", out rowsObject));
            rows = Assert.IsType<AssumptionRow[]>(rowsObject);
            Assert.Single(rows);
            Assert.Equal(firstId, rows[0].Assumption.Id);
            Assert.True(widget.TryGetValue("AssumptionCountLabel", out countLabel));
            Assert.Equal("1 of 2 assumptions", countLabel);

            // Time filter (last 7 days) keeps only the fresh assumption.
            await widget.DispatchAsync("assumption.clear-filters", null, token);
            Assert.True(widget.TrySetValue("AssumptionTimeIndex", 2));
            Assert.True(widget.TryGetValue("AssumptionRows", out rowsObject));
            rows = Assert.IsType<AssumptionRow[]>(rowsObject);
            Assert.Single(rows);
            Assert.Equal(firstId, rows[0].Assumption.Id);
            await widget.DispatchAsync("assumption.clear-filters", null, token);

            // Confirm marks the displayed revision and persists.
            Assert.True(widget.TryGetValue("AssumptionRows", out rowsObject));
            rows = Assert.IsType<AssumptionRow[]>(rowsObject);
            var firstRow = rows.Single(r => r.Assumption.Id == firstId);
            await widget.DispatchAsync("assumption.confirm", firstRow, token);
            var saved = await store.GetAsync<AssumptionBankDto>(key, token);
            Assert.NotNull(saved);
            var savedFirst = Assert.Single(saved!.Assumptions, a => a.Id == firstId);
            Assert.Equal("Confirmed", savedFirst.Support);
            Assert.Equal("Reviewed", savedFirst.Review);
            Assert.True(widget.TryGetValue("AssumptionStatus", out var status));
            Assert.Equal("Displayed revision confirmed.", status);

            // Source inspection reports unavailability honestly (no reconstructed source).
            await widget.DispatchAsync("assumption.source-inspect", firstRow, token);
            Assert.True(widget.TryGetItemValue(firstRow, "sourceDetail", out var sourceDetail));
            Assert.Contains("Evidence unavailable", Assert.IsType<string>(sourceDetail), StringComparison.Ordinal);

            // Correct: new revision, history keeps the earlier proposition, state Received.
            await widget.DispatchAsync("assumption.correct-open", firstRow, token);
            Assert.True(widget.TrySetItemValue(firstRow, "editText", "The venue holds 150 guests"));
            await widget.DispatchAsync("assumption.correct-save", firstRow, token);
            saved = await store.GetAsync<AssumptionBankDto>(key, token);
            Assert.NotNull(saved);
            savedFirst = Assert.Single(saved!.Assumptions, a => a.Id == firstId);
            Assert.Equal("The venue holds 150 guests", savedFirst.Proposition);
            Assert.Equal(2, savedFirst.Revision);
            Assert.Equal("Corrected", savedFirst.Support);
            Assert.Equal("Received", savedFirst.CorrectionState);
            var historyEntry = Assert.Single(savedFirst.History);
            Assert.Equal("The venue holds 200 guests", historyEntry.Text);

            // Apply adopts the correction for pending work only.
            await widget.DispatchAsync("assumption.apply", firstRow, token);
            saved = await store.GetAsync<AssumptionBankDto>(key, token);
            Assert.NotNull(saved);
            savedFirst = Assert.Single(saved!.Assumptions, a => a.Id == firstId);
            Assert.Equal("Applied", savedFirst.CorrectionState);
        }
        finally
        {
            window.Content = null;
            window.Close();
            await widget.DisposeAsync();
        }
    }

    private sealed class AssumptionsMemoryStore : IVersionedSettingsStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken) where T : class =>
            Task.FromResult(_values.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json) : null);

        public Task SetAsync<T>(string key, T value, CancellationToken cancellationToken) where T : class
        {
            _values[key] = JsonSerializer.Serialize(value);
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken)
        {
            _values.Remove(key);
            return Task.CompletedTask;
        }

        public Task<SettingsExportManifest> ExportAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SettingsExportManifest { Settings = new Dictionary<string, string>(_values) });

        public Task<SettingsImportResult> ImportAsync(SettingsExportManifest manifest, CancellationToken cancellationToken)
        {
            foreach (var item in manifest.Settings) _values[item.Key] = item.Value;
            return Task.FromResult(new SettingsImportResult(true, new Dictionary<string, string>(_values), "Imported"));
        }
    }
}
