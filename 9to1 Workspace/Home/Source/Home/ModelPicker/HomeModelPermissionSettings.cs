using System.Globalization;
using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>The V7 s13.C.11 remembered permission lists, in the authored order.</summary>
public enum HomeModelPermissionList
{
    Whitelist,
    Greylist,
    Blacklist,
}

/// <summary>The scoped permission gate choices. Allow and Deny affect only the current
/// request; Block and Always Allow also remember a scoped entry.</summary>
public enum HomeModelPermissionGateChoice
{
    Allow,
    Deny,
    Block,
    AlwaysAllow,
}

/// <summary>The effective permission outcome for one requested tool/action/resource.</summary>
public enum HomeModelPermissionVerdict
{
    Allow,
    Ask,
    Block,
    Deny,
}

/// <summary>The exact tool, action and resource scope requested by an attempted operation.</summary>
public sealed record HomeModelPermissionScope(
    string ToolId,
    string ActionId,
    string Resource);

/// <summary>One scoped request plus the remembered lists, at the moment of the check.</summary>
public sealed record HomeModelPermissionDecision(
    HomeModelPermissionVerdict Verdict,
    HomeModelPermissionList? Source,
    string Explanation);

/// <summary>The three sparse editable lists. They are manualled; no catalogue is
/// prepopulated, and no list grants access to a new source by itself.</summary>
public sealed record HomeModelPermissionLists(
    string[] AlwaysAllow,
    string[] AlwaysAsk,
    string[] AlwaysBlock)
{
    public static HomeModelPermissionLists Empty { get; } = new([], [], []);
}

/// <summary>Higher-level boundaries that a remembered allow entry can never bypass.</summary>
public sealed record HomeModelPermissionBoundaries(
    bool OperatingSystemDenied = false,
    bool ProviderDenied = false,
    bool AccountDenied = false,
    bool WorkspaceDenied = false,
    bool MandatoryApprovalRequired = false);

public sealed record HomeModelPermissionGateResult(
    HomeModelPermissionLists Lists,
    HomeModelPermissionVerdict CurrentResult,
    bool Remembered,
    string Explanation);

public sealed record HomeModelPermissionSettingsRecord(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    HomeModelPermissionLists Lists,
    long Revision);

public sealed record HomeModelPermissionValidation(
    bool Succeeded,
    string Explanation);

/// <summary>The authored Advanced Permission Options lists, scoped gate and restrictive
/// conflict precedence. A profile setting never grants access to a new source; OS,
/// provider, account, workspace and mandatory approval boundaries stay authoritative.</summary>
public static class HomeModelPermissionSettingsEditor
{
    public const int MaximumEntriesPerList = 256;
    public const int MaximumScopeFieldLength = 200;

    public const string Boundary =
        "A remembered allow entry cannot bypass the operating system, provider, account, " +
        "workspace or mandatory approval boundary. Profile settings do not themselves grant " +
        "access to a new source; the executing device applies the effective rules.";

    public const string SparseBoundary =
        "The three lists start empty. Add only the tools and permissions you intend to remember; " +
        "no full catalogue is prepopulated.";

    public const string GateBoundary =
        "Allow and Deny resolve only this request. Block remembers the scoped entry in the " +
        "Blacklist and Always Allow remembers it in the Whitelist; Always Ask always prompts.";

    public static IReadOnlyList<HomeModelPermissionList> ListOrder { get; } =
    [
        HomeModelPermissionList.Whitelist,
        HomeModelPermissionList.Greylist,
        HomeModelPermissionList.Blacklist,
    ];

    public static string ListLabel(HomeModelPermissionList list) => list switch
    {
        HomeModelPermissionList.Whitelist => "Whitelist (Always Allow)",
        HomeModelPermissionList.Greylist => "Greylist (Always Ask)",
        HomeModelPermissionList.Blacklist => "Blacklist (Always Block)",
        _ => list.ToString(),
    };

    public static string EntryKey(HomeModelPermissionScope scope) =>
        $"{scope.ToolId.Trim()} | {scope.ActionId.Trim()} | {scope.Resource.Trim()}";

