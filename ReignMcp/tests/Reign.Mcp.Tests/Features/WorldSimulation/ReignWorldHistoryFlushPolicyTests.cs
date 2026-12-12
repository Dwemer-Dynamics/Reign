using Reign.Client.WorldSimulation.Integration;

namespace Reign.Mcp.Tests;

public sealed class ReignWorldHistoryFlushPolicyTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Reconstruction_and_inflight_callbacks_leave_the_saved_head_intact(int noise)
    {
        var opening = new TimelineOpening<string>();
        var cursor = (Sequence: 100L, Head: "saved");
        var delivered = new List<string>();
        void Publish(string fact)
        {
            cursor = (cursor.Sequence + 1, fact);
            delivered.Add(fact);
        }
        void Emit(string fact, bool retain)
        {
            if (opening.ShouldCapture(retain) && !opening.DeferWhileOpening(fact)) Publish(fact);
        }

        opening.BeginLoad();
        for (int i = 0; i < noise; ++i) Emit("reconstruction", false);
        var request = cursor;
        Emit("first social outcome", true);
        Assert.Equal((100L, "saved"), request);
        Assert.Equal(request, cursor);
        Assert.False(opening.Ready);
        Assert.Empty(delivered);

        // A rejected attempt does not complete the opening. A retry sees the
        // same proof, even if another outcome arrives while awaiting its reply.
        var retry = cursor;
        Emit("second social outcome", true);
        Assert.Equal(request, retry);
        Assert.Equal(request, cursor);
        opening.Complete(Publish);
        opening.Complete(Publish);
        Assert.Equal((102L, "second social outcome"), cursor);
        Assert.Equal(new[] { "first social outcome", "second social outcome" }, delivered);
        Emit("gameplay", false);
        Assert.Equal((103L, "gameplay"), cursor);
    }

    [Fact]
    public void Reload_discards_only_previous_opening_drafts()
    {
        var opening = new TimelineOpening<string>();
        var delivered = new List<string> { "existing outbox" };
        opening.Complete(delivered.Add);
        opening.BeginLoad();
        Assert.True(opening.DeferWhileOpening("abandoned load"));
        opening.BeginLoad();
        Assert.False(opening.Ready);
        Assert.True(opening.DeferWhileOpening("restored outcome"));
        opening.Complete(delivered.Add);
        Assert.Equal(new[] { "existing outbox", "restored outcome" }, delivered);
    }

    [Fact]
    public void Native_open_fails_closed_before_drain_and_allocates_only_after_admission()
    {
        string code = File.ReadAllText(TestSourceLocator.Unique(Path.Combine(TestOptions.FindWorkspace(), "Reign"),
            "ReignWorldHistoryCampaignBehavior.cs", "/src/Modules/WorldSimulation/Campaign/"));
        int position = 0;
        void Next(string marker)
        {
            int found = code.IndexOf(marker, position, StringComparison.Ordinal);
            Assert.True(found >= 0, marker);
            position = found + marker.Length;
        }
        Next("_opening.BeginLoad()");
        Next("Sequence: _sequence, Head: _headEventId");
        Next("request.Timeline, request.Sequence, request.Head");
        Next("if (response?.Value<bool?>(\"ok\") != true)");
        Next("throw new InvalidOperationException");
        Next("_sequence != request.Sequence || _headEventId != request.Head");
        Next("throw new InvalidOperationException");
        Next("_timelineId = opened;");
        Next("ReignWorldHistoryTransport.Initialize(");
        Next("_opening.Complete(");
        Next("CaptureSharedPartyContact();");
        Next("_opening.ShouldCapture(");
        Next("if (IsDuplicateHighFrequencyEvent(");
        Next("if (_opening.DeferWhileOpening(evt)) return;");
        Next("PublishEvent(evt,");
        Next("++_sequence");
        Next("ReignWorldHistoryTransport.Enqueue(evt)");
    }

    [Fact]
    public void Unattributed_reconciliation_noise_never_enters_the_durable_outbox()
    {
        Assert.False(
            ReignWorldHistoryFlushPolicy.ShouldPersistEvent(
                "unattributed_state_change"));
        Assert.True(
            ReignWorldHistoryFlushPolicy.ShouldPersistEvent(
                "settlement_owner_changed"));
    }

    [Fact]
    public void Critical_save_boundary_has_time_to_finish_normal_local_uploads()
    {
        Assert.Equal(
            TimeSpan.FromSeconds(30),
            ReignWorldHistoryFlushPolicy.CriticalSaveBoundaryBudget);
    }

    [Fact]
    public void Save_boundary_waits_only_for_events_captured_by_that_save()
    {
        Assert.True(
            ReignWorldHistoryFlushPolicy.IsSequenceWithinBoundary(42, 42));
        Assert.True(
            ReignWorldHistoryFlushPolicy.IsSequenceWithinBoundary(41, 42));
        Assert.False(
            ReignWorldHistoryFlushPolicy.IsSequenceWithinBoundary(43, 42));
        Assert.True(
            ReignWorldHistoryFlushPolicy.IsSequenceWithinBoundary(null, 42));
    }

    [Fact]
    public void Critical_save_flush_uses_a_larger_bounded_upload_batch()
    {
        Assert.Equal(1000,
            ReignWorldHistoryFlushPolicy.UploadBatchSize(urgent: false));
        Assert.Equal(5000,
            ReignWorldHistoryFlushPolicy.UploadBatchSize(urgent: true));
    }

    [Fact]
    public void Normal_uploads_coalesce_microbatches_but_urgent_flushes_do_not_wait()
    {
        Assert.True(ReignWorldHistoryFlushPolicy
            .ShouldCoalesceNormalUpload(false, 1, 0));
        Assert.True(ReignWorldHistoryFlushPolicy
            .ShouldCoalesceNormalUpload(false, 127, 1999));
        Assert.False(ReignWorldHistoryFlushPolicy
            .ShouldCoalesceNormalUpload(false, 128, 0));
        Assert.False(ReignWorldHistoryFlushPolicy
            .ShouldCoalesceNormalUpload(false, 1, 2000));
        Assert.False(ReignWorldHistoryFlushPolicy
            .ShouldCoalesceNormalUpload(true, 1, 0));
    }

    [Fact]
    public void Transport_stages_the_configured_upload_batch_instead_of_the_legacy_hundred_event_cap()
    {
        var workspace = TestOptions.FindWorkspace();
        var source = File.ReadAllText(TestSourceLocator.Unique(
            Path.Combine(workspace, "Reign"),
            "ReignWorldHistoryClient.cs",
            "/src/Modules/WorldSimulation/"));

        Assert.Contains("PersistPendingPrefix(path, uploadBatchSize, epoch)", source,
            StringComparison.Ordinal);
        Assert.Contains("PersistPendingPrefix(path, uploadBatchSize - stagedCount, epoch)", source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("PersistPendingPrefix(path, 100,", source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_outboxes_do_not_restart_a_worker_while_waiting_for_it_to_stop()
    {
        Assert.False(
            ReignWorldHistoryFlushPolicy.ShouldKickWorker(
                memoryPending: false,
                diskPending: false,
                workerRunning: false));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Pending_work_starts_a_worker_only_when_one_is_not_already_running(
        bool memoryPending,
        bool diskPending)
    {
        Assert.True(
            ReignWorldHistoryFlushPolicy.ShouldKickWorker(
                memoryPending,
                diskPending,
                workerRunning: false));
        Assert.False(
            ReignWorldHistoryFlushPolicy.ShouldKickWorker(
                memoryPending,
                diskPending,
                workerRunning: true));
    }
}
