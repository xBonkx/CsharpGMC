using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlWriteFeedChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlWriteFeedCursor Capture()
        {
            using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
            var value = SqlWriteNotificationFeed.CaptureCursor(conn, tx); tx.Commit(); return value;
        }
        SqlWriteFeedPage Poll(SqlWriteFeedCursor cursor, int size = 64, bool reconnect = false)
        {
            // Keep the original connection open so a resumed cursor is tested
            // against another SQL session, not only an in-memory round trip.
            using var replacement = reconnect ? new SqlConnection(cs) : null;
            replacement?.Open();
            var readerConnection = replacement ?? conn;
            using var tx = readerConnection.BeginTransaction(IsolationLevel.Snapshot);
            var value = SqlWriteNotificationFeed.Read(readerConnection, tx, cursor, size); tx.Commit(); return value;
        }
        SqlWriteIntent Save(long target, string value)
        {
            var original = SqlNoteWriteBaseline.ReadOriginal(cs, document, target);
            var intent = original.CreateIntent(Guid.NewGuid(), session, value);
            if (SqlWriteExecutor.Execute(cs, intent, new SqlNoteWriteAdapter(original)).State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Feed setup note failed.");
            return intent;
        }
        var initial = Capture();
        var slowOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, document, row + 130);
        var slowIntent = slowOriginal.CreateIntent(Guid.NewGuid(), session, "late feed commit");
        SqlWriteFeedCursor afterFast;
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var slow = Task.Run(() => SqlWriteExecutor.Execute(cs, slowIntent,
                new SqlWriteAdmissionChecks.HeldProbeAdapter(new SqlNoteWriteAdapter(slowOriginal), entered, release)));
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Feed slow operation did not start.");
                var fast = Save(row + 131, "fast feed commit");
                var first = Poll(initial);
                if (first.RequiresResync || first.MoreInWindow || first.Notifications.Count != 1 || first.Notifications[0].OperationId != fast.OperationId)
                    throw new Exception("Feed included uncommitted operation or lost committed peer.");
                afterFast = first.Cursor;
            }
            finally { release.Set(); if (!slow.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Feed slow operation did not finish."); }
            if (slow.Result.State != SqlWriteExecutionState.ConfirmedApplied) throw new Exception("Feed slow writer failed.");
        }
        var late = Poll(afterFast);
        if (late.RequiresResync || late.Notifications.Count != 1 || late.Notifications[0].OperationId != slowIntent.OperationId ||
            late.Notifications[0].Targets.Single() != slowIntent.Changes[0].Target)
            throw new Exception("Real journal feed skipped late COMMIT.");
        Pass("journal_feed_reports_real_late_commit_without_global_revision_or_insert_order_cursor");
        var stable = Poll(late.Cursor);
        if (stable.RequiresResync || stable.Notifications.Count != 0 || stable.Cursor.Version != late.Cursor.Version)
            throw new Exception("Unchanged feed cursor did not remain stable.");
        Pass("journal_feed_repeat_empty_poll_stays_at_confirmed_commit_watermark");

        var beforeFailed = Capture();
        var failureOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, document, row + 132);
        var failed = new SqlWriteIntent(Guid.NewGuid(), session, "note_probe",
            [new(new(SqlWriteEntity.Position, row + 132, "note"), failureOriginal.OriginalNote, SqlWriteValue.From("rolled back feed"))], protocolEpoch: epoch);
        if (SqlWriteExecutor.Execute(cs, failed, new SqlWriteAdmissionChecks.NoteProbeAdapter(document) { FailAfterUpdate = true }).State != SqlWriteExecutionState.Rejected ||
            SqlWriteExecutor.Reconcile(cs, failed).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Feed rollback/fence setup failed.");
        var noDataEvent = Poll(beforeFailed, 1);
        if (noDataEvent.RequiresResync || noDataEvent.Notifications.Count != 0 || noDataEvent.MoreInWindow)
            throw new Exception("Rollback or terminal fence published a data invalidation.");
        Pass("journal_feed_rollback_and_terminal_fence_do_not_publish_data_changes");

        var pageStart = Capture();
        var together = RecordTogether();
        SqlWriteFeedPage Complete(int limit)
        {
            using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
            var result = SqlWriteNotificationFeed.ReadCompleteWindow(conn, tx, pageStart, limit);
            tx.Commit();
            return result;
        }
        var tooSmall = Complete(2);
        if (!tooSmall.RequiresResync || tooSmall.MoreInWindow || tooSmall.Notifications.Count != 0 ||
            !ReferenceEquals(tooSmall.Cursor, pageStart))
            throw new Exception("Incomplete aggregate window leaked a partial cursor or notifications.");
        var complete = Complete(3);
        if (complete.RequiresResync || complete.MoreInWindow || complete.Cursor.IsPartial ||
            complete.Notifications.Count != 3 ||
            !complete.Notifications.Select(e => e.OperationId).ToHashSet().SetEquals(together))
            throw new Exception("Complete journal window lost same-commit evidence.");
        Pass("journal_complete_window_refuses_partial_then_collects_all_same_commit_operations");
        var page1 = Poll(pageStart, 1);
        var repeat = Poll(pageStart, 1);
        if (page1.RequiresResync || !page1.MoreInWindow || page1.Cursor.Version != pageStart.Version ||
            !page1.Cursor.IsPartial || page1.Notifications.Count != 1 || repeat.Notifications.Single().OperationId != page1.Notifications[0].OperationId)
            throw new Exception("Partial commit page advanced a completed watermark or replay changed identity.");
        var later = Save(row + 150, "after frozen feed window");
        var seen = new List<SqlWriteNotification>(page1.Notifications);
        // Persist the partial cursor with the already-applied view. Resume
        // in another SQL session without changing the same-commit tie-break.
        var cursor = SqlWriteFeedCheckpointCodec.Decode(SqlWriteFeedCheckpointCodec.Encode(page1.Cursor));
        for (var index = 0; index < 3 && cursor.IsPartial; index++)
        {
            var page = Poll(cursor, 1, reconnect: true);
            if (page.RequiresResync) throw new Exception("Valid partial commit page requested resync.");
            seen.AddRange(page.Notifications); cursor = page.Cursor;
        }
        if (cursor.IsPartial || seen.Count != 3 || seen.Select(e => e.CommitVersion).Distinct().Count() != 1 ||
            !seen.Select(e => e.OperationId).ToHashSet().SetEquals(together))
            throw new Exception("Same-commit pagination skipped/duplicated evidence or leaked a newer window.");
        var nextWindow = Poll(cursor, reconnect: true);
        if (nextWindow.RequiresResync || nextWindow.Notifications.Single().OperationId != later.OperationId)
            throw new Exception("New commit after frozen page window was lost.");
        Pass("journal_feed_pages_same_commit_by_operation_and_keeps_later_window_without_loss");

        var displayedOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, document, row + 160);
        SqlWriteFeedCursor bootstrap;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            bootstrap = SqlWriteNotificationFeed.CaptureCursor(conn, snapshot);
            Save(row + 160, "after bootstrap cursor");
            var shown = SqlNoteWriteBaseline.ReadOriginals(conn, snapshot, [((long)document, row + 160)]).Single();
            if (!shown.OriginalNote.Equals(displayedOriginal.OriginalNote)) throw new Exception("Bootstrap originals escaped their cursor Snapshot.");
            snapshot.Commit();
        }
        if (Poll(bootstrap).Notifications.Count != 1) throw new Exception("Bootstrap gap lost a committed edit.");
        Pass("journal_feed_bootstrap_cursor_and_displayed_originals_share_one_snapshot_without_gap");

        // A note-only projection reads just its changed rows, not the whole estimate.
        // Capture the initial cursor and exact visible originals in the same Snapshot.
        SqlWriteFeedCursor viewCursor;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            viewCursor = SqlWriteNotificationFeed.CaptureCursor(conn, snapshot);
            var viewOriginals = SqlNoteWriteBaseline.ReadOriginals(conn, snapshot,
                [((long)document, row + 161), ((long)document, row + 160)]);
            if (viewOriginals[0].PositionId != row + 161 || viewOriginals[1].PositionId != row + 160)
                throw new Exception("Set-based original read lost requested order.");
            snapshot.Commit();
        }
        var gate = new SqlNoteFeedPublicationGate(new(document, [row + 160, row + 161]), viewCursor);
        SqlNoteFeedRefreshResult Refresh(SqlNoteFeedReadTicket ticket)
        {
            using var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot);
            var result = SqlNoteFeedReadback.Read(conn, snapshot, ticket);
            snapshot.Commit();
            return result;
        }

        Save(row + 160, "scoped note first");
        Save(row + 160, "scoped note latest");
        Save(row + 150, "outside note projection");
        var firstTicket = gate.TryBegin() ?? throw new Exception("Missing refresh ticket.");
        var refresh = Refresh(firstTicket);
        if (refresh.State != SqlNoteFeedRefreshState.Ready || !gate.CanPublish(refresh) ||
            refresh.Originals.Count != 1 || refresh.Originals[0].PositionId != row + 160 ||
            !refresh.Originals[0].OriginalNote.Equals(SqlWriteValue.From("scoped note latest")))
            throw new Exception("Scoped refresh read an unrelated row or missed the latest value.");
        // The fixture's in-memory publication is complete; no actual WPF editor is exercised here.
        if (!gate.ConfirmPublished(refresh) || gate.ConfirmPublished(refresh))
            throw new Exception("Refresh watermark was not accepted exactly once.");
        Pass("journal_feed_scoped_readback_deduplicates_visible_notes_and_preserves_input_order");

        gate.SetPending(row + 161, true);
        Save(row + 161, "foreign note during pending edit");
        Save(row + 160, "independent note during pending edit");
        var heldCursor = gate.Cursor;
        var deferred = Refresh(gate.TryBegin() ?? throw new Exception("Missing deferred refresh ticket."));
        if (deferred.State != SqlNoteFeedRefreshState.DeferredPendingInput || deferred.Originals.Count != 0 ||
            !gate.Reject(deferred) || !ReferenceEquals(gate.Cursor, heldCursor))
            throw new Exception("Pending note overlap advanced the cursor or published readback.");
        gate.SetPending(row + 161, false);
        var retired = Refresh(gate.TryBegin() ?? throw new Exception("Missing retry ticket."));
        gate.Retire();
        if (gate.ConfirmPublished(retired) || !ReferenceEquals(gate.Cursor, heldCursor))
            throw new Exception("Retired editor generation advanced the cursor.");
        if (gate.TryBegin() is not null) throw new Exception("Retired physical slot was reused early.");
        gate.Release(retired.Ticket);
        var retry = Refresh(gate.TryBegin() ?? throw new Exception("Missing current retry ticket."));
        if (retry.State != SqlNoteFeedRefreshState.Ready || retry.Originals.Count != 2 ||
            !retry.Originals.Select(o => o.PositionId).SequenceEqual(new[] { row + 160, row + 161 }) ||
            !gate.ConfirmPublished(retry))
            throw new Exception("Deferred notes were lost on retry.");
        gate.Close();
        Pass("journal_feed_scoped_readback_defers_pending_input_and_replays_after_generation_change");

        foreach (var invalid in new[]
        {
            new SqlWriteFeedCursor(Guid.NewGuid(), cursor.Version, cursor.TrackingStartVersion, cursor.JournalTableObjectId),
            new SqlWriteFeedCursor(epoch, cursor.Version, cursor.TrackingStartVersion + 1, cursor.JournalTableObjectId),
            new SqlWriteFeedCursor(epoch, cursor.Version, cursor.TrackingStartVersion, cursor.JournalTableObjectId == 1 ? 2 : 1),
            new SqlWriteFeedCursor(epoch, long.MaxValue, cursor.TrackingStartVersion, cursor.JournalTableObjectId),
            // A valid persisted partial key may still identify a frozen upper
            // watermark beyond the reconnected database's current version.
            new SqlWriteFeedCursor(epoch, cursor.Version, cursor.TrackingStartVersion,
                cursor.JournalTableObjectId, long.MaxValue, cursor.Version + 1, Guid.NewGuid())
        })
        {
            var refused = Poll(invalid, reconnect: true);
            if (!refused.RequiresResync || refused.MoreInWindow || refused.Notifications.Count != 0 ||
                !ReferenceEquals(refused.Cursor, invalid))
                throw new Exception("Invalid journal identity or watermark advanced on reconnect.");
        }
        // A complete-only aggregate refresh must not accept a checkpoint
        // from the middle of a previously published partial page.
        using (var partialTx = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var partialCheckpoint = SqlWriteFeedCheckpointCodec.Decode(SqlWriteFeedCheckpointCodec.Encode(page1.Cursor));
            var refused = SqlWriteNotificationFeed.ReadCompleteWindow(conn, partialTx, partialCheckpoint);
            if (!refused.RequiresResync || refused.Reason != "CompleteWindowRequiresCompletedCursor" ||
                refused.MoreInWindow || refused.Notifications.Count != 0 ||
                !ReferenceEquals(refused.Cursor, partialCheckpoint))
                throw new Exception("Complete-only refresh accepted an incomplete checkpoint.");
            partialTx.Commit();
        }
        using (var wrongTx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try { SqlWriteNotificationFeed.Read(conn, wrongTx, cursor); throw new Exception("Non-Snapshot feed accepted."); }
            catch (InvalidOperationException) { }
            wrongTx.Rollback();
        }
        Pass("journal_feed_rejects_invalid_generation_future_epoch_and_wrong_isolation_instead_of_silent_gap");
        // A cursor before its own tracking generation is now rejected by the
        // constructor. Exercise retention only if this actual Pilot has a
        // representable expired cursor; do not report an unexecuted expiry case.
        using (var expiryTx = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var current = SqlWriteNotificationFeed.CaptureCursor(conn, expiryTx, out var minimum,
                CancellationToken.None, requireCompleteGuardCoverage: false);
            if (minimum > current.TrackingStartVersion)
            {
                var expired = new SqlWriteFeedCursor(current.ProtocolEpoch, minimum - 1,
                    current.TrackingStartVersion, current.JournalTableObjectId);
                var refused = SqlWriteNotificationFeed.Read(conn, expiryTx, expired);
                if (!refused.RequiresResync || refused.Reason != "CursorExpired" ||
                    refused.MoreInWindow || refused.Notifications.Count != 0 ||
                    !ReferenceEquals(refused.Cursor, expired))
                    throw new Exception("Expired cursor advanced instead of requiring a bootstrap.");
                Pass("journal_feed_rejects_expired_cursor");
            }
            else Console.WriteLine("SKIP journal_feed_rejects_expired_cursor: no retained-generation expiry boundary");
            expiryTx.Commit();
        }

        foreach (var mutation in new[] { "UPDATE dbo.gmc_write_operations SET created_at=created_at WHERE operation_id=@id", "DELETE dbo.gmc_write_operations WHERE operation_id=@id" })
        {
            try
            {
                using var change = new SqlCommand(mutation, conn); change.Parameters.AddWithValue("@id", slowIntent.OperationId);
                change.ExecuteNonQuery(); throw new Exception("Immutable journal was changed.");
            }
            catch (SqlException ex) when (ex.Number == 51008) { }
        }
        Pass("journal_feed_immutable_evidence_guard_rejects_update_and_delete");
        string guard;
        using (var query = new SqlCommand("SELECT N'gmc_v2_guard_'+CONVERT(nvarchar(16),OBJECT_ID(N'dbo.gmc_write_operations'))", conn)) guard = (string)query.ExecuteScalar()!;
        using (var disable = new SqlCommand("DISABLE TRIGGER dbo.[" + guard + "] ON dbo.gmc_write_operations", conn)) disable.ExecuteNonQuery();
        try
        {
            if (!Poll(bootstrap).RequiresResync) throw new Exception("Feed ignored missing immutable evidence guard.");
        }
        finally { using var enable = new SqlCommand("ENABLE TRIGGER dbo.[" + guard + "] ON dbo.gmc_write_operations", conn); enable.ExecuteNonQuery(); }
        Pass("journal_feed_unavailable_journal_guard_requires_reinitialization");
        // Synthetic corrupt terminal row: the valid prefix remains readable, but
        // no complete cursor may advance through the malformed notification.
        var budgetStart = Capture();
        var validPrefix = Save(row + 150, "before oversized feed notification");
        using (var oversized = new SqlCommand("""
            INSERT dbo.gmc_write_operations
              (operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification)
            VALUES(@id,@session,@hash,@version,1,0x01,
              CONVERT(varbinary(max),REPLICATE(CONVERT(varchar(max),'x'),@length)));
            """, conn))
        {
            oversized.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
            oversized.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = session;
            oversized.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = new byte[32];
            oversized.Parameters.Add("@version", SqlDbType.Int).Value = SqlWriteReceiptCodec.Version;
            oversized.Parameters.Add("@length", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxPayloadBytes + 1;
            oversized.ExecuteNonQuery();
        }
        var prefix = Poll(budgetStart, 1);
        if (prefix.RequiresResync || !prefix.MoreInWindow || !prefix.Cursor.IsPartial ||
            prefix.Notifications.Single().OperationId != validPrefix.OperationId)
            throw new Exception("Oversized lookahead prevented reading the valid prefix.");
        var invalidTail = Poll(prefix.Cursor, 1);
        var invalidPage = Poll(budgetStart, 2);
        if (!invalidTail.RequiresResync || invalidTail.Reason != "InvalidNotificationBudget" ||
            !ReferenceEquals(invalidTail.Cursor, prefix.Cursor) || invalidTail.Notifications.Count != 0 ||
            !invalidPage.RequiresResync || invalidPage.Reason != "InvalidNotificationBudget" ||
            !ReferenceEquals(invalidPage.Cursor, budgetStart) || invalidPage.Notifications.Count != 0)
            throw new Exception("Malformed notification advanced the feed cursor.");
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var invalidWindow = SqlWriteNotificationFeed.ReadCompleteWindow(conn, snapshot, budgetStart, 2);
            if (!invalidWindow.RequiresResync || invalidWindow.Reason != "InvalidNotificationBudget" ||
                !ReferenceEquals(invalidWindow.Cursor, budgetStart) || invalidWindow.Notifications.Count != 0)
                throw new Exception("Malformed notification advanced the complete window.");
            snapshot.Commit();
        }
        Pass("journal_feed_oversized_lookahead_and_invalid_budget_preserve_cursor");

        // Malformed but bounded notification payloads must have the same
        // recovery semantics as invalid lengths, including a valid page prefix.
        // These synthetic rows belong exclusively to this owned Pilot probe.
        foreach (var corruption in new[] { "version", "truncated", "target" })
        {
            var corruptStart = Capture();
            var valid = Save(row + 150, "before corrupt feed " + corruption);
            var intent = new SqlWriteIntent(Guid.NewGuid(), session, "note_probe",
                [new(new(SqlWriteEntity.Position, row + 150, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
                protocolEpoch: epoch);
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            var payload = SqlWriteNotificationCodec.Encode(receipt, epoch);
            if (corruption == "version") payload[0] = 100;
            else if (corruption == "truncated") payload = payload[..^1];
            else payload[payload.Length - SqlWriteBinaryCodec.TargetSize(intent.Changes[0].Target)] = 255;

            using (var insert = new SqlCommand("""
                INSERT dbo.gmc_write_operations
                  (operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification)
                VALUES(@id,@session,@hash,@version,1,0x01,@payload);
                """, conn))
            {
                insert.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = intent.OperationId;
                insert.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = session;
                insert.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = Convert.FromHexString(intent.RequestFingerprint);
                insert.Parameters.Add("@version", SqlDbType.Int).Value = SqlWriteReceiptCodec.Version;
                insert.Parameters.Add("@payload", SqlDbType.VarBinary, -1).Value = payload;
                insert.ExecuteNonQuery();
            }
            var validPage = Poll(corruptStart, 1);
            if (validPage.RequiresResync || !validPage.MoreInWindow || !validPage.Cursor.IsPartial ||
                validPage.Notifications.Single().OperationId != valid.OperationId)
                throw new Exception("Malformed lookahead hid a valid page prefix.");
            void RequireCorrupt(SqlWriteFeedPage page, SqlWriteFeedCursor original)
            {
                if (!page.RequiresResync || page.Reason != "InvalidNotificationPayload" ||
                    page.MoreInWindow || page.Notifications.Count != 0 || !ReferenceEquals(page.Cursor, original))
                    throw new Exception("Malformed payload did not invalidate the entire unpublished page.");
            }
            RequireCorrupt(Poll(validPage.Cursor, 1), validPage.Cursor);
            RequireCorrupt(Poll(corruptStart, 2), corruptStart);
            using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                RequireCorrupt(SqlWriteNotificationFeed.ReadCompleteWindow(conn, snapshot, corruptStart, 2), corruptStart);
                snapshot.Commit();
            }

            var corruptGate = new SqlNoteFeedPublicationGate(new(document, [row + 150]), corruptStart);
            var invalid = Refresh(corruptGate.TryBegin()!);
            if (invalid.State != SqlNoteFeedRefreshState.RequiresResync ||
                invalid.Originals.Count != 0 || corruptGate.CanPublish(invalid) ||
                !corruptGate.Reject(invalid) || corruptGate.TryBegin() is not null ||
                !ReferenceEquals(corruptGate.Cursor, corruptStart))
                throw new Exception("Owner continued polling corrupt evidence or advanced its watermark.");
        }
        Pass("journal_feed_malformed_payload_preserves_cursor_and_requires_bootstrap");

        // A fence has no notification body, so header corruption must be
        // detected before its change key can advance the resume cursor.
        foreach (var corruption in new[] { "operation", "session", "receipt-version" })
        {
            var start = Capture();
            var valid = Save(row + 150, "before corrupt fence " + corruption);
            using (var insert = new SqlCommand("""
                INSERT dbo.gmc_write_operations
                  (operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification)
                VALUES(@id,@session,@hash,@version,2,NULL,NULL);
                """, conn))
            {
                insert.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value =
                    corruption == "operation" ? Guid.Empty : Guid.NewGuid();
                insert.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value =
                    corruption == "session" ? Guid.Empty : session;
                insert.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = new byte[32];
                insert.Parameters.Add("@version", SqlDbType.Int).Value =
                    corruption == "receipt-version" ? SqlWriteReceiptCodec.Version + 1 : SqlWriteReceiptCodec.Version;
                insert.ExecuteNonQuery();
            }
            var first = Poll(start, 1);
            if (first.RequiresResync || !first.MoreInWindow || !first.Cursor.IsPartial ||
                first.Notifications.Single().OperationId != valid.OperationId)
                throw new Exception("Malformed fence lookahead hid a valid page prefix.");
            var expectedReason = corruption == "operation" ? "InvalidFeedContinuation" : "InvalidTerminalEvidence";
            void RequireRejectedFence(SqlWriteFeedPage page, SqlWriteFeedCursor basis)
            {
                if (!page.RequiresResync || page.Reason != expectedReason ||
                    page.MoreInWindow || page.Notifications.Count != 0 || !ReferenceEquals(page.Cursor, basis))
                    throw new Exception("Malformed terminal header advanced the feed cursor.");
            }
            var restored = SqlWriteFeedCheckpointCodec.Decode(SqlWriteFeedCheckpointCodec.Encode(first.Cursor));
            RequireRejectedFence(Poll(restored, 1, reconnect: true), restored);
            RequireRejectedFence(Poll(start, 2), start);
            using var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot);
            RequireRejectedFence(SqlWriteNotificationFeed.ReadCompleteWindow(conn, snapshot, start, 2), start);
            snapshot.Commit();
        }
        Pass("journal_feed_malformed_terminal_header_preserves_cursor_after_reconnect");

        var beforeReset = Capture();
        using (var disableTracking = new SqlCommand("ALTER TABLE dbo.gmc_write_operations DISABLE CHANGE_TRACKING", conn)) disableTracking.ExecuteNonQuery();
        try
        {
            if (!Poll(beforeReset).RequiresResync) throw new Exception("Disabled Change Tracking silently returned empty success.");
        }
        finally { using var enableTracking = new SqlCommand("ALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING", conn); enableTracking.ExecuteNonQuery(); }
        if (!Poll(beforeReset).RequiresResync) throw new Exception("Tracking generation reset accepted an old feed cursor.");
        var resetOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, document, row + 161);
        var resetIntent = resetOriginal.CreateIntent(Guid.NewGuid(), session, "must wait for tracking readmission");
        var resetAttempt = SqlWriteExecutor.Execute(cs, resetIntent, new SqlNoteWriteAdapter(resetOriginal));
        if (resetAttempt.State != SqlWriteExecutionState.Rejected || resetAttempt.SqlErrorNumber != 51006)
            throw new Exception("Writer continued after tracking generation reset without protocol readmission.");
        if (SqlWriteExecutor.Reconcile(cs, slowIntent).State != SqlWriteExecutionState.ConfirmedApplied)
            throw new Exception("Tracking reset incorrectly erased durable operation evidence.");
        Pass("journal_feed_tracking_reset_requires_new_snapshot_and_cursor");
        return outcomes.ToArray();


        Guid[] RecordTogether()
        {
            // Fixture-only low-level transaction, proving pagination when multiple journal rows share one COMMIT.
            // These are actual conditional SQL mutations/receipts, not invented notification rows.
            var originals = SqlNoteWriteBaseline.ReadOriginals(cs, Enumerable.Range(140, 3).Select(i => ((long)document, row + i)));
            var intents = originals.Select(o => new SqlWriteIntent(Guid.NewGuid(), session, "note_probe",
                [new(new(SqlWriteEntity.Position, o.PositionId, "note"), o.OriginalNote, SqlWriteValue.From("same commit " + o.PositionId))], protocolEpoch: epoch)).ToArray();
            using var writer = new SqlConnection(cs); writer.Open();
            using var tx = writer.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteScopeLocks.Acquire(writer, tx, new(intents.SelectMany(i => new SqlWriteScopeRequest[] {
                new(SqlWriteScopeKey.ForOperation(i.OperationId), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Position, i.Changes[0].Target.Id, SqlWriteScopeRole.Field, "note"), SqlWriteLockMode.Exclusive) })
                .Append(new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared))));
            foreach (var intent in intents)
            {
                if (SqlWriteReceiptStore.Lookup(writer, tx, intent).State != SqlWriteJournalState.NotRecorded) throw new Exception("Fresh fixture operation exists.");
                // Use the common admission (including adapter identity); never handcraft a bypass.
                SqlWriteProtocolAdmission.Enter(writer, tx, intent);
                var actual = new SqlWriteAdmissionChecks.NoteProbeAdapter(document).Apply(writer, tx, intent);
                SqlWriteReceiptStore.Record(writer, tx, intent, actual);
            }
            tx.Commit();
            // This fixture connection is not pooled back with stale compatibility context.
            SqlConnection.ClearPool(writer);
            return intents.Select(i => i.OperationId).ToArray();
        }
    }
}
