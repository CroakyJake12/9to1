using System.Diagnostics;
using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Intelligence;

/// <summary>Thin canonical Blitz adapter over the existing Freefall donor
/// implementation. The donor tree under 9to1 OS/platform/Source/Freefall is
/// pinned by digest and provenance; this adapter maps Freefall's typed command
/// grammar into canonical Blitz session actions instead of rebuilding the donor
/// UI, router, permission authority, memory, scheduler or storage.</summary>
public sealed class FreefallBlitzAdapter : IFreefallBlitzAdapter
{
    private const string DonorCommit = "a6bd2ef7f8ec3f9546e16b10a73d0e1864678286";
    private const string DonorArchiveSha256 = "02e27d7b3da6c99d9b58dac80ad32fbdb5548843294924dc59931b5646a5387e";
    private const string DonorContentDigest = "06da0fcc423b3f146b6a0fbea01e6a62b162f9a18b26343913d1b178f955ed6c";

    private readonly IBlitzSessionService _blitz;

    public FreefallBlitzAdapter(IBlitzSessionService blitz)
    {
        _blitz = blitz ?? throw new ArgumentNullException(nameof(blitz));
    }

    public FreefallDonorIdentity Donor { get; } = new(
        "Freefall",
        "Freefall (Blitz computer-use donor)",
        "https://github.com/walidboulanouar/freefall",
        DonorCommit,
        "MIT (Copyright (c) 2026 Freefall contributors)",
        "9to1 OS/platform/Source/Freefall",
        DonorArchiveSha256,
        485,
        DonorContentDigest);

    public Task<FreefallBlitzTranslation> TranslateAsync(string commandLine, string expectedRevision,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(expectedRevision, nameof(expectedRevision));
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            throw V10Guard.Validation("intel.freefall_command_incomplete", "F-INTEL",
                "A Freefall command line must be complete before it becomes a typed Blitz operation.");
        }

        var trimmed = commandLine.Trim();
        var tokens = Tokenize(trimmed);
        if (tokens.Count == 0)
        {
            throw V10Guard.Validation("intel.freefall_command_incomplete", "F-INTEL",
                "A Freefall command line must be complete before it becomes a typed Blitz operation.");
        }

        var command = tokens[0].ToLowerInvariant();
        var (kind, requiresReview, capability, effective) = command switch
        {
            "click" => RequireCoordinateCommand(tokens, "click", "click", 2, true, "blitz.action"),
            "double" => RequireCoordinateCommand(tokens, "double", "double-click", 2, true, "blitz.action"),
            "drag" => RequireCoordinateCommand(tokens, "drag", "drag", 4, true, "blitz.action"),
            "scroll" => RequireCoordinateCommand(tokens, "scroll", "scroll", 4, false, "blitz.action"),
            "type" => RequireTextCommand(tokens, "type", "type", true, "blitz.action"),
            "press" => RequireTextCommand(tokens, "press", "press", true, "blitz.action"),
            "open" => RequireTextCommand(tokens, "open", "launch", true, "blitz.action"),
            "focus" => RequireElementCommand(tokens, "focus", "focus", false, "blitz.action"),
            "move" => RequireCoordinateCommand(tokens, "move", "move", 2, false, "blitz.action"),
            "wait" => RequireNumberCommand(tokens, "wait", "wait", false, "blitz.observe"),
            "say" => RequireTextCommand(tokens, "say", "say", false, "blitz.observe"),
            "done" => RequireTextCommand(tokens, "done", "done", false, "blitz.observe"),
            "point" => RequireCoordinateCommand(tokens, "point", "point", 2, false, "blitz.observe"),
            "hold" => RequireTextCommand(tokens, "hold", "hold", true, "blitz.action"),
            "release" => RequireTextCommand(tokens, "release", "release", true, "blitz.action"),
            "inspect" => RequireCoordinateCommand(tokens, "inspect", "inspect", 4, false, "blitz.observe"),
            _ => throw V10Guard.Unsupported("intel.freefall_command_unsupported", "F-INTEL",
                $"Freefall command '{command}' is not part of the adopted canonical Blitz command bridge.")
        };

