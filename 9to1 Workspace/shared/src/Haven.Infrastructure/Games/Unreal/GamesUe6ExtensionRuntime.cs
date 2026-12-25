namespace Haven.Infrastructure.Games.Unreal;

/// <summary>Maps shared 9to1 built-in component definitions whose behaviour is implemented by
/// the project's generated Verse extension runtime (Content/NineToOneExtension.verse in the
/// content plugin) to its UE6 Scene Graph component class path. The shared definition metadata
/// in Haven.SceneGraph remains the single authoring source; this is the UE6 engine-side runtime
/// adapter for the capabilities it covers.</summary>
public static class GamesUe6ExtensionRuntime
{
    public const string ExtensionSourceFileName = "NineToOneExtension.verse";

    private static readonly Dictionary<string, string> VerseClasses = new(StringComparer.Ordinal)
    {
        ["9to1.combat.health"] = "nine_to_one_health_component",
        ["9to1.combat.shield"] = "nine_to_one_shield_component",
        ["9to1.combat.hitscan-weapon"] = "nine_to_one_hitscan_weapon_component",
        ["9to1.utilities.timer"] = "nine_to_one_timer_component",
        ["9to1.ui.reticle"] = "nine_to_one_reticle_component",
        ["9to1.camera.camera"] = "nine_to_one_camera_component",
        ["9to1.animation.player"] = "nine_to_one_animation_component",
        ["9to1.sound.player"] = "nine_to_one_sound_component"
    };

    public static IReadOnlyCollection<string> DefinitionIds => VerseClasses.Keys;

    public static IReadOnlyDictionary<string, string> ClassNames => VerseClasses;

    public static bool HasExtensionRuntime(string definitionId) => VerseClasses.ContainsKey(definitionId);

    public static string? VerseClassName(string definitionId) =>
        VerseClasses.TryGetValue(definitionId, out var className) ? className : null;

    /// <summary>The reflected UE6 Verse class path for a definition in a project whose content
    /// plugin is mounted at <c>/&lt;ContentPlugin&gt;</c>. Returns null when the capability has
    /// no extension runtime implementation.</summary>
    public static string? ExtensionClassPath(string? contentPluginName, string? definitionId)
    {
        if (string.IsNullOrWhiteSpace(contentPluginName) || string.IsNullOrWhiteSpace(definitionId)) return null;
        return VerseClasses.TryGetValue(definitionId, out var verseClass)
            ? "/" + contentPluginName + "/_Verse." + verseClass
            : null;
    }
}
