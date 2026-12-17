using System;
using System.Collections.Generic;
using System.Linq;
using Reign.Client.Rebellion.Campaign;
using Xunit;

namespace Reign.Mcp.Tests.Features.WorldSimulation;

public sealed class RebelRealmNamingTests
{
    [Theory]
    [InlineData(4, 10, 39.99f, false)]
    [InlineData(4, 10, 40, false)]
    [InlineData(4, 10, 40.01f, true)]
    [InlineData(0, 0, 30.01f, true)]
    [InlineData(4, 10, 9, false)]
    [InlineData(8, 0, 100, false)]
    [InlineData(0, 10, float.NaN, false)]
    [InlineData(0, 10, float.PositiveInfinity, false)]
    public void ClockStartsAtOutbreakAndStrictlyPassesThirty(float created, float outbreak, float now, bool expected)
        => Assert.Equal(expected, ReignRebelRealmNaming.PassedDayThirty(created, outbreak, now));

    [Fact]
    public void ANewMovementUsesItsOwnOutbreakClock()
    {
        Assert.True(ReignRebelRealmNaming.PassedDayThirty(1, 2, 48));
        Assert.False(ReignRebelRealmNaming.PassedDayThirty(47, 48, 48));
        Assert.False(ReignRebelRealmNaming.PassedDayThirty(47, 48, 78));
        Assert.True(ReignRebelRealmNaming.PassedDayThirty(47, 48, 78.05f));
    }

    [Theory]
    [InlineData("rebel", "rebel_victory", true)]
    [InlineData("rebel", "reunification", true)]
    [InlineData("rebel", "recognized_independence", true)]
    [InlineData("rebel", "independence_execution", true)]
    [InlineData("negotiated", "recognized_independence", false)]
    [InlineData("loyalist", "loyalist_victory", false)]
    [InlineData("rebel", "failed_preflight", false)]
    public void OnlyRebelVictoryCanTriggerImmediateNaming(string side, string result, bool expected)
        => Assert.Equal(expected, ReignRebelRealmNaming.IsRebelVictory(side, result));

    [Theory]
    [InlineData("aserai")]
    [InlineData("battania")]
    [InlineData("empire")]
    [InlineData("khuzait")]
    [InlineData("nord")]
    [InlineData("sturgia")]
    [InlineData("vlandia")]
    public void CulturePoolsAreVariedAndStableAcrossReloads(string culture)
    {
        var first = ReignRebelRealmNaming.CultureNames(culture, "reign_rebels_1").ToArray();
        Assert.Equal(5, first.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(first, ReignRebelRealmNaming.CultureNames(culture, "reign_rebels_1").ToArray());
    }

    [Fact]
    public void ExhaustedAndModdedPoolsCanUseDistinctParameterizedFallbacks()
    {
        var pool = ReignRebelRealmNaming.CultureNames("empire", "reign_rebels_1").ToArray();
        const string fallback = "{=ReignRebelClanRealm}Realm of {CLAN}";
        var occupied = new HashSet<string>(pool, StringComparer.OrdinalIgnoreCase)
        {
            fallback, "Realm of Valdore", "Aurelian Empire"
        };
        Assert.DoesNotContain(pool, raw => ReignRebelRealmNaming.IsAvailable(occupied, raw, "Other"));
        Assert.Empty(ReignRebelRealmNaming.CultureNames("modded", "reign_rebels_1"));
        Assert.False(ReignRebelRealmNaming.IsAvailable(occupied, fallback, "Realm of Valdore"));
        Assert.True(ReignRebelRealmNaming.IsAvailable(occupied, fallback, "Realm of Darion"));
        Assert.False(ReignRebelRealmNaming.IsAvailable(occupied, "{=Different}Realm", " aurelian empire "));
    }

    [Theory]
    [InlineData("rebel", true, "assigned", true)]
    [InlineData("rebel", false, "assigned", false)]
    [InlineData("rebel", true, "manual", false)]
    [InlineData("parent", true, "assigned", false)]
    [InlineData("", true, "assigned", false)]
    public void SavedNameMayTransferOnceToAReunifiedCrown(
        string assignedKingdom, bool reunified, string liveName, bool expected)
        => Assert.Equal(expected, ReignRebelRealmNaming.CanTransfer(
            assignedKingdom, "rebel", reunified, "assigned", liveName, liveName, liveName));

    [Fact]
    public void EachNameFieldMustMatchBeforeReplacingAnOutbreakName()
    {
        Assert.True(ReignRebelRealmNaming.MatchesNames("full", "short", "title", "full", "short", "title"));
        Assert.False(ReignRebelRealmNaming.MatchesNames("custom", "short", "title", "full", "short", "title"));
        Assert.False(ReignRebelRealmNaming.MatchesNames("full", "custom", "title", "full", "short", "title"));
        Assert.False(ReignRebelRealmNaming.MatchesNames("full", "short", "custom", "full", "short", "title"));
    }

    [Theory]
    [InlineData("empire", "NF627oiX", "nsDj8Qxl", "NF627oiX", true)]
    [InlineData("empire_w", "yG3YUySN", "ZEmH0MwL", "yG3YUySN", true)]
    [InlineData("empire_s", "frBQ9mbP", "GbnlN6na", "frBQ9mbP", true)]
    [InlineData("sturgia", "PjO7oY16", "C4qjBqLO", "iYCR3xuQ", true)]
    [InlineData("aserai", "aseraifaction", "aseraimembers", "UsbwPmYb", true)]
    [InlineData("vlandia", "FjwRsf1C", "8HMyTKF6", "lAWwcO6b", true)]
    [InlineData("battania", "0B27RrYJ", "bgjiFSHZ", "qaDIU0XC", true)]
    [InlineData("khuzait", "sZLd6VHi", "vJOWy1QF", "bF7HmNGQ", true)]
    [InlineData("nord", "sYFaoW7G", "bpYLTRTL", "hvcyO1P4", true)]
    [InlineData("modded", "FjwRsf1C", "8HMyTKF6", "lAWwcO6b", false)]
    [InlineData("vlandia", "FjwRsf1C", "8HMyTKF6", "custom", false)]
    [InlineData("vlandia", "ReignRebelVlandia1", "ReignRebelVlandia1", "ReignRebelVlandia1", false)]
    public void ReunificationOnlyNamesAnUnchangedCanonicalCrown(
        string kingdom, string full, string informal, string formal, bool expected)
        => Assert.Equal(expected, ReignRebelRealmNaming.IsOriginalCrown(kingdom, full, informal, formal));
}
