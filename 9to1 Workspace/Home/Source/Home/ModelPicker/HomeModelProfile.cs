using System.Text.Json;
using HavenOS.Home.Core;

namespace HavenOS.Home;

/// <summary>The authored section order from V7 s13.C.3. Model Details is expanded first; the
/// remaining headings stay collapsed in this order until their own editors are implemented.</summary>
public enum HomeModelProfileSection
{
    ModelDetails,
    ResponsePreferences,
    ModelProfile,
    BasicRoleSettings,
    AdvancedRoleSettings,
    InferenceSettings,
    AdvancedResponseSettings,
    AdvancedInferenceSettings,
    AdvancedPermissionOptions,
    Mesh,
}

/// <summary>One durable model profile. It keeps stable identity, the owning local profile, the
/// exact base model/artifact, the user-facing description, a natural-language inference role and
/// the Show in picker choice. The role is instructions for a profile; it never changes model
/// weights, capabilities or permissions by itself.</summary>
public sealed record HomeModelProfileRecord(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    string DisplayName,
    string Description,
    string RoleDescription,
    bool ShowInPicker,
    long Revision,
    string ModelNickname = "",
    string UserNickname = "")
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public global::Haven.Core.ModelCapabilityPreference? CapabilityPreference { get; init; }
}

public sealed record HomeModelProfileValidation(
    bool Succeeded,
    string Code,
    string Explanation,
    string? DisplayName,
    string? Description,
    string? RoleDescription);

public static class HomeModelProfileEditor
{
    public const int MaximumDisplayNameLength = 120;
    public const int MaximumDescriptionLength = 2_000;
    public const int MaximumRoleDescriptionLength = 4_000;

    public static IReadOnlyList<HomeModelProfileSection> SectionOrder { get; } =
    [
        HomeModelProfileSection.ModelDetails,
        HomeModelProfileSection.ResponsePreferences,
        HomeModelProfileSection.ModelProfile,
        HomeModelProfileSection.BasicRoleSettings,
        HomeModelProfileSection.AdvancedRoleSettings,
        HomeModelProfileSection.InferenceSettings,
        HomeModelProfileSection.AdvancedResponseSettings,
        HomeModelProfileSection.AdvancedInferenceSettings,
        HomeModelProfileSection.AdvancedPermissionOptions,
        HomeModelProfileSection.Mesh,
    ];

    public static bool IsExpandedByDefault(HomeModelProfileSection section) =>
        section == HomeModelProfileSection.ModelDetails;

    public static string Label(HomeModelProfileSection section) => section switch
    {
        HomeModelProfileSection.ModelDetails => "Model Details",
        HomeModelProfileSection.ResponsePreferences => "Response Preferences",
        HomeModelProfileSection.ModelProfile => "Model Profile",
        HomeModelProfileSection.BasicRoleSettings => "Basic Role Settings",
        HomeModelProfileSection.AdvancedRoleSettings => "Advanced Role Settings",
        HomeModelProfileSection.InferenceSettings => "Inference Settings",
        HomeModelProfileSection.AdvancedResponseSettings => "Advanced Response Settings",
        HomeModelProfileSection.AdvancedInferenceSettings => "Advanced Inference Settings",
        HomeModelProfileSection.AdvancedPermissionOptions => "Advanced Permission Options",
        HomeModelProfileSection.Mesh => "Mesh",
        _ => section.ToString(),
    };

    /// <summary>Validates the editable Model Details and Basic Role Settings choices. A blank
    /// display name is refused; limits are stated with concrete counts. The explanation never
    /// claims that a role applies to the model's weights, capabilities or permissions.</summary>
    public static HomeModelProfileValidation Validate(string? displayName, string? description, string? roleDescription)
    {
        var name = displayName?.Trim() ?? string.Empty;
        var descriptionText = description?.Trim() ?? string.Empty;
        var role = roleDescription?.Trim() ?? string.Empty;
        if (name.Length == 0)
            return new(false, "ProfileNameRequired",
                "Enter a profile name so the model and its settings can be identified.", null, descriptionText, role);
        if (name.Length > MaximumDisplayNameLength)
            return new(false, "ProfileNameTooLong",
                $"The profile name is {name.Length:N0} characters; the limit is {MaximumDisplayNameLength:N0}.", name, descriptionText, role);
        if (descriptionText.Length > MaximumDescriptionLength)
            return new(false, "ProfileDescriptionTooLong",
                $"The description is {descriptionText.Length:N0} characters; the limit is {MaximumDescriptionLength:N0}.", name, descriptionText, role);
        if (role.Length > MaximumRoleDescriptionLength)
            return new(false, "ProfileRoleTooLong",
                $"The role description is {role.Length:N0} characters; the limit is {MaximumRoleDescriptionLength:N0}.", name, descriptionText, role);
        return new(true, "ProfileValid",
            "Saved as profile instructions. The role does not change the model's weights, capabilities or permissions.",
            name, descriptionText, role);
    }
}

