using Reign.Client.Dialogue.UI;

namespace Reign.Mcp.Tests.Features.WorldSimulation;

public sealed class LocalSightingPickerTests
{
    [Fact]
    public void AccentInsensitiveNameSearchRetainsBothAuthorizedNamesakeIds()
    {
        var picker = new ReignSightingPicker(new ReignSightingPicker.Person[]
        {
            new("exact-a", "Léna", "House A"),
            new("exact-b", "Léna", "House B"),
            new("other", "Leoric", "House B"),
        });

        var matches = picker.Find("  LENA ").ToList();
        Assert.Equal(new[] { "exact-a", "exact-b" }, matches.Select(row => row.Person.Id));
        Assert.Equal(new[] { "House A", "House B" }, matches.Select(row => row.Detail));
        Assert.All(matches, row => Assert.True(row.Selectable));
        Assert.Empty(picker.Find("House B"));
        Assert.Equal("", Assert.Single(picker.Find("Leoric")).Detail);
        Assert.Equal(3, picker.Find("").Count());
    }

    [Fact]
    public void EqualOrMissingQualifiersNeverArbitrarilyChooseANamesake()
    {
        var picker = new ReignSightingPicker(new ReignSightingPicker.Person[]
        {
            new("exact-a", "Lena", "House A"),
            new("exact-b", "Lena", "House A"),
            new("other", "Lena", ""),
        });

        Assert.Equal(2, picker.Find("Lena").Count());
        Assert.All(picker.Find("Lena"), row => Assert.False(row.Selectable));
    }

    [Fact]
    public void IdenticalSpeechCanCarryDistinctIdsOnlyForTheOriginalCampaignAndText()
    {
        const string sentence = "Have you seen Léna lately?";
        object campaign = new();
        var first = new ReignSightingDraft("exact-a", sentence, campaign);
        var second = new ReignSightingDraft("exact-b", sentence, campaign);

        Assert.True(first.TryCapture(sentence, campaign, out string firstId));
        Assert.True(second.TryCapture(sentence, campaign, out string secondId));
        Assert.Equal("exact-a", firstId);
        Assert.Equal("exact-b", secondId);
        Assert.True(first.TryCapture(sentence + " I need her help.", campaign, out string edited));
        Assert.Null(edited);
        Assert.False(first.TryCapture(sentence, new object(), out string stale));
        Assert.Null(stale);
    }
}
