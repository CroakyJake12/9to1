using System.Text.Json.Nodes;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

public sealed class HomeNativePreferenceFileTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("home-display-");
    private readonly HomeThemeScope _scope = new(HomeDataScope.DeviceLocal, "fixture");
    private string FilePath => Path.Combine(_directory.FullName, "preferences.json");
    public void Dispose() => _directory.Delete(recursive: true);

    private static HomeThemePreference Legacy(JsonObject document, HomeThemeScope scope) =>
        HomeNativePreferenceFile.ProjectLegacyTheme(document, scope, (_, _) => "#654321");

    private Task<HomeThemeWriteResult> SaveAsync(HomeThemePreference candidate) =>
        HomeNativePreferenceFile.CompareExchangeAsync(FilePath, _scope, candidate.Revision - 1, candidate, Legacy,
            _ => ValueTask.FromResult(true), CancellationToken.None);

    [Fact]
    public async Task Legacy_appearance_cannot_overwrite_follow_system_when_both_old_and_new_mirrors_are_dark()
    {
        var dark = HomeThemePreference.Default(_scope) with { Revision = 1, Appearance = "Dark", Display = new(HomeDisplayMode.Dark) };
        Assert.True((await SaveAsync(dark)).Succeeded);
        var baseline = HomeNativePreferenceFile.Read(FilePath);
        var stale = (JsonObject)baseline.DeepClone();
        stale["havenUiAppearance"] = 1;
        var follow = dark with { Revision = 2, Display = new(HomeDisplayMode.FollowSystem) };
        Assert.True((await SaveAsync(follow)).Succeeded);
        var original = File.ReadAllBytes(FilePath);
        Assert.Throws<InvalidOperationException>(() => HomeNativePreferenceFile.MergeLegacy(FilePath, baseline, stale, Legacy));
        Assert.Equal(original, File.ReadAllBytes(FilePath));
        var unrelated = (JsonObject)baseline.DeepClone();
        unrelated["defaultModel"] = "kept";
        var merged = HomeNativePreferenceFile.MergeLegacy(FilePath, baseline, unrelated, Legacy);
        Assert.Equal(follow, HomeNativePreferenceFile.Resolve(merged, _scope, Legacy));
        Assert.Equal("kept", merged["defaultModel"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_disagreeing_revision_or_null_envelope_is_preserved_on_both_write_paths()
    {
        var first = HomeThemePreference.Default(_scope) with { Revision = 1, Appearance = "Dark" };
        Assert.True((await SaveAsync(first)).Succeeded);
        var baseline = HomeNativePreferenceFile.Read(FilePath);
        var corrupt = (JsonObject)baseline.DeepClone();
        corrupt["homeThemePreferenceRevision"] = 9;
        foreach (var document in new[] { corrupt, new JsonObject { [HomeNativePreferenceFile.ThemeKey] = null } })
        {
            File.WriteAllText(FilePath, document.ToJsonString());
            var bytes = File.ReadAllBytes(FilePath);
            await Assert.ThrowsAsync<InvalidDataException>(() => SaveAsync(first with { Revision = 2 }));
            Assert.Throws<InvalidDataException>(() => HomeNativePreferenceFile.MergeLegacy(FilePath, baseline,
                new JsonObject { ["anotherSetting"] = "attempt" }, Legacy));
            Assert.Equal(bytes, File.ReadAllBytes(FilePath));
        }
    }

    [Theory]
    [InlineData("""{"homeThemePreferenceRevision":1,"homeThemePreferenceRevision":0}""")]
    [InlineData("""{"homeThemePreferenceRevision":1,"HomeThemePreferenceRevision":0}""")]
    [InlineData("""{"homeThemePreference":{"display":{"mode":0,"Mode":1}}}""")]
    public void Duplicate_preference_records_do_not_resolve_as_a_new_profile(string json)
    {
        File.WriteAllText(FilePath, json);
        Assert.Throws<InvalidDataException>(() => HomeNativePreferenceFile.Read(FilePath));
    }
}