public sealed record HomeModelNicknameValidation(
    bool Succeeded,
    string Explanation,
    string ModelNickname,
    string UserNickname);

/// <summary>The V7 s13.C.6 Model Profile nicknames. A nickname is saved as profile
/// presentation; it never changes the model's weights, capabilities or permissions.</summary>
public static class HomeModelNicknameEditor
{
    public const int MaximumNicknameLength = 80;

    public static HomeModelNicknameValidation Validate(string? modelNickname, string? userNickname)
    {
        var model = modelNickname?.Trim() ?? string.Empty;
        var user = userNickname?.Trim() ?? string.Empty;
        if (model.Length > MaximumNicknameLength)
            return new(false,
                $"The model nickname is {model.Length:N0} characters; the limit is {MaximumNicknameLength:N0}.",
                model, user);
        if (user.Length > MaximumNicknameLength)
            return new(false,
                $"Your nickname is {user.Length:N0} characters; the limit is {MaximumNicknameLength:N0}.",
                model, user);
        return new(true,
            "Nicknames are saved with this profile. They change how the model and you are addressed; " +
            "they do not change the model's weights, capabilities or permissions.",
            model, user);
    }
}

/// <summary>One saved model profile projected for Model Hub's downloaded-profile list. It
/// keeps the profile's stable ownership and the exact base model it belongs to; it does not
/// resolve the model in a catalogue or claim that the profile is loadable.</summary>
public sealed record HomeModelProfileListing(
    string StableKey,
    string ProfileId,
    string ModelStableKey,
    string DisplayName,
    string RoleSummary,
    bool ShowInPicker,
    long Revision);

/// <summary>Deterministic projection of one local profile's saved Model Hub profiles.
/// Invalid or duplicate records are refused rather than silently repaired; a listing is
/// never invented for a model that has no saved profile.</summary>
public static class HomeModelProfileCatalogue
{
    public const string NoRoleSummary = "No role instructions saved";

    public static IReadOnlyList<HomeModelProfileListing> Project(
        IEnumerable<HomeModelProfileRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var listings = records.Select(record =>
        {
            ArgumentNullException.ThrowIfNull(record);
            if (string.IsNullOrWhiteSpace(record.StableKey) || string.IsNullOrWhiteSpace(record.ProfileId) ||
                string.IsNullOrWhiteSpace(record.ModelStableKey) || record.Revision < 1 ||
                !string.Equals(record.StableKey,
                    HomeModelProfileRepository.ProfileKey(record.ProfileId, record.ModelStableKey),
                    StringComparison.Ordinal) ||
                !HomeModelProfileEditor.Validate(record.DisplayName, record.Description,
                    record.RoleDescription).Succeeded ||
                !HomeModelNicknameEditor.Validate(record.ModelNickname, record.UserNickname).Succeeded)
                throw new InvalidDataException("A saved model profile has invalid identity or settings.");
            return new HomeModelProfileListing(record.StableKey, record.ProfileId, record.ModelStableKey,
                record.DisplayName.Trim(), RoleSummary(record.RoleDescription), record.ShowInPicker,
                record.Revision);
        }).ToArray();
        if (listings.Select(listing => listing.StableKey).Distinct(StringComparer.Ordinal).Count() != listings.Length)
            throw new InvalidDataException("The saved model profiles contain a duplicate stable identity.");
        return listings.OrderBy(listing => listing.ModelStableKey, StringComparer.Ordinal)
            .ThenBy(listing => listing.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(listing => listing.StableKey, StringComparer.Ordinal)
            .ToArray();
    }

    public static string RoleSummary(string? roleDescription) =>
        string.IsNullOrWhiteSpace(roleDescription) ? NoRoleSummary : roleDescription.Trim();
}

public interface IHomeModelProfileRepository
{
    Task<HomeModelProfileRecord?> GetAsync(string stableKey, CancellationToken cancellationToken = default);

    /// <summary>Every durable profile owned by one authenticated local profile, ordered by model
    /// identity. Another local profile's records are never returned.</summary>
    Task<IReadOnlyList<HomeModelProfileRecord>> ListAsync(string profileId, CancellationToken cancellationToken = default);

    /// <summary>Saves only when <paramref name="expectedRevision"/> still matches the stored
    /// record (zero for a first save). Null means the record changed concurrently.</summary>
    Task<HomeModelProfileRecord?> SaveAsync(HomeModelProfileRecord record, long expectedRevision,
        CancellationToken cancellationToken = default);
}

/// <summary>Durable model profiles through Home's canonical record store. Profiles and context
/// policies are owned by the authenticated local profile, so two profiles cannot share or
/// overwrite each other's settings.</summary>
public sealed class HomeModelProfileRepository(IHomeCoreStateStore store) : IHomeModelProfileRepository
{
    private const string RecordType = "home.model-profile";

