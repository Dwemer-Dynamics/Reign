using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Reign.Client.Persistence.Campaign;
using Reign.Client.Platform.Integration;
using Reign.Client.World;
using Reign.Client.WorldSimulation.Rulers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Localization;

namespace Reign.Client.Rebellion.Campaign
{
    public sealed partial class ReignRebellionCampaignBehavior
    {
        private const string RealmNamingKey = "realmNamingV1";
        private bool _checkLoadedRealmNames;

        private void NameOverdueRebelRealms()
        {
            if (ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress) return;
            float day = CurrentDay();
            foreach (var movement in _movements.Where(IsCivilWar))
            {
                if (Same(movement.ExecutionPhase, "verified")
                    && ReignRebelRealmNaming.PassedDayThirty(movement.CreatedDay, movement.CivilWarStartedDay, day))
                    TryNameRebelRealm(movement, victory: false);
            }
        }

        private void NameLoadedRebelRealms()
        {
            if (!_checkLoadedRealmNames || ReignCampaignInitializationGate.IsPending
                || ReignSaveSyncCampaignBehavior.IsNativeSaveInProgress) return;

            _checkLoadedRealmNames = false;
            foreach (var movement in _movements.Where(row => row != null))
            {
                if ((movement.ResolutionApplied && movement.Stage == "resolved" && movement.ExecutionPhase == "verified")
                    || (!movement.ResolutionApplied && movement.Stage == "judgment"
                        && movement.ExecutionPhase == "awaiting_player_judgments"))
                    NameVictoriousRebelRealm(movement);
            }
            NameOverdueRebelRealms();
        }

        private void NameVictoriousRebelRealm(ReignRebellionMovementRecord movement)
        {
            if (ReignRebelRealmNaming.IsRebelVictory(movement.WinningSide, movement.Resolution)
                && !string.IsNullOrWhiteSpace(movement.LeaderHeroStringId)
                && movement.WinningLeaderHeroStringId == movement.LeaderHeroStringId)
                TryNameRebelRealm(movement, victory: true);
        }

        private void TryNameRebelRealm(ReignRebellionMovementRecord movement, bool victory)
        {
            string rebelId = movement.RebelKingdomStringId;
            if (string.IsNullOrWhiteSpace(movement.MovementId) || string.IsNullOrWhiteSpace(movement.ParentKingdomStringId)
                || string.IsNullOrWhiteSpace(rebelId) || Same(rebelId, movement.ParentKingdomStringId)
                || !rebelId.StartsWith("reign_rebels_" + SafeId(movement.ParentKingdomStringId), StringComparison.Ordinal)
                || _movements.Count(row => row != null && (Same(row.RebelKingdomStringId, rebelId)
                    || Same(row.MovementId, movement.MovementId))) != 1
                || HasRecognitionAttempt(movement)) return;

            var snapshot = ParseObject(movement.ExecutionSnapshotJson);
            if (ReadString(snapshot, "movementId") != movement.MovementId
                || ReadString(snapshot, "parentKingdomId") != movement.ParentKingdomStringId
                || ReadString(snapshot, "rules") != "relationship_weekly_leadership_victory") return;

            Kingdom parent = FindKingdom(movement.ParentKingdomStringId);
            Kingdom rebels = FindKingdom(rebelId);
            if (rebels == null) return;

            // Native peace temporarily breaks the stance, but ReconcileCivilWar restores
            // the same unresolved movement. A real resolution closes the movement and
            // any later outbreak receives its own ID, snapshot and clock.
            if (!victory && (ObserveCivilWar(rebels, parent) != true
                || ReignRulerCampaignBehavior.HoldsCivilWar(movement.MovementId)
                || rebels.Leader?.IsAlive != true || rebels.Leader.StringId != movement.LeaderHeroStringId
                || parent.Leader?.IsAlive != true || parent.Leader.StringId != movement.OriginalRulerHeroStringId))
                return;

            // Reunification keeps the original native Crown and disposes of the temporary object.
            // The verified claimant and the canonical Crown name are required before naming that survivor.
            bool reunified = victory && rebels.IsEliminated && rebels.Clans.Count == 0
                && (movement.Resolution == "reunification" || movement.Resolution == "rebel_victory")
                && parent?.RulingClan?.StringId == movement.LeaderClanStringId
                && ReignRebelRealmNaming.IsOriginalCrown(parent.StringId, parent.Name?.GetID(),
                    parent.InformalName?.GetID(), parent.FormalName?.GetID());
            Kingdom survivor = reunified ? parent : rebels;
            if (survivor.IsEliminated || survivor.RulingClan?.IsEliminated != false
                || survivor.RulingClan.Kingdom != survivor || survivor.Leader?.IsAlive != true) return;

            string previous = ReadString(snapshot, RealmNamingKey);
            bool usingPreviousName = ReignRebelRealmNaming.CanTransfer(previous, rebelId, reunified,
                ReadString(snapshot, "automaticRealmName"), rebels.Name?.Value, rebels.InformalName?.Value, rebels.FormalName?.Value);
            if (!usingPreviousName && (snapshot.Property(RealmNamingKey) != null
                || !HasOutbreakRealmName(snapshot, rebels, parent))) return;

            TextObject name = usingPreviousName ? rebels.Name.CopyTextObject()
                : ChooseRebelRealmName(survivor, rebels, FindClan(movement.LeaderClanStringId));
            if (name == null) return;
            if (usingPreviousName && !ReignRebelRealmNaming.IsAvailable(OccupiedKingdomNames(survivor, rebels),
                name.Value, name.ToString())) return;

            survivor.ChangeKingdomName(name, name.CopyTextObject(), name.CopyTextObject());
            snapshot[RealmNamingKey] = survivor.StringId;
            snapshot["automaticRealmName"] = name.Value;
            movement.ExecutionSnapshotJson = snapshot.ToString(Formatting.None);
        }

