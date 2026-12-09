using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Haven.Application;
using HavenOS.Apps.Dev;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

/// <summary>Complete freshly authorised clean content for this restore only; never durable text.</summary>
public sealed record DeveloperRestoredCleanEditorTab(DeveloperCleanEditorTab Observation, string Text);
public sealed record DeveloperRestoredCleanEditorSession(DeveloperCleanEditorSession Session,
    IReadOnlyList<DeveloperRestoredCleanEditorTab> Tabs);

/// <summary>Observed entries within an actually captured project, never Files IDs or grants.</summary>
public sealed record DeveloperProjectTreeEntry(string RelativePath, bool IsDirectory, long? SizeBytes)
{
    public string SelectionKey => (IsDirectory ? "folder:" : "file:") + RelativePath;
    public string Name => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];
    public string ParentPath
    {
        get { var separator = RelativePath.LastIndexOf('/'); return separator >= 0 ? RelativePath[..separator] : ""; }
    }
}

/// <summary>
/// Genuine manual (no-AI) source-read owner over a resolved saved project. It composes the REAL
/// configured Files selection, Home read-admission broker and kernel capture owners: every read
/// selects the SAME existing project (strictly beneath the configured Files root), acquires the
/// actual Home READ admission, captures under the kernel owner, and reads captured text through
/// <see cref="IDeveloperProjectOriginalReadAdmission.RunOriginalRead"/> on the retained kernel
/// handle — never raw <c>File</c>/<c>Directory</c> IO. Tree/search use the genuine captured manifest;
/// file text uses the kernel one-file read surface. No process execution, restore/build, terminal or
/// inference occurs here.
/// </summary>
public sealed partial class DeveloperManualSourceReadOwner(
    NativeFilesWorkspaceService files,
    FilesDeveloperOriginalSourceSelection selections,
    IDeveloperProjectOriginalReadAdmissionSource reads,
    IDeveloperProjectOriginalPhysicalCaptureSource capture,
    HomeDeveloperLargeSourceWriteReview? largeTextWrites = null)
{
    private const int MaximumSearchResults = 200;

    /// <summary>The genuine manual READ lease holds the SAME issued selection, admission and kernel
    /// capture for the whole read. Disposing it closes the exact Home read admission (joining its raw
    /// child tasks and audit); the Files selection and kernel capture drain with their global issuing
    /// owners at host close — this owner never retires shared owner providers.</summary>
    private sealed record ManualReadLease(IDeveloperProjectOriginalReadSelection Selection,
        IDeveloperProjectOriginalReadAdmission Admission, IDeveloperProjectOriginalExistingSourceCapture Capture)
        : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Admission.DisposeAsync();
    }

    /// <summary>Actual metadata from the same issued Home/Files/kernel source capture. These
    /// entries are navigation observations, not durable Files IDs or a read/write grant.</summary>
    public async Task<IReadOnlyList<DeveloperProjectTreeEntry>> ListEntriesAsync(DeveloperResolvedProject project, CancellationToken token)
    {
        await using var lease = await AcquireAsync(project, token).ConfigureAwait(false);
        var entries = new List<DeveloperProjectTreeEntry>();
        foreach (var folder in lease.Capture.OriginalFolderPaths)
        {
            var relative = folder.Replace('\\', '/').TrimEnd('/');
            if (relative is "" or ".") continue;
            DemandSafeProjectRelativePath(relative); entries.Add(new(relative, true, null));
        }
        foreach (var file in lease.Capture.OriginalFiles)
        {
            var relative = file.RelativePath.Replace('\\', '/');
            DemandSafeProjectRelativePath(relative);
            if (file.SizeBytes < 0) throw new InvalidDataException("The captured project file has an invalid length.");
            entries.Add(new(relative, false, file.SizeBytes));
        }
        if (entries.Select(value => value.RelativePath).Distinct(StringComparer.Ordinal).Count() != entries.Count)
            throw new InvalidDataException("The captured project tree contains ambiguous paths.");
        return entries.OrderBy(value => value.RelativePath, StringComparer.Ordinal).ToArray();
    }

    public async Task<string> ListAsync(DeveloperResolvedProject project, CancellationToken token)
    {
        await using var lease = await AcquireAsync(project, token).ConfigureAwait(false);
        var sb = new StringBuilder();
        foreach (var folder in lease.Capture.OriginalFolderPaths.Order(StringComparer.Ordinal))
            sb.Append(folder).Append('/').Append('\n');
        foreach (var file in lease.Capture.OriginalFiles.OrderBy(value => value.RelativePath, StringComparer.Ordinal))
            sb.Append(file.RelativePath).Append('\n');
        return sb.Length == 0 ? "(empty project folder)" : sb.ToString().TrimEnd();
    }

    // Compatibility facade keeps the existing ordinal, one-hit-per-line literal output.
    public async Task<string> SearchAsync(DeveloperResolvedProject project, string query, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("A literal search query is required.", nameof(query));
        if (query.Length > 4000) throw new ArgumentOutOfRangeException(nameof(query));
        var result = await SearchMatchesAsync(project, query, new(), token).ConfigureAwait(false);
        if (result.Matches.Count == 0) return "(no literal matches)";
        return string.Join('\n', result.Matches.Select(hit =>
        {
            var line = $"{hit.RelativePath}:{hit.LineNumber}:{hit.LineText}";
            return line.Length > 4096 ? line[..4096] : line;
        })).TrimEnd();
    }

    /// <summary>Structured observations from the SAME genuine capture and Home READ lease.
    /// Match coordinates/hashes are comparisons, never Files identity or permission grants.
    /// A failed/denied/timed-out source never returns truncated or fabricated successful results.</summary>
    public async Task<DeveloperProjectSearchResult> SearchMatchesAsync(DeveloperResolvedProject project,
        string query, DeveloperProjectSearchOptions options, CancellationToken token,
        DeveloperProjectSearchResult? previousPage = null,
        Func<string, CancellationToken, Task>? presentReview = null)
    {
        if (previousPage is not null && (previousPage.Project != project.Reference ||
            previousPage.Query != query || previousPage.Options != options || !previousPage.HasMore ||
            previousPage.Matches.Count != MaximumSearchResults || previousPage.SourceRevisionSha256 is null))
            throw new InvalidOperationException("The previous search page is not a continuation of this project and query.");
        var matcher = new DeveloperProjectSearchMatcher(query, options); // validate before acquiring permission
        var lease = await AcquireAsync(project, token, presentReview).ConfigureAwait(false);
        Exception? originalFailure = null;
        try
        {
            var source = DeveloperProjectViewSourceObservation.Create(project.Reference,
                lease.Capture.OriginalCaptureReference, lease.Capture.OriginalCaptureDigest,
                lease.Capture.OriginalFolderPaths, lease.Capture.OriginalFiles, token: token);
            if (previousPage is not null && previousPage.SourceRevisionSha256 != source.ContentRevisionSha256)
                throw new InvalidOperationException("Saved project source changed between search pages. Search again; open drafts are preserved.");
            var after = previousPage?.Matches.Last();
            var matches = new List<DeveloperProjectSearchMatch>(); var readable = 0; var skipped = 0;
            foreach (var file in source.Files)
            {
                token.ThrowIfCancellationRequested();
                if (after is not null && StringComparer.Ordinal.Compare(file.RelativePath, after.RelativePath) < 0) continue;
                DemandSafeProjectRelativePath(file.RelativePath);
                var text = await capture.ReadOriginalCapturedFileTextAsync(lease.Capture, lease.Admission,
                    file.RelativePath, token).ConfigureAwait(false);
                if (text is null) { skipped++; continue; }
                readable++;
                matches.AddRange(matcher.MatchText(file.RelativePath, text, MaximumSearchResults + 1 - matches.Count, token,
                    after is not null && after.RelativePath == file.RelativePath ? after.LineNumber : 0));
                if (matches.Count > MaximumSearchResults) break; // sentinel proves actual truncation
            }
            await capture.RevalidateOriginalCaptureAsync(lease.Capture, token).ConfigureAwait(false);
            await lease.Admission.RevalidateOriginalAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new(Guid.NewGuid(), project.Reference, query, options,
                Array.AsReadOnly(matches.Take(MaximumSearchResults).ToArray()), matches.Count > MaximumSearchResults, readable, skipped)
            {
                SourceRevisionSha256 = source.ContentRevisionSha256,
                FirstMatchIndex = checked((previousPage?.FirstMatchIndex ?? 0) + (previousPage?.Matches.Count ?? 0))
            };
        }
        catch (Exception error) { originalFailure = error; throw; }
        finally
        {
            try { await lease.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup) when (originalFailure is not null)
            { throw new AggregateException("Project search and its exact Home READ close both failed.", originalFailure, cleanup); }
        }
    }

    public async Task<string> ReadFileAsync(DeveloperResolvedProject project, string relativePath, CancellationToken token,
        Func<string, CancellationToken, Task>? presentReview = null)
    {
        DemandSafeProjectRelativePath(relativePath);
        await using var lease = await AcquireAsync(project, token, presentReview).ConfigureAwait(false);
        var text = await capture.ReadOriginalCapturedFileTextAsync(lease.Capture, lease.Admission,
            relativePath, token).ConfigureAwait(false)
            ?? throw new FileNotFoundException("The requested source file is not part of the genuine saved-project capture.", relativePath);
        return text;
    }

    /// <summary>Loads metadata from the SAME store recognised by a privately issued registered
    /// selection, then freshly reads every file through its actual Home/kernel admission. Paths
    /// and hashes are comparisons, never grants. Any missing, changed or denied file refuses the
    /// entire restore, preserving the prior session rather than returning a truncated success.</summary>
    public async Task<DeveloperOperationResult<DeveloperRestoredCleanEditorSession?>> RestoreCleanEditorSessionAsync(
        FileDeveloperWorkspaceStore store, DeveloperResolvedProject project, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            var selection = await SelectRegisteredAsync(project, token).ConfigureAwait(false);
            var profile = DemandEditorSessionStore(store, selection);
            var loaded = await store.GetEditorSessionAsync(project, profile, token).ConfigureAwait(false);
            if (!loaded.Succeeded) return SessionError<DeveloperRestoredCleanEditorSession?>(loaded.Error!);
            if (loaded.Value is null)
            {
                await RevalidateRegisteredAsync(selection, token).ConfigureAwait(false);
                return DeveloperOperationResult<DeveloperRestoredCleanEditorSession?>.Success(null);
            }
            await using var lease = await AcquireAsync(selection, token).ConfigureAwait(false);
            loaded = await store.GetEditorSessionAsync(project, profile, token).ConfigureAwait(false);
            if (!loaded.Succeeded) return SessionError<DeveloperRestoredCleanEditorSession?>(loaded.Error!);
            if (loaded.Value is not { } session)
                return DeveloperOperationResult<DeveloperRestoredCleanEditorSession?>.Success(null);
            var tabs = new List<DeveloperRestoredCleanEditorTab>();
            foreach (var tab in session.Tabs)
            {
                var text = await capture.ReadOriginalCapturedFileTextAsync(lease.Capture, lease.Admission,
                    tab.RelativePath, token).ConfigureAwait(false);
                if (text is null || !StringComparer.OrdinalIgnoreCase.Equals(DeveloperManualSourceEditOwner.Sha256(text), tab.ContentSha256))
                    return DeveloperOperationResult<DeveloperRestoredCleanEditorSession?>.Failure(
                        DeveloperOperationErrorCode.RevisionConflict,
                        "A saved tab is missing or changed. The previous session was preserved; open current project files explicitly.", project.Reference.ProjectId.ToString("D"));
                tabs.Add(new(tab, text));
            }
            await lease.Admission.RevalidateOriginalAsync(token).ConfigureAwait(false);
            return DeveloperOperationResult<DeveloperRestoredCleanEditorSession?>.Success(new(session, Array.AsReadOnly(tabs.ToArray())));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or InvalidOperationException or AggregateException)
        {
            // The actual configured owners retain their original read/close failures. Returning
            // a structured refused restoration keeps ordinary manual open usable; no source text
            // from a failed capture is returned and the prior canonical session is not rewritten.
            return DeveloperOperationResult<DeveloperRestoredCleanEditorSession?>.Failure(
                error is UnauthorizedAccessException ? DeveloperOperationErrorCode.PermissionRequired :
                    error is IOException or AggregateException ? DeveloperOperationErrorCode.StorageUnavailable : DeveloperOperationErrorCode.RevisionConflict,
                "Clean tab restoration could not obtain a current authorised source observation. Open files explicitly; the previous session remains saved.",
                project.Reference.ProjectId.ToString("D"));
        }
    }

    /// <summary>Re-observes the complete bounded clean session under real READ, closes that
    /// observation, then CAS-updates its presentation metadata in the canonical workspace. No
    /// draft text leaves the page, and no source write or project revision change occurs.</summary>
    public async Task<DeveloperOperationResult<DeveloperCleanEditorSession>> SaveCleanEditorSessionAsync(
        FileDeveloperWorkspaceStore store, FilesDeveloperOriginalCurrentProjectExecutionBridge? execution,
        DeveloperResolvedProject project, long expectedGeneration,
        IReadOnlyList<DeveloperCleanEditorTab> cleanTabs, string? selectedRelativePath, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(store); ArgumentNullException.ThrowIfNull(cleanTabs);
        if (execution is null)
            return DeveloperOperationResult<DeveloperCleanEditorSession>.Failure(DeveloperOperationErrorCode.CapabilityUnavailable,
                "The genuine command/pin reservation owner is unavailable. Clean tab state was not changed.", project.Reference.ProjectId.ToString("D"));
        if (cleanTabs.Count > DeveloperSourceReviewSession.MaximumOpenDocuments)
            throw new ArgumentOutOfRangeException(nameof(cleanTabs));
        var tabs = Array.AsReadOnly(cleanTabs.ToArray());
        IDisposable? reservation = null;
        try
        {
            Guid profile; IDeveloperProjectOriginalReadSelection selection; AuthenticatedResourceActor actor;
            await using (var lease = await AcquireAsync(project, token).ConfigureAwait(false))
            {
                profile = DemandEditorSessionStore(store, lease);
                selection = lease.Selection;
                actor = selections.GetOriginalRegisteredDescriptor(selection).OriginalActor;
                // Actual admission fence precedes the physical metadata write and is held across
                // every await, including exact READ close and the canonical CAS/atomic rename.
                reservation = execution.AcquireOriginalEditorSessionUpdate(project.Reference.WorkspaceId, actor);
                foreach (var tab in tabs)
                {
                    DemandSafeProjectRelativePath(tab.RelativePath);
                    var text = await capture.ReadOriginalCapturedFileTextAsync(lease.Capture, lease.Admission,
                        tab.RelativePath, token).ConfigureAwait(false);
                    if (text is null || !StringComparer.OrdinalIgnoreCase.Equals(DeveloperManualSourceEditOwner.Sha256(text), tab.ContentSha256))
                        return DeveloperOperationResult<DeveloperCleanEditorSession>.Failure(DeveloperOperationErrorCode.RevisionConflict,
                            "A clean tab changed before its session could be saved. The previous session was preserved.", project.Reference.ProjectId.ToString("D"));
                }
                await lease.Admission.RevalidateOriginalAsync(token).ConfigureAwait(false);
            }
            // Do not mutate the workspace document while this metadata-read witness is held.
            await selections.RevalidateOriginalAsync(selection, actor, token).ConfigureAwait(false);
            return await store.SaveEditorSessionAsync(project, profile, expectedGeneration, tabs, selectedRelativePath, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or InvalidOperationException or AggregateException)
        {
            var code = error is UnauthorizedAccessException ? DeveloperOperationErrorCode.PermissionRequired :
                error is IOException or AggregateException ? DeveloperOperationErrorCode.StorageUnavailable : DeveloperOperationErrorCode.RevisionConflict;
            return DeveloperOperationResult<DeveloperCleanEditorSession>.Failure(code,
                "Clean tab state could not be saved under the current source/execution owners. Its previous session was preserved; reopen the project to retry.",
                project.Reference.ProjectId.ToString("D"));
        }
        finally { reservation?.Dispose(); }
    }

    private Guid DemandEditorSessionStore(FileDeveloperWorkspaceStore store, ManualReadLease lease) =>
        DemandEditorSessionStore(store, lease.Selection);

    private Guid DemandEditorSessionStore(FileDeveloperWorkspaceStore store, IDeveloperProjectOriginalReadSelection selection)
    {
        var descriptor = selections.GetOriginalRegisteredDescriptor(selection);
        if (!selections.IsIssuedOriginalRegisteredDescriptor(selection, descriptor) ||
            !ReferenceEquals(descriptor.OriginalStore, store) || descriptor.OriginalActor.AccountId is not null ||
            descriptor.OriginalActor.OrganisationId is not null ||
            !Guid.TryParse(descriptor.OriginalActor.ProfileId, out var profile) || profile == Guid.Empty)
            throw new UnauthorizedAccessException("The actual registered source/profile must recognise the SAME canonical editor-session store.");
        return profile;
    }

    private static DeveloperOperationResult<T> SessionError<T>(DeveloperOperationError error) =>
        DeveloperOperationResult<T>.Failure(error.Code, error.Message, error.TargetId, error.Recoverable, error.Retryable);

    private async Task<IDeveloperProjectOriginalReadSelection> SelectRegisteredAsync(DeveloperResolvedProject project, CancellationToken token)
    {
        var configuration = await files.GetConfigurationAsync(token).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The original configured Files workspace is unavailable.");
        return await selections.SelectOriginalRegisteredProjectAsync(configuration.StoreId, project, token).ConfigureAwait(false);
    }

    private Task RevalidateRegisteredAsync(IDeveloperProjectOriginalReadSelection selection, CancellationToken token) =>
        selections.RevalidateOriginalAsync(selection, selections.GetOriginalRegisteredDescriptor(selection).OriginalActor, token);

    private async Task<ManualReadLease> AcquireAsync(DeveloperResolvedProject project, CancellationToken token,
        Func<string, CancellationToken, Task>? presentReview = null) =>
        await AcquireAsync(await SelectRegisteredAsync(project, token).ConfigureAwait(false), token, presentReview).ConfigureAwait(false);

    private async Task<ManualReadLease> AcquireAsync(IDeveloperProjectOriginalReadSelection selection, CancellationToken token,
        Func<string, CancellationToken, Task>? presentReview = null)
    {
        IDeveloperProjectOriginalReadAdmission admission;
        if (presentReview is null)
            admission = await reads.AcquireOriginalAsync(selection, token).ConfigureAwait(false);
        else if (reads is HomeDeveloperProjectReadAdmissionSource home)
        {
            // Only the explicit human Build present-review route may opt in. Existing cold
            // setup, edit, run, AI and recovery callers do not pass this presenter.
            var descriptor = selections.GetOriginalRegisteredDescriptor(selection);
            admission = await (selections.HasOriginalRegisteredReadTrustIdentity(selection, descriptor)
                ? home.AcquireOriginalRegisteredProjectReadAsync(selection, descriptor, token, presentReview)
                : home.AcquireOriginalAsync(selection, token, presentReview)).ConfigureAwait(false);
        }
        else throw new InvalidOperationException("The canonical Home source review is unavailable.");
        return await CaptureLeaseAsync(selection, admission, token).ConfigureAwait(false);
    }

    private async Task<ManualReadLease?> TryAcquireRestoredExplorerAsync(DeveloperResolvedProject project,
        CancellationToken token, Func<string, CancellationToken, Task> presentReview)
    {
        var selection = await SelectRegisteredAsync(project, token).ConfigureAwait(false);
        if (reads is not HomeDeveloperProjectReadAdmissionSource home)
            throw new InvalidOperationException("The canonical Home source review is unavailable.");
        var descriptor = selections.GetOriginalRegisteredDescriptor(selection);
        if (!selections.HasOriginalRegisteredReadTrustIdentity(selection, descriptor))
            return await AcquireAsync(selection, token, presentReview).ConfigureAwait(false);
        var admission = await home.TryAcquireRestoredExplorerReadAsync(selection, descriptor, token, presentReview).ConfigureAwait(false);
        return admission is null ? null : await CaptureLeaseAsync(selection, admission, token).ConfigureAwait(false);
    }

    private async Task<ManualReadLease> CaptureLeaseAsync(IDeveloperProjectOriginalReadSelection selection,
        IDeveloperProjectOriginalReadAdmission admission, CancellationToken token)
    {
        try
        {
            var capture = await selections.CaptureOriginalAsync(selection, admission, token).ConfigureAwait(false);
            return new(selection, admission, capture);
        }
        catch (Exception error)
        {
            // Close the SAME acquired admission before surfacing the acquisition fault. Preserve
            // BOTH the original acquisition fault and any close fault; never let a close fault
            // replace or swallow the acquisition failure.
            try { await admission.DisposeAsync().ConfigureAwait(false); }
            catch (Exception disposeError)
            {
                throw new AggregateException("Manual source acquisition failed and its genuine READ admission did not close cleanly.", error, disposeError);
            }
            throw;
        }
    }

    private static void DemandSafeProjectRelativePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Path.IsPathRooted(path) || path.Length > 2048 || path.IndexOf('\0') >= 0 ||
            path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(value => value is "." or ".."))
            throw new ArgumentException("A safe project-relative source path is required.", nameof(path));
    }
}


