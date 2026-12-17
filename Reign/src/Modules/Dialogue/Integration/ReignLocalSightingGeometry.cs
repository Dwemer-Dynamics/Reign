using System;
using System.Linq;
using Reign.Client.Platform.Runtime;
using Reign.Shared.Dialogue;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;

namespace Reign.Client.Dialogue.Integration
{
    internal static class ReignLocalSightingGeometry
    {
        internal const float EncounterDistance = 1.5f;

        internal sealed class Anchor
        {
            internal Settlement Place;
            internal PartyBase Carrier;
            internal CampaignVec2 Position;
            internal string Status;
        }

        internal static bool IsPublic(Settlement place) => place?.IsActive == true
            && (place.IsTown || place.IsCastle || place.IsVillage)
            && !string.IsNullOrWhiteSpace(place.Name?.ToString());

        internal static bool TryAnchor(Hero hero, out Anchor anchor)
        {
            anchor = null;
            if (hero == null || !hero.IsAlive || hero.IsChild || hero.IsDisabled || hero.IsFugitive
                || hero.IsNotSpawned || hero.IsReleased || hero.CharacterObject == null) return false;

            MobileParty party = hero.PartyBelongedTo;
            PartyBase holder = hero.PartyBelongedToAsPrisoner;
            if (hero.IsPrisoner)
            {
                if (holder == null || party != null || hero.StayingInSettlement != null
                    || holder.PrisonRoster.GetTroopCount(hero.CharacterObject) != 1
                    || holder.MemberRoster.GetTroopCount(hero.CharacterObject) != 0) return false;
                if (holder.IsSettlement)
                {
                    Settlement settlement = holder.Settlement;
                    if (!IsPublic(settlement) || settlement.Party != holder || hero.CurrentSettlement != settlement
                        || settlement.HeroesWithoutParty.Contains(hero)) return false;
                    anchor = new Anchor { Place = settlement, Carrier = holder, Position = settlement.GatePosition,
                        Status = "captive_settlement" };
                    return true;
                }
                return holder.IsMobile && TryCarrier(hero, holder.MobileParty, "captive_party", out anchor);
            }
            if (!hero.IsActive || holder != null) return false;
            if (party == null)
            {
                Settlement settlement = hero.CurrentSettlement;
                if (!IsPublic(settlement) || !settlement.HeroesWithoutParty.Contains(hero)
                    || settlement.Party.PrisonRoster.GetTroopCount(hero.CharacterObject) != 0) return false;
                anchor = new Anchor { Place = settlement, Position = settlement.GatePosition, Status = "in_settlement" };
                return true;
            }

            if (hero.StayingInSettlement != null || party.MemberRoster.GetTroopCount(hero.CharacterObject) != 1
                || party.PrisonRoster.GetTroopCount(hero.CharacterObject) != 0
                || !TryCarrier(hero, party, "with_party", out anchor)) return false;
            var army = party.Army;
            if (army != null)
            {
                MobileParty leader = army.LeaderParty;
                if (!Usable(leader) || leader.Army != army || !army.Parties.Contains(party)
                    || !army.Parties.Contains(leader)) return false;
                if (leader == party)
                {
                    if (party.AttachedTo != null || party.LeaderHero == null) return false;
                    anchor.Status = party.LeaderHero == hero ? "leading_army" : "with_army";
                    return true;
                }
                if (party.AttachedTo != null)
                {
                    if (party.AttachedTo != leader || !leader.AttachedParties.Contains(party)
                        || party.CurrentSettlement != leader.CurrentSettlement
                        || !TryDistance(party.Position, leader.Position, EncounterDistance, out _)) return false;
                    anchor.Status = "with_army";
                    return true;
                }
            }
            else if (party.AttachedTo != null) return false;

            anchor.Status = party.IsCaravan ? "with_caravan" : party.LeaderHero == hero ? "leading_party" : "with_party";
            return true;
        }

        private static bool Usable(MobileParty party) => party?.IsActive == true && !party.IsDisbanding
            && party.MapEvent == null && !party.IsTransitionInProgress && !party.IsInRaftState
            && ReignServices.TemporaryPartyGuest?.IsProtectedCamp(party) != true;