        var digest = V10Hashing.Sha256("freefall|" + effective + "|" + expectedRevision.Trim());
        return Task.FromResult(new FreefallBlitzTranslation(
            trimmed,
            kind,
            digest,
            IsComplete: true,
            requiresReview,
            capability,
            requiresReview
                ? $"Freefall command {command} maps to typed Blitz {kind} requiring exact review before dispatch."
                : $"Freefall command {command} maps to typed Blitz {kind} for the current observation sequence."));
    }

    public async Task<ActionAck> ExecuteAsync(string sessionId, string commandLine, string? approvalRef,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(sessionId, nameof(sessionId));
        var handle = await _blitz.InspectAsync(sessionId, ctx, ct).ConfigureAwait(false);
        var translation = await TranslateAsync(commandLine, handle.Revision, ctx, ct).ConfigureAwait(false);
        var action = new TypedAction(
            $"freefall-{translation.PayloadDigest[..16]}",
            translation.Kind,
            translation.PayloadDigest,
            approvalRef,
            handle.Revision,
            translation.RequiresReview);
        return await _blitz.ActAsync(sessionId, action, ctx, ct).ConfigureAwait(false);
    }

    private static (string Kind, bool RequiresReview, string Capability, string Effective) RequireCoordinateCommand(
        IReadOnlyList<string> tokens, string donorCommand, string kind, int minimumIntegers,
        bool requiresReview, string capability)
    {
        if (tokens.Count < 1 + minimumIntegers)
        {
            throw Incomplete(donorCommand);
        }

        foreach (var token in tokens.Skip(1).Take(minimumIntegers))
        {
            if (!int.TryParse(token, out _))
            {
                throw Invalid(donorCommand, "coordinate arguments must be integers");
            }
        }

        return (kind, requiresReview, capability, string.Join(' ', tokens));
    }

    private static (string Kind, bool RequiresReview, string Capability, string Effective) RequireTextCommand(
        IReadOnlyList<string> tokens, string donorCommand, string kind, bool requiresReview, string capability)
    {
        if (tokens.Count < 2 || string.IsNullOrWhiteSpace(tokens[1]))
        {
            throw Incomplete(donorCommand);
        }

        return (kind, requiresReview, capability,
            donorCommand + " " + string.Join(' ', tokens.Skip(1)));
    }

    private static (string Kind, bool RequiresReview, string Capability, string Effective) RequireNumberCommand(
        IReadOnlyList<string> tokens, string donorCommand, string kind, bool requiresReview, string capability)
    {
        if (tokens.Count < 2 || !int.TryParse(tokens[1], out _))
        {
            throw Incomplete(donorCommand);
        }

        return (kind, requiresReview, capability, donorCommand + " " + tokens[1]);
    }

    private static (string Kind, bool RequiresReview, string Capability, string Effective) RequireElementCommand(
        IReadOnlyList<string> tokens, string donorCommand, string kind, bool requiresReview, string capability)
    {
        if (tokens.Count < 2 || string.IsNullOrWhiteSpace(tokens[1]))
        {
            throw Incomplete(donorCommand);
        }

        return (kind, requiresReview, capability, donorCommand + " " + tokens[1]);
    }

    private static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        var escaped = false;
        foreach (var ch in line)
        {
            if (escaped)
            {
                current.Append(ch);
                escaped = false;
                continue;
            }

            if (ch == '\\' && inQuotes)
            {
                escaped = true;
                continue;
            }

            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (inQuotes || escaped)
        {
            throw V10Guard.Validation("intel.freefall_command_incomplete", "F-INTEL",
                "A Freefall command line with an unterminated quote is partial and is not consent.");
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static V10Exception Incomplete(string donorCommand) =>
        V10Guard.Validation("intel.freefall_command_incomplete", "F-INTEL",
            $"Freefall command {donorCommand} is partial and cannot become a typed Blitz operation.");

    private static V10Exception Invalid(string donorCommand, string reason) =>
        V10Guard.Validation("intel.freefall_command_invalid", "F-INTEL",
            $"Freefall command {donorCommand} is invalid: {reason}.");
}
