using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Reign.Client.WorldSimulation.Campaign
{
    // Objects in the native MapEventManager are serialized by Bannerlord. Bind a receipt to
    // that exact reference at capture and to the restored reference when loading the save.
    internal sealed class ReignBattleReceipts<T> where T : class
    {
        private const string Started = "started:";
        private const string Suppressed = "unbound";

        internal sealed class Entry
        {
            internal readonly string Id;
            internal bool HistoryStarted;
            internal bool HistoryCompleted;
            internal bool CommandsCompleted;

            internal Entry(string id) => Id = id;
        }

        private ConditionalWeakTable<T, Entry> _known = new ConditionalWeakTable<T, Entry>();

        internal Entry For(T battle) =>
            _known.GetValue(battle, _ => new Entry(Guid.NewGuid().ToString("N")));

        internal IEnumerable<KeyValuePair<string, T>> Active(IEnumerable<T> nativeEvents)
        {
            foreach (T battle in nativeEvents)
                if (battle != null && _known.TryGetValue(battle, out var entry) && !entry.HistoryCompleted)
                {
                    string value = entry.Id.Length == 0 ? Suppressed : (entry.HistoryStarted ? Started : "") + entry.Id;
                    yield return new KeyValuePair<string, T>(value, battle);
                }
        }

        internal bool Restore(IList<T> events, IList<string> ids)
        {
            _known = new ConditionalWeakTable<T, Entry>();
            if (events.Count != ids.Count) return Suppress(events);
            var unique = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < events.Count; i++)
            {
                T battle = events[i];
                string value = ids[i] ?? "";
                bool started = value.StartsWith(Started, StringComparison.Ordinal);
                string id = started ? value.Substring(Started.Length) : value;
                if (battle == null || _known.TryGetValue(battle, out _)
                    || (value != Suppressed && (!Guid.TryParseExact(id, "N", out var receipt)
                        || receipt == Guid.Empty || receipt.ToString("N") != id || !unique.Add(id))))
                    return Suppress(events);
                _known.Add(battle, new Entry(value == Suppressed ? "" : id) { HistoryStarted = started });
            }
            return true;
        }

        private bool Suppress(IList<T> events)
        {
            // An ambiguous saved binding cannot be used to assign fresh outcome numbers.
            _known = new ConditionalWeakTable<T, Entry>();
            foreach (T battle in events)
                if (battle != null) _known.GetValue(battle, _ => new Entry(string.Empty));
            return false;
        }
    }
}
