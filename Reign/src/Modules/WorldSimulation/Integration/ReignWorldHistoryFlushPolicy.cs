using System;
using System.Collections.Generic;

namespace Reign.Client.WorldSimulation.Integration
{
    // Main-thread only. A retry keeps the same draft facts. A different native
    // load starts a new scope, independent of the durable transport outbox.
    internal sealed class TimelineOpening<T>
    {
        private readonly Queue<T> _drafts = new Queue<T>();
        internal bool Ready { get; private set; }

        internal void BeginLoad()
        {
            Ready = false;
            _drafts.Clear();
        }

        internal bool ShouldCapture(bool retainUntilReady) => Ready || retainUntilReady;

        internal bool DeferWhileOpening(T draft)
        {
            if (Ready) return false;
            _drafts.Enqueue(draft);
            return true;
        }

        internal void Complete(Action<T> publish)
        {
            while (_drafts.Count != 0)
            {
                publish(_drafts.Peek());
                _drafts.Dequeue();
            }
            Ready = true;
        }
    }

    internal static class ReignWorldHistoryFlushPolicy
    {
        internal const int NormalUploadBatchSize = 1000;
        internal const int UrgentUploadBatchSize = 5000;
        internal const int NormalMinimumBatchSize = 128;
        internal const int NormalMaximumCoalesceDelayMs = 2000;
        internal const int NormalCoalescePollDelayMs = 100;

        internal static TimeSpan CriticalSaveBoundaryBudget =>
            TimeSpan.FromSeconds(30);

        internal static int UploadBatchSize(bool urgent)
        {
            return urgent ? UrgentUploadBatchSize : NormalUploadBatchSize;
        }

        internal static bool ShouldCoalesceNormalUpload(
            bool urgent, int stagedCount, long elapsedMilliseconds)
        {
            return !urgent
                && stagedCount > 0
                && stagedCount < NormalMinimumBatchSize
                && elapsedMilliseconds < NormalMaximumCoalesceDelayMs;
        }

        internal static bool IsSequenceWithinBoundary(
            long? sequence,
            long maximumSequence)
        {
            // An event without a sequence cannot be proven to fall after the
            // save boundary, so retain the conservative behavior and wait for it.
            return !sequence.HasValue || sequence.Value <= maximumSequence;
        }

        internal static bool ShouldPersistEvent(string eventType)
        {
            return !string.Equals(
                eventType,
                "unattributed_state_change",
                StringComparison.OrdinalIgnoreCase);
        }

        internal static bool ShouldKickWorker(
            bool memoryPending,
            bool diskPending,
            bool workerRunning)
        {
            return (memoryPending || diskPending) && !workerRunning;
        }
    }
}
