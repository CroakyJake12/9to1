using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Study;

internal sealed record StudyTopicImportRow(Guid Id, string Section, string Name, bool Existing, DateTimeOffset RequestedAt)
{
    internal string Mapping => Existing ? "Existing topic retained" : "New user-defined topic";
}

// The reviewed rows are immutable and retain stable identities across an uncertain
// per-row acknowledgement. The view owns the text revision and acknowledgement set.
internal sealed class StudyTopicImportPreview
{
    internal StudyWorkspaceIntent Intent { get; }
    internal string Text { get; }
    internal IReadOnlyList<StudyTopicImportRow> Rows { get; }
    internal StudyTopicImportPreview(StudyWorkspaceIntent intent, string text, IEnumerable<StudyTopicImportRow> rows)
    { Intent = intent; Text = text; Rows = Array.AsReadOnly(rows.ToArray()); }
}

internal static class StudyTopicImport
{
    private const int MaxRows = 500;
    private const int MaxText = 150_000;
    private static bool SamePair(Lesson lesson, string section, string name) =>
        string.Equals(lesson.TopicGroup.Trim(), section, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(lesson.Name.Trim(), name, StringComparison.OrdinalIgnoreCase);

    private static ContainerDefinition Subject(StudyWorkspaceIntent intent)
    {
        if (intent.Route != StudyWorkspaceRoute.AddTopic || intent.OriginalSubject is not { } subject ||
            subject.Id == Guid.Empty || subject.Id != intent.SubjectId || subject.Mode != HavenMode.Study ||
            subject.IsArchived || intent.LessonId is not null || intent.OriginalTopic is not null)
            throw new StudyTopicEditRefusal("Reopen the original Study subject before importing topics.");
        return subject;
    }

    private static async Task<IReadOnlyList<Lesson>> ReadCurrentAsync(IContainerRepository repository,
        StudyWorkspaceIntent intent, Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        var subject = Subject(intent);
        if (repository is not IStudyTopicRepository)
            throw new StudyTopicEditRefusal("This subject store cannot safely import topics.");
        token.ThrowIfCancellationRequested();
        await demandCurrent(token);
        var subjects = await repository.GetByModeAsync(HavenMode.Study, token);
        if (subjects.SingleOrDefault(item => item.Id == subject.Id) != subject)
            throw new StudyTopicEditRefusal("The subject changed or is unavailable. Reopen it before importing.");
        var lessons = await repository.GetLessonsAsync(subject.Id, token);
        await demandCurrent(token);
        token.ThrowIfCancellationRequested();
        return lessons;
    }

    internal static async Task<StudyTopicImportPreview> PreviewAsync(IContainerRepository repository,
        StudyWorkspaceIntent intent, string text, Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        if (text.Length > MaxText) throw new StudyTopicEditRefusal("Use at most 150,000 characters in one import.");
        var pairs = new List<(string Section, string Name)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lineNumber = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            token.ThrowIfCancellationRequested();
            lineNumber++;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var parts = raw.Split('>').Select(part => part.Trim()).ToArray();
            var name = parts[^1];
            var section = string.Join(" > ", parts.Take(parts.Length - 1));
            if (parts.Any(string.IsNullOrWhiteSpace))
                throw new StudyTopicEditRefusal($"Line {lineNumber}: every hierarchy level needs a name.");
            if (StudyTopicEditing.Validate(name, section) is { } issue)
                throw new StudyTopicEditRefusal($"Line {lineNumber}: {issue}");
            if (name.Any(char.IsControl) || section.Any(char.IsControl))
                throw new StudyTopicEditRefusal($"Line {lineNumber}: remove control characters.");
            if (!seen.Add(section + "\0" + name))
                throw new StudyTopicEditRefusal($"Line {lineNumber}: this section and topic already appear in the import.");
            pairs.Add((section, name));
            if (pairs.Count > MaxRows) throw new StudyTopicEditRefusal("Review at most 500 topics at a time.");
        }
        if (pairs.Count == 0) throw new StudyTopicEditRefusal("Enter at least one topic, one per line.");
        var current = await ReadCurrentAsync(repository, intent, demandCurrent, token);
        var now = DateTimeOffset.UtcNow;
        var rows = new List<StudyTopicImportRow>();
        foreach (var (section, name) in pairs)
        {
            var matches = current.Where(lesson => SamePair(lesson, section, name)).ToArray();
            if (matches.Length > 1)
                throw new StudyTopicEditRefusal($"More than one existing topic matches '{name}' in '{section}'. Resolve that ambiguity before importing.");
            rows.Add(matches.Length == 1
                ? new(matches[0].Id, section, name, true, now)
                : new(Guid.NewGuid(), section, name, false, now));
        }
        return new(intent, text, rows);
    }

    private static void ValidateMapping(StudyTopicImportRow row, IReadOnlyList<Lesson> current, bool acknowledged)
    {
        var matches = current.Where(lesson => SamePair(lesson, row.Section, row.Name)).ToArray();
        if (row.Existing || acknowledged)
        {
            if (matches.Length != 1 || matches[0].Id != row.Id)
                throw new StudyTopicEditRefusal($"The reviewed mapping for '{row.Name}' changed. Reopen and review the current subject.");
        }
        else if (matches.Any(lesson => lesson.Id != row.Id) ||
                 current.Any(lesson => lesson.Id == row.Id && !SamePair(lesson, row.Section, row.Name)))
            throw new StudyTopicEditRefusal($"The reviewed new topic '{row.Name}' now conflicts with a saved topic. Reopen and review the current subject.");
    }

    internal static async Task CommitAsync(IContainerRepository repository, StudyTopicImportPreview preview,
        IReadOnlySet<Guid> acknowledged, Action<Guid> acknowledge,
        Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        var subject = Subject(preview.Intent);
        var initial = await ReadCurrentAsync(repository, preview.Intent, demandCurrent, token);
        // Refuse already-visible conflicts before writing the first row.
        foreach (var row in preview.Rows) ValidateMapping(row, initial, acknowledged.Contains(row.Id));
        var topics = (IStudyTopicRepository)repository;
        foreach (var row in preview.Rows)
        {
            var current = await ReadCurrentAsync(repository, preview.Intent, demandCurrent, token);
            ValidateMapping(row, current, acknowledged.Contains(row.Id));
            if (row.Existing || acknowledged.Contains(row.Id)) continue;
            var saved = await topics.CreateTopicAsync(subject, row.Id, row.Name, row.Section, row.RequestedAt, token);
            if (saved is null)
                throw new StudyTopicEditRefusal($"Could not safely add '{row.Name}'. Earlier saved rows remain; retry this same review or reopen the subject.");
            // Record the actual committed row before any later authority check or read.
            // Never undo acknowledged work and never recreate a new ID on retry.
            acknowledge(saved.Id);
        }
        // Recheck the entire reviewed mapping after the last acknowledged write.
        // A failure here reports partial completion; it never undoes any row.
        var final = await ReadCurrentAsync(repository, preview.Intent, demandCurrent, token);
        foreach (var row in preview.Rows) ValidateMapping(row, final, acknowledged.Contains(row.Id));
    }
}