    public static bool TryParse(string? entry, out HomeModelPermissionScope scope)
    {
        scope = new(string.Empty, string.Empty, string.Empty);
        if (string.IsNullOrWhiteSpace(entry)) return false;
        var parts = entry.Split('|');
        if (parts.Length != 3) return false;
        var tool = parts[0].Trim();
        var action = parts[1].Trim();
        var resource = parts[2].Trim();
        if (tool.Length == 0 || action.Length == 0 || resource.Length == 0) return false;
        if (tool.Length > MaximumScopeFieldLength || action.Length > MaximumScopeFieldLength ||
            resource.Length > MaximumScopeFieldLength) return false;
        scope = new(tool, action, resource);
        return true;
    }

    public static string[] Entries(HomeModelPermissionLists lists, HomeModelPermissionList list) =>
        list switch
        {
            HomeModelPermissionList.Whitelist => lists.AlwaysAllow ?? [],
            HomeModelPermissionList.Greylist => lists.AlwaysAsk ?? [],
            HomeModelPermissionList.Blacklist => lists.AlwaysBlock ?? [],
            _ => [],
        };

    public static HomeModelPermissionLists WithEntries(HomeModelPermissionLists lists,
        HomeModelPermissionList list, string[] entries) => list switch
        {
            HomeModelPermissionList.Whitelist => lists with { AlwaysAllow = entries },
            HomeModelPermissionList.Greylist => lists with { AlwaysAsk = entries },
            HomeModelPermissionList.Blacklist => lists with { AlwaysBlock = entries },
            _ => lists,
        };

    public static HomeModelPermissionValidation Validate(HomeModelPermissionLists lists)
    {
        ArgumentNullException.ThrowIfNull(lists);
        foreach (var list in ListOrder)
        {
            var entries = Entries(lists, list);
            if (entries.Length > MaximumEntriesPerList)
                return new(false,
                    $"{ListLabel(list)} has {entries.Length:N0} entries; at most " +
                    $"{MaximumEntriesPerList:N0} can be saved.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (!TryParse(entry, out var scope))
                    return new(false,
                        $"{ListLabel(list)} has an entry that is not " +
                        "\"tool | action | resource\" with non-blank, bounded fields: " +
                        $"{entry ?? string.Empty}.");
                var key = EntryKey(scope);
                if (!seen.Add(key))
                    return new(false,
                        $"{ListLabel(list)} contains {key} twice. Keep one remembered entry.");
            }
        }
        return new(true, Boundary + " " + SparseBoundary + " " + GateBoundary);
    }

    public static string[] NormalizeEntries(IEnumerable<string?>? entries)
    {
        var normalized = new List<string>();
        foreach (var entry in entries ?? [])
        {
            if (!TryParse(entry, out var scope)) continue;
            var key = EntryKey(scope);
            if (!normalized.Contains(key, StringComparer.Ordinal)) normalized.Add(key);
        }
        return normalized.ToArray();
    }

    public static HomeModelPermissionLists Normalize(HomeModelPermissionLists lists) => new(
        NormalizeEntries(lists.AlwaysAllow),
        NormalizeEntries(lists.AlwaysAsk),
        NormalizeEntries(lists.AlwaysBlock));

