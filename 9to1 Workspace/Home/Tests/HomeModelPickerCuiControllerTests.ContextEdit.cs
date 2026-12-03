using CakeOS.Cui.Language;
using Dulche.Runtime;
using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 saved context policy editing: context can be changed later through the SAME
/// Auto/Set Manually editor, saving through the existing compare-and-swap owner. The durable
/// record is never touched until the explicit save succeeds.</summary>
public sealed partial class HomeModelPickerCuiControllerTests
{
    [Fact]
    public async Task Saved_context_policy_can_be_edited_later_and_saved_with_its_revision()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-context-edit-{Guid.NewGuid():N}.json");
        try
        {
            var (surface, controller, store) = await ConfiguredModelAsync(path);
            Assert.True(Value<bool>(surface, "HasCompactContextPolicy"));
            Assert.True(Value<bool>(surface, "HasSavedContextPolicyEdit"));
            Assert.False(Value<bool>(surface, "HasFirstTimeContextSetup"));

            var begun = await controller.ExecuteAsync(new(HomeModelPickerAction.BeginContextPolicyEdit));

            Assert.True(begun.Succeeded);
            Assert.True(Value<bool>(surface, "HasFirstTimeContextSetup"));
            Assert.Equal("Edit context", Value<string>(surface, "FirstTimeContextHeading"));
            Assert.False(Value<bool>(surface, "HasCompactContextPolicy"));
            Assert.False(Value<bool>(surface, "HasSavedContextPolicyEdit"));
            Assert.True(Value<bool>(surface, "CanCancelFirstTimeContextPolicy"));

            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
                ContextPolicy: "manual"))).Succeeded);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SetFirstTimeContextTokens,
                ContextTokens: 16_000))).Succeeded);
            var saved = await controller.ExecuteAsync(new(HomeModelPickerAction.SaveFirstTimeContextPolicy));

            Assert.True(saved.Succeeded);
            Assert.False(Value<bool>(surface, "HasFirstTimeContextSetup"));
            Assert.True(Value<bool>(surface, "HasCompactContextPolicy"));
            Assert.Equal("Context policy: 16,000 tokens (Set manually).", Value<string>(surface, "CompactContextPolicy"));

            var stored = await store.GetAsync(HomeModelContextPolicyRepository.ProfileKey("profile",
                new ModelIdentity("p", "model").StableKey));
            Assert.NotNull(stored);
            Assert.Equal(2, stored!.Revision);
            Assert.Equal(16_000, stored.EffectiveTokens);
            Assert.Equal(HomeModelContextPolicyMode.Manual, stored.Mode);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Canceling_a_saved_context_edit_leaves_the_policy_unchanged()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-context-edit-cancel-{Guid.NewGuid():N}.json");
        try
        {
            var (surface, controller, store) = await ConfiguredModelAsync(path);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.BeginContextPolicyEdit))).Succeeded);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
                ContextPolicy: "manual"))).Succeeded);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SetFirstTimeContextTokens,
                ContextTokens: 8_000))).Succeeded);

            var cancelled = await controller.ExecuteAsync(new(HomeModelPickerAction.CancelContextPolicyEdit));

            Assert.True(cancelled.Succeeded);
            Assert.False(Value<bool>(surface, "HasFirstTimeContextSetup"));
            Assert.True(Value<bool>(surface, "HasCompactContextPolicy"));
            Assert.Equal("Context policy: 128,000 tokens (Auto).", Value<string>(surface, "CompactContextPolicy"));
            var stored = await store.GetAsync(HomeModelContextPolicyRepository.ProfileKey("profile",
                new ModelIdentity("p", "model").StableKey));
            Assert.Equal(1, stored!.Revision);
            Assert.Equal(128_000, stored.EffectiveTokens);
            Assert.Equal(HomeModelContextPolicyMode.Auto, stored.Mode);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private async Task<(HomeModelPickerCuiSurface Surface, HomeModelPickerCuiController Controller,
        HomeModelContextPolicyRepository Store)> ConfiguredModelAsync(string path)
    {
        var route = Route("chat.active", new HomeModelRouteCandidate("p", "model", null, true, 0));
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
        {
            Catalogue = new([ContextModel("model", 262_144, "Text")], 0, 1, false, 1),
        };
        var store = new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path));
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface,
            contextPolicyRepository: store, actor: TestActor);
        Assert.True((await controller.OpenAsync("User", "chat")).Succeeded);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
            Category: "chat", ProviderId: "p", ModelId: "model"))).Succeeded);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
            ContextPolicy: "auto"))).Succeeded);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SaveFirstTimeContextPolicy))).Succeeded);
        return (surface, controller, store);
    }
}
