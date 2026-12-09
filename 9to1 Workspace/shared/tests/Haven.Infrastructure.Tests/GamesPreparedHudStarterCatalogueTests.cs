using System.Security.Cryptography;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using Xunit;

namespace Haven.Infrastructure.Tests;

public sealed class GamesPreparedHudStarterCatalogueTests
{
    [Fact]
    public void SignedFixedClosureYieldsOnlyImmutableExactMembers()
    {
        using var key = RSA.Create(2048);
        var members = Members();
        var runtime = Sha(members["Hud/9to1-game-hud-runtime.sha256"]);
        var closure = Sha("independently reviewed release closure"u8);
        var signature = Sign(key, members, closure, runtime);
        var result = GamesPreparedHudStarterCatalogue.Admit(key.ExportSubjectPublicKeyInfo(),
            closure, runtime, signature, members);
        Assert.Equal(closure, result.ClosureSha256);
        Assert.Equal(runtime, result.RuntimeManifestSha256);
        Assert.Equal(Sha(GamesPreparedHudStarterCatalogue.CanonicalBytes(members, closure, runtime)), result.CatalogueSha256);
        var exact = "fixture CUI"u8.ToArray();
        Assert.Equal(exact, result.ReadMember("Hud/Starter.cui"));
        members["Hud/Starter.cui"][0] ^= 1;
        result.ReadMember("Hud/Starter.cui")[0] ^= 1;
        Assert.Equal(exact, result.ReadMember("Hud/Starter.cui"));
        Assert.Throws<KeyNotFoundException>(() => result.ReadMember("../project.godot"));
    }

    [Fact]
    public void OldRuntimeWrongKeyChangedMemberAndAliasAreIneligible()
    {
        using var key = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var members = Members();
        var runtime = Sha(members["Hud/9to1-game-hud-runtime.sha256"]);
        var closure = Sha("independently reviewed release closure"u8);
        var signature = Sign(key, members, closure, runtime);
        var trustedKey = key.ExportSubjectPublicKeyInfo();
        Assert.Throws<InvalidDataException>(() => GamesPreparedHudStarterCatalogue.Admit(
            trustedKey, closure, GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256, signature, members));
        Assert.Throws<InvalidDataException>(() => GamesPreparedHudStarterCatalogue.Admit(
            other.ExportSubjectPublicKeyInfo(), closure, runtime, signature, members));
        Assert.Throws<InvalidDataException>(() => GamesPreparedHudStarterCatalogue.Admit(
            trustedKey, Sha("different release closure"u8), runtime, signature, members));
        members["StarterGame.cs"][0] ^= 1;
        Assert.Throws<InvalidDataException>(() => GamesPreparedHudStarterCatalogue.Admit(
            trustedKey, closure, runtime, signature, members));

        var aliases = new Dictionary<string, byte[]>(Members(), StringComparer.OrdinalIgnoreCase);
        var original = aliases["Hud/Starter.cui"];
        aliases.Remove("Hud/Starter.cui");
        aliases.Add("hud/Starter.cui", original);
        Assert.Throws<InvalidDataException>(() => GamesPreparedHudStarterCatalogue.Admit(
            trustedKey, closure, runtime, signature, aliases));

        members = Members();
        members[GamesSavedHudPlayDeclaration.CompanionPath][0] ^= 1;
        var signedChangedCompanion = Sign(key, members, closure, runtime);
        Assert.Throws<InvalidDataException>(() => GamesPreparedHudStarterCatalogue.Admit(
            trustedKey, closure, runtime, signedChangedCompanion, members));
    }

    private static Dictionary<string, byte[]> Members()
    {
        using var companion = typeof(GamesPreparedHudStarterCatalogueTests).Assembly
            .GetManifestResourceStream("Games.Tests.ExactGameCuiHud")!;
        using var bytes = new MemoryStream();
        companion.CopyTo(bytes);
        return new(StringComparer.Ordinal)
        {
            ["project.godot"] = "config_version=5"u8.ToArray(),
            ["GamesHudStarter.csproj"] = "<Project />"u8.ToArray(),
            ["StarterGame.cs"] = "fixture game"u8.ToArray(),
            [GamesSavedHudPlayDeclaration.CompanionPath] = bytes.ToArray(),
            ["Hud/Starter.cui"] = "fixture CUI"u8.ToArray(),
            ["Hud/9to1-game-hud-runtime.sha256"] = "fixture new runtime manifest"u8.ToArray(),
            ["scenes/main.tscn"] = "[gd_scene format=3]"u8.ToArray(),
        };
    }

    private static byte[] Sign(RSA key, IReadOnlyDictionary<string, byte[]> members, string closure, string runtime) =>
        key.SignData(GamesPreparedHudStarterCatalogue.CanonicalBytes(members, closure, runtime),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    private static string Sha(ReadOnlySpan<byte> source) => Convert.ToHexStringLower(SHA256.HashData(source));
}