    /// <summary>Determines the effective verdict. Higher-level denials win over every list,
    /// Blacklist wins over Greylist, and Greylist wins over Whitelist. An unlisted scope
    /// returns Ask so the scoped permission gate can be shown.</summary>
    public static HomeModelPermissionDecision Evaluate(HomeModelPermissionLists lists,
        HomeModelPermissionScope scope, HomeModelPermissionBoundaries? boundaries = null)
    {
        ArgumentNullException.ThrowIfNull(lists);
        boundaries ??= new();
        if (!TryParse(EntryKey(scope), out var normalizedScope))
            return new(HomeModelPermissionVerdict.Deny, null,
                "The requested tool, action and resource must all be named before a " +
                "permission can be checked. " + Boundary);
        var key = EntryKey(normalizedScope);
        if (HigherLevelDenial(boundaries) is { } denial)
            return new(HomeModelPermissionVerdict.Block, null,
                $"{denial} This boundary takes precedence over every remembered allow entry. " +
                Boundary);
        if (boundaries.MandatoryApprovalRequired)
            return new(HomeModelPermissionVerdict.Ask, null,
                "A mandatory approval is required for this request. A remembered allow entry " +
                "does not bypass it. " + GateBoundary);
        if (Contains(lists.AlwaysBlock, key))
            return new(HomeModelPermissionVerdict.Block, HomeModelPermissionList.Blacklist,
                $"{key} is in the Blacklist (Always Block). " + Boundary);
        if (Contains(lists.AlwaysAsk, key))
            return new(HomeModelPermissionVerdict.Ask, HomeModelPermissionList.Greylist,
                $"{key} is in the Greylist (Always Ask); the scoped permission gate is shown. " +
                GateBoundary);
        if (Contains(lists.AlwaysAllow, key))
            return new(HomeModelPermissionVerdict.Allow, HomeModelPermissionList.Whitelist,
                $"{key} is in the Whitelist (Always Allow). " + Boundary);
        return new(HomeModelPermissionVerdict.Ask, null,
            $"{key} is not in any remembered list, so the scoped permission gate is shown. " +
            GateBoundary);
    }

    /// <summary>Applies one gate choice. Allow/Deny affect the current request only; Block
    /// moves the scope to the Blacklist and Always Allow moves it to the Whitelist. The
    /// opposite list entry is removed so the same scope cannot conflict.</summary>
    public static HomeModelPermissionGateResult ResolveGate(HomeModelPermissionLists lists,
        HomeModelPermissionScope scope, HomeModelPermissionGateChoice choice)
    {
        ArgumentNullException.ThrowIfNull(lists);
        if (!Enum.IsDefined(choice))
            return new(lists, HomeModelPermissionVerdict.Deny, false,
                "Choose Allow, Deny, Block or Always Allow for this request.");
        if (!TryParse(EntryKey(scope), out var normalizedScope))
            return new(lists, HomeModelPermissionVerdict.Deny, false,
                "The requested tool, action and resource must all be named before this " +
                "permission can be resolved.");
        var key = EntryKey(normalizedScope);
        switch (choice)
        {
            case HomeModelPermissionGateChoice.Allow:
                return new(lists, HomeModelPermissionVerdict.Allow, false,
                    $"Allowed {key} for this request only. No remembered list changed. " + Boundary);
            case HomeModelPermissionGateChoice.Deny:
                return new(lists, HomeModelPermissionVerdict.Deny, false,
                    $"Denied {key} for this request only. No remembered list changed. " + Boundary);
            case HomeModelPermissionGateChoice.Block:
                return new(Move(lists, key, HomeModelPermissionList.Blacklist),
                    HomeModelPermissionVerdict.Block, true,
                    $"Blocked {key} and remembered it in the Blacklist (Always Block). " + Boundary);
            default:
                return new(Move(lists, key, HomeModelPermissionList.Whitelist),
                    HomeModelPermissionVerdict.Allow, true,
                    $"Always allowed {key} and remembered it in the Whitelist. " + Boundary);
        }
    }

    public static HomeModelPermissionLists Remove(HomeModelPermissionLists lists,
        HomeModelPermissionList list, string entry)
    {
        ArgumentNullException.ThrowIfNull(lists);
        if (!TryParse(entry, out var scope)) return lists;
        var key = EntryKey(scope);
        var entries = Entries(lists, list);
        return WithEntries(lists, list,
            entries.Where(item => !string.Equals(Canonical(item), key, StringComparison.Ordinal))
                .ToArray());
    }

    public static HomeModelPermissionLists RevokeConflicts(HomeModelPermissionLists lists) => new(
        NormalizeEntries(lists.AlwaysAllow),
        NormalizeEntries(lists.AlwaysAsk),
        NormalizeEntries(lists.AlwaysBlock));

