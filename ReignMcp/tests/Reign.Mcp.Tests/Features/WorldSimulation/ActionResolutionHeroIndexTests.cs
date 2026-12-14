using System.Diagnostics;
using Xunit.Abstractions;

namespace Reign.Mcp.Tests.Features.WorldSimulation;

public sealed class ActionResolutionHeroIndexTests(ITestOutputHelper output)
{
    [Fact]
    public async Task CompactAndWorldRostersKeepFirstReferencesInOrderWithLinearIdReads()
    {
        // Exercise the shipping roster loops and helpers with countable stand-ins for native objects.
        string source = File.ReadAllText(Path.Combine(TestOptions.FindWorkspace(),
            "Reign/src/Modules/Platform/Integration/Requests/ReignServerClient.ScenePayloads.cs"));
        string Slice(string from, string until)
        {
            int start = source.IndexOf(from, StringComparison.Ordinal);
            Assert.True(start >= 0, "Missing " + from);
            int end = source.IndexOf(until, start, StringComparison.Ordinal);
            Assert.True(end > start, "Missing " + until);
            return source[start..end];
        }
        string probe = $$$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.RegularExpressions;

            public static class HeroIndexProbe
            {
                sealed class Hero
                {
                    public static Hero MainHero;
                    public static Hero[] AllAliveHeroes;
                    public static int Reads;
                    readonly string id;
                    public Hero(string value) { id = value; }
                    public string StringId { get { Reads++; return id; } }
                    public Hero Spouse, Father, Mother;
                    public Hero[] Children, Siblings;
                    public bool IsLord, IsNotable, IsWanderer, IsPrisoner;
                }
                sealed class Kingdom { public static Kingdom[] All; public Hero Leader; }
                sealed class Clan { public static Clan[] All; public Hero Leader; }
                sealed class Town { public static Town[] AllTowns; public Hero Governor; }
                sealed class Residents : List<Hero> { public List<Hero> ResidentsAt(object settlement) => this; }
                static class ReignServices { public static Residents EncounteredResidents = new Residents(); }
                sealed class JArray : List<Hero> { }
                static Hero HeroReference(Hero hero) => hero;

                static List<Hero> Build(Hero speaker, Hero[] activeHeroList, string text)
                {
                    object currentSettlement = new object();
                    bool includeWorldCatalog = RequiresFullActionResolutionIndex(text);
                    {{{Slice("List<Hero> heroes = new List<Hero>();", "JArray aliases = new JArray")}}}
                    return heroRefs;
                }
                {{{Slice("private static bool RequiresFullActionResolutionIndex(", "private static Settlement KingdomCapital(")}}}

                public static void Run()
                {
                    var player = Hero.MainHero = new Hero("player");
                    var speaker = new Hero("speaker");
                    var spouse = player.Spouse = new Hero("spouse");
                    var father = player.Father = new Hero("Father");
                    var mother = player.Mother = new Hero("mother");
                    var child = new Hero("child");
                    var sibling = new Hero("sibling");
                    player.Children = new[] { child, null, new Hero("speaker") };
                    player.Siblings = new[] { sibling, new Hero("child") };
                    speaker.Spouse = new Hero("spouse");
                    var resident = new Hero("father");
                    ReignServices.EncounteredResidents.AddRange(new[] {
                        null, new Hero(null), new Hero(""), new Hero(" \t"), new Hero("child"), resident });
                    var actor = new Hero("actor") { Father = new Hero("father"), Mother = new Hero("relative") };
                    var active = new[] { speaker, actor, actor };
                    var compact = new[] { player, speaker, spouse, father, mother, child, sibling, resident, actor, actor.Mother };
                    var king = new Hero("king");
                    var leader = new Hero("leader");
                    var governor = new Hero("governor");
                    Kingdom.All = new[] { new Kingdom { Leader = new Hero("Father") }, new Kingdom { Leader = king } };
                    Clan.All = new[] { new Clan { Leader = new Hero("king") }, new Clan { Leader = leader } };
                    Town.AllTowns = new[] { new Town { Governor = new Hero("father") }, new Town { Governor = governor } };
                    var prefix = compact.Concat(new[] { king, leader, governor }).ToArray();
                    var world = Enumerable.Range(0, 4618 - prefix.Length).Select(i => new Hero("world" + i) {
                        IsLord = i % 4 == 0, IsNotable = i % 4 == 1, IsWanderer = i % 4 == 2, IsPrisoner = i % 4 == 3
                    }).ToArray();
                    Hero.AllAliveHeroes = new[] { null, new Hero("excluded"), new Hero("leader") { IsLord = true } }
                        .Concat(world).Concat(world.Reverse()).ToArray();

                    // Hero uses reference equality, so a later instance with the same ID cannot win.
                    if (!Build(speaker, active, "Hello").SequenceEqual(compact))
                        throw new Exception("Compact roster identity, order or eligibility changed.");
                    Hero.Reads = 0;
                    var full = Build(speaker, active, "Go to the capital");
                    if (!full.SequenceEqual(prefix.Concat(world)))
                        throw new Exception("Full roster identity, order or eligibility changed.");
                    if (Hero.Reads > 2 * (Hero.AllAliveHeroes.Length + 64))
                        throw new Exception("Repeated ID scans in world roster: " + Hero.Reads);
                    Console.WriteLine("World heroes=" + full.Count + ", ID reads=" + Hero.Reads);
                    if (!Build(speaker, active, "Please summon the governor").SequenceEqual(prefix.Concat(world)))
                        throw new Exception("A named-target request did not expand the world roster.");
                    var nextSpeaker = new Hero("speaker");
                    compact[1] = nextSpeaker;
                    if (!Build(nextSpeaker, active, "").SequenceEqual(compact))
                        throw new Exception("A second compact request retained prior membership or instances.");
                }
            }
            """;

        var start = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment["REIGN_HERO_INDEX_CONTRACTS"] = typeof(Reign.Core.Contracts.Actions.ActionProposalCues).Assembly.Location;
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-Command", """
            $ErrorActionPreference = 'Stop'
            $contracts = $env:REIGN_HERO_INDEX_CONTRACTS
            Add-Type -LiteralPath $contracts
            $references = @(Get-ChildItem -Path "$PSHOME/ref/*.dll" | ForEach-Object FullName) + $contracts
            Add-Type -ReferencedAssemblies $references -TypeDefinition ([Console]::In.ReadToEnd())
            [HeroIndexProbe]::Run()
            """ })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start hero index probe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(probe);
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException("Hero index probe timed out.");
        }
        string result = await stdout;
        Assert.True(process.ExitCode == 0, result + await stderr);
        Assert.Contains("World heroes=4618,", result);
        output.WriteLine(result.Trim());
    }
}
