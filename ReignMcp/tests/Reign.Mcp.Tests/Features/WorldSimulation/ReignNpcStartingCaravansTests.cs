using Newtonsoft.Json;
using Reign.Client.WorldSimulation.Economy;

namespace Reign.Mcp.Tests;

public sealed class ReignNpcStartingCaravansTests
{
    [Fact]
    public void HistoricalGrantDoesNotReopenTheStartingCohort()
    {
        var state = JsonConvert.DeserializeObject<EconomyCaravanState>("""
            {"StartingCaravansInitialized":true,"StartingCaravans":1,"Launches":5,"FeesPaid":60000,
            "CapitalSeeded":20000,"Active":{"starting_party":{"Party":"starting_party","NativeId":"17",
            "StartingCaravan":true,"Capital":20000,"CapitalFundedBySponsor":false}}}
            """)!;
        var reloaded = JsonConvert.DeserializeObject<EconomyCaravanState>(JsonConvert.SerializeObject(state))!;
        reloaded.InitializeStartingCaravans(new[] { "historical", "new_clan" });

        Assert.True(reloaded.StartingCaravansInitialized);
        Assert.Empty(reloaded.StartingCaravanPending);
        Assert.Equal(1, reloaded.StartingCaravans);
        Assert.Equal("17", reloaded.Active["starting_party"].NativeId);
        Assert.True(reloaded.Active["starting_party"].StartingCaravan);
        Assert.Equal(0, reloaded.Active["starting_party"].Fee);
        Assert.Equal(60000, reloaded.FeesPaid);
        Assert.Equal(5, reloaded.Launches);
        Assert.Equal(20000, reloaded.CapitalSeeded);
    }

    [Fact]
    public void OnlyPendingClansRemainEligibleAfterReload()
    {
        var state = new EconomyCaravanState();
        state.InitializeStartingCaravans(new[] { "launched", "pending" });
        state.StartingCaravanPending.Remove("launched");

        var reloaded = JsonConvert.DeserializeObject<EconomyCaravanState>(JsonConvert.SerializeObject(state))!;
        reloaded.InitializeStartingCaravans(new[] { "launched", "pending", "new_clan" });

        Assert.Equal("pending", Assert.Single(reloaded.StartingCaravanPending));
    }

    [Theory]
    [InlineData(0, 2, 3, true)]
    [InlineData(1, 1, 3, true)]
    [InlineData(2, 1, 3, false)]
    [InlineData(1, 2, 3, false)]
    [InlineData(0, 3, 3, false)]
    [InlineData(1, 0, 1, false)]
    public void BothTradeModesShareTheSameThreeSlots(int same, int other, int modeLimit, bool expected)
        => Assert.Equal(expected, EconomyCaravanState.HasTradeSlot(same, other, modeLimit));
}
