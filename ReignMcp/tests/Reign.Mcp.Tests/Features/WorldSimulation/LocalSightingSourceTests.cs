namespace Reign.Mcp.Tests.Features.WorldSimulation;

public sealed class LocalSightingSourceTests
{
    private static string Client(string path) => File.ReadAllText(Path.Combine(TestOptions.FindWorkspace(),
        "Reign", "src", "Modules", path));

    [Fact]
    public void SearchBypassesLegacyArrivalsAndDirectPreview()
    {
        string context = Client("Platform/Integration/ReignServerClient.ContextBundles.cs");
        string direct = Client("Platform/Integration/ReignServerClient.Conversations.cs");
        Assert.DoesNotContain("Whereabouts.Attach", context, StringComparison.Ordinal);
        Assert.Contains("payload == null || ReignLocalSightings.IsInquiry(payload)", context, StringComparison.Ordinal);
        Assert.Contains("!ReignLocalSightings.IsInquiry(payload)", direct, StringComparison.Ordinal);
    }

    [Fact]
    public void SingleSpeakerAndProgressiveGroupCaptureAndAcceptAtTheirOwnBoundaries()
    {
        string single = Client("Characters/Integration/ReignWandererClient.cs");
        string group = Client("WorldSimulation/Integration/ReignSocialEventClient.cs");
        Assert.Contains("ReignLocalSightings.Capture(payload, hero, requestOwner, socialAttendance)", single, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.Capture(built, speaker, owned,", group, StringComparison.Ordinal);
        Assert.Contains("session.Record.GetPresentAttendees().Contains(speaker)", group, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.PruneStale(request)", group, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.Accepted(request, heroId, row)", group, StringComparison.Ordinal);
        Assert.Contains("originalFence.IsCurrent() && RequestOwnerCurrent(requestOwner)", single, StringComparison.Ordinal);
        Assert.Contains("participantRequests.OfType<JObject>().All(ReignLocalSightings.IsCurrentSample)", group, StringComparison.Ordinal);
        Assert.Contains("if (ReignLocalSightings.TranscriptOnly(response)) return;", single, StringComparison.Ordinal);
        Assert.Contains("if (!transcriptOnly && speaker != null)", group, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeSamplingRequiresDualBoundedRoutesAndRealCustody()
    {
        string capture = Client("Dialogue/Integration/ReignLocalSightings.cs");
        string geometry = Client("Dialogue/Integration/ReignLocalSightingGeometry.cs");
        Assert.Contains("Geometry.TryDistance(playerAnchor, targetAnchor, distance", capture, StringComparison.Ordinal);
        Assert.Contains("Geometry.TryDistance(speakerAnchor, targetAnchor, distance", capture, StringComparison.Ordinal);
        Assert.Contains("PlayerEncounter.EncounteredParty == witness.Carrier", capture, StringComparison.Ordinal);
        Assert.Contains("VisibleFrom(mission, observer, subject)", capture, StringComparison.Ordinal);
        Assert.Contains("GetPathDistanceBetweenAIFaces", geometry, StringComparison.Ordinal);
        Assert.Contains("holder.PrisonRoster.GetTroopCount(hero.CharacterObject) != 1", geometry, StringComparison.Ordinal);
        Assert.Contains("party.AttachedTo != leader", geometry, StringComparison.Ordinal);
    }

    [Fact]
    public void GenericFollowUpsRequireAReceiptBeforeCapabilityAndPreviewGates()
    {
        string capture = Client("Dialogue/Integration/ReignLocalSightings.cs");
        string context = Client("Platform/Integration/ReignServerClient.ContextBundles.cs");
        string direct = Client("Characters/Integration/ReignWandererClient.cs");
        string social = Client("WorldSimulation/Integration/ReignSocialEventClient.cs");
        Assert.Contains("? BoundFollowUps.TryGetValue(payload, out _) : LocalSightingInquiry.IsSearch(speech)", capture, StringComparison.Ordinal);
        Assert.Contains("!Antecedents.TryGetValue(speaker.StringId, out var previous)", capture, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.BindFollowUp(payload, speaker)", context, StringComparison.Ordinal);
        Assert.Contains("if (sighting && !TryGetLocalSightingDistance(out _))", direct, StringComparison.Ordinal);
        Assert.Contains("participantRequests.OfType<JObject>().Any(ReignLocalSightings.IsInquiry)", social, StringComparison.Ordinal);
    }

    [Fact]
    public void TavernDiscoveryIsBoundToTheAuthorizedRoomAndSelectedSpeaker()
    {
        string tavern = Client("Characters/Integration/ReignTavernHouseClient.cs");
        Assert.Contains("view.Town == town && ReignTavernHouseScreenManager.IsOpen", tavern, StringComparison.Ordinal);
        Assert.Contains("receipt.ParticipantHeroIds.Contains(speaker.StringId)", tavern, StringComparison.Ordinal);
        Assert.Contains("Contains(speaker.StringId, StringComparer.OrdinalIgnoreCase)", tavern, StringComparison.Ordinal);
        Assert.Contains("if (restoredRetry || string.IsNullOrEmpty(requestId)", tavern, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.Capture(request, speaker, sightingOwner)", tavern, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.Accepted(request, speaker.StringId, response)", tavern, StringComparison.Ordinal);
        Assert.Contains("ReignLocalSightings.IsCurrentSample(request)", tavern, StringComparison.Ordinal);
        int plan = tavern.IndexOf("PostJsonAsync(\"/tavern-house/turn-plan\"", StringComparison.Ordinal);
        int picked = tavern.IndexOf("request[ReignLocalSightings.PickedSubjectField] = pickedLocalSightingSubjectId", StringComparison.Ordinal);
        int replay = tavern.IndexOf("if (floor.Value<bool?>(\"completedReplay\") != true)", StringComparison.Ordinal);
        Assert.True(plan >= 0 && plan < picked && picked < replay);
    }

    [Fact]
    public void UnknownSettingsFollowUpAndUnconfirmedAcceptanceCannotAddEvidence()
    {
        string capture = Client("Dialogue/Integration/ReignLocalSightings.cs");
        Assert.Contains("!ReignServerClient.TryGetLocalSightingDistance(out int distance)", capture, StringComparison.Ordinal);
        Assert.Contains("previous.Identity.Turn == turn", capture, StringComparison.Ordinal);
        Assert.Contains("antecedentReceiptId", capture, StringComparison.Ordinal);
        Assert.Contains("JToken.DeepEquals(Descriptor(previous.Fact), detail)", capture, StringComparison.Ordinal);
        Assert.Contains("!PlainSpeech(speech)", capture, StringComparison.Ordinal);
        Assert.Contains("localSightingAcceptance", capture, StringComparison.Ordinal);
        Assert.Contains("LocalSightingInquiry.IsPickerQuestion(speech, display)", capture, StringComparison.Ordinal);
        Assert.Contains("else if (payload[PickedSubjectField] != null)", capture, StringComparison.Ordinal);
    }
}