        private static bool HasOutbreakRealmName(JObject snapshot, Kingdom rebels, Kingdom parent)
        {
            if (snapshot["outbreakRealmNames"] is JObject original)
                return ReignRebelRealmNaming.MatchesNames(rebels.Name?.Value, rebels.InformalName?.Value,
                    rebels.FormalName?.Value, ReadString(original, "full"), ReadString(original, "informal"),
                    ReadString(original, "formal"));

            // The legacy short name was saved as flattened text in the language used at outbreak.
            // A different language or an earlier custom name can leave no reliable ownership proof.
            return parent != null && rebels.Name?.Value == ReignRebelRealmNaming.OutbreakName
                && ReignRebelRealmNaming.MatchesNames(rebels.Name.Value, rebels.InformalName?.Value,
                    rebels.FormalName?.Value, ReignRebelRealmNaming.OutbreakName, rebels.Name.ToString(),
                    string.IsNullOrEmpty(parent.FormalName?.Value) ? ReignRebelRealmNaming.OutbreakName : parent.FormalName.Value);
        }

        private static HashSet<string> OccupiedKingdomNames(Kingdom survivor, Kingdom retiring = null)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kingdom in Kingdom.All.Where(realm => realm != null && realm != survivor && realm != retiring))
            {
                foreach (TextObject name in new[] { kingdom.Name, kingdom.InformalName, kingdom.FormalName })
                {
                    if (string.IsNullOrWhiteSpace(name?.Value)) continue;
                    names.Add(name.Value.Trim());
                    names.Add(name.ToString().Trim());
                }
            }
            return names;
        }

        private static TextObject ChooseRebelRealmName(Kingdom survivor, Kingdom rebels, Clan founder)
        {
            var occupied = OccupiedKingdomNames(survivor, survivor == rebels ? null : rebels);
            foreach (string candidate in ReignRebelRealmNaming.CultureNames(rebels.Culture?.StringId, survivor.StringId))
            {
                var name = new TextObject(candidate);
                if (ReignRebelRealmNaming.IsAvailable(occupied, name.Value, name.ToString())) return name;
            }

            TextObject seat = rebels.InitialHomeSettlement?.Name;
            TextObject fallback = !string.IsNullOrWhiteSpace(founder?.Name?.Value)
                ? new TextObject("{=ReignRebelClanRealm}Realm of {CLAN}").SetTextVariable("CLAN", founder.Name)
                : new TextObject("{=ReignRebelSeatRealm}Realm of {SEAT}").SetTextVariable("SEAT", seat ?? rebels.Culture?.Name ?? rebels.Name);
            string display = fallback.ToString().Trim();
            if (display.Length == 0) return null;
            if (ReignRebelRealmNaming.IsAvailable(occupied, fallback.Value, display)) return fallback;

            // Treat translated output as the identity for parameterized fallbacks.
            // If a translation collapses numbered variants, leave the verified source name in place.
            for (int number = 2; number <= occupied.Count + 2; number++)
            {
                var numbered = new TextObject("{=ReignRebelRealmNumber}{REALM} ({NUMBER})")
                    .SetTextVariable("REALM", fallback).SetTextVariable("NUMBER", number);
                string rendered = numbered.ToString().Trim();
                if (ReignRebelRealmNaming.IsAvailable(occupied, numbered.Value, rendered)) return numbered;
            }
            return null;
        }
    }
}
