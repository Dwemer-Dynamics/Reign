namespace Reign.Mcp.Tests;

public sealed class CraftingStaminaSourceContractTests
{
    [Fact]
    public void RecoveryUsesTheNativeHourlyBranchWithoutADuplicateListenerOrWriter()
    {
        string source = ReadPlatformSource("Compatibility", "ReignCraftingStaminaPatch.cs");

        Assert.Contains("typeof(CraftingCampaignBehavior), \"HourlyTick\", Type.EmptyTypes", source);
        Assert.Contains("nameof(Hero.CurrentSettlement)", source);
        Assert.Contains("code.FindLastIndex", source);
        Assert.Contains("OpCodes.Brfalse_S && code[index + 1].opcode != OpCodes.Brfalse", source);
        Assert.Matches(@"return code;\s*}[^}]*code\[index\]\.opcode = OpCodes\.Call;", source);
        Assert.DoesNotContain("AddNonSerializedListener", source);
        Assert.DoesNotContain("SetHeroCraftingStamina", source);
        Assert.DoesNotContain("GetHeroCraftingStamina", source);
    }

    [Fact]
    public void NativeSettlementRecoveryPrecedesTheLivePartyMembershipCheck()
    {
        string source = ReadPlatformSource("Compatibility", "ReignCraftingStaminaPatch.cs");

        Assert.Matches(@"if \(hero\.CurrentSettlement != null\)\s*return true;\s*var mainParty = MobileParty\.MainParty;", source);
        Assert.Contains("mainParty != null && !hero.IsPrisoner && hero.PartyBelongedTo == mainParty", source);
        Assert.Contains("mainParty.MemberRoster.GetTroopCount(hero.CharacterObject) > 0", source);
    }

    [Fact]
    public void CampaignStartupAndModuleUnloadWireThePatch()
    {
        string source = ReadPlatformSource("SubModule.cs");

        Assert.Contains("ReignCraftingStaminaPatch.Apply();", source);
        Assert.Contains("ReignCraftingStaminaPatch.Unapply();", source);
    }

    private static string ReadPlatformSource(params string[] path)
    {
        string platform = Path.Combine(TestOptions.FindWorkspace(), "Reign", "src", "Modules", "Platform");
        return File.ReadAllText(Path.Combine(platform, Path.Combine(path)));
    }
}
