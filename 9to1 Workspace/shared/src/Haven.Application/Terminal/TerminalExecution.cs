/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Application/Terminal/TerminalExecution.cs.
 * What: Shared Terminal permission, redaction, and command-activity contracts.
 * Why: Terminal and agent commands must share policy and never leak secrets into visible history.
 */
using System.Text.RegularExpressions;
using Haven.Core;
namespace Haven.Application;
public enum TerminalPermissionDecision { Allowed, RequiresApproval, Denied }
public enum TerminalExecutionState { Requested, PermissionRequired, Denied, Running, Succeeded, Failed, Cancelled }
public enum TerminalCommandOrigin { User, Agent }
public sealed record TerminalPermissionResult(TerminalPermissionDecision Decision, string Reason);
public static class TerminalCommandPolicy
{
    public static TerminalPermissionResult Evaluate(PermissionMode permission, bool approvedOnce = false)
    {
        if (RuntimeSafetyState.IsSafeMode) return new(TerminalPermissionDecision.Denied, "9to1 recovery Safe Mode disables local command execution.");
        if (approvedOnce || permission == PermissionMode.FullAccess) return new(TerminalPermissionDecision.Allowed, "Command execution is allowed.");
        return permission switch
        {
            PermissionMode.Ask => new(TerminalPermissionDecision.RequiresApproval, "Command permission is Ask. Approve this command once to run it."),
            PermissionMode.AutoSafe => new(TerminalPermissionDecision.RequiresApproval, "Auto Safe does not automatically run arbitrary shell commands. Approve this command once to run it."),
            _ => new(TerminalPermissionDecision.Denied, "Command execution is not available.")
        };
    }
}
public static class SensitiveTextRedactor
{
    private const RegexOptions Scan = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private const string SensitiveName =
        @"(?:api[-_]?key|access[-_]?token|refresh[-_]?token|token|secret|password|passwd|authorization|cookie|credentials?|private[-_]?key|connection[-_]?string)";
    private static readonly Regex UrlPattern = new(@"https?://[^\s<>""']+", Scan);
    private static readonly Regex AuthHeader = new(@"^(?<key>[ \t]*(?:(?:proxy-)?authorization|(?:set-)?cookie))[ \t]*:[^\r\n]*", Scan | RegexOptions.Multiline);
    private static readonly Regex BearerPattern = new(@"\bBearer[ \t]+[A-Za-z0-9._~+/=-]+", Scan);
    private static readonly Regex SecretAssignment = new(
        @"(?<prefix>[""']?" + SensitiveName + @"[""']?[ \t]*[:=][ \t]*)(?:""(?:[^""\\\r\n]|\\[^\r\n])*""?|'(?:[^'\\\r\n]|\\[^\r\n])*'?|[^\s,;]+)", Scan);
    private static readonly Regex LongLineMarker = new(
        @"(?:https?://|\bBearer(?:[ \t]|$)|" + SensitiveName + @"[""']?[ \t]*(?:[:=]|$))", Scan);

    // At a forced split the current chunk cannot prove where an arbitrary
    // quoted value or URL ends. Do not release an unlabelled suffix later.
    internal static int SensitivePrefix(string text) => LongLineMarker.Match(text) is { Success: true } marker ? marker.Index : -1;

    public static string Redact(string? value, int maximumLength = 4_000)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (maximumLength < 1) throw new ArgumentOutOfRangeException(nameof(maximumLength));
        var sanitized = value.Replace('\0', ' ');
        sanitized = UrlPattern.Replace(sanitized, match => RedactUrl(match.Value));
        sanitized = AuthHeader.Replace(sanitized, "${key}: <redacted>");
        sanitized = BearerPattern.Replace(sanitized, "Bearer <redacted>");
        sanitized = SecretAssignment.Replace(sanitized, "${prefix}<redacted>");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile)) sanitized = sanitized.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        if (sanitized.Length <= maximumLength) return sanitized;
        var end = char.IsHighSurrogate(sanitized[maximumLength - 1]) ? maximumLength - 1 : maximumLength;
        return sanitized[..end] + "…";
    }
    private static string RedactUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return "<redacted URL>";
        try { return new UriBuilder(uri) { Query = string.Empty, Fragment = string.Empty, UserName = string.Empty, Password = string.Empty }.Uri.AbsoluteUri; }
        catch (UriFormatException) { return "<redacted URL>"; }
    }
}
public sealed record TerminalCommandActivity(Guid Id, TerminalCommandOrigin Origin, TerminalExecutionState State, string Command, string WorkingDirectory, ProcessResult? Result, string? Error, DateTimeOffset Timestamp);
public sealed class TerminalCommandActivityHub
{
    public event EventHandler<TerminalCommandActivity>? ActivityPublished;
    public void Publish(TerminalCommandActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ProcessResult? result = activity.Result is null ? null : activity.Result with { StandardOutput = SensitiveTextRedactor.Redact(activity.Result.StandardOutput, 120_000), StandardError = SensitiveTextRedactor.Redact(activity.Result.StandardError, 120_000) };
        ActivityPublished?.Invoke(this, activity with { Command = SensitiveTextRedactor.Redact(activity.Command, 8_000), WorkingDirectory = SensitiveTextRedactor.Redact(activity.WorkingDirectory, 8_000), Error = SensitiveTextRedactor.Redact(activity.Error, 8_000), Result = result });
    }
}
