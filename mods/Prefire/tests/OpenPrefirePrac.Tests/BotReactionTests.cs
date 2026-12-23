using OpenPrefirePrac;
using Xunit;

public class BotReactionTests
{
    [Fact]
    public void AdaptsToResults()
    {
        Assert.Equal(255, BotReaction.AfterRoute(300, 0));
        Assert.Equal(300, BotReaction.AfterRoute(300, 1));
        Assert.Equal(360, BotReaction.AfterRoute(300, 4));
        Assert.Equal(BotReaction.Fastest, BotReaction.AfterRoute(50, 0));
        Assert.Equal(BotReaction.Slowest, BotReaction.Ease(1000));
    }

    [Fact]
    public void RewritesOnlyTheTwoKeys()
    {
        const string kv = "a = 1\n\taim_target_acquisition_lerp_time = 0.00005\n\taim_target_acquisition_lerp_time_deviation = 0.00\n\treaction_time = 0.05\n";
        var slow = BotReaction.Rewrite(kv, 300);
        Assert.Contains("\treaction_time = 0.3\n", slow);
        Assert.Contains("lerp_time = 0.12\n", slow);
        Assert.Contains("lerp_time_deviation = 0.00\n", slow);
        Assert.Equal(kv, BotReaction.Rewrite(slow, 50));
    }

    [Theory]
    [InlineData("300", 300)]
    [InlineData("10", null)]
    [InlineData("fast", null)]
    public void Parses(string token, int? want) => Assert.Equal(want, BotReaction.Parse(token));
}
