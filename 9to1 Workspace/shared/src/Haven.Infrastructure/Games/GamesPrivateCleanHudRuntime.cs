namespace Haven.Infrastructure.Games;

/// <summary>Compile-owned identities for the unsigned private native acceptance only.
/// The opt-in is not registration, a package signature, or production release trust.
/// No project, environment value, or caller can supply a substitute digest.</summary>
internal static class GamesPrivateCleanHudRuntime
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("HAVEN_GAMES_PRIVATE_CLEAN_HUD_357E") == "1";
    internal const string StarterGameSha = "9e0baf4ed42a385392b48d36f91b0d262e1178458836e0337880344e89d28457";
    internal const string ProjectSha = "7635114f683def1d080b17ef94e7c7ae46d153d2d5ec0753b4a98d0524375eb9";
    internal const string GameConfigSha = "badb3c4454249cba66e6d9cec6464258b9290f6853e7b394cc4e5316173b797e";
    internal const string PackageRelativePath = ".9to1-hud-feed/NineToOne.Games.CuiHud.Runtime.0.1.0-private.357e.1.nupkg";
    internal const string PackageSha = "633487323716611f12cd99fc0ebeb4036186c23196ba58a0f1864166ce8f1689";
    internal const string SavedRuntimeManifest = "Hud/9to1-game-hud-runtime.sha256";
}
