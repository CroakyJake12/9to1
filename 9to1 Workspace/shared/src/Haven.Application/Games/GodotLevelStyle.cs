namespace Haven.Application.Games;

/// <summary>The saved lighting model of a playable level. <see cref="InWorld"/> keeps
/// the engine's normal lighting and shadows. <see cref="Lit"/> is 9to1's intentional
/// flat style: the level runtime renders its visual nodes unshaded so world lights and
/// light-dependent shadows do not change their appearance.</summary>
public enum GodotLevelLightingStyle { InWorld, Lit }

/// <summary>Project-bound level metadata stored on the scene root node. The property
/// names are ordinary Godot metadata keys, so the values travel with the real .tscn
/// file and remain readable by the engine and by exported builds. Nothing here
/// executes a command or rewrites a shared material.</summary>
public static class GodotLevelStyle
{
    // Godot requires metadata identifiers to start with a letter or underscore.
    // A digit-leading key such as `9to1_level` is rejected by set_meta, so the
    // engine records an error and silently drops the saved style. Keep the same
    // 9to1 names behind a leading underscore, which Godot accepts, and migrate
    // files written by earlier Games builds.
    public const string LightingProperty = "metadata/_9to1_lighting_style";
    public const string LevelProperty = "metadata/_9to1_level";
    /// <summary>Marks a .tscn template whose entities are copied into a scene
    /// when the prefab is placed (see GodotSceneDocument.ExpandPrefabNodes).
    /// A prefab is stored like a scene but is not a level: it never carries
    /// the level marker and is never a project's main scene.</summary>
    public const string PrefabProperty = "metadata/_9to1_prefab";
    public const string LegacyLightingProperty = "metadata/9to1_lighting_style";
    public const string LegacyLevelProperty = "metadata/9to1_level";
    public const string InWorldValue = "in_world";
    public const string LitValue = "lit";

    public static bool IsLegacyProperty(string name) =>
        name is LegacyLightingProperty or LegacyLevelProperty;

    /// <summary>9to1's own level metadata drives the Level section rather than the
    /// generic component property chooser. Keeping it out of that chooser avoids a
    /// duplicate, developer-shaped field beside the real level controls.</summary>
    public static bool IsLevelProperty(string name) =>
        name is LightingProperty or LevelProperty or LegacyLightingProperty or LegacyLevelProperty
            or PrefabProperty;

    public static string Value(GodotLevelLightingStyle style) =>
        style == GodotLevelLightingStyle.Lit ? LitValue : InWorldValue;

    public static string Label(GodotLevelLightingStyle style) =>
        style == GodotLevelLightingStyle.Lit ? "Lit" : "In World";

    /// <summary>Reads the saved style from the declared root node. An absent or
    /// unrecognised value is In World, so imported engine projects keep their
    /// original lighting until an owner explicitly changes it.</summary>
    public static GodotLevelLightingStyle Read(GodotSceneDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Nodes.FirstOrDefault(node => node.Parent is null);
        var value = root?.Property(LightingProperty) ?? root?.Property(LegacyLightingProperty);
        return value is { Kind: GodotSceneValueKind.String }
            && string.Equals(value.Text, LitValue, StringComparison.Ordinal)
            ? GodotLevelLightingStyle.Lit : GodotLevelLightingStyle.InWorld;
    }

    public static bool IsLevel(GodotSceneDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Nodes.FirstOrDefault(node => node.Parent is null);
        return (root?.Property(LevelProperty) ?? root?.Property(LegacyLevelProperty))
            is { Kind: GodotSceneValueKind.Boolean, Boolean: true };
    }

    public static bool IsPrefab(GodotSceneDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Nodes.FirstOrDefault(node => node.Parent is null);
        return root?.Property(PrefabProperty) is { Kind: GodotSceneValueKind.Boolean, Boolean: true };
    }
}