    private static HomeModelPermissionLists Move(HomeModelPermissionLists lists, string key,
        HomeModelPermissionList target)
    {
        var without = new HomeModelPermissionLists(
            Entries(lists, HomeModelPermissionList.Whitelist)
                .Where(item => !string.Equals(Canonical(item), key, StringComparison.Ordinal)).ToArray(),
            Entries(lists, HomeModelPermissionList.Greylist)
                .Where(item => !string.Equals(Canonical(item), key, StringComparison.Ordinal)).ToArray(),
            Entries(lists, HomeModelPermissionList.Blacklist)
                .Where(item => !string.Equals(Canonical(item), key, StringComparison.Ordinal)).ToArray());
        var targetEntries = Entries(without, target).Append(key).ToArray();
        return WithEntries(without, target, targetEntries);
    }

    private static bool Contains(string[]? entries, string key) =>
        (entries ?? []).Any(item => string.Equals(Canonical(item), key, StringComparison.Ordinal));

    private static string Canonical(string entry) =>
        TryParse(entry, out var scope) ? EntryKey(scope) : entry.Trim();

    private static string? HigherLevelDenial(HomeModelPermissionBoundaries boundaries)
    {
        if (boundaries.OperatingSystemDenied)
            return "The operating system denies this request.";
        if (boundaries.ProviderDenied)
            return "The selected provider denies this request.";
        if (boundaries.AccountDenied)
            return "The account boundary denies this request.";
        if (boundaries.WorkspaceDenied)
            return "The workspace boundary denies this request.";
        return null;
    }
}

public interface IHomeModelPermissionSettingsRepository
{
    Task<HomeModelPermissionSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored
    /// lists (zero for a first save). Null means it changed concurrently.</summary>
    Task<HomeModelPermissionSettingsRecord?> SaveAsync(
        HomeModelPermissionSettingsRecord settings, long expectedRevision,
        CancellationToken cancellationToken = default);
}

/// <summary>Durable Advanced Permission Options through Home's canonical record store.
/// They are owned by the authenticated local profile and the exact model, contain no
/// credential, and never stand in for an OS, provider, account, workspace or approval grant.</summary>
public sealed class HomeModelPermissionSettingsRepository(IHomeCoreStateStore store)
    : IHomeModelPermissionSettingsRepository
{
    private const string RecordType = "home.model-permission-settings";

    public static string ProfileKey(string profileId, string modelStableKey) =>
        $"{profileId.Length}:{profileId}{modelStableKey.Length}:{modelStableKey}";

    public async Task<HomeModelPermissionSettingsRecord?> GetAsync(string stableKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ??
                "Home permission-settings state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record =>
            record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<HomeModelPermissionSettingsRecord?> SaveAsync(
        HomeModelPermissionSettingsRecord settings, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!HomeModelPermissionSettingsEditor.Validate(settings.Lists).Succeeded) return null;
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) ||
            settings.Revision != expectedRevision + 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal))
            return null;
        var normalized = settings with
        {
            Lists = HomeModelPermissionSettingsEditor.Normalize(settings.Lists),
        };
        var envelope = new HomeCoreStateRecord(
            RecordId(normalized.StableKey), RecordType, 1, HomeDataScope.DeviceLocal,
            HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static HomeModelPermissionSettingsRecord Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home permission-settings schema; state preserved.");
        var settings = envelope.Payload.Deserialize<HomeModelPermissionSettingsRecord>()
            ?? throw new InvalidDataException("Home permission-settings payload is invalid.");
        if (string.IsNullOrWhiteSpace(settings.StableKey) || string.IsNullOrWhiteSpace(settings.ProfileId) ||
            string.IsNullOrWhiteSpace(settings.ModelStableKey) ||
            envelope.RecordId != RecordId(settings.StableKey) ||
            envelope.Revision != settings.Revision || settings.Revision < 1 ||
            !string.Equals(settings.StableKey,
                ProfileKey(settings.ProfileId, settings.ModelStableKey), StringComparison.Ordinal) ||
            !HomeModelPermissionSettingsEditor.Validate(settings.Lists).Succeeded)
            throw new InvalidDataException(
                "Home permission-settings identity, revision or values are invalid.");
        return settings with
        {
            Lists = HomeModelPermissionSettingsEditor.Normalize(settings.Lists),
        };
    }

    private static string RecordId(string stableKey) => RecordType + ":" + stableKey;
}