        private static bool TryCarrier(Hero hero, MobileParty party, string status, out Anchor anchor)
        {
            anchor = null;
            if (!Usable(party) || !party.Party.IsValid || party.IsCurrentlyAtSea == party.Position.IsOnLand
                || party.CurrentSettlement != hero.CurrentSettlement) return false;
            Settlement settlement = party.CurrentSettlement;
            if (settlement != null && (!IsPublic(settlement) || !settlement.Parties.Contains(party)
                || (party.IsCurrentlyAtSea && (!settlement.HasPort || !settlement.PortPosition.IsValid())))) return false;
            CampaignVec2 position = settlement == null ? party.Position
                : party.IsCurrentlyAtSea ? settlement.PortPosition : settlement.GatePosition;
            anchor = new Anchor { Place = settlement, Carrier = party.Party, Position = position, Status = status };
            return true;
        }

        internal static bool SameAnchor(Anchor first, Anchor second) =>
            (first.Place != null && first.Place == second.Place)
            || (first.Carrier != null && first.Carrier == second.Carrier);

        internal static bool TryDistance(Anchor first, Anchor second, float limit, out float distance)
        {
            if (SameAnchor(first, second))
            {
                distance = 0f;
                return true;
            }
            return TryDistance(first.Position, second.Position, limit, out distance);
        }

        private static bool TryDistance(CampaignVec2 first, CampaignVec2 second, float limit, out float distance)
        {
            distance = 0f;
            if (first.IsOnLand != second.IsOnLand || !first.IsValid() || !second.IsValid()
                || !(first.DistanceSquared(second) <= limit * limit)) return false;
            var campaign = NativeCampaign.Current;
            var model = campaign.Models.PartyNavigationModel;
            var terrain = model.GetInvalidTerrainTypesForNavigationType(first.IsOnLand
                ? MobileParty.NavigationType.Default : MobileParty.NavigationType.Naval);
            float radius = first.IsOnLand ? 0.3f : model.GetEmbarkDisembarkThresholdDistance();
            return campaign.MapSceneWrapper.GetPathDistanceBetweenAIFaces(first.Face, second.Face, first.ToVec2(),
                second.ToVec2(), radius, limit, out distance, terrain, 0, 0)
                && distance >= 0f && distance <= limit;
        }

        internal static (string Relation, string Landmark, string Bearing, string LandmarkId) Describe(
            Anchor encounter, Anchor target, float limit)
        {
            if (target.Place != null && LocalSightingInquiry.IsSafeLabel(target.Place.Name.ToString()))
                return ("in", target.Place.Name.ToString(), "", target.Place.StringId);
            bool land = target.Position.IsOnLand;
            var shortlist = Settlement.All.Where(place => IsPublic(place) && (land || place.HasPort)
                    && LocalSightingInquiry.IsSafeLabel(place.Name.ToString()))
                .Select(place => (Place: place, Position: land ? place.GatePosition : place.PortPosition))
                .Where(row => row.Position.IsOnLand == land && row.Position.DistanceSquared(target.Position) <= limit * limit
                    && row.Position.IsValid())
                .OrderBy(row => row.Position.DistanceSquared(target.Position))
                .ThenBy(row => row.Place.StringId, StringComparer.Ordinal).Take(4).ToList();
            if (land && encounter.Place != null && LocalSightingInquiry.IsSafeLabel(encounter.Place.Name.ToString())
                && !shortlist.Any(row => row.Place == encounter.Place))
                shortlist.Add((encounter.Place, encounter.Place.GatePosition));

            Settlement best = null;
            CampaignVec2 origin = encounter.Position;
            float shortest = float.PositiveInfinity;
            foreach (var candidate in shortlist.OrderBy(row => row.Place.StringId, StringComparer.Ordinal))
            {
                if (!TryDistance(candidate.Position, target.Position, limit, out float distance) || distance >= shortest)
                    continue;
                best = candidate.Place;
                origin = candidate.Position;
                shortest = distance;
            }
            string bearing = Bearing(origin.ToVec2(), target.Position.ToVec2());
            if (best == null) return ("encounter", "", bearing, "");
            return (shortest <= 3f ? "outside" : shortest <= 6f ? "near" : "short_ride", best.Name.ToString(),
                bearing, best.StringId);
        }

        private static string Bearing(Vec2 origin, Vec2 target)
        {
            Vec2 delta = target - origin;
            if (delta.LengthSquared < 0.0625f) return "";
            double eighthTurns = Math.Atan2(delta.x, delta.y) * (4d / Math.PI);
            int sector = ((int)Math.Floor(eighthTurns + 0.5d) + 8) % 8;
            return Bearings[sector];
        }

        private static readonly string[] Bearings =
            { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" };
    }
}
