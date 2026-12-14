using Reign.Core.Contracts.Actions;
using Reign.Core.Contracts.Family;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace Reign.Mcp.Tests;

public sealed class PregnancyContextTests
{
    [Theory]
    [InlineData(36d, 19.99d, false)]
    [InlineData(36d, 20d, true)]
    [InlineData(36d, 21d, true)]
    [InlineData(54d, 29.99d, false)]
    [InlineData(54d, 30d, true)]
    public void NativeStatusRevealsAtFiveOfNinePregnancyMonths(double term, double elapsed, bool visible)
    {
        var facts = new PregnancyFacts { Active = true, TimingKnown = true, ConceptionDay = 100d, DueDay = 100d + term, WorldDay = 100d + elapsed };
        Assert.Equal(visible, PregnancyContextPolicy.NativeStatusVisible(facts));
        facts.TimingKnown = false;
        Assert.False(PregnancyContextPolicy.NativeStatusVisible(facts));
        facts.TimingKnown = true;
        facts.Active = false;
        Assert.False(PregnancyContextPolicy.NativeStatusVisible(facts));
    }

    private static PregnancyFacts Pregnancy() => new() { PregnancyId = "pregnancy", MotherId = "mother", MotherName = "Ingunde",
        BiologicalFatherId = "father", BiologicalFatherName = "Actual Father", LegalFatherId = "husband", LegalFatherName = "Husband",
        SpouseId = "husband", SpouseName = "Husband", SpouseAtConceptionId = "husband", MarriageAtConceptionKnown = true,
        Active = true, Illicit = true, TimingKnown = true, ConceptionDay = 10, DueDay = 46, WorldDay = 28 };
    private static PregnancyKnowledge Knowledge(bool paternity = false) => new() {
        Pregnancy = true, Illicit = true, Paternity = paternity, EvidenceId = "accepted_source" };

