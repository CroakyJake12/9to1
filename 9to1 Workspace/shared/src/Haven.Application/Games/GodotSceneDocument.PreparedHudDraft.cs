namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    // Only called with the validated, single-companion reviewed opt-in. Neither writes nor resolves files.
    public string DraftPreparedStarterHud(GamesSavedHudPlayDeclaration plan)
    {
        const string nodeName = "NineToOneCuiHud";
        const string resourceId = "9to1_cui_hud";
        if (plan.CapabilityRegistration != "hud.dismiss" || plan.AssetPath != "Hud/Starter.cui"
            || plan.AssetSha256.Length != 64 || !plan.AssetSha256.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')
            || plan.RuntimeManifestSha256 != GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256)
            throw new InvalidDataException("This attachment requires the prepared starter HUD and its saved action.");
        var scriptResources = _sections.Where(section => section.Kind == "ext_resource"
            && section.Attributes.GetValueOrDefault("path") == "\"res://StarterGame.cs\""
            && section.Attributes.GetValueOrDefault("type") == "\"Script\"").ToArray();
        var roots = _sections.Where(section => section.Kind == "node"
            && !section.Attributes.ContainsKey("parent")).ToArray();
        if (scriptResources.Length != 1 || roots.Length != 1
            || ScalarId(scriptResources[0].Attributes.GetValueOrDefault("id") ?? "") is not { } starterId
            || _sections.Count(section => section.Kind == "ext_resource"
                && ScalarId(section.Attributes.GetValueOrDefault("id") ?? "") == starterId) != 1
            || roots[0].Properties.Count(p => p.Name == "script") != 1
            || ReferenceId(roots[0].Properties.Single(p => p.Name == "script").RawValue, "ExtResource") != starterId)
            throw new InvalidDataException("Open the starter scene whose root runs the prepared HUD action.");
        var header = _sections.FirstOrDefault();
        var resourceInsertion = _sections.FirstOrDefault(s => s.Kind is "sub_resource" or "node");
        if (!IsEditable || header?.Kind != "gd_scene" || header.Attributes.GetValueOrDefault("format") != "3"
            || resourceInsertion is null || Nodes.Count == 0 || Nodes[0].Type is null
            || Nodes.Any(n => n.NodePath == nodeName)
            || SourceText.Contains("res://GameCuiHud.cs", StringComparison.OrdinalIgnoreCase)
            || _sections.Any(s => s.Attributes.TryGetValue("id", out var id) && ScalarId(id) == resourceId))
            throw new InvalidDataException("Cannot add a reviewed HUD to this saved scene without an attachment collision.");

        var eol = SourceText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var nodeInsertion = _sections.FirstOrDefault(s => s.Kind is "connection" or "editable")?.Header.Start ?? SourceText.Length;
        if (nodeInsertion <= resourceInsertion.Header.Start)
            throw new InvalidDataException("Unsupported saved scene section order.");
        var node = string.Join(eol, "", $"[node name=\"{nodeName}\" type=\"CanvasLayer\" parent=\".\"]",
            "layer = 5", $"script = ExtResource(\"{resourceId}\")",
            $"HudAsset = \"{plan.AssetPath}\"", $"HudAssetSha256 = \"{plan.AssetSha256}\"",
            $"CapabilityRegistration = \"{plan.CapabilityRegistration}\"",
            $"RuntimeManifestSha256 = \"{plan.RuntimeManifestSha256}\"", "", "");
        if (nodeInsertion == SourceText.Length && !SourceText.EndsWith('\n')) node = eol + node;
        var replacement = SourceText.Insert(nodeInsertion, node).Insert(resourceInsertion.Header.Start,
            $"[ext_resource type=\"Script\" path=\"res://GameCuiHud.cs\" id=\"{resourceId}\"]{eol}{eol}");
        // load_steps is a Godot progress hint. Preserve its position and update it if originally specified.
        if (header.Attributes.TryGetValue("load_steps", out var steps))
        {
            var originalHeader = SourceText[header.Header.Start..header.Header.ContentEnd];
            var key = "load_steps=" + steps;
            var index = originalHeader.IndexOf(key, StringComparison.Ordinal);
            if (index < 0 || !int.TryParse(steps, out var count) || count is < 1 or > 32768)
                throw new InvalidDataException("Unsupported saved scene load steps.");
            var start = header.Header.Start + index + "load_steps=".Length;
            replacement = replacement.Remove(start, steps.Length)
                .Insert(start, (count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        var updated = Parse(ProjectRoot, SceneRelativePath, replacement);
        if (!updated.IsEditable || updated.Nodes.Count != Nodes.Count + 1
            || !updated.Nodes.Any(n => n.NodePath == nodeName && n.Type == "CanvasLayer")
            || updated.ReadCanonicalSavedHud() != plan)
            throw new InvalidDataException("The scene cannot safely represent the reviewed HUD addition.");
        return replacement;
    }
}
