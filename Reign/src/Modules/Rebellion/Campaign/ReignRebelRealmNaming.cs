using System;
using System.Collections.Generic;

namespace Reign.Client.Rebellion.Campaign
{
    internal static class ReignRebelRealmNaming
    {
        internal const string OutbreakName = "{=ReignRebelRealm}{CLAN} Rebellion";

        private static readonly Dictionary<string, string[]> NamesByCulture = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["aserai"] = new[]
            {
                "{=ReignRebelAserai1}Sultanate of Al-Sahra",
                "{=ReignRebelAserai2}Emirate of Qasrayn",
                "{=ReignRebelAserai3}Sultanate of Dar al-Rimal",
                "{=ReignRebelAserai4}Emirate of Wadi Safir",
                "{=ReignRebelAserai5}Sultanate of Al-Manara",
            },
            ["battania"] = new[]
            {
                "{=ReignRebelBattania1}Kingdom of Dun Caer",
                "{=ReignRebelBattania2}High Kingdom of Tir Glas",
                "{=ReignRebelBattania3}Kingdom of Ard Fenn",
                "{=ReignRebelBattania4}Kingdom of Bryn Coed",
                "{=ReignRebelBattania5}High Kingdom of Dun Arawn",
            },
            ["empire"] = new[]
            {
                "{=ReignRebelEmpire1}Aurelian Empire",
                "{=ReignRebelEmpire2}Thalassian Empire",
                "{=ReignRebelEmpire3}Eirenic Empire",
                "{=ReignRebelEmpire4}Calradic Commonwealth",
                "{=ReignRebelEmpire5}Vesperian Empire",
            },
            ["khuzait"] = new[]
            {
                "{=ReignRebelKhuzait1}Altan Khanate",
                "{=ReignRebelKhuzait2}Kok Ordu",
                "{=ReignRebelKhuzait3}Khanate of the White Standard",
                "{=ReignRebelKhuzait4}Khanate of the Iron Bow",
                "{=ReignRebelKhuzait5}Khanate of the Dawn Banner",
            },
            ["nord"] = new[]
            {
                "{=ReignRebelNord1}Kingdom of Skjoldheim",
                "{=ReignRebelNord2}Kingdom of Hrafnvik",
                "{=ReignRebelNord3}Jarldom of Isfjord",
                "{=ReignRebelNord4}Kingdom of Valdsund",
                "{=ReignRebelNord5}Kingdom of Stormvik",
            },
            ["sturgia"] = new[]
            {
                "{=ReignRebelSturgia1}Principality of Severogard",
                "{=ReignRebelSturgia2}Grand Principality of Belogard",
                "{=ReignRebelSturgia3}Principality of Dubrova",
                "{=ReignRebelSturgia4}Principality of Veznograd",
                "{=ReignRebelSturgia5}Grand Principality of Volnogard",
            },
            ["vlandia"] = new[]
            {
                "{=ReignRebelVlandia1}Kingdom of Valdore",
                "{=ReignRebelVlandia2}Kingdom of Ardelonne",
                "{=ReignRebelVlandia3}Grand Duchy of Montferrand",
                "{=ReignRebelVlandia4}Kingdom of Bellegarde",
                "{=ReignRebelVlandia5}Principality of Clairmont",
            },
        };

        internal static bool PassedDayThirty(float createdDay, float outbreakDay, float day)
            => createdDay >= 0f && outbreakDay >= createdDay && !float.IsInfinity(day)
                && (double)day - outbreakDay > 30d;

        internal static bool IsRebelVictory(string side, string outcome)
            => side == "rebel" && (outcome == "rebel_victory" || outcome == "reunification"
                || outcome == "recognized_independence" || outcome == "independence_execution");

        // Canonical base-game and NavalDLC text keys. Both custom names and earlier
        // Reign-selected Crown names are excluded, including on old saves.
        internal static bool IsOriginalCrown(string kingdomId, string full, string informal, string formal)
        {
            switch (kingdomId)
            {
                case "empire": return full == "NF627oiX" && informal == "nsDj8Qxl" && formal == "NF627oiX";
                case "empire_w": return full == "yG3YUySN" && informal == "ZEmH0MwL" && formal == "yG3YUySN";
                case "empire_s": return full == "frBQ9mbP" && informal == "GbnlN6na" && formal == "frBQ9mbP";
                case "sturgia": return full == "PjO7oY16" && informal == "C4qjBqLO" && formal == "iYCR3xuQ";
                case "aserai": return full == "aseraifaction" && informal == "aseraimembers" && formal == "UsbwPmYb";
                case "vlandia": return full == "FjwRsf1C" && informal == "8HMyTKF6" && formal == "lAWwcO6b";
                case "battania": return full == "0B27RrYJ" && informal == "bgjiFSHZ" && formal == "qaDIU0XC";
                case "khuzait": return full == "sZLd6VHi" && informal == "vJOWy1QF" && formal == "bF7HmNGQ";
                case "nord": return full == "sYFaoW7G" && informal == "bpYLTRTL" && formal == "hvcyO1P4";
                default: return false;
            }
        }

        internal static bool CanTransfer(string assignedKingdomId, string rebelKingdomId, bool reunified,
            string assignedName, string full, string informal, string formal)
            => reunified && assignedKingdomId == rebelKingdomId
                && MatchesNames(full, informal, formal, assignedName, assignedName, assignedName);

        internal static bool MatchesNames(string full, string informal, string formal,
            string originalFull, string originalInformal, string originalFormal)
            => !string.IsNullOrWhiteSpace(full) && !string.IsNullOrWhiteSpace(informal) && formal != null
                && full == originalFull && informal == originalInformal && formal == originalFormal;

        internal static IEnumerable<string> CultureNames(string cultureId, string kingdomId)
        {
            if (!NamesByCulture.TryGetValue(cultureId ?? string.Empty, out var names))
                yield break;

            // A stable rotation spreads concurrent rebellions across the pool and survives reloads.
            uint hash = 2166136261;
            foreach (char character in kingdomId)
                hash = unchecked((hash ^ character) * 16777619u);

            int start = (int)(hash % (uint)names.Length);
            for (int index = 0; index < names.Length; index++)
                yield return names[(start + index) % names.Length];
        }

        internal static bool IsAvailable(ISet<string> occupied, string rawName, string displayName)
            => !string.IsNullOrWhiteSpace(displayName) && !occupied.Contains(displayName.Trim())
                && (rawName.IndexOf('{', 1) >= 0
                    || !occupied.Contains(rawName.Trim()));
    }
}
