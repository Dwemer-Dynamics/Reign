using System;
using System.Collections.Generic;

namespace Reign.Client.WorldSimulation.Economy
{
    internal sealed class ReignFrontierRaidState
    {
        public Dictionary<string, ReignFrontierSiegeDenial> Denials = new Dictionary<string, ReignFrontierSiegeDenial>(StringComparer.Ordinal);
        public Dictionary<string, ReignFrontierRaidOrder> Orders = new Dictionary<string, ReignFrontierRaidOrder>(StringComparer.Ordinal);
        public Dictionary<string, double> LastDamageDays = new Dictionary<string, double>(StringComparer.Ordinal);
        public Dictionary<string, double> LastDispatchDays = new Dictionary<string, double>(StringComparer.Ordinal);
        public Dictionary<string, double> LastPartyDispatchDays = new Dictionary<string, double>(StringComparer.Ordinal);
        public Dictionary<string, ReignFrontierRaidTally> Tallies = new Dictionary<string, ReignFrontierRaidTally>(StringComparer.Ordinal);
        public Dictionary<string, long> Reasons = new Dictionary<string, long>(StringComparer.Ordinal);
        public long OrdersReleased;

        internal void Normalize()
        {
            Denials ??= new Dictionary<string, ReignFrontierSiegeDenial>(StringComparer.Ordinal);
            Orders ??= new Dictionary<string, ReignFrontierRaidOrder>(StringComparer.Ordinal);
            LastDamageDays ??= new Dictionary<string, double>(StringComparer.Ordinal);
            LastDispatchDays ??= new Dictionary<string, double>(StringComparer.Ordinal);
            LastPartyDispatchDays ??= new Dictionary<string, double>(StringComparer.Ordinal);
            Tallies ??= new Dictionary<string, ReignFrontierRaidTally>(StringComparer.Ordinal);
            Reasons ??= new Dictionary<string, long>(StringComparer.Ordinal);
        }

        internal void Count(string reason)
        {
            Reasons.TryGetValue(reason, out long count);
            Reasons[reason] = count + 1;
        }

        internal ReignFrontierRaidTally ForFront(string front)
        {
            if (!Tallies.TryGetValue(front, out var tally) || tally == null)
            {
                tally = new ReignFrontierRaidTally();
                Tallies[front] = tally;
            }
            return tally;
        }
    }

    internal sealed class ReignFrontierSiegeDenial
    {
        public string Target, Enemy, Reason;
        public double Day;
    }

    internal sealed class ReignFrontierRaidOrder
    {
        public string Target, Front;
        public double ExpiresDay;
    }

    internal sealed class ReignFrontierRaidTally
    {
        public long Selected;
        public long Dispatched;
        public long Started;
        public long CompletedLooting;
        public long Interrupted;
        public long PartialDamage;
    }
}
