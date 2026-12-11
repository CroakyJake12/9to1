namespace Haven.Application.Games;

/// <summary>Saved declaration, not execution authority or a reflective action name.</summary>
public sealed record GamesSavedHudPlayDeclaration(string AssetPath, string AssetSha256,
    string CapabilityRegistration, string RuntimeManifestSha256, Guid? SetupOperationId = null)
{
    public const string CompanionPath = "GameCuiHud.cs";
    public const string CompanionSha256 = "bd7b3f615706cf3de5773bf989c444464cc8b89c2e73764df5730f150be7a2a7";
    public const string PinnedRuntimeManifestSha256 = "2a2624e39422f3d2defdf152335466e25cca42041f6d062810778aea2db162cc";
    public const string RuntimeManifestPath = ".godot/mono/temp/bin/Debug/9to1-game-hud-runtime.sha256";
    public const int MaximumAssetBytes = 4096;

    internal static bool IsAllowedAsset(string? asset) =>
        asset?.Split('/') is ["Hud", var name] && name.Length is > 4 and <= 56
        && name.EndsWith(".cui", StringComparison.Ordinal)
        && name[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static bool IsAllowedRegistration(string? registration) =>
        registration is { Length: > 0 and <= 64 }
        && registration.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static bool HasCanonicalOptIn(string savedText) => GodotSceneDocument.HasSavedHudHeader(savedText);
}

public sealed partial class GodotSceneDocument
{
    internal static bool HasSavedHudHeader(string savedText)
    {
        const string path = "res://" + GamesSavedHudPlayDeclaration.CompanionPath;
        if (!savedText.Contains("NineToOneCuiHud", StringComparison.Ordinal) &&
            !savedText.Contains(path, StringComparison.Ordinal)) return false;
        using var lines = new StringReader(savedText);
        while (lines.ReadLine() is { } line)
        {
            var text = line.TrimStart();
            if (!text.StartsWith('[')) continue;
            var nodeMarker = text.StartsWith("[node", StringComparison.Ordinal)
                && text.Contains("\"NineToOneCuiHud\"", StringComparison.Ordinal);
            var scriptMarker = text.StartsWith("[ext_resource", StringComparison.Ordinal)
                && text.Contains("\"" + path + "\"", StringComparison.Ordinal);
            if (!nodeMarker && !scriptMarker) continue;
            // Parse real header attributes (including legal whitespace) rather
            // than matching a handwritten second scene grammar. A malformed
            // header bearing the exact marker cannot turn this admission off.
            if (!TryHeader(text, out var kind, out var attributes)) return true;
            if (kind == "node" && attributes.GetValueOrDefault("name") == "\"NineToOneCuiHud\""
                || kind == "ext_resource" && attributes.GetValueOrDefault("path") == "\"" + path + "\"")
                return true;
        }
        return false;
    }

    public GamesSavedHudPlayDeclaration ReadCanonicalSavedHud()
    {
        const string companion = "res://" + GamesSavedHudPlayDeclaration.CompanionPath;
        var namedNodes = _sections.Where(section => section.Kind == "node"
            && section.Attributes.GetValueOrDefault("name") == "\"NineToOneCuiHud\"").ToArray();
        var scripts = _sections.Where(section => section.Kind == "ext_resource"
            && section.Attributes.GetValueOrDefault("path") == "\"" + companion + "\"").ToArray();
        if (!IsEditable || _sections.FirstOrDefault()?.Attributes.GetValueOrDefault("format") != "3"
            || namedNodes.Length != 1 || scripts.Length != 1
            || namedNodes[0].Attributes.GetValueOrDefault("type") != "\"CanvasLayer\""
            || namedNodes[0].Attributes.GetValueOrDefault("parent") != "\".\""
            || scripts[0].Attributes.GetValueOrDefault("type") != "\"Script\""
            || scripts[0].Attributes.GetValueOrDefault("id") != "\"9to1_cui_hud\""
            || _sections.Count(section => section.Kind == "ext_resource"
                && ScalarId(section.Attributes.GetValueOrDefault("id") ?? "") == "9to1_cui_hud") != 1)
            throw new InvalidDataException("Play requires one saved 9to1 HUD attached to the scene root. Review the saved scene attachment.");

        var properties = namedNodes[0].Properties;
        string Require(string name)
        {
            var rows = properties.Where(property => property.Name == name).ToArray();
            if (rows.Length != 1)
                throw new InvalidDataException("The saved CUI HUD attachment is incomplete or ambiguous. Review it before Play.");
            return rows[0].RawValue;
        }

        if (ReferenceId(Require("script"), "ExtResource") != "9to1_cui_hud"
            || _sections.Where(section => section.Kind == "node").Count(section =>
                section.Properties.Any(property => property.Name == "script"
                    && ReferenceId(property.RawValue, "ExtResource") == "9to1_cui_hud")) != 1)
            throw new InvalidDataException("The saved CUI HUD must use its one declared Games runtime.");
        var asset = Literal(Require("HudAsset"));
        var digest = Literal(Require("HudAssetSha256"));
        var registration = Literal(Require("CapabilityRegistration"));
        var manifest = Literal(Require("RuntimeManifestSha256"));
        if (!GamesSavedHudPlayDeclaration.IsAllowedAsset(asset)
            || digest.Length != 64 || !digest.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')
            || !GamesSavedHudPlayDeclaration.IsAllowedRegistration(registration)
            || manifest != GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256)
            throw new InvalidDataException("The saved CUI HUD needs its exact project asset, named gameplay registration and qualified runtime.");
        var setup = properties.Where(property => property.Name == "metadata/9to1_hud_setup_operation").ToArray();
        Guid? operation = null;
        if (setup.Length != 0)
        {
            if (setup is not [var marker] || !Guid.TryParseExact(Literal(marker.RawValue), "N", out var parsed)
                || parsed == Guid.Empty || Literal(marker.RawValue) != parsed.ToString("N"))
                throw new InvalidDataException("The saved HUD setup marker does not identify one exact operation.");
            operation = parsed;
        }
        return new(asset, digest, registration, manifest, operation);
    }

    /// <summary>Updates only the prepared starter HUD digest in this scene
    /// draft after its .cui asset was edited in the CUI Visual Builder and
    /// saved. Installed (reviewed Home setup) HUDs are refused: their digest
    /// is part of the completed setup receipt and must be re-reviewed by its
    /// owner, never rewritten here.</summary>
    public string DraftUpdatedPreparedHudSha(string currentAssetSha256)
    {
        var declaration = ReadCanonicalSavedHud();
        if (declaration.SetupOperationId is not null || declaration.CapabilityRegistration != "hud.dismiss"
            || declaration.AssetPath != "Hud/Starter.cui")
            throw new InvalidDataException("This scene's saved HUD was set up by a reviewed install. Update it through that setup; this editor does not rewrite its reference.");
        if (currentAssetSha256.Length != 64 || !currentAssetSha256.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f' or >= 'A' and <= 'F'))
            throw new InvalidDataException("The current saved HUD file has no valid digest. Review it in the Visual Builder and save it again.");
        var digest = currentAssetSha256.ToLowerInvariant();
        if (digest == declaration.AssetSha256) return SourceText;
        var node = _sections.Single(section => section.Kind == "node"
            && section.Attributes.GetValueOrDefault("name") == "\"NineToOneCuiHud\"");
        var property = node.Properties.Single(entry => entry.Name == "HudAssetSha256");
        var replacement = Replace(SourceText, [(property.ValueSpan, "\"" + digest + "\"")]);
        var expected = declaration with { AssetSha256 = digest };
        var updated = Parse(ProjectRoot, SceneRelativePath, replacement);
        if (!updated.IsEditable || updated.Nodes.Count != Nodes.Count
            || updated.ReadCanonicalSavedHud() != expected)
            throw new InvalidDataException("The scene cannot safely represent the updated saved HUD reference.");
        return replacement;
    }

    private static string Literal(string token) => token.Length >= 2 && token[0] == '"' && token[^1] == '"'
        ? token[1..^1] : throw new InvalidDataException("Review the saved CUI HUD attachment before Play.");
}
