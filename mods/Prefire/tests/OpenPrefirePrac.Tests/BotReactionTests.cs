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

    private static string Shipped([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "resources", "bt", "bt_hard_config.kv3")).Replace("\r", "");

    [Fact]
    public void ScalesTheShippedConfig()
    {
        var easy = BotReaction.Rewrite(Shipped(), 500);
        Assert.Contains("reaction_time = 0.5\n", easy);
        Assert.Contains("aim_target_acquisition_lerp_time = 0.5\n", easy);
        Assert.Contains("aim_target_acquisition_lerp_time_deviation = 0.1\n", easy);
        Assert.Contains("aim_ready_angle_tolerance = 4\n", easy);
        var nightmare = BotReaction.Rewrite(easy, 50);
        Assert.Contains("reaction_time = 0.05\n", nightmare);
        Assert.Contains("aim_target_acquisition_lerp_time = 0.00005\n", nightmare);
        Assert.Equal(easy, BotReaction.Rewrite(nightmare, 500));
    }

    /// <summary>The game drops the whole file, silently, when this table has the wrong size.</summary>
    [Fact]
    public void AttackTableHasThirteenRowsOfFive()
    {
        var table = Shipped().Split("attack =")[1];
        var rows = System.Text.RegularExpressions.Regex.Matches(table, @"\[([^\[\]]*)\]");
        Assert.Equal(13, rows.Count);
        Assert.All(rows, r => Assert.Equal(5, r.Groups[1].Value.Split(',').Length));
    }

    [Theory]
    [InlineData("300", 300)]
    [InlineData("10", null)]
    [InlineData("fast", null)]
    public void Parses(string token, int? want) => Assert.Equal(want, BotReaction.Parse(token));
}