    [Theory]
    [InlineData(27.999, false)]
    [InlineData(28, true)]
    [InlineData(46, true)]
    [InlineData(50, true)]
    public void VisibilityStartsExactlyHalfwayAndWaitsForActualBirth(double day, bool visible)
    {
        var f = Pregnancy(); f.WorldDay = day;
        Assert.Equal(visible, PregnancyContextPolicy.Visible(f));
    }
    [Fact]
    public void UnknownOrInvalidTimingDoesNotInventVisibleStage()
    {
        var f = Pregnancy(); f.TimingKnown = false;
        Assert.Null(PregnancyContextPolicy.Progress(f)); Assert.False(PregnancyContextPolicy.Visible(f));
        f.TimingKnown = true; f.DueDay = double.NaN; Assert.Null(PregnancyContextPolicy.Progress(f));
    }
    [Fact]
    public void MotherAlwaysKnowsIncludingLegacyFlagWithoutFatherOrDates()
    {
        var f = new PregnancyFacts { MotherId = "mother", MotherName = "Ingunde", Active = true };
        string prompt = PregnancyContextPolicy.SelfPrompt(f);
        Assert.Contains("ARE pregnant", prompt); Assert.Contains("timing is unknown", prompt);
        Assert.Contains("paternity is unknown", prompt); Assert.DoesNotContain("Private biological father:", prompt);
    }
    [Fact]
    public void VisiblePregnancyDoesNotRevealFatherAndRemoteContactDoesNotObserve()
    {
        var f = Pregnancy();
        Assert.Contains("is pregnant", PregnancyContextPolicy.ObserverPrompt(f, new(), true));
        Assert.DoesNotContain("Actual Father", PregnancyContextPolicy.ObserverPrompt(f, new(), true));
        Assert.DoesNotContain("Ingunde", PregnancyContextPolicy.ObserverPrompt(f, new(), false));
    }
    [Fact]
    public void LegitimatePregnancyCannotBeExposedEvenWithCompleteKnowledge()
    {
        var f = Pregnancy(); f.Illicit = false; f.BiologicalFatherId = f.LegalFatherId;
        Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, Knowledge(true), "mother", true));
        Assert.Contains("ordinary family", PregnancyContextPolicy.SelfPrompt(f));
    }
    [Fact]
    public void ExposureRequiresKnowledgeOfIllicitCircumstancesAndSource()
    {
        var f = Pregnancy();
        Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, new() { Pregnancy = true }, "mother", false));
        var k = Knowledge(); k.EvidenceId = "";
        Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, k, "mother", false));
    }
    [Fact]
    public void MotherOnlyExposureKeepsFatherSecretButAllowsLaterNaming()
    {
        var f = Pregnancy(); Assert.Empty(PregnancyContextPolicy.ExposureError(f, Knowledge(), "mother", false));
        f.MotherExposed = true;
        Assert.DoesNotContain("Actual Father", PregnancyContextPolicy.ObserverPrompt(f, new(), false));
        Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, Knowledge(), "mother", false));
        Assert.Empty(PregnancyContextPolicy.ExposureError(f, Knowledge(true), "mother", true));
        f.FatherExposed = true; Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, Knowledge(true), "mother", true));
    }
    [Fact]
    public void FatherTargetRequiresHisConfirmedIdentityAndNamesBoth()
    {
        var f = Pregnancy();
        Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, Knowledge(), "father", true));
        Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, Knowledge(true), "father", false));
        Assert.Empty(PregnancyContextPolicy.ExposureError(f, Knowledge(true), "father", true));
        Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, Knowledge(true), "husband", true));
        Assert.Equal(-50, PregnancyContextPolicy.MotherPenalty); Assert.Equal(-5, PregnancyContextPolicy.FatherPenalty);
    }
    [Fact]
    public void UnilateralDeclarationCannotBeTurnedIntoBargainOrDeferredAction()
    {
        var a = new ActionAgreement { PlayerId = "player", NpcId = "mother", ProposerId = "player", Origin = ActionOrigin.Conversation };
        a.Clauses.Add(new ActionClause { ActionId = PregnancyContextPolicy.ActionId, ActorId = "player", RecipientId = "mother",
            Arguments = new() { ["pregnancyId"] = "pregnancy", ["disclosure"] = "mother_only" } });
        Assert.True(AgreementRules.IsPlayerDeclaration(a));
        Assert.Empty(AgreementRules.Validate(a, ReignActionCatalog.Find, 1));
        a.PlayerAcceptedHash = a.TermsHash(); Assert.True(a.HasRequiredConsents); Assert.False(a.HasBothConsents);
        a.Clauses[0].DueDay = 5; Assert.NotEmpty(AgreementRules.Validate(a, ReignActionCatalog.Find, 1));
        a.Clauses[0].DueDay = 0; a.Clauses.Add(new() { ActionId = "give.gold", ActorId = "player", RecipientId = "mother" });
        Assert.False(AgreementRules.IsPlayerDeclaration(a)); Assert.NotEmpty(AgreementRules.Validate(a, ReignActionCatalog.Find, 1));
    }
    [Fact]
    public void BirthOrEndedPregnancyRemovesExposureWithoutErasingHistory()
    {
        var f = Pregnancy(); f.Active = false;
        Assert.Empty(PregnancyContextPolicy.SelfPrompt(f)); Assert.NotEmpty(PregnancyContextPolicy.ExposureError(f, Knowledge(true), "mother", true));
        Assert.Equal("father", f.BiologicalFatherId); Assert.Equal("husband", f.LegalFatherId);
    }

    [Fact]
    public async Task KnowledgeAcceptanceResolvesOnlyMatchingMothersAndPreservesFirstActiveRecord()
    {
        // Exercise the client method and active predicate with a counting substitute for the native roster.
        string source = File.ReadAllText(Path.Combine(TestOptions.FindWorkspace(),
            "Reign/src/Modules/Characters/Campaign/Family/ReignFamilyPregnancyContext.cs"));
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
            using Newtonsoft.Json;
            using Newtonsoft.Json.Linq;
            public class KnowledgeProbe
            {
                internal class ReignConceptionRecord
                {
                    public string ConceptionId, MotherId, Status = "active", KnowledgeJson = "unchanged";
                }
                static class ReignActionService
                {
                    public static int Calls;
                    public static KnowledgeProbe HeroById(string id)
                    {
                        Calls++;
                        return id == "gone" ? null : new KnowledgeProbe { IsPregnant = id != "delivered" };
                    }
                }
                public bool IsPregnant { get; set; }
                readonly List<ReignConceptionRecord> _conceptions = new List<ReignConceptionRecord>();
                readonly List<ReignConceptionRecord> _nativePregnancyContexts = new List<ReignConceptionRecord>();
                {{{Slice("internal IEnumerable<ReignConceptionRecord> PregnancyRecords", "internal bool IsPregnancyStatusVisible")}}}
                {{{Slice("internal void AcceptPregnancyKnowledge(", "internal List<ReignActionOption> PregnancyExposureOptions")}}}
                public void Run()
                {
                    var rows = new JArray();
                    for (int i = 0; i < 256; i++)
                    {
                        _conceptions.Add(new ReignConceptionRecord { ConceptionId = "p" + i, MotherId = "m" + i });
                        rows.Add(new JObject { ["pregnancyId"] = "p" + i, ["knowledge"] = new JObject { ["observer"] = i } });
                    }
                    AcceptPregnancyKnowledge(rows);
                    if (ReignActionService.Calls != 256 || _conceptions.Where((r, i) =>
                        JObject.Parse(r.KnowledgeJson).Value<int>("observer") != i).Any()) throw new Exception("Roster lookup budget or row identity");

                    var managed = _conceptions[0];
                    var native = new ReignConceptionRecord { ConceptionId = "p0", MotherId = "other" };
                    _nativePregnancyContexts.Add(native);
                    _conceptions.Insert(0, null);
                    AcceptPregnancyKnowledge(JArray.Parse(@"[{'pregnancyId':'P0','knowledge':{}}, {'knowledge':{}}]"));
                    if (ReignActionService.Calls != 256) throw new Exception("Unrelated or missing identity reached the roster");
                    AcceptPregnancyKnowledge(JArray.Parse(@"[{'pregnancyId':'p0','knowledge':{'first':true}},
                        {'pregnancyId':'p0','knowledge':{'last':true}},
                        {'pregnancyId':'p0','knowledge':null}]"));
                    if (managed.KnowledgeJson != "{\"last\":true}" || native.KnowledgeJson != "unchanged")
                        throw new Exception("Managed precedence or observer replacement");
                    managed.MotherId = "delivered";
                    AcceptPregnancyKnowledge(new JArray(rows[0]));
                    managed.MotherId = "gone";
                    native.Status = "ended";
                    AcceptPregnancyKnowledge(JArray.Parse(@"[{'pregnancyId':'p0','knowledge':{}}]"));
                    if (managed.KnowledgeJson != "{\"last\":true}" || native.KnowledgeJson != "{\"observer\":0}")
                        throw new Exception("Stale or ended pregnancy");
                }
            }
            """;
        var startInfo = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-Command", """
            $ErrorActionPreference = 'Stop'
            $refs = @((Get-ChildItem -LiteralPath (Join-Path $PSHOME 'ref') -Filter '*.dll' -File).FullName)
            $refs += (Join-Path $PSHOME 'Newtonsoft.Json.dll')
            Add-Type -TypeDefinition ([Console]::In.ReadToEnd()) -ReferencedAssemblies $refs -CompilerOptions '/nowarn:CS1701'
            [KnowledgeProbe]::new().Run()
            """ })
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the knowledge probe.");
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(probe);
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(true); await process.WaitForExitAsync(); throw new TimeoutException("Knowledge probe timed out."); }
        Assert.True(process.ExitCode == 0, (await output) + (await error));
    }

    [Fact]
    public void LicensedNativeAssemblyRetainsReadOnlyScheduleBinding()
    {
        string? root = Environment.GetEnvironmentVariable("REIGN_BANNERLORD_PATH");
        string installation = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".reign", "installation.json");
        if (string.IsNullOrWhiteSpace(root) && File.Exists(installation))
        {
            using var record = JsonDocument.Parse(File.ReadAllText(installation));
            root = record.RootElement.GetProperty("bannerlordRoot").GetString();
        }
        Assert.False(string.IsNullOrWhiteSpace(root), "Licensed Bannerlord path is required for native pregnancy compatibility coverage.");
        using var file = File.OpenRead(Path.Combine(root!, "bin", "Win64_Shipping_Client", "TaleWorlds.CampaignSystem.dll"));
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        var behavior = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
            .Single(type => metadata.GetString(type.Name) == "PregnancyCampaignBehavior");
        Assert.Contains(behavior.GetFields(), field => metadata.GetString(metadata.GetFieldDefinition(field).Name) == "_heroPregnancies");
        var schedule = behavior.GetNestedTypes().Select(metadata.GetTypeDefinition)
            .Single(type => metadata.GetString(type.Name) == "Pregnancy");
        var fields = schedule.GetFields().Select(field => metadata.GetString(metadata.GetFieldDefinition(field).Name)).ToArray();
        Assert.Contains("Mother", fields); Assert.Contains("Father", fields); Assert.Contains("DueDate", fields);
    }
}
