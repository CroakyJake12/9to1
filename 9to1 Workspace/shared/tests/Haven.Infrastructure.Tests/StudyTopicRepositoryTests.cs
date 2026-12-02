using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Haven.Infrastructure.Tests;

/// <summary>Exercises the actual canonical SQLite store, including writes from another owner.</summary>
public sealed class StudyTopicRepositoryTests
{
    [Fact]
    public async Task Create_appends_once_and_matching_retry_returns_the_same_durable_record()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await Fixture.CreateAsync(token);
        IStudyTopicRepository topics = fixture.Repository;
        var id = Guid.NewGuid();
        var createdAt = fixture.Topic.CreatedAt.AddHours(1);
        var created = Assert.IsType<Lesson>(await topics.CreateTopicAsync(fixture.Subject.Id, id,
            "  New topic  ", "  New section  ", createdAt, token));
        Assert.Equal(new Lesson(id, fixture.Subject.Id, "New section", "New topic", "{}",
            fixture.Topic.SortOrder + 1, createdAt, createdAt), created);
        var later = Assert.IsType<Lesson>(await topics.CreateTopicAsync(fixture.Subject.Id, Guid.NewGuid(),
            "Later topic", "", createdAt.AddMinutes(1), token));
        Assert.Equal(created.SortOrder + 1, later.SortOrder);

