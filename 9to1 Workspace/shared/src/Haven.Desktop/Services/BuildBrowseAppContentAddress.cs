using System.Globalization;
using System.Text;
using Haven.Core;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Services;

/// <summary>
/// Resource identity for an Open-in-Build native content address. It names the EXACT existing
/// canonical project (workspace/project/root/repository with their saved revisions). A manual
/// address opens the existing project without a Task; an agent address also names the canonical
/// Task/Run/context the workbench borrows. It is
/// identity only: it grants no project, task, permission or readiness authority.
/// </summary>
internal sealed record BuildBrowseAppContentAddress(
    DeveloperProjectReference? ProjectReference,
    Guid TaskId,
    Guid ExecutionId,
    Guid ContextId)
{
    internal const string Authority = "dev";
    private const int SourcePathCharacters = 2048;
    private const int EncodedSegmentCharacters = 511;
    internal string? DocumentPath { get; init; }

    private static readonly UTF8Encoding RepositoryEncoding = new(false, true);

    /// <summary>The plain Build landing (no specific project) opens the saved-project discovery entry.</summary>
    internal static readonly BuildBrowseAppContentAddress Landing = new(null, Guid.Empty, Guid.Empty, Guid.Empty);

    internal bool IsManualProject => ProjectReference is not null && TaskId == Guid.Empty
        && ExecutionId == Guid.Empty && ContextId == Guid.Empty;

    internal static BuildBrowseAppContentAddress Parse(AppContentAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.Namespace != AppContentNamespace.NativeApp || address.Authority != Authority)
            throw new UnauthorizedAccessException("Select the registered native Build (Dev) app.");

        var segments = address.ResourceSegments;
        if (segments.Count == 0) return Landing;
        if (segments.Count < 11 || segments[0] != "projects")
            throw new FormatException("A Build location requires its canonical project reference.");

        Guid RequireGuid(string segment, string what) => Guid.TryParseExact(segment, "D", out var id) && id != Guid.Empty
            ? id : throw new FormatException($"A Build location requires a canonical {what}.");
        long RequireLong(string segment, string what) => long.TryParse(segment, NumberStyles.None,
            CultureInfo.InvariantCulture, out var value) && value >= 1
            ? value : throw new FormatException($"A Build location requires {what}.");

        string Check(string expected, int index, string what) =>
            string.Equals(segments[index], expected, StringComparison.Ordinal)
                ? segments[index] : throw new FormatException($"A Build project-open address requires {what}.");

        Check("workspace", 2, "the workspace marker");
        var workspaceId = RequireGuid(segments[3], "workspace identity");
        Check("roots", 4, "the root marker");
        var rootId = RequireGuid(segments[5], "root identity");
        Check("wsrv", 6, "the workspace-revision marker");
        var workspaceRevision = RequireLong(segments[7], "workspace revision");
        Check("prv", 8, "the project-revision marker");
        var projectRevision = RequireLong(segments[9], "project revision");
        var projectId = RequireGuid(segments[1], "project identity");
        if (segments[10] == "manual")
        {
            var offset = 11;
            string? documentPath = null;
            if (segments.Count > offset && segments[offset] == "source")
            {
                var begin = ++offset;
                while (offset < segments.Count && segments[offset] != "repo") offset++;
                documentPath = ReadDocumentPath(segments.Skip(begin).Take(offset - begin).ToArray());
            }
            var manualReference = new DeveloperProjectReference(workspaceId, workspaceRevision,
                projectId, projectRevision, rootId, ReadRepository(segments, offset));
            return new(manualReference, Guid.Empty, Guid.Empty, Guid.Empty) { DocumentPath = documentPath };
        }

        if (segments.Count < 16)
            throw new FormatException("An agent Build location requires its exact Task/Run/context.");
        Check("task", 10, "the Task marker");
        var taskId = RequireGuid(segments[11], "Task identity");
        Check("run", 12, "the run marker");
        var executionId = RequireGuid(segments[13], "run identity");
        Check("ctx", 14, "the context marker");
        var contextId = RequireGuid(segments[15], "context identity");

        var taskOffset = 16;
        string? taskDocumentPath = null;
        if (segments.Count > taskOffset && segments[taskOffset] == "source")
        {
            var begin = ++taskOffset;
            while (taskOffset < segments.Count && segments[taskOffset] != "repo") taskOffset++;
            taskDocumentPath = ReadDocumentPath(segments.Skip(begin).Take(taskOffset - begin).ToArray());
        }
        var reference = new DeveloperProjectReference(workspaceId, workspaceRevision, projectId, projectRevision,
            rootId, ReadRepository(segments, taskOffset));
        return new(reference, taskId, executionId, contextId) { DocumentPath = taskDocumentPath };
    }

    internal static AppContentAddress ForManual(DeveloperProjectReference reference) =>
        CreateAddress(ProjectAddress(reference) + "/manual" + RepositorySuffix(reference.RepositoryBindingId));

    /// <summary>One Haven address per exact registered project and canonical relative file.
    /// The address carries no READ/WRITE grant and cannot select an unregistered disk root.</summary>
    internal static AppContentAddress ForManualDocument(DeveloperProjectReference reference, string relativePath)
    {
        var encoded = EncodeRepository(ValidateDocumentPath(relativePath));
        var pieces = Enumerable.Range(0, (encoded.Length + EncodedSegmentCharacters - 1) / EncodedSegmentCharacters)
            .Select(i => encoded.Substring(i * EncodedSegmentCharacters,
                Math.Min(EncodedSegmentCharacters, encoded.Length - i * EncodedSegmentCharacters)));
        // The marker disambiguates an encoded path piece that happens to be named "repo".
        return CreateAddress(ProjectAddress(reference) + "/manual/source/" + string.Join('/', pieces.Select(piece => "_" + piece))
            + RepositorySuffix(reference.RepositoryBindingId));
    }

    internal static string ValidateDocumentPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.Length > SourcePathCharacters ||
            Path.IsPathRooted(relativePath) || relativePath.Contains('\\') || relativePath.Contains(':') ||
            relativePath.Any(char.IsControl) || relativePath.Split('/').Any(part => part is "" or "." or ".."))
            throw new FormatException("A Build document must identify one source inside the saved project.");
        return relativePath;
    }

    private static string ReadDocumentPath(IReadOnlyList<string> segments)
    {
        if (segments.Count == 0 || segments.Count > 24 || segments.Any(segment => segment.Length < 2 || segment[0] != '_') ||
            segments.SkipLast(1).Any(segment => segment.Length != EncodedSegmentCharacters + 1))
            throw new FormatException("The Build document path is not canonically encoded.");
        var encoded = string.Concat(segments.Select(segment => segment[1..]));
        try
        {
            var base64 = encoded.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var decoded = RepositoryEncoding.GetString(Convert.FromBase64String(base64));
            if (!string.Equals(encoded, EncodeRepository(decoded), StringComparison.Ordinal))
                throw new FormatException("The Build document path is not canonically encoded.");
            return ValidateDocumentPath(decoded);
        }
        catch (DecoderFallbackException error)
        { throw new FormatException("The Build document path is not valid UTF-8.", error); }
    }

    internal static AppContentAddress For(DeveloperProjectReference reference, Guid taskId, Guid executionId, Guid contextId) =>
        CreateAddress(ProjectAddress(reference) + $"/task/{taskId:D}/run/{executionId:D}/ctx/{contextId:D}" +
            RepositorySuffix(reference.RepositoryBindingId));

    /// <summary>One Haven address per exact registered document inside a Task-backed Build
    /// project. Identity only, like the manual document address: it grants no READ/WRITE
    /// authority and cannot select an unregistered disk root.</summary>
    internal static AppContentAddress ForTaskDocument(DeveloperProjectReference reference, Guid taskId, Guid executionId, Guid contextId, string relativePath)
    {
        if (taskId == Guid.Empty || executionId == Guid.Empty || contextId == Guid.Empty)
            throw new FormatException("A Task Build document requires its exact Task/Run/context.");
        var encoded = EncodeRepository(ValidateDocumentPath(relativePath));
        var pieces = Enumerable.Range(0, (encoded.Length + EncodedSegmentCharacters - 1) / EncodedSegmentCharacters)
            .Select(i => encoded.Substring(i * EncodedSegmentCharacters,
                Math.Min(EncodedSegmentCharacters, encoded.Length - i * EncodedSegmentCharacters)));
        return CreateAddress(ProjectAddress(reference) + $"/task/{taskId:D}/run/{executionId:D}/ctx/{contextId:D}"
            + "/source/" + string.Join('/', pieces.Select(piece => "_" + piece))
            + RepositorySuffix(reference.RepositoryBindingId));
    }

    private static string ProjectAddress(DeveloperProjectReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return FormattableString.Invariant($"9to1://{Authority}/projects/{reference.ProjectId:D}/workspace/{reference.WorkspaceId:D}/roots/{reference.RootId:D}/wsrv/{reference.WorkspaceRevision}/prv/{reference.ProjectRevision}");
    }

    private static AppContentAddress CreateAddress(string value)
    {
        var address = AppContentAddress.Parse(value);
        _ = Parse(address); // Refuse an invalid identity before a caller can start opening it.
        return address;
    }

    private static string RepositorySuffix(string? bindingId)
    {
        if (bindingId is null) return string.Empty;
        if (string.IsNullOrWhiteSpace(bindingId))
            throw new FormatException("A Build repository binding must be a non-empty canonical identity.");
        var encoded = EncodeRepository(bindingId);
        // AppContentAddress resource segments are opaque ASCII IDs of at most 512 characters.
        // Encoding preserves punctuation, Unicode and case; it is not a filesystem path or grant.
        return "/repo/" + string.Join('/', Enumerable.Range(0, (encoded.Length + 511) / 512)
            .Select(index => encoded.Substring(index * 512, Math.Min(512, encoded.Length - index * 512))));
    }

    private static string EncodeRepository(string bindingId) =>
        Convert.ToBase64String(RepositoryEncoding.GetBytes(bindingId)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string? ReadRepository(IReadOnlyList<string> segments, int offset)
    {
        if (segments.Count == offset) return null;
        if (segments.Count <= offset + 1 || segments[offset] != "repo" ||
            segments.Skip(offset + 1).SkipLast(1).Any(segment => segment.Length != 512))
            throw new FormatException("A Build location has an invalid repository binding suffix.");
        var encoded = string.Concat(segments.Skip(offset + 1));
        try
        {
            var base64 = encoded.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var bindingId = RepositoryEncoding.GetString(Convert.FromBase64String(base64));
            if (string.IsNullOrWhiteSpace(bindingId) || !string.Equals(encoded, EncodeRepository(bindingId), StringComparison.Ordinal))
                throw new FormatException("The Build repository binding is not canonically encoded.");
            return bindingId;
        }
        catch (DecoderFallbackException error)
        { throw new FormatException("The Build repository binding is not valid UTF-8.", error); }
    }
}
