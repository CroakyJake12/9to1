using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Optional capability of the canonical container repository for creating and renaming
/// Study topics without replacing existing evidence, identity or resource references.
/// </summary>
public interface IStudyTopicRepository
{
    /// <summary>
    /// Atomically appends a new unassessed topic to the exact unarchived Study subject only
    /// when topicId is absent from the whole store. The stable ID and createdAt identify a
    /// retry: an existing same-subject row is returned only when its name, section, creation
    /// time and untouched initial metadata still match. No existing row is ever updated.
    /// Returns null for a conflicting/moved/changed ID, unavailable subject or exhausted order.
    /// Name must be nonblank; name and section are trimmed and limited to 200 characters each.
    /// </summary>
    Task<Lesson?> CreateTopicAsync(Guid subjectId, Guid topicId, string name,
        string section, DateTimeOffset createdAt, CancellationToken cancellationToken);

    /// <summary>
    /// Reviewed import overload: additionally requires the exact reviewed subject and
    /// absence of any other row with the same trimmed, case-insensitive section/name
    /// pair in the create transaction. Unsupported repositories refuse rather than
    /// falling back to an unguarded create.
    /// </summary>
    Task<Lesson?> CreateTopicAsync(ContainerDefinition reviewedSubject, Guid topicId, string name,
        string section, DateTimeOffset createdAt, CancellationToken cancellationToken) => Task.FromResult<Lesson?>(null);

    /// <summary>
    /// Atomically changes only Name and UpdatedAt when the topic still belongs to the exact
    /// unarchived Study subject and its name exactly matches expectedName. Returns the actual
    /// saved row, including current metadata, or null if that target no longer matches.
    /// A nonblank newName of at most 200 characters is required; surrounding whitespace is trimmed.
    /// </summary>
    Task<Lesson?> RenameTopicAsync(Guid subjectId, Guid topicId, string expectedName,
        string newName, DateTimeOffset updatedAt, CancellationToken cancellationToken);
}

/// <summary>Records a learner's own confidence, never an assessment result.</summary>
public interface IStudyConfidenceRepository
{
    Task<IReadOnlyDictionary<Guid, int>> SubjectRatingsAsync(CancellationToken token);
    Task<bool> SetSubjectConfidenceAsync(ContainerDefinition subject, int before, int rating, DateTimeOffset now, CancellationToken token);
    Task<bool> SetConfidenceAsync(Lesson reviewed, int rating, DateTimeOffset now, CancellationToken token);
}
