using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 Advanced Permission Options (s13.C.11): three sparse editable lists, the
/// scoped Allow/Deny/Block/Always Allow gate, restrictive conflict precedence, higher-level
/// boundaries and durable compare-and-swap.</summary>
public sealed class HomeModelPermissionSettingsTests
{
    [Fact]
    public void Authored_lists_start_sparse_and_use_the_specification_labels()
    {
        Assert.Equal(
        [
            HomeModelPermissionList.Whitelist,
            HomeModelPermissionList.Greylist,
            HomeModelPermissionList.Blacklist,
        ], HomeModelPermissionSettingsEditor.ListOrder);
        Assert.Equal("Whitelist (Always Allow)",
            HomeModelPermissionSettingsEditor.ListLabel(HomeModelPermissionList.Whitelist));
        Assert.Equal("Greylist (Always Ask)",
            HomeModelPermissionSettingsEditor.ListLabel(HomeModelPermissionList.Greylist));
        Assert.Equal("Blacklist (Always Block)",
            HomeModelPermissionSettingsEditor.ListLabel(HomeModelPermissionList.Blacklist));
        var empty = HomeModelPermissionLists.Empty;
        Assert.Empty(empty.AlwaysAllow);
        Assert.Empty(empty.AlwaysAsk);
        Assert.Empty(empty.AlwaysBlock);
        Assert.Contains("start empty", HomeModelPermissionSettingsEditor.Validate(empty).Explanation,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Manual_entries_are_parsed_and_invalid_or_duplicate_entries_are_refused()
    {
        Assert.True(HomeModelPermissionSettingsEditor.TryParse(
            " plugin:git | run-command | workspace ", out var scope));
        Assert.Equal("plugin:git", scope.ToolId);
        Assert.Equal("run-command", scope.ActionId);
        Assert.Equal("workspace", scope.Resource);
        Assert.Equal("plugin:git | run-command | workspace",
            HomeModelPermissionSettingsEditor.EntryKey(scope));

        Assert.False(HomeModelPermissionSettingsEditor.TryParse("plugin:git", out _));
        Assert.False(HomeModelPermissionSettingsEditor.TryParse("plugin:git | | workspace", out _));
        Assert.False(HomeModelPermissionSettingsEditor.TryParse("  ", out _));

        var duplicate = HomeModelPermissionSettingsEditor.Validate(Lists(
            ["plugin:git | run-command | workspace",
             "plugin:git | run-command | workspace"], [], []));
        Assert.False(duplicate.Succeeded);
        Assert.Contains("twice", duplicate.Explanation, StringComparison.OrdinalIgnoreCase);

        var malformed = HomeModelPermissionSettingsEditor.Validate(Lists(
            ["not a scoped entry"], [], []));
        Assert.False(malformed.Succeeded);
        Assert.Contains("tool | action | resource", malformed.Explanation);
    }

    [Fact]
    public void Blacklist_and_higher_level_denials_take_precedence_restrictively()
    {
        var scope = new HomeModelPermissionScope("plugin:git", "run-command", "workspace");
        var key = HomeModelPermissionSettingsEditor.EntryKey(scope);

        var whiteAndBlack = HomeModelPermissionSettingsEditor.Evaluate(
            Lists([key], [], [key]), scope);
        Assert.Equal(HomeModelPermissionVerdict.Block, whiteAndBlack.Verdict);
        Assert.Equal(HomeModelPermissionList.Blacklist, whiteAndBlack.Source);

        var whiteAndGrey = HomeModelPermissionSettingsEditor.Evaluate(
            Lists([key], [key], []), scope);
        Assert.Equal(HomeModelPermissionVerdict.Ask, whiteAndGrey.Verdict);
        Assert.Equal(HomeModelPermissionList.Greylist, whiteAndGrey.Source);

        var greyAndBlack = HomeModelPermissionSettingsEditor.Evaluate(
            Lists([], [key], [key]), scope);
        Assert.Equal(HomeModelPermissionVerdict.Block, greyAndBlack.Verdict);

        var allowed = HomeModelPermissionSettingsEditor.Evaluate(
            Lists([key], [], []), scope);
        Assert.Equal(HomeModelPermissionVerdict.Allow, allowed.Verdict);
        Assert.Contains("executing device applies", allowed.Explanation);

        var unlisted = HomeModelPermissionSettingsEditor.Evaluate(
            HomeModelPermissionLists.Empty,
            new("plugin:other", "access-files", "workspace"));
        Assert.Equal(HomeModelPermissionVerdict.Ask, unlisted.Verdict);
        Assert.Null(unlisted.Source);

        var osDenied = HomeModelPermissionSettingsEditor.Evaluate(
            Lists([key], [], []), scope,
            new(OperatingSystemDenied: true));
        Assert.Equal(HomeModelPermissionVerdict.Block, osDenied.Verdict);
        Assert.Contains("operating system denies", osDenied.Explanation);
        Assert.Contains("precedence", osDenied.Explanation);

        var mandatory = HomeModelPermissionSettingsEditor.Evaluate(
            Lists([key], [], []), scope,
            new(MandatoryApprovalRequired: true));
        Assert.Equal(HomeModelPermissionVerdict.Ask, mandatory.Verdict);
        Assert.Contains("mandatory approval", mandatory.Explanation,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Gate_allow_and_deny_affect_only_the_current_request()
    {
        var scope = new HomeModelPermissionScope("plugin:git", "run-command", "workspace");
        var allow = HomeModelPermissionSettingsEditor.ResolveGate(
            HomeModelPermissionLists.Empty, scope, HomeModelPermissionGateChoice.Allow);
        Assert.False(allow.Remembered);
        Assert.Equal(HomeModelPermissionVerdict.Allow, allow.CurrentResult);
        Assert.Empty(allow.Lists.AlwaysAllow);
        Assert.Empty(allow.Lists.AlwaysBlock);

        var deny = HomeModelPermissionSettingsEditor.ResolveGate(
            HomeModelPermissionLists.Empty, scope, HomeModelPermissionGateChoice.Deny);
        Assert.False(deny.Remembered);
        Assert.Equal(HomeModelPermissionVerdict.Deny, deny.CurrentResult);
        Assert.Empty(deny.Lists.AlwaysAllow);
        Assert.Empty(deny.Lists.AlwaysBlock);
    }

    [Fact]
    public void Block_and_always_allow_remember_the_scope_and_remove_conflicts()
    {
        var scope = new HomeModelPermissionScope("plugin:git", "run-command", "workspace");
        var key = HomeModelPermissionSettingsEditor.EntryKey(scope);
        var starting = Lists([key], [key], []);

        var blocked = HomeModelPermissionSettingsEditor.ResolveGate(
            starting, scope, HomeModelPermissionGateChoice.Block);
        Assert.True(blocked.Remembered);
        Assert.Equal(HomeModelPermissionVerdict.Block, blocked.CurrentResult);
        Assert.Equal([key], blocked.Lists.AlwaysBlock);
        Assert.DoesNotContain(key, blocked.Lists.AlwaysAllow);
        Assert.DoesNotContain(key, blocked.Lists.AlwaysAsk);

        var allowed = HomeModelPermissionSettingsEditor.ResolveGate(
            starting, scope, HomeModelPermissionGateChoice.AlwaysAllow);
        Assert.True(allowed.Remembered);
        Assert.Equal(HomeModelPermissionVerdict.Allow, allowed.CurrentResult);
        Assert.Equal([key], allowed.Lists.AlwaysAllow);
        Assert.DoesNotContain(key, allowed.Lists.AlwaysBlock);
        Assert.DoesNotContain(key, allowed.Lists.AlwaysAsk);

        var revoked = HomeModelPermissionSettingsEditor.Remove(
            allowed.Lists, HomeModelPermissionList.Whitelist, key);
        Assert.Empty(revoked.AlwaysAllow);
    }

    [Fact]
    public async Task Permission_lists_are_durable_cas_and_profile_scoped()
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"home-permission-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var keyA = HomeModelPermissionSettingsRepository.ProfileKey("profile-a", modelKey);
            var keyB = HomeModelPermissionSettingsRepository.ProfileKey("profile-b", modelKey);
            var repository = new HomeModelPermissionSettingsRepository(
                new FileHomeCoreStateStore(path));
            var saved = await repository.SaveAsync(Draft(keyA), expectedRevision: 0);
            Assert.NotNull(saved);
            Assert.Equal(1, saved!.Revision);
            Assert.Equal(["plugin:git | run-command | workspace"], saved.Lists.AlwaysAllow);
            Assert.Equal(["plugin:image | create-image | workspace"], saved.Lists.AlwaysAsk);
            Assert.Equal(["plugin:files | access-files | private"], saved.Lists.AlwaysBlock);

            var reopened = new HomeModelPermissionSettingsRepository(
                new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync(keyA);
            Assert.NotNull(read);
            Assert.Equal(1, read!.Revision);

            var stale = await reopened.SaveAsync(Draft(keyA) with
            {
                Lists = HomeModelPermissionLists.Empty,
                Revision = 2,
            }, expectedRevision: 0);
            Assert.Null(stale);
            Assert.Single((await reopened.GetAsync(keyA))!.Lists.AlwaysAllow);

            var updated = await reopened.SaveAsync(Draft(keyA) with
            {
                Lists = HomeModelPermissionLists.Empty,
                Revision = 2,
            }, expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.Empty(updated!.Lists.AlwaysAllow);

            var claimed = await reopened.SaveAsync(Draft(keyA) with
            {
                ProfileId = "profile-b",
                Revision = 3,
            }, expectedRevision: 2);
            Assert.Null(claimed);
            Assert.Null(await reopened.GetAsync(keyB));
            Assert.Null(await reopened.GetAsync(""));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Invalid_permission_lists_are_refused_by_the_durable_repository()
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"home-permission-settings-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var key = HomeModelPermissionSettingsRepository.ProfileKey("profile-a", modelKey);
            var repository = new HomeModelPermissionSettingsRepository(
                new FileHomeCoreStateStore(path));

            Assert.Null(await repository.SaveAsync(Draft(key) with
            {
                Lists = Lists(["broken"], [], []),
            }, 0));
            Assert.Null(await repository.SaveAsync(Draft(key) with
            {
                Lists = Lists(["plugin:git | run-command | workspace",
                    "plugin:git | run-command | workspace"], [], []),
            }, 0));
            Assert.Null(await repository.GetAsync(key));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static HomeModelPermissionLists Lists(string[] allow, string[] ask, string[] block) =>
        new(allow, ask, block);

    private static HomeModelPermissionSettingsRecord Draft(
        string stableKey = "9:profile-a22:provider:model:current") =>
        new(stableKey, "profile-a", "provider:model:current",
            Lists(
                ["plugin:git | run-command | workspace"],
                ["plugin:image | create-image | workspace"],
                ["plugin:files | access-files | private"]),
            Revision: 1);
}
