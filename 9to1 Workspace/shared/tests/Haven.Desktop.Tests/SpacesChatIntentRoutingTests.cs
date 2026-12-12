using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class SpacesChatIntentRoutingTests
{
    [Fact]
    public void ExplicitGoalRoutesToCanonicalTask()
    {
        Assert.True(SpacesChatIntentRouting.IsExplicitGoal("@goal plan my week"));
        Assert.True(SpacesChatIntentRouting.ShouldRouteToCanonicalTask("@goal plan my week", ChatActionMode.AllowBasicActions, false));
    }

    [Fact]
    public void QuestionStaysChat()
    {
        Assert.False(SpacesChatIntentRouting.ShouldRouteToCanonicalTask("What is the weather today?", ChatActionMode.AllowBasicActions, false));
    }

    [Fact]
    public void JustChatNeverRoutes()
    {
        Assert.False(SpacesChatIntentRouting.ShouldRouteToCanonicalTask("@goal plan my week", ChatActionMode.JustChat, false));
    }
}