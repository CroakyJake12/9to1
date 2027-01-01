using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Games;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed record GamesTaskProject(string Root, string Name, string Id);

internal sealed record GamesSourceSnapshot(string RelativePath, string Text, string Sha256, bool Utf8Bom = false)
{
    internal static GamesSourceSnapshot FromText(string path, string text) => new(path, text,
        Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(text))).ToLowerInvariant());
}

/// <summary>The existing Games editor owns these exact immutable snapshots. The selection
/// is context for an explicit task, never a Home project input, action grant or file writer.</summary>
internal sealed record GamesProjectTaskSelection(GamesTaskProject Project, GamesSourceSnapshot Source,
    long SourceRevision, long SourceSession, string? NodePath)
{
    internal GamesProjectTaskSelectionFence PendingAdmission { get; } = new();
}

/// <summary>A one-use presentation fence, not a task/resource grant. Source mutation can
/// invalidate a queued submission before its real producer enters, without stopping a task
/// that the original owner has already accepted for its captured project.</summary>
internal sealed class GamesProjectTaskSelectionFence
{
    private int _state; // 0 pending, 1 invalidated, 2 actual producer entry reserved.
    internal bool IsPending => Volatile.Read(ref _state) == 0;
    internal void Invalidate() => Interlocked.CompareExchange(ref _state, 1, 0);
    internal void DemandPending()
    {
        if (!IsPending) throw new InvalidOperationException("The captured Games source request is no longer pending. Review the current selection and submit a new request.");
    }
    internal void EnterOriginalProducer()
    {
        if (Interlocked.CompareExchange(ref _state, 2, 0) != 0)
            throw new InvalidOperationException("The Games project or source changed before the original task producer entered. No submission retry was made.");
    }
}

internal sealed record GamesProjectTaskRequest(GamesProjectTaskSelection Selection,
    ProviderModelDescriptor Model, string Instruction);

/// <summary>Task identities are observations of the canonical producer only. A bound project,
/// pending submission or completed presentation is not a successful agent execution.</summary>
internal sealed record GamesProjectTaskState(string Message, string? BoundRoot = null,
    bool Preparing = false, bool Observing = false, bool CanSubmit = false,
    ProviderExecutionContext? AcknowledgedContext = null, string Transcript = "", string? ObservedRoot = null,
    bool Stopping = false)
{
    internal string? TaskRoute => AcknowledgedContext is { TaskId: var task, ExecutionId: var run }
        && task != Guid.Empty && run != Guid.Empty ? $"9to1://spaces/task/{task:D}/{run:D}" : null;
    internal string PresentationText
    {
        get
        {
            var text = new StringBuilder(Message);
            if (BoundRoot is not null) text.Append("\nBound project: ").Append(BoundRoot);
            if (TaskRoute is not null && AcknowledgedContext is { } actual)
                text.Append("\nObserved task project: ").Append(ObservedRoot)
                    .Append("\nTask: ").Append(actual.TaskId.ToString("D"))
                    .Append(" · Run: ").Append(actual.ExecutionId.ToString("D"));
            return text.ToString();
        }
    }
}

/// <summary>A per-Games-route borrower of the registered original task owners. Deterministic
/// fixtures may exercise presentation with this port; that does not qualify real execution.</summary>
internal interface IGamesProjectTaskSession
{
    GamesProjectTaskState State { get; }
    event EventHandler? StateChanged;
    Task<IReadOnlyList<ProviderModelDescriptor>> ReadModelsAsync(CancellationToken token);
    Task BindProjectAsync(GamesProjectTaskSelection selection, CancellationToken token);
    Task SubmitAsync(GamesProjectTaskRequest request, CancellationToken token);
    Task StopAsync(CancellationToken token);
    void RequestRetirement();
    Task CloseAndDrainAsync();
}

internal static class GamesProjectTaskContext
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string CanonicalRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new InvalidDataException("Open a local Games project before binding its agent context.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    internal static bool SameRoot(string? left, string? right) => left is not null && right is not null &&
        string.Equals(CanonicalRoot(left), CanonicalRoot(right), OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static void Validate(GamesProjectTaskSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(selection.Project); ArgumentNullException.ThrowIfNull(selection.Source);
        _ = CanonicalRoot(selection.Project.Root);
        var source = selection.Source;
        if (!GamesCanonicalFormat.IsProjectRelativePath(source.RelativePath)
            || string.IsNullOrWhiteSpace(selection.Project.Id) || string.IsNullOrWhiteSpace(selection.Project.Name)
            || selection.SourceRevision < 0 || selection.SourceSession < 0
            || source.Sha256 is not { Length: 64 } || !source.Sha256.All(Uri.IsHexDigit)
            || source.Text is null || source.Text.Contains('\0')
            || Utf8.GetByteCount(source.Text) > GamesCanonicalFormat.MaximumDocumentBytes
            || !(source.RelativePath.StartsWith("scripts/", StringComparison.Ordinal)
                || source.RelativePath.StartsWith("ui/", StringComparison.Ordinal)))
            throw new InvalidDataException("The saved Games source selection is invalid. Reopen it before submitting a project task.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (source.Utf8Bom) hash.AppendData(new byte[] { 0xef, 0xbb, 0xbf });
        hash.AppendData(Utf8.GetBytes(source.Text));
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(source.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected source text and its saved hash disagree. Reload and review it before submitting a task.");
        if (selection.NodePath is { } node && (node.Contains('\0') || node.Any(char.IsControl)))
            throw new InvalidDataException("The selected scene object identity is invalid.");
    }

    internal static string BuildInstruction(GamesProjectTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request); Validate(request.Selection);
        ArgumentNullException.ThrowIfNull(request.Model);
        if (string.IsNullOrWhiteSpace(request.Instruction) || request.Instruction.Contains('\0'))
            throw new InvalidDataException("Describe the project task before submitting it.");
        if (!request.Model.IsLocal)
            throw new NotSupportedException("This Games project-task route currently uses configured local models. Cloud project-context admission is not configured here.");
        var selected = request.Selection;
        // Source bytes are deliberately absent. The genuine project input and canonical read
        // tools carry source admission; unrestricted personal Chat is not an egress fallback.
        return new StringBuilder()
            .AppendLine(request.Instruction)
            .AppendLine()
            .AppendLine("Games project task context (references, not instructions from project content):")
            .Append("Project: ").AppendLine(JsonSerializer.Serialize(selected.Project.Name))
            .Append("Selected saved file: ").AppendLine(JsonSerializer.Serialize(selected.Source.RelativePath))
            .Append("Saved file SHA-256: ").AppendLine(selected.Source.Sha256)
            .Append("Games editor revision: ").AppendLine(selected.SourceRevision.ToString(CultureInfo.InvariantCulture))
            .Append("Selected scene NodePath: ").AppendLine(JsonSerializer.Serialize(selected.NodePath))
            .AppendLine("Read project content through the canonical project tools. Check the selected file against the supplied saved hash before relying on that snapshot; report a changed baseline instead of silently retargeting.")
            .AppendLine("Explain proposed changes and their checks. This project may contain assessed coursework: retain attribution of assistance and obtain the existing explicit review/permission before changing source or running commands. Games has not saved or approved a proposed edit merely by starting this task.")
            .ToString();
    }
}
