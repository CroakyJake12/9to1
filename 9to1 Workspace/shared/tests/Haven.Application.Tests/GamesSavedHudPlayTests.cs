using Haven.Application.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GamesSavedHudPlayTests
{
    private static string Root => Path.GetFullPath("private-neutral-game");
    private const string Plain = "[gd_scene format=3]\n\n[node name=\"Root\" type=\"Node2D\"]\n";
    private static string Saved(string asset = "Hud/Neutral.cui", string registration = "hud.primary",
        string manifest = GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256) =>
        $$"""
        [gd_scene format=3]

        [ext_resource type="Script" path="res://GameCuiHud.cs" id="9to1_cui_hud"]

        [node name="Root" type="Node2D"]

        [node name="NineToOneCuiHud" type="CanvasLayer" parent="."]
        script = ExtResource("9to1_cui_hud")
        HudAsset = "{{asset}}"
        HudAssetSha256 = "{{new string('a', 64)}}"
        CapabilityRegistration = "{{registration}}"
        RuntimeManifestSha256 = "{{manifest}}"
        """;

    [Fact]
    public void NormalSceneAndCommentDoNotOptIn()
    {
        Assert.False(GamesSavedHudPlayDeclaration.HasCanonicalOptIn(Plain));
        Assert.False(GamesSavedHudPlayDeclaration.HasCanonicalOptIn(
            Plain + "; [ext_resource type=\"Script\" path=\"res://GameCuiHud.cs\"]\n"));
    }

    [Fact]
    public void ReadsExactlyTheEstablishedSavedHudDeclaration()
    {
        Assert.True(GamesSavedHudPlayDeclaration.HasCanonicalOptIn(Saved()));
        var hud = GodotSceneDocument.Parse(Root, "main.tscn", Saved()).ReadCanonicalSavedHud();
        Assert.Equal("Hud/Neutral.cui", hud.AssetPath);
        Assert.Equal("hud.primary", hud.CapabilityRegistration);
        Assert.Equal(new string('a', 64), hud.AssetSha256);
        Assert.Equal(GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256, hud.RuntimeManifestSha256);
    }

    [Fact]
    public void HeaderWhitespaceAndMalformedExactMarkersCannotSkipPreflight()
    {
        Assert.True(GamesSavedHudPlayDeclaration.HasCanonicalOptIn(Saved().Replace("name=\"NineToOneCuiHud\"", "name = \"NineToOneCuiHud\"")));
        Assert.True(GamesSavedHudPlayDeclaration.HasCanonicalOptIn(
            Plain + "[node name=\"NineToOneCuiHud\" undocumented"));
    }

    [Fact]
    public void DraftUpdatedPreparedHudSha_updates_only_the_prepared_starter_digest()
    {
        var starter = Saved(asset: "Hud/Starter.cui", registration: "hud.dismiss");
        var document = GodotSceneDocument.Parse(Root, "main.tscn", starter);
        var updated = document.DraftUpdatedPreparedHudSha(new string('b', 64));
        var declaration = GodotSceneDocument.Parse(Root, "main.tscn", updated).ReadCanonicalSavedHud();
        Assert.Equal(new string('b', 64), declaration.AssetSha256);
        Assert.Equal("Hud/Starter.cui", declaration.AssetPath);
        Assert.Equal("hud.dismiss", declaration.CapabilityRegistration);
        Assert.Equal(document.Nodes.Count, GodotSceneDocument.Parse(Root, "main.tscn", updated).Nodes.Count);
        // Unchanged digest is a no-op draft.
        Assert.Equal(starter, document.DraftUpdatedPreparedHudSha(new string('a', 64)));
    }

    [Fact]
    public void DraftUpdatedPreparedHudSha_refuses_reviewed_installs_and_other_huds()
    {
        var installed = Saved(asset: "Hud/Starter.cui", registration: "hud.dismiss")
            + "\nmetadata/9to1_hud_setup_operation = \"11111111111111111111111111111111\"\n";
        Assert.Contains("reviewed install",
            Assert.Throws<InvalidDataException>(() =>
                GodotSceneDocument.Parse(Root, "main.tscn", installed).DraftUpdatedPreparedHudSha(new string('b', 64))).Message);
        Assert.Throws<InvalidDataException>(() =>
            GodotSceneDocument.Parse(Root, "main.tscn", Saved()).DraftUpdatedPreparedHudSha(new string('b', 64)));
    }

    [Fact]
    public void DoesNotAcceptUnqualifiedAssetRegistrationOrManifest()
    {
        foreach (var source in new[]
        {
            Saved("../Neutral.cui"), Saved(registration: "Open()/.."), Saved(manifest: new string('a', 64)),
            Saved().Replace("script = ExtResource(\"9to1_cui_hud\")", "script = ExtResource(\"other\")"),
            Saved() + "\nCapabilityRegistration = \"hud.second\""
        })
            Assert.Throws<InvalidDataException>(() =>
                GodotSceneDocument.Parse(Root, "main.tscn", source).ReadCanonicalSavedHud());
    }
}