    /// <summary>A profile-owned key: every component is length-prefixed so profile, model and
    /// revision identity containing separators cannot collide.</summary>
    public static string ProfileKey(string profileId, string modelStableKey)
    {
        var profile = profileId ?? string.Empty;
        var model = modelStableKey ?? string.Empty;
        return $"{profile.Length}:{profile}{model.Length}:{model}";
    }

    public async Task<HomeModelProfileRecord?> GetAsync(string stableKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stableKey)) return null;
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home model-profile state unavailable.");
        var envelope = read.State!.Records.SingleOrDefault(record => record.RecordId == RecordId(stableKey));
        return envelope is null ? null : Decode(envelope);
    }

    public async Task<IReadOnlyList<HomeModelProfileRecord>> ListAsync(string profileId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return Array.Empty<HomeModelProfileRecord>();
        var read = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
            throw new InvalidOperationException(read.Failure?.Message ?? "Home model-profile state unavailable.");
        // The profile component is length-prefixed before the model component, so this prefix
        // selects every model key owned by the profile without matching another profile.
        var prefix = RecordId($"{profileId.Length}:{profileId}");
        return read.State!.Records
            .Where(record => record.RecordId.StartsWith(prefix, StringComparison.Ordinal))
            .Select(Decode)
            .OrderBy(record => record.ModelStableKey, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<HomeModelProfileRecord?> SaveAsync(HomeModelProfileRecord record, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        var validation = HomeModelProfileEditor.Validate(record.DisplayName, record.Description, record.RoleDescription);
        var nicknames = HomeModelNicknameEditor.Validate(record.ModelNickname, record.UserNickname);
        if (!validation.Succeeded || !nicknames.Succeeded || record.CapabilityPreference?.IsValid() == false) return null;
        if (string.IsNullOrWhiteSpace(record.StableKey) || string.IsNullOrWhiteSpace(record.ProfileId)
            || string.IsNullOrWhiteSpace(record.ModelStableKey) || record.Revision != expectedRevision + 1
            || !string.Equals(record.StableKey, ProfileKey(record.ProfileId, record.ModelStableKey), StringComparison.Ordinal))
            return null;
        var normalized = record with
        {
            DisplayName = validation.DisplayName!,
            Description = validation.Description ?? string.Empty,
            RoleDescription = validation.RoleDescription ?? string.Empty,
            ModelNickname = nicknames.ModelNickname,
            UserNickname = nicknames.UserNickname,
        };
        var envelope = new HomeCoreStateRecord(RecordId(normalized.StableKey), RecordType, 1,
            HomeDataScope.DeviceLocal, HomeRecordAuthority.LocalCanonical, normalized.Revision,
            JsonSerializer.SerializeToElement(normalized));
        var write = await store.WriteAsync(envelope, expectedRevision, cancellationToken).ConfigureAwait(false);
        return write.IsSuccess
            ? Decode(write.State!.Records.Single(item => item.RecordId == envelope.RecordId))
            : null;
    }

    private static HomeModelProfileRecord Decode(HomeCoreStateRecord envelope)
    {
        if (envelope.SchemaVersion != 1 || envelope.RecordType != RecordType)
            throw new InvalidDataException("Unsupported Home model-profile schema; state preserved.");
        var record = envelope.Payload.Deserialize<HomeModelProfileRecord>()
            ?? throw new InvalidDataException("Home model-profile payload is invalid.");
        var expectedKey = ProfileKey(record.ProfileId, record.ModelStableKey);
        if (string.IsNullOrWhiteSpace(record.StableKey) || envelope.RecordId != RecordId(record.StableKey)
            || envelope.Revision != record.Revision || record.Revision < 1 || record.CapabilityPreference?.IsValid() == false
            || !string.Equals(record.StableKey, expectedKey, StringComparison.Ordinal)
            || !HomeModelProfileEditor.Validate(record.DisplayName, record.Description, record.RoleDescription).Succeeded
            || !HomeModelNicknameEditor.Validate(record.ModelNickname, record.UserNickname).Succeeded)
            throw new InvalidDataException("Home model-profile identity, revision or settings are invalid.");
        return record with
        {
            DisplayName = record.DisplayName.Trim(),
            Description = record.Description.Trim(),
            RoleDescription = record.RoleDescription.Trim(),
            ModelNickname = (record.ModelNickname ?? string.Empty).Trim(),
            UserNickname = (record.UserNickname ?? string.Empty).Trim(),
        };
    }

    private static string RecordId(string stableKey) => "home.model-profile:" + stableKey;
}