/// <summary>Explicit deterministic per-line matching. No language semantics, IO, store or grants.</summary>
public sealed record DeveloperProjectSearchOptions(bool UseRegex = false, bool MatchCase = true);
public sealed record DeveloperProjectSearchMatch(string RelativePath, int LineNumber, int ColumnNumber,
    int CharacterOffset, int Length, string LineText, string Preview, string ContentSha256);
public sealed record DeveloperProjectSearchResult(Guid ObservationId, DeveloperProjectReference Project,
    string Query, DeveloperProjectSearchOptions Options, IReadOnlyList<DeveloperProjectSearchMatch> Matches,
    bool HasMore, int ReadableFiles, int SkippedFiles)
{
    // Presentation provenance only. Continuation still requires fresh original Home/Files READ.
    public string? SourceRevisionSha256 { get; init; }
    public int FirstMatchIndex { get; init; }
}

/// <summary>Pure bounded search used by the genuine source owner, independently testable without
/// pretending a fixture issued Home admission. One hit per matching line matches existing search.</summary>
public sealed class DeveloperProjectSearchMatcher
{
    private readonly string _query;
    private readonly DeveloperProjectSearchOptions _options;
    private readonly Regex? _regex;
    public DeveloperProjectSearchMatcher(string query, DeveloperProjectSearchOptions options)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 4000)
            throw new ArgumentException("Use a literal or per-line regular expression of 1–4000 characters.", nameof(query));
        _query = query; _options = options ?? throw new ArgumentNullException(nameof(options));
        if (options.UseRegex)
        {
            _regex = new(query, RegexOptions.CultureInvariant | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase),
                TimeSpan.FromMilliseconds(100));
            var empty = _regex.Match("");
            if (empty.Success && empty.Length == 0) throw new ArgumentException("Zero-width regular expressions are not supported by project search.", nameof(query));
        }
    }
    public IReadOnlyList<DeveloperProjectSearchMatch> MatchText(string relativePath, string text, int maximumResults,
        CancellationToken token = default, int afterLine = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (maximumResults is < 1 or > 201) throw new ArgumentOutOfRangeException(nameof(maximumResults));
        if (afterLine < 0) throw new ArgumentOutOfRangeException(nameof(afterLine));
        var results = new List<DeveloperProjectSearchMatch>();
        var hash = DeveloperManualSourceEditOwner.Sha256(text); var begin = 0; var lineNumber = 1;
        while (begin < text.Length)
        {
            token.ThrowIfCancellationRequested();
            var end = begin;
            while (end < text.Length && text[end] is not '\r' and not '\n') end++;
            if (lineNumber <= afterLine)
            {
                if (end < text.Length && text[end] == '\r') end++;
                if (end < text.Length && text[end] == '\n') end++;
                begin = end; lineNumber++; continue;
            }
            var line = text[begin..end];
            int offset, length;
            if (_regex is { } regex)
            {
                var match = regex.Match(line); offset = match.Success ? match.Index : -1; length = match.Length;
                if (match.Success && length == 0) throw new ArgumentException("Zero-width regular-expression matches are not supported by project search.");
            }
            else { offset = line.IndexOf(_query, _options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase); length = _query.Length; }
            token.ThrowIfCancellationRequested();
            if (offset >= 0)
            {
                var start = Math.Max(0, offset - 60); var available = Math.Min(240, line.Length - start);
                var preview = (start > 0 ? "…" : "") + line.Substring(start, available) + (start + available < line.Length ? "…" : "");
                results.Add(new(relativePath, lineNumber, offset + 1, begin + offset, length,
                    line.Length > 4096 ? line[..4096] : line, preview, hash));
                if (results.Count == maximumResults) break;
            }
            if (end < text.Length && text[end] == '\r') end++;
            if (end < text.Length && text[end] == '\n') end++;
            begin = end; lineNumber++;
        }
        return results.AsReadOnly();
    }
}
