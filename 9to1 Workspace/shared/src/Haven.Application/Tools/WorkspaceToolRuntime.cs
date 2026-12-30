/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Application/WorkspaceToolRuntime.cs, in the Application layer, which coordinates use cases through abstractions without owning platform details.
 * What: This file owns WorkspaceToolResult, WorkspaceToolRuntime, WorkspaceMutation. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The implementation depends on interfaces so policy remains testable and platform-specific details can be replaced.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>
/// Represents workspace tool result and keeps its related state and behavior together.
/// </summary>
public sealed record WorkspaceToolResult(ToolActivity Activity, string Output, ToolFailureDescriptor? Failure = null)
{
    // Source-only owner evidence. The task owner validates SAME preparation/result/physical receipt;
    // caller-written fields, Activity.Succeeded and output prose never become accepted mutation.
    public bool OriginalEffectBodyCompleted { get; init; }
    public Exception? OriginalRuntimeError { get; init; }
    // SAME returned process outcome; observation only, never permission or accepted-effect evidence.
    [System.Text.Json.Serialization.JsonIgnore]
    public ProcessResult? OriginalProcessResult { get; init; }
    // Full SAME original read result for local Dev/editor consumers; agent output remains bounded.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OriginalReadText { get; init; }
}

/// <summary>
/// Represents workspace tool runtime and keeps its related state and behavior together.
/// </summary>
public sealed class WorkspaceToolRuntime(
    IWorkspaceToolService tools,
    IWorkspaceStateRepository? history = null,
    TerminalCommandActivityHub? commandActivity = null,
    ToolOutputArchive? outputs = null)
{
    // Composition identity only; callers still need the actual issued preparation,
    // native review, original action fence and runtime admission before any write.
    internal IWorkspaceToolService OriginalWorkspaceService => tools;

    /// <summary>
    /// Stores max file characters locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaxFileCharacters = 1_000_000;
    /// <summary>
    /// Stores max tool output characters locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private const int MaxToolOutputCharacters = 120_000;
    /// <summary>
    /// Stores change sets locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private readonly WorkspaceChangeSetService _changeSets = new(tools);
    private sealed record OriginalResultBinding(IWorkspaceToolActionPreparation Preparation, string Root, string CallDigest);
    private static readonly ConditionalWeakTable<WorkspaceToolResult, OriginalResultBinding> OriginalResults = new();
    public static bool IsIssuedOriginalResult(IWorkspaceToolActionPreparation preparation, WorkspaceToolResult result) =>
        OriginalResults.TryGetValue(result, out var recorded) && ReferenceEquals(recorded.Preparation, preparation) &&
        recorded.Root == preparation.CanonicalWorkspaceRoot && recorded.CallDigest == WorkspaceToolOriginalDigest.Call(preparation.OriginalCall);

    /// <summary>
    /// Stores ignored directories locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".vs", ".idea", "node_modules", "bin", "obj", "dist", "build", "target", ".venv", "venv"
    };

    /// <summary>
    /// Gets or updates definitions, the bindable or domain state represented by this property.
    /// </summary>
    public IReadOnlyList<OllamaToolDefinition> Definitions =>
    [
        Definition("list_files", "List files and folders inside the selected 9to1 workspace.",
            new() { ["path"] = StringProperty("Workspace-relative folder, or . for the root."), ["max_depth"] = IntegerProperty("Recursion depth from 1 to 10.") }),
        Definition("read_file", "Read a UTF-8 text file inside the selected workspace.",
            new() { ["path"] = StringProperty("Workspace-relative file path.") }, "path"),
        Definition("search_files", "Search text files in the workspace for a literal query.",
            new() { ["query"] = StringProperty("Text to find."), ["path"] = StringProperty("Optional workspace-relative folder."), ["max_results"] = IntegerProperty("Maximum matches from 1 to 200.") }, "query"),
        Definition("write_file", "Create or completely replace a UTF-8 text file in the selected workspace using an atomic write.",
            new() { ["path"] = StringProperty("Workspace-relative file path."), ["content"] = StringProperty("Complete new file contents.") }, "path", "content"),
        Definition("replace_in_file", "Replace exact text in a workspace file. Prefer this for focused edits.",
            new() { ["path"] = StringProperty("Workspace-relative file path."), ["old_text"] = StringProperty("Exact text to replace."), ["new_text"] = StringProperty("Replacement text."), ["replace_all"] = BooleanProperty("Replace every match when true.") }, "path", "old_text", "new_text"),
        Definition("preview_change_set", "Preflight a multi-file change set without writing files. Returns hashes and line impact for review.",
            new() { ["changes_json"] = StringProperty("JSON array of objects with path, content, and optional expectedSha256.") }, "changes_json"),
        Definition("apply_change_set", "Apply a preflightable multi-file change set using sequential atomic file writes. A later failure may leave earlier changes applied; inspect the actual outcome before retrying.",
            new() { ["changes_json"] = StringProperty("JSON array of objects with path, content, and optional expectedSha256.") }, "changes_json"),
        Definition("run_command", "Run a command in the selected workspace using PowerShell on Windows or /bin/sh on POSIX, returning its exit code, output, and errors.",
            new() { ["command"] = StringProperty("Original command in the host shell: PowerShell on Windows, /bin/sh on POSIX."), ["timeout_seconds"] = IntegerProperty("Timeout from 1 to 900 seconds.") }, "command"),
        Definition("run_tests", "Detect and run this workspace's tests, or run a supplied test command.",
            new() { ["command"] = StringProperty("Optional explicit command in the same host shell (PowerShell on Windows, /bin/sh on POSIX)."), ["timeout_seconds"] = IntegerProperty("Timeout from 1 to 1800 seconds.") })
    ];

    /// <summary>
    /// Runs execute async while preserving the surrounding cancellation and error-handling contract.
    /// </summary>
    public Task<WorkspaceToolResult> ExecuteAsync(string workspaceRoot, OllamaToolCall call, CancellationToken cancellationToken, Guid? conversationId = null, Guid? containerId = null)
        => ExecuteCoreAsync(workspaceRoot, call, cancellationToken, conversationId, containerId, originalOwned: false);

    internal Task<WorkspaceToolResult> ExecuteOnBranchAsync(string workspaceRoot, OllamaToolCall call,
        CancellationToken token, Guid conversation, Guid? container, Guid? branch, Action<string>? preview) =>
        ExecuteCoreAsync(workspaceRoot, call, token, conversation, container, false, branch, preview);

    public Task<WorkspaceToolResult> ExecuteOriginalAsync(string workspaceRoot, OllamaToolCall call,
        ITaskRunToolActionPreparation originalPreparation, CancellationToken cancellationToken,
        Guid? conversationId = null, Guid? containerId = null)
    {
        if (originalPreparation is not IWorkspaceToolActionPreparation original ||
            !original.IsIssuedOriginalRuntime(tools, workspaceRoot, call))
            throw new UnauthorizedAccessException("Actual original workspace preparation/service/call pairing required.");
        // SAME executor body and change-set engine; only the native service is per-invocation fenced.
        // The external action owner, not this runtime, owns physical invocation Complete/Close.
        var owning = original.OriginalInvocation is { } physical
            ? new WorkspaceToolRuntime(physical.Tools, history, commandActivity, outputs) : this;
        return original.RunOriginalRuntimeAsync(tools, workspaceRoot, call,
            ct => owning.RecordOriginalRuntimeAsync(original, workspaceRoot, call, ct, conversationId, containerId), cancellationToken);
    }

    private async Task<WorkspaceToolResult> RecordOriginalRuntimeAsync(IWorkspaceToolActionPreparation preparation,
        string root, OllamaToolCall call, CancellationToken token, Guid? conversationId, Guid? containerId)
    {
        var result = await ExecuteCoreAsync(root, call, token, conversationId, containerId, originalOwned: true).ConfigureAwait(false);
        OriginalResults.Add(result, new(preparation, root, WorkspaceToolOriginalDigest.Call(call)));
        return result;
    }

    private async Task<WorkspaceToolResult> ExecuteCoreAsync(string workspaceRoot, OllamaToolCall call,
        CancellationToken cancellationToken, Guid? conversationId, Guid? containerId, bool originalOwned,
        Guid? branch = null, Action<string>? preview = null)
    {
        var started = Stopwatch.GetTimestamp();
        var originalEffectBodyCompleted = false;
        Task? originalHistoryTask = null;
        using var capture = outputs is not null && call.Name is "run_command" or "run_tests"
            ? outputs.Capture(conversationId ?? Guid.NewGuid(), branch ?? Guid.Empty, preview) : null;
        var originalProcess = new ProcessObservation { Capture = capture };
        var originalRead = new ReadObservation();
        var originalTraversal = new TraversalObservation();
        try
        {
            IReadOnlyList<WorkspaceMutation> mutations = [];
            string output;
            switch (call.Name)
            {
                case "write_file":
                    mutations = [await WriteFileAsync(workspaceRoot, RequiredText(call, "path"), Text(call, "content"), cancellationToken).ConfigureAwait(false)];
                    output = mutations[0].Output;
                    break;
                case "replace_in_file":
                    mutations = [await ReplaceInFileAsync(workspaceRoot, RequiredText(call, "path"), RequiredText(call, "old_text"), Text(call, "new_text"), Boolean(call, "replace_all"), cancellationToken).ConfigureAwait(false)];
                    output = mutations[0].Output;
                    break;
                case "preview_change_set":
                    output = await PreviewChangeSetAsync(workspaceRoot, RequiredText(call, "changes_json"), cancellationToken).ConfigureAwait(false);
                    break;
                case "apply_change_set":
                    var applied = await _changeSets.ApplyAsync(workspaceRoot, RequiredText(call, "changes_json"), cancellationToken).ConfigureAwait(false);
                    mutations = applied.Changes.Select(change => new WorkspaceMutation(change.Path, change.Before, change.After,
                        $"Applied change-set entry {change.Path} (+{change.LinesAdded}/-{change.LinesRemoved} lines).", change.LinesAdded, change.LinesRemoved)).ToArray();
                    output = applied.Summary;
                    break;
                default:
                    output = call.Name switch
                    {
                        "list_files" => originalOwned
                            ? await TraverseOriginalAsync(workspaceRoot, Text(call, "path", "."), Integer(call, "max_depth", 5), null, cancellationToken, originalTraversal).ConfigureAwait(false)
                            : await ListFilesAsync(workspaceRoot, Text(call, "path", "."), Integer(call, "max_depth", 5), cancellationToken).ConfigureAwait(false),
                        "read_file" => await ReadFileAsync(workspaceRoot, RequiredText(call, "path"), cancellationToken, originalOwned, originalRead).ConfigureAwait(false),
                        "search_files" => originalOwned
                            ? await TraverseOriginalAsync(workspaceRoot, Text(call, "path", "."), Integer(call, "max_results", 100), RequiredText(call, "query"), cancellationToken, originalTraversal).ConfigureAwait(false)
                            : await SearchFilesAsync(workspaceRoot, Text(call, "path", "."), RequiredText(call, "query"), Integer(call, "max_results", 100), cancellationToken).ConfigureAwait(false),
                        "run_command" => await RunCommandAsync(workspaceRoot, RequiredText(call, "command"), Integer(call, "timeout_seconds", 120), cancellationToken, originalProcess).ConfigureAwait(false),
                        "run_tests" => await RunTestsAsync(workspaceRoot, Text(call, "command"), Integer(call, "timeout_seconds", 600), cancellationToken, originalProcess).ConfigureAwait(false),
                        _ => throw new InvalidOperationException($"Unknown workspace tool '{call.Name}'.")
                    };
                    break;
            }

            originalEffectBodyCompleted = true; // Physical body settled before optional history/observers.
            if (history is not null)
            {
                foreach (var mutation in mutations)
                {
                    originalHistoryTask = history.AddVersionAsync(new WorkspaceVersion(Guid.NewGuid(), conversationId, containerId, Path.GetFullPath(workspaceRoot),
                        mutation.Path, WorkspaceVersionKind.Edit, mutation.Before, mutation.After, mutation.Output,
                        mutation.LinesAdded, mutation.LinesRemoved, DateTimeOffset.UtcNow), cancellationToken);
                    await originalHistoryTask.ConfigureAwait(false);
                }
            }

            var process = originalProcess.Result;
            var success = process is null || !process.TimedOut && process.ExitCode == 0;
            if (process is not null && capture is not null)
            {
                // Fall back to the returned process streams only when the process
                // owner did not supply a complete pipe observation.
                if (!capture.Observed)
                {
                    capture.Append(false, process.StandardOutput);
                    capture.CompletePipe(false);
                    capture.Append(true, process.StandardError);
                    capture.CompletePipe(true);
                }
                var summary = process.TimedOut ? "Command timed out" :
                    $"Exit code {process.ExitCode} · {process.Duration.TotalSeconds:0.0}s";
                output = summary + "\n" + capture.Finish(interrupted: process.TimedOut);
            }
            else output = Truncate(output, MaxToolOutputCharacters);
            var added = mutations.Sum(item => item.LinesAdded);
            var removed = mutations.Sum(item => item.LinesRemoved);
            var activity = new ToolActivity(Guid.NewGuid(), HumanLabel(call.Name), FirstLine(output),
                success, Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow, added, removed)
            {
                ExitCode = process?.ExitCode, ArtifactPath = capture?.Artifact,
                OutputExcerpt = capture is null ? null : output
            };
            return new WorkspaceToolResult(activity, output)
            {
                OriginalEffectBodyCompleted = originalOwned && originalEffectBodyCompleted,
                OriginalProcessResult = process, OriginalReadText = originalOwned ? originalRead.Text : null
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || originalOwned &&
            (originalHistoryTask?.IsFaulted == true || originalProcess.Task?.IsFaulted == true || originalTraversal.Task?.IsFaulted == true))
        {
            var detail = SensitiveTextRedactor.Redact(ex.Message, 1200);
            var partial = capture?.Artifact;
            var output = $"Tool error: {detail}";
            if (partial is not null)
                output += capture!.Capped ? $"\n[Partial session log, 64 MiB limit reached: {partial}]" :
                    $"\n[Incomplete session log: {partial}]";
            return new WorkspaceToolResult(
                new ToolActivity(Guid.NewGuid(), HumanLabel(call.Name), detail, false, Stopwatch.GetElapsedTime(started), DateTimeOffset.UtcNow)
                { ArtifactPath = partial, OutputExcerpt = partial is null ? null : output },
                output)
            {
                OriginalEffectBodyCompleted = originalOwned && originalEffectBodyCompleted,
                // One actual Task.Exception capture preserves every direct original history cause.
                // A sole cause keeps its exact object; nested groups remain exact, never Flattened.
                OriginalRuntimeError = originalOwned ? OriginalHistoryCause(originalHistoryTask?.IsFaulted == true
                    ? originalHistoryTask : originalProcess.Task?.IsFaulted == true ? originalProcess.Task : originalTraversal.Task, ex) : null,
                OriginalProcessResult = originalProcess.Result,
                OriginalReadText = originalOwned ? originalRead.Text : null
            };
        }
    }

    private sealed class TraversalObservation { internal Task<WorkspaceOriginalTraversalResult>? Task; }
    private async Task<string> TraverseOriginalAsync(string root, string path, int limit, string? query,
        CancellationToken token, TraversalObservation observation)
    {
        if (tools is not IWorkspaceOriginalTraversalService traversal)
            throw new PlatformNotSupportedException("The original invocation has no retained per-child traversal owner.");
        observation.Task = query is null ? traversal.ListOriginalFilesAsync(root, path, limit, token)
            : traversal.SearchOriginalFilesAsync(root, path, query, limit, token);
        var result = await observation.Task.ConfigureAwait(false);
        var lines = query is null
            ? result.Entries.Select(entry => entry.IsDirectory ? entry.RelativePath + "/" : $"{entry.RelativePath} ({entry.Size} bytes)")
            : result.Matches.Select(match => $"{match.RelativePath}:{match.Line}: {match.Text}");
        var body = string.Join('\n', lines);
        // Keep the coverage footer inside the existing presentation bound. The outer
        // runtime truncation must never erase a reached limit or exclusion report.
        const string marker = "\n[output character limit reached]";
        var outputLimited = body.Length > MaxToolOutputCharacters - 512;
        if (outputLimited) body = body[..(MaxToolOutputCharacters - 512 - marker.Length)] + marker;
        var bounded = outputLimited || result.EntryLimitReached || result.DepthLimitReached || result.ResultLimitReached || result.ByteLimitReached || result.ValidationLimitReached;
        if (body.Length == 0) body = query is null ? "No entries observed." : "No matches observed.";
        return body + $"\n[read coverage: {(bounded ? "bounded" : "declared folder scanned")}; output-limit={outputLimited}; entry-limit={result.EntryLimitReached}; depth-limit={result.DepthLimitReached}; match-limit={result.ResultLimitReached}; byte-limit={result.ByteLimitReached}; validation-limit={result.ValidationLimitReached}; ignored-folders={result.IgnoredDirectoryCount}; large-files={result.LargeFileCount}; binary-files={result.BinaryFileCount}]";
    }

    private static Exception OriginalHistoryCause(Task? actualHistory, Exception observed)
    {
        var original = actualHistory?.Exception;
        return original is null ? observed : original.InnerExceptions.Count == 1 ? original.InnerExceptions[0] : original;
    }

    /// <summary>
    /// Performs preview change set asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private async Task<string> PreviewChangeSetAsync(string root, string json, CancellationToken cancellationToken)
    {
        var preview = await _changeSets.PreviewAsync(root, json, cancellationToken).ConfigureAwait(false);
        var builder = new StringBuilder();
        builder.Append("Change set preview: ").Append(preview.Count).AppendLine(preview.Count == 1 ? " file" : " files");
        foreach (var item in preview)
        {
            builder.Append("- ").Append(item.Path)
                .Append(item.Existed ? " [modify]" : " [create]")
                .Append(" +").Append(item.LinesAdded).Append("/-").Append(item.LinesRemoved)
                .Append(" before=").Append(item.BeforeSha256)
                .Append(" after=").Append(item.AfterSha256).AppendLine();
        }
        return builder.ToString().TrimEnd();
    }

    /// <summary>
    /// Performs list files asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private async Task<string> ListFilesAsync(string root, string relativePath, int maxDepth, CancellationToken cancellationToken)
    {
        var start = tools.ResolveWorkspacePath(root, relativePath);
        if (!Directory.Exists(start)) throw new DirectoryNotFoundException(relativePath);
        maxDepth = Math.Clamp(maxDepth, 1, 10);
        var baseDepth = start.Count(character => character == Path.DirectorySeparatorChar || character == Path.AltDirectorySeparatorChar);
        var results = new List<string>();
        var pending = new Stack<string>();
        pending.Push(start);
        while (pending.Count > 0 && results.Count < 2000)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            var depth = current.Count(character => character == Path.DirectorySeparatorChar || character == Path.AltDirectorySeparatorChar) - baseDepth;
            foreach (var entry in Directory.EnumerateFileSystemEntries(current).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry);
                var relative = Path.GetRelativePath(root, entry).Replace(Path.DirectorySeparatorChar, '/');
                if (Directory.Exists(entry))
                {
                    if (IgnoredDirectories.Contains(name)) continue;
                    results.Add(relative + "/");
                    if (depth + 1 < maxDepth) pending.Push(entry);
                }
                else results.Add($"{relative} ({new FileInfo(entry).Length} bytes)");
                if (results.Count >= 2000) break;
            }
        }
        await Task.CompletedTask;
        return results.Count == 0 ? "Workspace folder is empty." : string.Join('\n', results);
    }

    /// <summary>
    /// Performs read file asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private sealed class ReadObservation { internal string? Text; }

    private async Task<string> ReadFileAsync(string root, string path, CancellationToken cancellationToken, bool originalOwned, ReadObservation observation)
    {
        var resolved = tools.ResolveWorkspacePath(root, path);
        if (!originalOwned)
        {
            var info = new FileInfo(resolved);
            if (!info.Exists) throw new FileNotFoundException("Workspace file was not found.", path);
            if (info.Length > 4 * 1024 * 1024) throw new InvalidOperationException("File is larger than 9to1's 4 MB text-read limit.");
        }
        // The original physical source checks the SAME held read handle and existing 4 MB
        // limit. Do not follow a mutable filename again outside that owning read port.
        var content = await tools.ReadTextAsync(root, path, cancellationToken).ConfigureAwait(false);
        if (content.IndexOf('\0') >= 0) throw new InvalidOperationException("File appears to be binary.");
        if (originalOwned) observation.Text = content; // SAME returned read string, before presentation truncation.
        return Truncate(content, MaxFileCharacters);
    }

    /// <summary>
    /// Performs search files asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private async Task<string> SearchFilesAsync(string root, string relativePath, string query, int maxResults, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("Search query is required.");
        var start = tools.ResolveWorkspacePath(root, relativePath);
        if (!Directory.Exists(start)) throw new DirectoryNotFoundException(relativePath);
        maxResults = Math.Clamp(maxResults, 1, 200);
        var matches = new List<string>();
        foreach (var path in Directory.EnumerateFiles(start, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ContainsIgnoredDirectory(root, path)) continue;
            var info = new FileInfo(path);
            if (info.Length > 2 * 1024 * 1024) continue;
            string[] lines;
            try { lines = await File.ReadAllLinesAsync(path, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException) { continue; }
            for (var index = 0; index < lines.Length; index++)
            {
                if (!lines[index].Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                matches.Add($"{Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')}:{index + 1}: {Truncate(lines[index].Trim(), 300)}");
                if (matches.Count >= maxResults) return string.Join('\n', matches) + "\n[search result limit reached]";
            }
        }
        return matches.Count == 0 ? "No matches found." : string.Join('\n', matches);
    }

    /// <summary>
    /// Performs write file asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private async Task<WorkspaceMutation> WriteFileAsync(string root, string path, string content, CancellationToken cancellationToken)
    {
        string before;
        try { before = await tools.ReadTextAsync(root, path, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { before = string.Empty; }
        await tools.WriteTextAtomicAsync(root, path, content, cancellationToken).ConfigureAwait(false);
        var (added, removed) = CountLineChanges(before, content);
        return new WorkspaceMutation(path, before, content, $"Wrote {path} ({content.Length} characters, +{added}/-{removed} lines).", added, removed);
    }

    /// <summary>
    /// Performs replace in file asynchronously so I/O does not block the caller's thread.
    /// </summary>
    private async Task<WorkspaceMutation> ReplaceInFileAsync(string root, string path, string oldText, string newText, bool replaceAll, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(oldText)) throw new ArgumentException("old_text is required.");
        var content = await tools.ReadTextAsync(root, path, cancellationToken).ConfigureAwait(false);
        var first = content.IndexOf(oldText, StringComparison.Ordinal);
        if (first < 0) throw new InvalidOperationException("Exact old_text was not found in the file.");
        int replacements;
        string updated;
        if (replaceAll)
        {
            replacements = CountOccurrences(content, oldText);
            updated = content.Replace(oldText, newText, StringComparison.Ordinal);
        }
        else
        {
            replacements = 1;
            updated = string.Concat(content.AsSpan(0, first), newText, content.AsSpan(first + oldText.Length));
        }
        await tools.WriteTextAtomicAsync(root, path, updated, cancellationToken).ConfigureAwait(false);
        var (added, removed) = CountLineChanges(content, updated);
        return new WorkspaceMutation(path, content, updated,
            $"Updated {path} ({replacements} replacement{(replacements == 1 ? string.Empty : "s")}, +{added}/-{removed} lines).", added, removed);
    }

    /// <summary>
    /// Runs run command async while preserving the surrounding cancellation and error-handling contract.
    /// </summary>
    private sealed class ProcessObservation
    {
        internal ToolOutputCapture? Capture;
        internal Task<ProcessResult>? Task;
        internal ProcessResult? Result;
    }

    private async Task<string> RunCommandAsync(string root, string command, int timeoutSeconds, CancellationToken cancellationToken,
        ProcessObservation observation)
    {
        timeoutSeconds = Math.Clamp(timeoutSeconds, 1, 900);
        var executionId = Guid.NewGuid();
        commandActivity?.Publish(new TerminalCommandActivity(executionId, TerminalCommandOrigin.Agent, TerminalExecutionState.Requested, command, root, null, null, DateTimeOffset.UtcNow));
        commandActivity?.Publish(new TerminalCommandActivity(executionId, TerminalCommandOrigin.Agent, TerminalExecutionState.Running, command, root, null, null, DateTimeOffset.UtcNow));
        try
        {
            var originalRequest = WorkspaceToolProcessRequestFactory.CreateOriginal(root, command, timeoutSeconds)
                with { OutputCapture = observation.Capture };
            observation.Task = tools.RunProcessAsync(originalRequest, cancellationToken);
            var result = await observation.Task.ConfigureAwait(false);
            observation.Result = result; // Retain known process outcome before observer/formatting work.
            var state = result.TimedOut ? TerminalExecutionState.Cancelled : result.ExitCode == 0 ? TerminalExecutionState.Succeeded : TerminalExecutionState.Failed;
            commandActivity?.Publish(new TerminalCommandActivity(executionId, TerminalCommandOrigin.Agent, state, command, root, result, result.TimedOut ? "Command timed out." : null, DateTimeOffset.UtcNow));
            return FormatProcess(result);
        }
        catch (OperationCanceledException)
        {
            commandActivity?.Publish(new TerminalCommandActivity(executionId, TerminalCommandOrigin.Agent, TerminalExecutionState.Cancelled, command, root, null, "Command cancelled.", DateTimeOffset.UtcNow));
            throw;
        }
        catch (Exception ex)
        {
            commandActivity?.Publish(new TerminalCommandActivity(executionId, TerminalCommandOrigin.Agent, TerminalExecutionState.Failed, command, root, null, ex.Message, DateTimeOffset.UtcNow));
            throw;
        }
    }

    /// <summary>
    /// Runs run tests async while preserving the surrounding cancellation and error-handling contract.
    /// </summary>
    private async Task<string> RunTestsAsync(string root, string command, int timeoutSeconds, CancellationToken cancellationToken,
        ProcessObservation observation)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            command = Directory.EnumerateFiles(root, "*.sln", SearchOption.TopDirectoryOnly).Any() ? "dotnet test"
                : File.Exists(Path.Combine(root, "package.json")) ? "npm test"
                : File.Exists(Path.Combine(root, "go.mod")) ? "go test ./..."
                : throw new InvalidOperationException("No supported test project was detected. Supply a test command.");
        }
        return await RunCommandAsync(root, command, Math.Clamp(timeoutSeconds, 1, 1800), cancellationToken, observation).ConfigureAwait(false);
    }

    /// <summary>
    /// Performs the format process step owned by this component.
    /// </summary>
    private static string FormatProcess(ProcessResult result)
    {
        var builder = new StringBuilder();
        builder.Append("Exit code: ").Append(result.ExitCode).Append(" · Duration: ").Append(result.Duration.TotalSeconds.ToString("0.0")).AppendLine("s");
        if (result.TimedOut) builder.AppendLine("Command timed out.");
        if (!string.IsNullOrWhiteSpace(result.StandardOutput)) builder.AppendLine("STDOUT:").AppendLine(result.StandardOutput.TrimEnd());
        if (!string.IsNullOrWhiteSpace(result.StandardError)) builder.AppendLine("STDERR:").AppendLine(result.StandardError.TrimEnd());
        return builder.ToString().TrimEnd();
    }

    /// <summary>
    /// Performs the definition step owned by this component.
    /// </summary>
    private static OllamaToolDefinition Definition(string name, string description, Dictionary<string, object> properties, params string[] required) => new(name, description, properties, required);
    /// <summary>
    /// Performs the string property step owned by this component.
    /// </summary>
    private static Dictionary<string, object> StringProperty(string description) => new() { ["type"] = "string", ["description"] = description };
    /// <summary>
    /// Performs the integer property step owned by this component.
    /// </summary>
    private static Dictionary<string, object> IntegerProperty(string description) => new() { ["type"] = "integer", ["description"] = description };
    /// <summary>
    /// Performs the boolean property step owned by this component.
    /// </summary>
    private static Dictionary<string, object> BooleanProperty(string description) => new() { ["type"] = "boolean", ["description"] = description };

    /// <summary>
    /// Performs the required text step owned by this component.
    /// </summary>
    private static string RequiredText(OllamaToolCall call, string key)
    {
        var value = Text(call, key);
        return string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{key} is required.") : value;
    }

    /// <summary>
    /// Performs the text step owned by this component.
    /// </summary>
    private static string Text(OllamaToolCall call, string key, string fallback = "") =>
        call.Arguments.TryGetValue(key, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : value.ToString() : fallback;
    /// <summary>
    /// Performs the integer step owned by this component.
    /// </summary>
    private static int Integer(OllamaToolCall call, string key, int fallback) =>
        call.Arguments.TryGetValue(key, out var value) && value.TryGetInt32(out var result) ? result : fallback;
    /// <summary>
    /// Performs the boolean step owned by this component.
    /// </summary>
    private static bool Boolean(OllamaToolCall call, string key) =>
        call.Arguments.TryGetValue(key, out var value) && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var result) && result);

    /// <summary>
    /// Performs the contains ignored directory step owned by this component.
    /// </summary>
    private static bool ContainsIgnoredDirectory(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(IgnoredDirectories.Contains);
    }

    /// <summary>
    /// Performs the count occurrences step owned by this component.
    /// </summary>
    private static int CountOccurrences(string content, string value)
    {
        var count = 0;
        var offset = 0;
        while ((offset = content.IndexOf(value, offset, StringComparison.Ordinal)) >= 0) { count++; offset += value.Length; }
        return count;
    }

    private static (int Added, int Removed) CountLineChanges(string before, string after)
    {
        var oldLines = before.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var newLines = after.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var prefix = 0;
        while (prefix < oldLines.Length && prefix < newLines.Length && oldLines[prefix] == newLines[prefix]) prefix++;
        var suffix = 0;
        while (suffix < oldLines.Length - prefix && suffix < newLines.Length - prefix && oldLines[oldLines.Length - 1 - suffix] == newLines[newLines.Length - 1 - suffix]) suffix++;
        return (Math.Max(0, newLines.Length - prefix - suffix), Math.Max(0, oldLines.Length - prefix - suffix));
    }

    /// <summary>
    /// Performs the human label step owned by this component.
    /// </summary>
    private static string HumanLabel(string name) => name switch
    {
        "list_files" => "Listed project files",
        "read_file" => "Read a file",
        "search_files" => "Searched project files",
        "write_file" => "Wrote a file",
        "replace_in_file" => "Edited a file",
        "preview_change_set" => "Previewed a change set",
        "apply_change_set" => "Applied a change set",
        "run_command" => "Ran a command",
        "run_tests" => "Ran tests",
        _ => name.Replace('_', ' ')
    };

    /// <summary>
    /// Performs the first line step owned by this component.
    /// </summary>
    private static string FirstLine(string value) => value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "Completed";
    /// <summary>
    /// Performs the truncate step owned by this component.
    /// </summary>
    private static string Truncate(string value, int limit) => value.Length <= limit ? value : value[..limit] + "\n[truncated]";
    /// <summary>
    /// Represents workspace mutation and keeps its related state and behavior together.
    /// </summary>
    private sealed record WorkspaceMutation(string Path, string Before, string After, string Output, int LinesAdded, int LinesRemoved);
}
