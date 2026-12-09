namespace Haven.Application.Games;

public sealed partial class GodotSceneDocument
{
    public string DraftPreparedStarterHud(GamesSavedHudPlayDeclaration plan)
    {
        if (plan.CapabilityRegistration != "hud.dismiss" || plan.AssetPath != "Hud/Starter.cui" || plan.SetupOperationId is not null)
            throw new InvalidDataException("This attachment requires the prepared starter HUD and its saved action.");
        return DraftReviewedHudAttachment(plan, "StarterGame.cs");
    }

    // Source codec only, used after the same-root owner has obtained an exact
    // saved script and compiled registration binding. This is not an execution
    // capability, write permission or proof the game implements its action.
    public string DraftReviewedHudAttachment(GamesSavedHudPlayDeclaration plan, string reviewedRootScript)
    {
        ArgumentNullException.ThrowIfNull(plan);
        const string nodeName = "NineToOneCuiHud";
        const string resourceId = "9to1_cui_hud";
        if (!GamesSavedHudPlayDeclaration.IsAllowedAsset(plan.AssetPath)
            || !GamesSavedHudPlayDeclaration.IsAllowedRegistration(plan.CapabilityRegistration)
            || plan.AssetSha256.Length != 64 || !plan.AssetSha256.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')
            || plan.RuntimeManifestSha256 != GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256
            || ReadHudRootScript() != reviewedRootScript)
            throw new InvalidDataException("Choose a saved CUI HUD and the action registered by this scene’s root script.");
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
            $"RuntimeManifestSha256 = \"{plan.RuntimeManifestSha256}\"");
        if (plan.SetupOperationId is { } marker)
        {
            if (marker == Guid.Empty) throw new InvalidDataException("The reviewed HUD operation must have a durable identity.");
            node += eol + $"metadata/9to1_hud_setup_operation = \"{marker:N}\"";
        }
        node += eol + eol;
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

    // Resolve the one actual root script from the parsed scene; a resource merely
    // present in the same document is not the equipped root script.
    public string ReadHudRootScript()
    {
        var roots = _sections.Where(section => section.Kind == "node" && !section.Attributes.ContainsKey("parent")).ToArray();
        if (!IsEditable || roots.Length != 1 || roots[0].Properties.Where(p => p.Name == "script").ToArray() is not [var script]
            || ReferenceId(script.RawValue, "ExtResource") is not { } resourceId)
            throw new InvalidDataException("The scene root has no single saved C# script for the HUD action.");
        var matching = _sections.Where(section => section.Kind == "ext_resource"
            && ScalarId(section.Attributes.GetValueOrDefault("id") ?? "") == resourceId).ToArray();
        if (matching is not [var resource] || resource.Attributes.GetValueOrDefault("type") != "\"Script\""
            || resource.Attributes.GetValueOrDefault("path") is not { } uri || !uri.StartsWith("\"res://", StringComparison.Ordinal)
            || !uri.EndsWith("\"", StringComparison.Ordinal))
            throw new InvalidDataException("The root action script must be an exact project-contained C# source.");
        var path = uri[7..^1];
        if (GodotDiagnostics.SafeProjectRelativePath(path) != path || !path.EndsWith(".cs", StringComparison.Ordinal)
            || path == GamesSavedHudPlayDeclaration.CompanionPath || path.Length > 200
            || path.Any(character => char.IsControl(character) || character is '"' or '\\'))
            throw new InvalidDataException("The root action script must be an exact project-contained C# source.");
        return path;
    }
}