        var reopened = new ContainerRepository(new SqliteDatabase(fixture));
        Assert.Equal(created, await ((IStudyTopicRepository)reopened).CreateTopicAsync(fixture.Subject.Id, id,
            "New topic", "New section", createdAt, token));
        Assert.Equal(new[] { fixture.Topic, created, later }, await reopened.GetLessonsAsync(fixture.Subject.Id, token));
    }

    [Fact]
    public async Task Create_retry_cannot_reparent_or_overwrite_a_saved_topic_moved_after_an_uncertain_acknowledgement()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await Fixture.CreateAsync(token);
        IStudyTopicRepository topics = fixture.Repository;
        var id = Guid.NewGuid();
        var createdAt = fixture.Topic.CreatedAt.AddHours(1);
        // The actual initial write succeeded; the caller retries the same request because
        // its acknowledgement was lost. No second identity is generated for that retry.
        var created = Assert.IsType<Lesson>(await topics.CreateTopicAsync(fixture.Subject.Id, id,
            "Retained topic", "Original section", createdAt, token));
        var other = fixture.Subject with { Id = Guid.NewGuid(), Name = "Destination subject" };
        await fixture.Repository.UpsertAsync(other, token);
        var gate = new HeldOpen(fixture.Database);
        IStudyTopicRepository delayed = new ContainerRepository(gate);
        var retry = delayed.CreateTopicAsync(fixture.Subject.Id, id, "Retained topic", "Original section", createdAt, token);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            var moved = created with
            {
                SubjectId = other.Id, TopicGroup = "New section", Name = "Moved topic", SortOrder = 47,
                StructureJson = "{\"attempts\":[\"new-evidence\"],\"resources\":[\"retained-source\"]}",
                UpdatedAt = createdAt.AddMinutes(1)
            };
            await new ContainerRepository(new SqliteDatabase(fixture)).UpsertLessonAsync(moved, token);
            Assert.DoesNotContain(await fixture.Repository.GetLessonsAsync(fixture.Subject.Id, token), topic => topic.Id == id);
            gate.Release.TrySetResult();

            Assert.Null(await retry.WaitAsync(TimeSpan.FromSeconds(10), token));
            var reopened = new ContainerRepository(new SqliteDatabase(fixture));
            Assert.Equal(moved, Assert.Single(await reopened.GetLessonsAsync(other.Id, token)));
            Assert.Equal(fixture.Topic, Assert.Single(await reopened.GetLessonsAsync(fixture.Subject.Id, token)));
        }
        finally
        {
            gate.Release.TrySetResult();
            await retry.WaitAsync(TimeSpan.FromSeconds(10), token);
        }
    }

    [Fact]
    public async Task Create_retry_refuses_a_same_subject_record_with_new_evidence_without_mutating_it()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await Fixture.CreateAsync(token);
        IStudyTopicRepository topics = fixture.Repository;
        var createdAt = fixture.Topic.CreatedAt.AddHours(1);
        var id = Guid.NewGuid();
        var created = Assert.IsType<Lesson>(await topics.CreateTopicAsync(fixture.Subject.Id, id,
            "Assessed after creation", "", createdAt, token));
        var assessed = created with { StructureJson = "{\"attempts\":[\"actual-result\"]}", UpdatedAt = createdAt.AddMinutes(1) };
        await new ContainerRepository(new SqliteDatabase(fixture)).UpsertLessonAsync(assessed, token);

        Assert.Null(await topics.CreateTopicAsync(fixture.Subject.Id, id, created.Name, "", createdAt, token));
        Assert.Equal(assessed, Assert.Single(await fixture.Repository.GetLessonsAsync(fixture.Subject.Id, token), topic => topic.Id == id));
    }

    [Fact]
    public async Task Rename_preserves_evidence_section_order_and_identity_saved_after_the_editor_snapshot()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await Fixture.CreateAsync(token);
        var original = fixture.Topic;
        var gate = new HeldOpen(fixture.Database);
        IStudyTopicRepository names = new ContainerRepository(gate);
        var updatedAt = original.UpdatedAt.AddMinutes(3);
        var pending = names.RenameTopicAsync(original.SubjectId, original.Id, original.Name,
            "Revised topic name", updatedAt, token);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            // The dialog already captured its original topic. Another real repository
            // instance now records evidence and changes the section/order before rename writes.
            var concurrent = original with
            {
                StructureJson = "{\"attempts\":[{\"id\":\"retained-attempt\",\"score\":7}],\"resources\":[\"source-revision-2\"]}",
                TopicGroup = "Moved section",
                SortOrder = 73,
                UpdatedAt = original.UpdatedAt.AddMinutes(2)
            };
            await new ContainerRepository(new SqliteDatabase(fixture)).UpsertLessonAsync(concurrent, token);
            gate.Release.TrySetResult();

            var saved = Assert.IsType<Lesson>(await pending.WaitAsync(TimeSpan.FromSeconds(10), token));
            var expected = concurrent with { Name = "Revised topic name", UpdatedAt = updatedAt };
            Assert.Equal(expected, saved);
            var reopened = new ContainerRepository(new SqliteDatabase(fixture));
            Assert.Equal(expected, Assert.Single(await reopened.GetLessonsAsync(original.SubjectId, token)));
            Assert.Equal(fixture.Subject, Assert.Single(await reopened.GetByModeAsync(HavenMode.Study, token)));
        }
        finally
        {
            gate.Release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(10), token);
        }
    }

    [Fact]
    public async Task Rename_cannot_overwrite_a_name_saved_by_another_owner_after_capture()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await Fixture.CreateAsync(token);
        var original = fixture.Topic;
        var gate = new HeldOpen(fixture.Database);
        IStudyTopicRepository delayed = new ContainerRepository(gate);
        var pending = delayed.RenameTopicAsync(original.SubjectId, original.Id, original.Name,
            "Stale proposed label", original.UpdatedAt.AddMinutes(2), token);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
            IStudyTopicRepository current = new ContainerRepository(new SqliteDatabase(fixture));
            var winner = Assert.IsType<Lesson>(await current.RenameTopicAsync(original.SubjectId, original.Id,
                original.Name, "Already saved label", original.UpdatedAt.AddMinutes(1), token));
            gate.Release.TrySetResult();

            Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(10), token));
            Assert.Equal(winner, Assert.Single(await fixture.Repository.GetLessonsAsync(original.SubjectId, token)));
        }
        finally
        {
            gate.Release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(10), token);
        }
    }

    [Theory]
    [InlineData(HavenMode.Study, true)]
    [InlineData(HavenMode.Chat, false)]
    public async Task Topic_mutations_require_an_existing_unarchived_Study_subject(HavenMode currentMode, bool archived)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await Fixture.CreateAsync(token);
        await fixture.Repository.UpsertAsync(fixture.Subject with { Mode = currentMode, IsArchived = archived }, token);
        IStudyTopicRepository names = fixture.Repository;

        Assert.Null(await names.RenameTopicAsync(fixture.Subject.Id, fixture.Topic.Id, fixture.Topic.Name,
            "Unavailable subject rename", fixture.Topic.UpdatedAt.AddMinutes(1), token));
        Assert.Null(await names.CreateTopicAsync(fixture.Subject.Id, Guid.NewGuid(), "Unavailable subject create",
            "", fixture.Topic.CreatedAt.AddMinutes(1), token));
        Assert.Equal(fixture.Topic, Assert.Single(await fixture.Repository.GetLessonsAsync(fixture.Subject.Id, token)));
    }

    [Fact]
    public async Task Rename_requires_exact_subject_topic_and_case_sensitive_expected_name_and_never_recreates_deleted_topics()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await Fixture.CreateAsync(token);
        var original = fixture.Topic;
        var other = fixture.Subject with { Id = Guid.NewGuid(), Name = "Other subject" };
        await fixture.Repository.UpsertAsync(other, token);
        IStudyTopicRepository names = fixture.Repository;
        var when = original.UpdatedAt.AddMinutes(1);

        Assert.Null(await names.RenameTopicAsync(other.Id, original.Id, original.Name, "Wrong subject", when, token));
        Assert.Null(await names.RenameTopicAsync(original.SubjectId, Guid.NewGuid(), original.Name, "Wrong topic", when, token));
        Assert.Null(await names.RenameTopicAsync(original.SubjectId, original.Id, original.Name.ToLowerInvariant(), "Wrong expected name", when, token));
        Assert.Equal(original, Assert.Single(await fixture.Repository.GetLessonsAsync(original.SubjectId, token)));

        await fixture.Repository.UpsertLessonAsync(original with { SubjectId = other.Id }, token);
        Assert.Null(await names.RenameTopicAsync(original.SubjectId, original.Id, original.Name, "Moved topic", when, token));
        Assert.Equal(original with { SubjectId = other.Id }, Assert.Single(await fixture.Repository.GetLessonsAsync(other.Id, token)));
        await fixture.Repository.DeleteLessonAsync(original.Id, token);
        Assert.Null(await names.RenameTopicAsync(other.Id, original.Id, original.Name, "Deleted topic", when, token));
        Assert.Empty(await fixture.Repository.GetLessonsAsync(other.Id, token));
    }

    [Fact]
    public async Task Cancelled_rename_leaves_the_actual_row_unchanged()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = await Fixture.CreateAsync(token);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancelled.Cancel();
        IStudyTopicRepository names = fixture.Repository;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => names.RenameTopicAsync(fixture.Subject.Id,
            fixture.Topic.Id, fixture.Topic.Name, "Cancelled label", DateTimeOffset.UtcNow, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => names.CreateTopicAsync(fixture.Subject.Id,
            Guid.NewGuid(), "Cancelled create", "", DateTimeOffset.UtcNow, cancelled.Token));
        Assert.Equal(fixture.Topic, Assert.Single(await fixture.Repository.GetLessonsAsync(fixture.Subject.Id, token)));
    }

    private sealed class HeldOpen(ISqliteConnectionFactory actual) : ISqliteConnectionFactory
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await actual.OpenAsync(cancellationToken);
        }
    }

    private sealed class Fixture : IAppPaths, IDisposable
    {
        public string DataDirectory { get; } = Directory.CreateTempSubdirectory("study-topic-name-").FullName;
        public string DatabasePath => Path.Combine(DataDirectory, "study.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "missing.json");
        internal SqliteDatabase Database { get; private set; } = null!;
        internal ContainerRepository Repository { get; private set; } = null!;
        internal ContainerDefinition Subject { get; private set; } = null!;
        internal Lesson Topic { get; private set; } = null!;

        internal static async Task<Fixture> CreateAsync(CancellationToken token)
        {
            var fixture = new Fixture();
            fixture.Database = new SqliteDatabase(fixture);
            await fixture.Database.InitializeAsync(token);
            fixture.Repository = new ContainerRepository(fixture.Database);
            var now = new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
            fixture.Subject = new(Guid.NewGuid(), HavenMode.Study, "Maths", null, "Preserved course context", "Preserved instructions", now, now);
            await fixture.Repository.UpsertAsync(fixture.Subject, token);
            fixture.Topic = new(Guid.NewGuid(), fixture.Subject.Id, "Original section", "Original Topic", "{\"evidence\":\"before\"}", 9, now, now);
            await fixture.Repository.UpsertLessonAsync(fixture.Topic, token);
            return fixture;
        }

        public void Dispose()
        {
            try { Directory.Delete(DataDirectory, recursive: true); }
            catch (IOException) { }
        }
    }
}
