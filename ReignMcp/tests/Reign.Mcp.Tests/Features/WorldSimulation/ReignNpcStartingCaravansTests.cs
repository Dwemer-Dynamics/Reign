using Newtonsoft.Json;
using ReignBeta.WorldSimulation.Economy;

namespace Reign.Mcp.Tests;

public sealed class ReignNpcStartingCaravansTests
{
    [Fact]
    public void HistoricalGrantRemainsReadableAfterRemovingTheStartingCaravanFeature()
    {
        var state = JsonConvert.DeserializeObject<EconomyCaravanState>("""
            {"StartingCaravansInitialized":true,"StartingCaravans":1,"Launches":5,"FeesPaid":60000,
            "CapitalSeeded":20000,"Active":{"starting_party":{"Party":"starting_party","NativeId":"17",
            "StartingCaravan":true,"Capital":20000,"CapitalFundedBySponsor":false}}}
            """)!;
        var reloaded = JsonConvert.DeserializeObject<EconomyCaravanState>(JsonConvert.SerializeObject(state))!;

        Assert.True(reloaded.StartingCaravansInitialized);
        Assert.Equal(1, reloaded.StartingCaravans);
        Assert.Equal("17", reloaded.Active["starting_party"].NativeId);
        Assert.True(reloaded.Active["starting_party"].StartingCaravan);
        Assert.Equal(0, reloaded.Active["starting_party"].Fee);
        Assert.Equal(60000, reloaded.FeesPaid);
        Assert.Equal(5, reloaded.Launches);
        Assert.Equal(20000, reloaded.CapitalSeeded);
    }
}
