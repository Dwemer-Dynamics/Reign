using System;

namespace Reign.Client.Reputation.Campaign
{
    internal sealed class ReignSiegeOutcomeReceipt
    {
        public double? ClosedAtDay { get; set; }
        public bool Recorded { get; set; }

        // Bannerlord can close the camp before transferring the settlement and reporting the assault.
        internal void Close(double day)
        {
            if (!ClosedAtDay.HasValue) ClosedAtDay = day;
        }

        internal bool Expired(double day) => ClosedAtDay.HasValue && ClosedAtDay.Value < day;

        internal void Complete(double day, bool attackersWon, Action<bool> record)
        {
            if (Recorded || (ClosedAtDay.HasValue && ClosedAtDay.Value != day)) return;
            record(attackersWon);
            Recorded = true;
            Close(day);
        }
    }
}
