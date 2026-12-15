using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlNoteFeedReadbackTests
{
    private static SqlWriteFeedCursor Cursor() => new(Guid.NewGuid(), 10, 2, 1);
    private static SqlWriteTarget Note(long id) => new(SqlWriteEntity.Position, id, "note");
    private static SqlWriteFeedPage Page(SqlNoteFeedReadTicket ticket, params SqlWriteTarget[][] targets)
    {
        var next = new SqlWriteFeedCursor(ticket.Cursor.ProtocolEpoch, ticket.Cursor.Version + 1,
            ticket.Cursor.TrackingStartVersion, ticket.Cursor.JournalTableObjectId);
        return new(next, targets.Select(t => new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(),
            ticket.Cursor.ProtocolEpoch, new string('A', 64), next.Version, t)));
    }

    [Fact]
    public void ScopeFiltersOtherRowsAndDeduplicatesRepeatedChanges()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2, 3]), Cursor());
        var ticket = gate.TryBegin()!;
        var plan = SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1), Note(10)], [Note(1), Note(2)]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, plan.State);
        Assert.Equal(new long[] { 1, 2 }, plan.Positions);
        Assert.Empty(SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(100)])).Positions);
        var trash = SqlNoteFeedReadback.Plan(ticket, Page(ticket, new SqlWriteTarget[] { new(SqlWriteEntity.Trash, 17, "snapshot") }));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, trash.State);
        Assert.Empty(trash.Targets);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, new SqlWriteTarget[] { new(SqlWriteEntity.Trash, 17, "unknown") })).State);
    }

    [Fact]
    public void PendingOverlapDefersWholePageButIndependentPageRemainsEligible()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2]), Cursor());
        gate.SetPending(1, true);
        var ticket = gate.TryBegin()!;
        var mixed = Page(ticket, [Note(1), Note(2)]);
        var plan = SqlNoteFeedReadback.Plan(ticket, mixed);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput, plan.State);
        Assert.Empty(plan.Positions);
        Assert.True(gate.Reject(new(ticket, mixed, plan.State, [])));
        Assert.Same(ticket.Cursor, gate.Cursor);
        var next = gate.TryBegin()!;
        Assert.Equal(new long[] { 2 }, SqlNoteFeedReadback.Plan(next, Page(next, [Note(2)])).Positions);
    }

    [Fact]
    public void LocalEditOrViewRetirementRejectsLateReadAndStaleRelease()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2]), Cursor());
        var stale = gate.TryBegin()!;
        Assert.Null(gate.TryBegin());
        gate.SetPending(1, true);
        Assert.Null(gate.TryBegin()); // Retired worker still owns the physical slot.
        gate.Release(stale);
        var current = gate.TryBegin()!;
        gate.Release(stale);
        Assert.Null(gate.TryBegin());
        var oldResult = new SqlNoteFeedRefreshResult(stale, Page(stale, [Note(2)]), SqlNoteFeedRefreshState.Ready, []);
        Assert.False(gate.CanPublish(oldResult));
        Assert.False(gate.ConfirmPublished(oldResult));
        Assert.Same(stale.Cursor, gate.Cursor);
        var result = new SqlNoteFeedRefreshResult(current, Page(current, [Note(2)]), SqlNoteFeedRefreshState.Ready, []);
        Assert.True(gate.CanPublish(result));
        gate.Close();
        Assert.False(gate.ConfirmPublished(result));
        Assert.Null(gate.TryBegin());
    }

    [Fact]
    public void PublicationRejectsForeignRegressingAndIncompleteWindowEvidence()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor());
        var ticket = gate.TryBegin()!;
        var basis = ticket.Cursor;
        var partial = new SqlWriteFeedCursor(basis.ProtocolEpoch, basis.Version,
            basis.TrackingStartVersion, basis.JournalTableObjectId, 20, 15, Guid.NewGuid());
        var wrong = new[]
        {
            new SqlWriteFeedPage(new(Guid.NewGuid(), 11, 2, 1), []),
            new SqlWriteFeedPage(new(basis.ProtocolEpoch, 9, 2, 1), []),
            new SqlWriteFeedPage(new(basis.ProtocolEpoch, 11, 3, 1), []),
            new SqlWriteFeedPage(new(basis.ProtocolEpoch, 11, 2, 2), []),
            new SqlWriteFeedPage(partial, []),
            new SqlWriteFeedPage(basis, [], more: true),
            new SqlWriteFeedPage(basis, [], reason: "CursorExpired")
        };
        foreach (var page in wrong)
        {
            var plan = SqlNoteFeedReadback.Plan(ticket, page);
            Assert.Equal(SqlNoteFeedRefreshState.RequiresResync, plan.State);
            var mislabeled = new SqlNoteFeedRefreshResult(ticket, page, SqlNoteFeedRefreshState.Ready, []);
            Assert.False(gate.CanPublish(mislabeled));
            Assert.False(gate.ConfirmPublished(mislabeled));
            Assert.Same(basis, gate.Cursor);
        }
        foreach (var invalidVersion in new[] { basis.Version, basis.Version + 2 })
        {
            var wrongEvent = new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(), basis.ProtocolEpoch,
                new string('A', 64), invalidVersion, [Note(1)]);
            var wrongPage = new SqlWriteFeedPage(new(basis.ProtocolEpoch, basis.Version + 1, 2, 1), [wrongEvent]);
            Assert.Equal(SqlNoteFeedRefreshState.RequiresResync, SqlNoteFeedReadback.Plan(ticket, wrongPage).State);
        }
        Assert.True(gate.ConfirmPublished(new(ticket, new(partial, [], more: true),
            SqlNoteFeedRefreshState.Ready, [])));
        var continuation = gate.TryBegin()!;
        var skipsWindow = new SqlWriteFeedPage(new(basis.ProtocolEpoch, 21, 2, 1), []);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(continuation, skipsWindow).State);
        Assert.False(gate.ConfirmPublished(new(continuation, skipsWindow, SqlNoteFeedRefreshState.Ready, [])));
        Assert.Same(partial, gate.Cursor);
        var completed = new SqlWriteFeedPage(new(basis.ProtocolEpoch, 20, 2, 1), []);
        Assert.True(gate.ConfirmPublished(new(continuation, completed, SqlNoteFeedRefreshState.Ready, [])));
    }

    [Fact]
    public void SuccessfulPublicationAdvancesExactlyOnceAndResyncCannotSilentlyAdvance()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor());
        var ticket = gate.TryBegin()!;
        var page = Page(ticket, [Note(100)]);
        var result = new SqlNoteFeedRefreshResult(ticket, page, SqlNoteFeedRefreshState.Ready, []);
        Assert.True(gate.ConfirmPublished(result));
        Assert.Same(page.Cursor, gate.Cursor);
        Assert.False(gate.ConfirmPublished(result));
        var next = gate.TryBegin()!;
        var unknown = Page(next, [new SqlWriteTarget(SqlWriteEntity.Contract, 99, "locked")]);
        var plan = SqlNoteFeedReadback.Plan(next, unknown);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync, plan.State);
        Assert.True(gate.Reject(new(next, unknown, plan.State, [])));
        Assert.Same(page.Cursor, gate.Cursor);
        Assert.Null(gate.TryBegin());
    }

    [Fact]
    public void ProcurementNotificationCannotAdvanceAnUnintegratedPositionProjection()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.All), Cursor());
        var ticket = gate.TryBegin()!;
        // Same numeric ID as a displayed position is still a different entity.
        var unrelatedNote = SqlNoteFeedReadback.Plan(ticket,
            Page(ticket, new SqlWriteTarget[] { new(SqlWriteEntity.Procurement, 1, "note") }));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, unrelatedNote.State);
        Assert.Empty(unrelatedNote.Targets);
        Assert.Empty(unrelatedNote.ProcurementTargets);
        var mixedNotes = SqlNoteFeedReadback.Plan(ticket,
            Page(ticket, [new(SqlWriteEntity.Procurement, 1, "note"), Note(2)]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, mixedNotes.State);
        Assert.Equal(new[] { (2L, SqlPositionFeedFields.Note) }, mixedNotes.Targets);
        var page = Page(ticket, [new(SqlWriteEntity.Procurement, 99, "cost_price"), Note(1)]);
        var plan = SqlNoteFeedReadback.Plan(ticket, page);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync, plan.State);
        Assert.True(gate.Reject(new(ticket, page, plan.State, [])));
        Assert.Same(ticket.Cursor, gate.Cursor);
        Assert.Null(gate.TryBegin());
    }

    [Fact]
    public void ProcurementProjectionMapsActualIdAndCoalescesIndependentFields()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.ProcurementAll,
            [(91L, 1L), (92L, 2L)]), Cursor());
        gate.SetPending(1, SqlPositionFeedFields.ProcurementNote, true);
        var ticket = gate.TryBegin()!;
        SqlWriteTarget P(long id, string field) => new(SqlWriteEntity.Procurement, id, field);
        var plan = SqlNoteFeedReadback.Plan(ticket, Page(ticket,
            [P(91, "cost_price"), P(91, "invoice_ref"), P(999, "cost_price")], [P(91, "cost_price"), P(92, "note")]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, plan.State);
        Assert.Empty(plan.Targets);
        Assert.Equal(new[]
        {
            (91L, SqlPositionFeedFields.FactCost | SqlPositionFeedFields.InvoiceRef),
            (92L, SqlPositionFeedFields.ProcurementNote)
        }, plan.ProcurementTargets);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [P(91, "note")])).State);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [P(999, "position_id")])).State);
    }

    [Fact]
    public void ProcurementCompanionChangesProtectPendingSourceAndOrder()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.ProcurementAll,
            [(91L, 1L)]), Cursor());
        gate.SetPending(1, SqlPositionFeedFields.OrderRef, true);
        var ticket = gate.TryBegin()!;
        SqlWriteTarget P(string field) => new(SqlWriteEntity.Procurement, 91, field);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [P("stage")])).State);
        gate.Release(ticket);
        gate.SetPending(1, SqlPositionFeedFields.OrderRef, false);
        gate.SetPending(1, SqlPositionFeedFields.Supplier, true);
        ticket = gate.TryBegin()!;
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [P("source")])).State);
        Assert.Equal(SqlNoteFeedRefreshState.Ready,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [P("cost_price")])).State);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [new SqlWriteTarget(SqlWriteEntity.Supplier, 5, "name")])).State);
    }

    [Fact]
    public void ProcurementProjectionRequiresExactIdentityMapAndRejectsMixedPlainView()
    {
        Assert.Throws<ArgumentOutOfRangeException>("fields", () => new SqlNoteFeedView(7, [1], SqlPositionFeedFields.ProcurementAll));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [1], SqlPositionFeedFields.ProcurementAll, [(91L, 2L)]));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [1, 2], SqlPositionFeedFields.ProcurementAll, [(91L, 1L)]));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [1, 2], SqlPositionFeedFields.ProcurementAll, [(91L, 1L), (91L, 2L)]));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [1, 2], SqlPositionFeedFields.ProcurementAll, [(91L, 1L), (92L, 1L)]));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [1], SqlPositionFeedFields.ProcurementAll | SqlPositionFeedFields.Note, [(91L, 1L)]));
    }

    [Fact]
    public void ProcurementBootstrapBoundsCombinedFieldGroupsBeforeOpeningSql()
    {
        var ids = Enumerable.Range(1, 36).Select(i => (long)i);
        Assert.Equal(36, SqlProcurementFeedBootstrap.ValidateSelection(7, ids, SqlPositionFeedFields.ProcurementAll).Length);
        Assert.Throws<ArgumentException>(() => SqlProcurementFeedBootstrap.ValidateSelection(7,
            Enumerable.Range(1, 37).Select(i => (long)i), SqlPositionFeedFields.ProcurementAll));
        Assert.Throws<ArgumentException>(() => SqlProcurementFeedBootstrap.ValidateSelection(7, [1, 1], SqlPositionFeedFields.FactCost));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlProcurementFeedBootstrap.ValidateSelection(7, [1], SqlPositionFeedFields.Note));
    }

    [Fact]
    public async Task CancelledProcurementBootstrapNeverOpensSql()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SqlProcurementFeedBootstrap.CaptureAsync(
            "must not connect", 7, [1], SqlPositionFeedFields.FactCost, cts.Token));
    }

    [Fact]
    public async Task CancelledBackgroundReadDoesNotOpenAnyConnection()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor());
        var ticket = gate.TryBegin()!;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlNoteFeedReadback.ReadAsync("invalid connection must not be opened", ticket, cts.Token));
    }

    [Fact]
    public void MixedProjectionDeduplicatesPriceAndFormulaAndKeepsNoteIndependent()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2],
            SqlPositionFeedFields.Note | SqlPositionFeedFields.PurchasePrice), Cursor());
        gate.SetPending(1, SqlPositionFeedFields.Note, true);
        var ticket = gate.TryBegin()!;
        SqlWriteTarget Price(long id) => new(SqlWriteEntity.Position, id, "purchase_price");
        SqlWriteTarget Formula(long id) => new(SqlWriteEntity.Position, id, "formulas");
        var plan = SqlNoteFeedReadback.Plan(ticket, Page(ticket,
            [Price(1), Formula(1), Price(100)], [Price(1), Note(2)]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, plan.State);
        Assert.Equal(new long[] { 1 }, plan.PurchasePositions);
        Assert.Equal(new long[] { 2 }, plan.Positions);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1), Price(2)])).State);
        gate.Release(ticket);
        gate.SetPending(1, SqlPositionFeedFields.Note, false);
        gate.SetPending(1, SqlPositionFeedFields.PurchasePrice, true);
        ticket = gate.TryBegin()!;
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Formula(1)])).State);
        Assert.Equal(SqlNoteFeedRefreshState.Ready,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1)])).State);
    }

    [Fact]
    public void NarrowProjectionIgnoresOnlyKnownIndependentFields()
    {
        var noteGate = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor());
        var noteTicket = noteGate.TryBegin()!;
        var price = new SqlWriteTarget(SqlWriteEntity.Position, 1, "purchase_price");
        var ignored = SqlNoteFeedReadback.Plan(noteTicket, Page(noteTicket, [price]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, ignored.State);
        Assert.Empty(ignored.Positions);
        Assert.Empty(ignored.PurchasePositions);
        var priceGate = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.PurchasePrice), Cursor());
        var priceTicket = priceGate.TryBegin()!;
        Assert.Empty(SqlNoteFeedReadback.Plan(priceTicket, Page(priceTicket, [Note(1)])).Targets);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("unit")]
    public void IdentityChangesOutsideFrozenSelectionNeedNoReadback(string field)
    {
        long[] selection = [1];
        var gate = new SqlNoteFeedPublicationGate(new(7, selection, SqlPositionFeedFields.All), Cursor());
        selection[0] = 999;
        gate.SetPending(1, SqlPositionFeedFields.PurchasePrice, true);
        var ticket = gate.TryBegin()!;
        var page = Page(ticket, new[] { new SqlWriteTarget(SqlWriteEntity.Position, 999, field) });
        var plan = SqlNoteFeedReadback.Plan(ticket, page);

        Assert.Equal(SqlNoteFeedRefreshState.Ready, plan.State);
        Assert.Empty(plan.Targets);
        Assert.Empty(plan.ProcurementTargets);
        Assert.Equal((SqlPositionFeedFields)0, plan.ArticleFields);
        Assert.True(gate.ConfirmPublished(new(ticket, page, plan.State, [])));
        Assert.Same(page.Cursor, gate.Cursor);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("unit")]
    public void IdentityChangesRefreshEverySelectedOriginalAndDeferPendingInput(string field)
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.All), Cursor());
        var target = new SqlWriteTarget(SqlWriteEntity.Position, 1, field);
        gate.SetPending(2, SqlPositionFeedFields.PurchasePrice, true);
        var ticket = gate.TryBegin()!;
        var page = Page(ticket, [target]);
        var plan = SqlNoteFeedReadback.Plan(ticket, page);
        Assert.Equal(SqlNoteFeedRefreshState.Ready, plan.State);
        Assert.Equal(new[] { (1L, SqlPositionFeedFields.All) }, plan.Targets);
        gate.Release(ticket);

        gate.SetPending(1, SqlPositionFeedFields.WorkSell, true);
        ticket = gate.TryBegin()!;
        page = Page(ticket, [Note(2), target]);
        plan = SqlNoteFeedReadback.Plan(ticket, page);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput, plan.State);
        Assert.Empty(plan.Targets);
        Assert.True(gate.Reject(new(ticket, page, plan.State, [])));
        Assert.Same(ticket.Cursor, gate.Cursor);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("unit")]
    public void ProcurementIdentityChangeOnlyResyncsForCapturedPosition(string field)
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.OrderRef,
            [(91L, 1L)]), Cursor());
        var ticket = gate.TryBegin()!;
        // 91 is a captured procurement ID, not a captured position ID.
        var foreignPage = Page(ticket, new[] { new SqlWriteTarget(SqlWriteEntity.Position, 91, field) });
        var foreign = SqlNoteFeedReadback.Plan(ticket, foreignPage);
        Assert.Equal(SqlNoteFeedRefreshState.Ready, foreign.State);
        Assert.Empty(foreign.Targets);
        Assert.Empty(foreign.ProcurementTargets);
        Assert.True(gate.ConfirmPublished(new(ticket, foreignPage, foreign.State, [])));

        gate.SetPending(1, SqlPositionFeedFields.OrderRef, true);
        ticket = gate.TryBegin()!;
        var ownPage = Page(ticket, new[] { new SqlWriteTarget(SqlWriteEntity.Position, 1, field) });
        var own = SqlNoteFeedReadback.Plan(ticket, ownPage);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync, own.State);
        var rejected = new SqlNoteFeedRefreshResult(ticket, ownPage, own.State, []);
        Assert.False(gate.ConfirmPublished(rejected));
        Assert.True(gate.Reject(rejected));
        Assert.Same(ticket.Cursor, gate.Cursor);
        Assert.Null(gate.TryBegin());
    }

    [Fact]
    public void MembershipChangeOutsideFrozenSelectionRequiresResync()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.PurchasePrice), Cursor());
        var ticket = gate.TryBegin()!;
        var page = Page(ticket, new[] { new SqlWriteTarget(SqlWriteEntity.Position, 999, "system_id") });
        var plan = SqlNoteFeedReadback.Plan(ticket, page);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync, plan.State);
        Assert.Empty(plan.Targets);
        Assert.True(gate.Reject(new(ticket, page, plan.State, [])));
        Assert.Same(ticket.Cursor, gate.Cursor);
        Assert.Null(gate.TryBegin());
    }

    [Theory]
    [InlineData("name", 1)]
    [InlineData("unit", 1)]
    [InlineData("name", 999)]
    [InlineData("unit", 999)]
    public void FinancialCompleteWindowDoesNotInheritNarrowIdentityFiltering(string field, long id)
    {
        var view = SqlNoteFeedView.ForFinancialRows(7, [1], includeClientAmounts: true);
        var gate = new SqlNoteFeedPublicationGate(view, Cursor());
        var ticket = gate.TryBegin()!;
        var page = Page(ticket, new[] { new SqlWriteTarget(SqlWriteEntity.Position, id, field) });
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(ticket.Cursor, page, view.FinancialRows,
            out _, includeClientAmounts: view.FinancialClientAmounts, contractId: view.ContractId));
    }

    [Fact]
    public void MultipleNumericTargetsCoalesceByRowAndPendingIsExact()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.All), Cursor());
        gate.SetPending(1, SqlPositionFeedFields.Quantity, true);
        var ticket = gate.TryBegin()!;
        SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Position, id, field);
        var independent = SqlNoteFeedReadback.Plan(ticket, Page(ticket,
            [Target(1, "price"), Target(1, "formula_price"), Target(1, "work_price")],
            [Target(1, "purchase_price"), Target(2, "note")]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, independent.State);
        Assert.Equal(new[]
        {
            (1L, SqlPositionFeedFields.SalePrice | SqlPositionFeedFields.WorkPrice | SqlPositionFeedFields.PurchasePrice),
            (2L, SqlPositionFeedFields.Note)
        }, independent.Targets);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Target(1, "formula_qty")])).State);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Target(1, "formulas")])).State);
        var raw = SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Target(2, "formulas")]));
        Assert.Equal(new[] { (2L, SqlPositionFeedFields.FormulaNumeric) }, raw.Targets);
    }

    [Fact]
    public void SummaryScalarsDoNotOverlapRawFormulaNotifications()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.All), Cursor());
        gate.SetPending(1, SqlPositionFeedFields.WorkCost, true);
        var ticket = gate.TryBegin()!;
        SqlWriteTarget Target(string field) => new(SqlWriteEntity.Position, 1, field);
        var raw = SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Target("formulas"), Target("work_sell")]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, raw.State);
        Assert.Equal(new[] { (1L, SqlPositionFeedFields.FormulaNumeric | SqlPositionFeedFields.WorkSell) }, raw.Targets);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Target("work_cost")])).State);
    }

    [Fact]
    public void OversizedPageDoesNotAllocateUnboundedReadbackOrAdvanceCursor()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, Enumerable.Range(1, 500).Select(i => (long)i)), Cursor());
        var ticket = gate.TryBegin()!;
        var oversized = Page(ticket, Enumerable.Range(1, 150).Select(i => Note(i)).ToArray(),
            Enumerable.Range(151, 150).Select(i => Note(i)).ToArray());
        var plan = SqlNoteFeedReadback.Plan(ticket, oversized);
        Assert.Equal(SqlNoteFeedRefreshState.ReducePageSize, plan.State);
        Assert.Empty(plan.Positions);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, Enumerable.Range(1, 300).Select(i => Note(i)).ToArray())).State);

        Assert.Equal(64, ticket.PageSize);
        var refused = new SqlNoteFeedRefreshResult(ticket, oversized, plan.State, []);
        Assert.True(gate.Reject(refused));
        Assert.Same(ticket.Cursor, gate.Cursor);
        var retry = gate.TryBegin()!;
        Assert.Equal(32, retry.PageSize);
        Assert.Same(ticket.Cursor, retry.Cursor);
        Assert.False(gate.Reject(refused));

        var partialCursor = new SqlWriteFeedCursor(retry.Cursor.ProtocolEpoch, retry.Cursor.Version,
            retry.Cursor.TrackingStartVersion, retry.Cursor.JournalTableObjectId,
            retry.Cursor.Version + 2, retry.Cursor.Version + 1, Guid.NewGuid());
        var partial = new SqlWriteFeedPage(partialCursor, [], more: true);
        Assert.True(gate.ConfirmPublished(new(retry, partial, SqlNoteFeedRefreshState.Ready, [])));
        var continuation = gate.TryBegin()!;
        Assert.Equal(32, continuation.PageSize);
        Assert.Same(partialCursor, continuation.Cursor);
        var completed = new SqlWriteFeedPage(new SqlWriteFeedCursor(partialCursor.ProtocolEpoch,
            partialCursor.WindowUpper!.Value, partialCursor.TrackingStartVersion, partialCursor.JournalTableObjectId), []);
        Assert.True(gate.ConfirmPublished(new(continuation, completed, SqlNoteFeedRefreshState.Ready, [])));
        var next = gate.TryBegin()!;
        Assert.Equal(64, next.PageSize);
        Assert.Same(completed.Cursor, next.Cursor);
    }
    [Fact]
    public void PositionBootstrapBoundsAllFieldGroupsAndRejectsDuplicateOrForeignFields()
    {
        Assert.Equal(36, SqlPositionFeedBootstrap.ValidateSelection(7,
            Enumerable.Range(1, 36).Select(i => (long)i), SqlPositionFeedFields.All).Length);
        Assert.Throws<ArgumentException>(() => SqlPositionFeedBootstrap.ValidateSelection(7,
            Enumerable.Range(1, 37).Select(i => (long)i), SqlPositionFeedFields.All));
        Assert.Equal(256, SqlPositionFeedBootstrap.ValidateSelection(7,
            Enumerable.Range(1, 256).Select(i => (long)i), SqlPositionFeedFields.Note).Length);
        Assert.Empty(SqlPositionFeedBootstrap.ValidateSelection(7, [], SqlPositionFeedFields.All));
        Assert.Throws<ArgumentException>(() => SqlPositionFeedBootstrap.ValidateSelection(7, [1, 1], SqlPositionFeedFields.Note));
        Assert.Throws<ArgumentException>(() => SqlPositionFeedBootstrap.ValidateSelection(7, [0], SqlPositionFeedFields.Note));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlPositionFeedBootstrap.ValidateSelection(7, [1], SqlPositionFeedFields.FactCost));
    }

    [Fact]
    public void BootstrapStopsEnumeratingAtBudgetPlusOne()
    {
        int visited = 0;
        IEnumerable<long> Infinite()
        {
            while (true) yield return ++visited;
        }
        Assert.Throws<ArgumentException>(() => SqlPositionFeedBootstrap.ValidateSelection(7, Infinite(), SqlPositionFeedFields.All));
        Assert.Equal(37, visited);
    }

    [Fact]
    public async Task CancelledPositionBootstrapNeverOpensSql()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SqlPositionFeedBootstrap.CaptureAsync(
            "must not connect", 7, [1], SqlPositionFeedFields.Note, cts.Token));
    }

    [Fact]
    public void CancelledPlannerCannotProducePublishableResult()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor());
        var ticket = gate.TryBegin()!;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1)]), cts.Token));
        Assert.Same(ticket.Cursor, gate.Cursor);
        gate.Release(ticket);
        Assert.NotNull(gate.TryBegin());
    }

    [Fact]
    public void SameContractProjectionUsesStableParameterizedMasks()
    {
        using var first = new Microsoft.Data.SqlClient.SqlCommand();
        using var second = new Microsoft.Data.SqlClient.SqlCommand();
        var rows = new[] { (7L, 10L), (7L, 11L) };
        var shape = SqlPlainPositionRead.BindTargets(first, rows, [1, 2]);
        Assert.Equal(shape, SqlPlainPositionRead.BindTargets(second, rows, [32, 64]));
        Assert.Equal(5, first.Parameters.Count);
        Assert.Equal(7L, first.Parameters["@contract"].Value);
        Assert.Equal(10L, first.Parameters["@position0"].Value);
        Assert.Equal(1, first.Parameters["@mask0"].Value);
        Assert.Equal(64, second.Parameters["@mask1"].Value);
        Assert.Equal("(@contract,@position0,0,@mask0),(@contract,@position1,1,@mask1)", shape);
    }

    [Fact]
    public void TargetBindingRetainsMixedContractIdsAndBoundedParameterCount()
    {
        using var mixed = new Microsoft.Data.SqlClient.SqlCommand();
        var shape = SqlPlainPositionRead.BindTargets(mixed, [(7L, 10L), (8L, 11L)], null);
        Assert.Equal("(@contract0,@position0,0),(@contract1,@position1,1)", shape);
        Assert.Equal(7L, mixed.Parameters["@contract0"].Value);
        Assert.Equal(8L, mixed.Parameters["@contract1"].Value);
        using var max = new Microsoft.Data.SqlClient.SqlCommand();
        var rows = Enumerable.Range(1, 256).Select(i => (7L, (long)i)).ToArray();
        _ = SqlPlainPositionRead.BindTargets(max, rows, Enumerable.Repeat(1, 256).ToArray());
        Assert.Equal(258, max.Parameters.Count);
        Assert.Equal(1, max.Parameters["@mask"].Value);
        using var varied = new Microsoft.Data.SqlClient.SqlCommand();
        _ = SqlPlainPositionRead.BindTargets(varied, rows, Enumerable.Range(1, 256).ToArray());
        Assert.Equal(513, varied.Parameters.Count);
    }

    [Fact]
    public void LargeBootstrapBoundsRowsAndPreservesOrderedBatches()
    {
        var ids = Enumerable.Range(1, 2500).Select(i => (long)i).Reverse().ToArray();
        var captured = SqlPositionFeedBootstrap.ValidateLargeSelection(7, ids, SqlPositionFeedFields.All);
        Assert.Equal(ids, captured);
        var batches = SqlFeedSnapshot.Batches(captured, SqlPositionFeedFields.All).ToArray();
        Assert.Equal(70, batches.Length);
        Assert.All(batches, batch => Assert.InRange(batch.Count, 1, 36));
        Assert.Equal(ids, batches.SelectMany(batch => batch).ToArray());
        Assert.Throws<ArgumentException>(() => SqlPositionFeedBootstrap.ValidateLargeSelection(7,
            ids.Append(2501L), SqlPositionFeedFields.All));
        Assert.Throws<ArgumentException>(() => SqlPositionFeedBootstrap.ValidateLargeSelection(7,
            ids.Take(50).Append(ids[0]), SqlPositionFeedFields.All));
        Assert.Equal(2500, SqlProcurementFeedBootstrap.ValidateLargeSelection(7, ids,
            SqlPositionFeedFields.ProcurementAll).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlProcurementFeedBootstrap.ValidateLargeSelection(
            7, ids, SqlPositionFeedFields.Note));
    }

    [Fact]
    public void LargeProcurementIdentityMapRejectsDuplicatesAndUnknownRows()
    {
        var ids = Enumerable.Range(1, 2500).Select(i => (long)i).ToArray();
        var map = ids.Select(id => (id + 10_000, id)).ToArray();
        var view = new SqlNoteFeedView(7, ids, SqlPositionFeedFields.ProcurementAll, map);
        Assert.Equal(2500, view.ProcurementPositions!.Count);
        var gate = new SqlNoteFeedPublicationGate(view, Cursor());
        var ticket = gate.TryBegin()!;
        var plan = SqlNoteFeedReadback.Plan(ticket, Page(ticket,
            [new SqlWriteTarget(SqlWriteEntity.Procurement, 12_500, "cost_price")]));
        Assert.Equal(new[] { (12_500L, SqlPositionFeedFields.FactCost) }, plan.ProcurementTargets);
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, ids, SqlPositionFeedFields.FactCost,
            map.Take(2499).Append(map[0])));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, ids.Append(2501L),
            SqlPositionFeedFields.FactCost, map.Append((12_501L, 2501L))));
    }

    [Fact]
    public void ProjectionTextBudgetIsCumulativeAndRejectsOverflowWithoutMutation()
    {
        var budget = new SqlFeedProjectionBudget();
        for (var i = 0; i < 8; i++) budget.Charge(1_000_000);
        budget.Charge(388_608);
        Assert.Equal(16L * 1024 * 1024, budget.Bytes);
        Assert.Throws<SqlWriteDependencyException>(() => budget.Charge(1));
        Assert.Equal(16L * 1024 * 1024, budget.Bytes);
        var fresh = new SqlFeedProjectionBudget();
        Assert.Throws<SqlWriteDependencyException>(() => fresh.Charge(1_000_001));
        Assert.Throws<SqlWriteDependencyException>(() => fresh.Charge(-1));
        Assert.Equal(0L, fresh.Bytes);
    }

    [Fact]
    public void UnchangedPendingSnapshotIsReusedButRetiredTicketIsImmutable()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.All), Cursor());
        gate.SetPending(1, SqlPositionFeedFields.Note, true);
        var first = gate.TryBegin()!;
        gate.Release(first);
        var second = gate.TryBegin()!;
        Assert.Same(first.Pending, second.Pending);
        gate.SetPending(2, SqlPositionFeedFields.WorkCost, true);
        Assert.Null(gate.TryBegin());
        Assert.DoesNotContain((2L, SqlPositionFeedFields.WorkCost), second.Pending.ToArray());
        gate.Release(second);
        var third = gate.TryBegin()!;
        Assert.NotSame(second.Pending, third.Pending);
        Assert.Contains((2L, SqlPositionFeedFields.WorkCost), third.Pending.ToArray());
    }

    [Fact]
    public async Task CancelledLargeBootstrapsNeverOpenSql()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ids = Enumerable.Range(1, 300).Select(i => (long)i);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SqlPositionFeedBootstrap.CaptureLargeAsync(
            "must not connect", 7, ids, SqlPositionFeedFields.All, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SqlProcurementFeedBootstrap.CaptureLargeAsync(
            "must not connect", 7, ids, SqlPositionFeedFields.ProcurementAll, cts.Token));
    }

    [Fact]
    public void UniformMaskBatchesReuseOneParameterAndStableText()
    {
        using var first = new Microsoft.Data.SqlClient.SqlCommand();
        using var second = new Microsoft.Data.SqlClient.SqlCommand();
        var rows = new[] { (7L, 10L), (7L, 11L) };
        var shape = SqlPlainPositionRead.BindTargets(first, rows, [1, 1]);
        Assert.Equal(shape, SqlPlainPositionRead.BindTargets(second, rows, [64, 64]));
        Assert.Equal("(@contract,@position0,0,@mask),(@contract,@position1,1,@mask)", shape);
        Assert.Equal(4, first.Parameters.Count);
        Assert.Equal(1, first.Parameters["@mask"].Value);
        Assert.Equal(64, second.Parameters["@mask"].Value);
    }

    [Fact]
    public void InternalArticlesCoalesceAndIgnoreKnownIndependentRowEvents()
    {
        var gate = new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForTotalsArticles(7), Cursor());
        gate.SetPending(7, SqlPositionFeedFields.PnrCost, true);
        var ticket = gate.TryBegin()!;
        SqlWriteTarget C(long id, string field) => new(SqlWriteEntity.Contract, id, field);
        var plan = SqlNoteFeedReadback.Plan(ticket, Page(ticket,
            [C(7, "transport_cost"), C(99, "pnr_cost"), Note(7)],
            [C(7, "transport_cost"), C(7, "reserve_cost"), new(SqlWriteEntity.Procurement, 7, "cost_price")]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, plan.State);
        Assert.Equal(SqlPositionFeedFields.TransportCost | SqlPositionFeedFields.ReserveCost, plan.ArticleFields);
        Assert.Empty(plan.Targets);
        Assert.Empty(plan.ProcurementTargets);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [C(7, "pnr_cost")])).State);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [C(7, "smr_amount")])).State);
    }

    [Fact]
    public void NarrowArticleViewCannotMixWithPositionFieldsOrAdvanceOnPendingInput()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlNoteFeedView.ForTotalsArticles(7, SqlPositionFeedFields.Note));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [1], SqlPositionFeedFields.PnrCost));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [7], SqlPositionFeedFields.PnrCost | SqlPositionFeedFields.Note));
        var gate = new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForTotalsArticles(7), Cursor());
        var ticket = gate.TryBegin()!;
        gate.SetPending(7, SqlPositionFeedFields.OtherCost, true);
        Assert.Null(gate.TryBegin());
        Assert.False(gate.ConfirmPublished(new(ticket, Page(ticket, []), SqlNoteFeedRefreshState.Ready, [])));
        gate.Release(ticket);
        Assert.NotNull(gate.TryBegin());
    }

    [Fact]
    public void InternalContractArticleDoesNotInvalidateNarrowPositionProjection()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor());
        var ticket = gate.TryBegin()!;
        var plan = SqlNoteFeedReadback.Plan(ticket, Page(ticket, [new SqlWriteTarget(SqlWriteEntity.Contract, 7, "transport_cost")]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, plan.State);
        Assert.Empty(plan.Targets);
    }

    [Fact]
    public void InternalTotalsPolicyPreservesNullAndZeroAndRejectsNegative()
    {
        Assert.Null(SqlTotalsArticlePolicy.Prepare(null).Value);
        Assert.Equal(0d, SqlTotalsArticlePolicy.Prepare(0m).Value);
        Assert.Equal(123.456d, SqlTotalsArticlePolicy.Prepare(123.456m).Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlTotalsArticlePolicy.Prepare(-1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlTotalsArticlePolicy.Column((SqlTotalsArticle)99));
    }

    [Fact]
    public void ClientArticleProjectionUsesExplicitOptInAndDisjointPendingMasks()
    {
        var gate = new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForTotalsArticles(7,
            SqlPositionFeedFields.ContractTotalsArticles), Cursor());
        gate.SetPending(7, SqlPositionFeedFields.SmrAmount, true);
        var ticket = gate.TryBegin()!;
        SqlWriteTarget C(long id, string field) => new(SqlWriteEntity.Contract, id, field);
        var ready = SqlNoteFeedReadback.Plan(ticket, Page(ticket,
            [C(7, "transport_amount"), C(7, "transport_cost"), C(8, "pnr_amount")],
            [C(7, "pnr_amount"), Note(7)]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, ready.State);
        Assert.Equal(SqlPositionFeedFields.TransportAmount | SqlPositionFeedFields.TransportCost | SqlPositionFeedFields.PnrAmount,
            ready.ArticleFields);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [C(7, "smr_amount")])).State);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [C(7, "smr_mode")])).State);
        var old = new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForTotalsArticles(7), Cursor()).TryBegin()!;
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(old, Page(old, [C(7, "transport_amount")])).State);
        var position = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor()).TryBegin()!;
        foreach (var field in new[] { "pnr_amount", "transport_amount", "smr_amount", "smr_percent" })
        {
            var unrelated = SqlNoteFeedReadback.Plan(old, Page(old, [C(8, field)]));
            Assert.Equal(SqlNoteFeedRefreshState.Ready, unrelated.State);
            Assert.Equal((SqlPositionFeedFields)0, unrelated.ArticleFields);
            var row = SqlNoteFeedReadback.Plan(position, Page(position, [C(8, field)]));
            Assert.Equal(SqlNoteFeedRefreshState.Ready, row.State);
            Assert.Empty(row.Targets);
            Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
                SqlNoteFeedReadback.Plan(position, Page(position, [C(7, field)])).State);
        }
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(old, Page(old, [C(8, "smr_mode")])).State);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(position, Page(position, [C(8, "smr_mode")])).State);
    }

    [Fact]
    public void SharedDirectArticleValidationPreservesLegacyNullAndModeRules()
    {
        foreach (var article in SqlTotalsArticlePolicy.Articles)
        {
            Assert.True(SqlTotalsArticlePolicy.TryFind(SqlTotalsArticlePolicy.Column(article), out var parsed));
            Assert.Equal(article, parsed);
            Assert.Equal(article == SqlTotalsArticle.SmrPercent ? (object)0d : null,
                SqlTotalsArticlePolicy.Prepare(article, null).Value);
            Assert.Equal(0d, SqlTotalsArticlePolicy.Prepare(article, 0m).Value);
            Assert.Throws<ArgumentOutOfRangeException>(() => SqlTotalsArticlePolicy.Prepare(article, -1m));
        }
        Assert.False(SqlTotalsArticlePolicy.TryFind("smr_mode", out _));
        Assert.Equal("sum", SqlTotalsArticlePolicy.RequiredMode(SqlTotalsArticle.SmrAmount));
        Assert.Equal("percent", SqlTotalsArticlePolicy.RequiredMode(SqlTotalsArticle.SmrPercent));
        Assert.Null(SqlTotalsArticlePolicy.RequiredMode(SqlTotalsArticle.PnrAmount));
        Assert.False(SqlTotalsArticlePolicy.IsClient(SqlTotalsArticle.PnrCost));
        Assert.True(SqlTotalsArticlePolicy.IsClient(SqlTotalsArticle.PnrAmount));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlTotalsArticlePolicy.Prepare(SqlTotalsArticle.SmrPercent, 1_000_000_000_001m));
    }

    [Fact]
    public void PendingLeasesKeepNewerInputProtectedWhenOlderWriteCompletes()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.All), Cursor());
        using var older = gate.AcquirePending(1, SqlPositionFeedFields.Note);
        var stale = gate.TryBegin()!;
        using var newer = gate.AcquirePending(1, SqlPositionFeedFields.Note);
        Assert.False(gate.CanPublish(new(stale, Page(stale, [Note(2)]), SqlNoteFeedRefreshState.Ready, [])));
        Assert.Null(gate.TryBegin());
        gate.Release(stale);
        older.Dispose();
        older.Dispose();
        var ticket = gate.TryBegin()!;
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1)])).State);
        Assert.Equal(SqlNoteFeedRefreshState.Ready,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(2)])).State);
        newer.Dispose();
        Assert.False(gate.ConfirmPublished(new(ticket, Page(ticket, [Note(2)]), SqlNoteFeedRefreshState.Ready, [])));
        gate.Release(ticket);
        var next = gate.TryBegin()!;
        Assert.Equal(SqlNoteFeedRefreshState.Ready, SqlNoteFeedReadback.Plan(next, Page(next, [Note(1)])).State);
    }

    [Fact]
    public void PendingLeaseAndLegacyMarkerCannotClearEachOther()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.All), Cursor());
        gate.SetPending(1, SqlPositionFeedFields.Note, true);
        using var lease = gate.AcquirePending(1, SqlPositionFeedFields.Note | SqlPositionFeedFields.Quantity);
        gate.SetPending(1, SqlPositionFeedFields.Note, false);
        var ticket = gate.TryBegin()!;
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput, SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1)])).State);
        gate.Release(ticket);
        gate.SetPending(1, SqlPositionFeedFields.Note, true);
        lease.Dispose();
        ticket = gate.TryBegin()!;
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput, SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1)])).State);
        Assert.Equal(SqlNoteFeedRefreshState.Ready, SqlNoteFeedReadback.Plan(ticket,
            Page(ticket, [new SqlWriteTarget(SqlWriteEntity.Position, 1, "qty")])).State);
    }

    [Fact]
    public void FinancialPendingLeasesAreIndependentOfArticleWithSameNumericId()
    {
        var view = SqlNoteFeedView.ForFinancialRows(7, [7, 9], includeClientAmounts: true);
        var gate = new SqlNoteFeedPublicationGate(view, Cursor());
        using var article = gate.AcquirePending(7, SqlPositionFeedFields.PnrCost);
        using var first = gate.AcquireFinancialRowPending(7);
        using var second = gate.AcquireFinancialRowPending(7);
        first.Dispose();
        var ticket = gate.TryBegin()!;
        Assert.Contains(ticket.Pending, pending => pending == (7L, SqlPositionFeedFields.PnrCost));
        Assert.Contains(ticket.Pending, pending => pending == (7L, SqlPositionFeedFields.Quantity));
        second.Dispose();
        gate.Release(ticket);
        ticket = gate.TryBegin()!;
        Assert.Contains(ticket.Pending, pending => pending == (7L, SqlPositionFeedFields.PnrCost));
        Assert.DoesNotContain(ticket.Pending, pending => pending == (7L, SqlPositionFeedFields.Quantity));
        gate.Close();
        Assert.Throws<InvalidOperationException>(() => gate.AcquireFinancialRowPending(7));
        Assert.Throws<InvalidOperationException>(() => gate.AcquirePending(7, SqlPositionFeedFields.PnrCost));
        article.Dispose();
        Assert.Null(gate.TryBegin());
    }

    [Fact]
    public void PlainProjectionBoundsEnumerationAndRejectsDuplicateIdentity()
    {
        Assert.Equal(2500, new SqlNoteFeedView(7, Enumerable.Range(1, 2500).Select(i => (long)i)).Positions.Count);
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [1, 1]));
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, [0]));
        var enumerated = 0;
        IEnumerable<long> Oversized()
        {
            for (long i = 1; i <= 2502; i++)
            {
                enumerated++;
                yield return i;
            }
        }
        Assert.Throws<ArgumentException>(() => new SqlNoteFeedView(7, Oversized()));
        Assert.Equal(2501, enumerated);
    }

    [Fact]
    public void PartialPublicationFailureRequiresBootstrapEvenAfterReentrantRetirement()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2]), Cursor());
        var stale = gate.TryBegin()!;
        gate.Release(stale);
        var current = gate.TryBegin()!;
        Assert.False(gate.InvalidatePublication(stale));
        Assert.True(gate.CanPublish(new(current, Page(current, [Note(1)]), SqlNoteFeedRefreshState.Ready, [])));
        using var edit = gate.AcquirePending(2, SqlPositionFeedFields.Note);
        Assert.True(gate.InvalidatePublication(current));
        Assert.False(gate.ConfirmPublished(new(current, Page(current, [Note(1)]), SqlNoteFeedRefreshState.Ready, [])));
        Assert.Same(current.Cursor, gate.Cursor);
        gate.Release(current);
        Assert.Null(gate.TryBegin());
        edit.Dispose();
        Assert.Null(gate.TryBegin());
    }

    private static SqlWriteIntent PositionIntent(SqlWriteFeedCursor cursor, long contract,
        params (long Id, string Field)[] fields)
    {
        var dependencies = fields.Select(f => f.Id).Distinct().Select(id =>
            new SqlWriteExpectation(new(SqlWriteEntity.Position, id, "system_id"), SqlWriteValue.From(11L)))
            .Append(new(new(SqlWriteEntity.System, 11, "contract_id"), SqlWriteValue.From(contract)));
        return new(Guid.NewGuid(), Guid.NewGuid(), "test_position",
            fields.Select(f => new SqlWriteChange(new(SqlWriteEntity.Position, f.Id, f.Field),
                SqlWriteValue.From("old"), SqlWriteValue.From("new"))),
            dependencies, protocolEpoch: cursor.ProtocolEpoch);
    }

    [Fact]
    public void IntentProtectionDerivesExactFieldMasksAndCoalescesFormulaAndPrice()
    {
        var cursor = Cursor();
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.All), cursor);
        using var protection = gate.AcquirePositionIntentPending(PositionIntent(cursor, 7,
            (1, "purchase_price"), (1, "formula_purchase_price"), (2, "note")));
        var ticket = gate.TryBegin()!;
        Assert.Equal(2, ticket.Pending.Count);
        Assert.Contains(ticket.Pending, pending => pending == (1L, SqlPositionFeedFields.PurchasePrice));
        Assert.Contains(ticket.Pending, pending => pending == (2L, SqlPositionFeedFields.Note));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1)])).State);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(2)])).State);
        protection.Dispose();
        gate.Release(ticket);
        Assert.Empty(gate.TryBegin()!.Pending);
    }

    [Fact]
    public void IntentProtectionRefusesForeignOrUnsupportedGroupWithoutPartialLease()
    {
        var cursor = Cursor();
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.Note), cursor);
        Assert.Throws<InvalidOperationException>(() => gate.AcquirePositionIntentPending(PositionIntent(cursor, 8, (1, "note"))));
        Assert.Throws<InvalidOperationException>(() => gate.AcquirePositionIntentPending(PositionIntent(Cursor(), 7, (1, "note"))));
        Assert.Throws<InvalidOperationException>(() => gate.AcquirePositionIntentPending(PositionIntent(cursor, 7, (1, "note"), (3, "note"))));
        Assert.Throws<InvalidOperationException>(() => gate.AcquirePositionIntentPending(PositionIntent(cursor, 7, (1, "note"), (2, "qty"))));
        Assert.Throws<InvalidOperationException>(() => gate.AcquirePositionIntentPending(PositionIntent(cursor, 7, (1, "unit"))));
        Assert.Empty(gate.TryBegin()!.Pending);
    }

    private static SqlWriteIntent ProcurementIntent(SqlWriteFeedCursor cursor, long contract, long row, long procurement,
        params string[] fields)
    {
        var old = SqlWriteValue.From("old");
        return new(Guid.NewGuid(), Guid.NewGuid(), "test_procurement",
            fields.Select(field =>
            {
                var original = field == "position_id" ? SqlWriteValue.From(row) : old;
                return new SqlWriteChange(new(SqlWriteEntity.Procurement, procurement, field), original, original);
            }),
            [new(new(SqlWriteEntity.Position, row, "system_id"), SqlWriteValue.From(11L)),
             new(new(SqlWriteEntity.System, 11, "contract_id"), SqlWriteValue.From(contract)),
             new(new(SqlWriteEntity.Position, row, "procurement_id"), SqlWriteValue.From(procurement)),
             new(new(SqlWriteEntity.Procurement, procurement, "position_id"), SqlWriteValue.From(row))],
            protocolEpoch: cursor.ProtocolEpoch);
    }

    [Fact]
    public void ProcurementIntentProtectsCompanionGroupsUsingExactBidirectionalIdentity()
    {
        var cursor = Cursor();
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2], SqlPositionFeedFields.ProcurementAll,
            [(91L, 1L), (92L, 2L)]), cursor);
        using var protection = gate.AcquireIntentPending(ProcurementIntent(cursor, 7, 1, 91, "order_ref", "stage"));
        var ticket = gate.TryBegin()!;
        Assert.Contains(ticket.Pending, pending => pending == (1L, SqlPositionFeedFields.OrderRef));
        Assert.Contains(ticket.Pending, pending => pending == (1L, SqlPositionFeedFields.ProcurementStage));
        Assert.Equal(2, ticket.Pending.Count);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, new SqlWriteTarget[] { new(SqlWriteEntity.Procurement, 91, "stage") })).State);
        Assert.Equal(SqlNoteFeedRefreshState.Ready,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, new SqlWriteTarget[] { new(SqlWriteEntity.Procurement, 92, "stage") })).State);
        Assert.Throws<InvalidOperationException>(() => gate.AcquireIntentPending(ProcurementIntent(cursor, 7, 2, 91, "note")));
        Assert.Throws<InvalidOperationException>(() => gate.AcquireIntentPending(ProcurementIntent(cursor, 8, 1, 91, "note")));
        Assert.Throws<InvalidOperationException>(() => gate.AcquireIntentPending(ProcurementIntent(cursor, 7, 1, 91, "position_id")));
        var narrow = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.OrderRef, [(91L, 1L)]), cursor);
        Assert.Throws<InvalidOperationException>(() => narrow.AcquireIntentPending(ProcurementIntent(cursor, 7, 1, 91, "order_ref", "stage")));
        Assert.Empty(narrow.TryBegin()!.Pending);
    }

    [Fact]
    public void FinancialIntentUsesConservativeRowMaskAndIndependentArticleMask()
    {
        var cursor = Cursor();
        var gate = new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForFinancialRows(7, [7, 9],
            new Dictionary<long, long> { [91] = 7 }, includeClientAmounts: true), cursor);
        var article = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "test_article",
            [new(new(SqlWriteEntity.Contract, 7, "pnr_cost"), SqlWriteValue.From(1d), SqlWriteValue.From(2d))],
            protocolEpoch: cursor.ProtocolEpoch);
        using var articleProtection = gate.AcquireIntentPending(article);
        using var supplier = gate.AcquireIntentPending(ProcurementIntent(cursor, 7, 7, 91, "supplier_id", "source"));
        var ticket = gate.TryBegin()!;
        Assert.Contains(ticket.Pending, pending => pending == (7L, SqlPositionFeedFields.PnrCost));
        Assert.Contains(ticket.Pending, pending => pending == (7L, SqlPositionFeedFields.Supplier));
        Assert.Contains(ticket.Pending, pending => pending == (7L, SqlPositionFeedFields.Quantity));
        Assert.DoesNotContain(ticket.Pending, pending => pending == (7L, SqlPositionFeedFields.ProcurementStage));
        Assert.Throws<InvalidOperationException>(() => gate.AcquireIntentPending(ProcurementIntent(cursor, 7, 7, 91, "order_ref")));
        Assert.Throws<InvalidOperationException>(() => gate.AcquireIntentPending(PositionIntent(cursor, 7, (7, "note"))));
        supplier.Dispose();
        gate.Release(ticket);
        Assert.Equal(new[] { (7L, SqlPositionFeedFields.PnrCost) }, gate.TryBegin()!.Pending);
    }

    [Fact]
    public void MarkupInputProtectsItsDisplayedCostDependencyAsWellAsSell()
    {
        var cursor = Cursor();
        var gate = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.All), cursor);
        var intent = PositionIntent(cursor, 7, (1, "work_sell"));
        var withCost = new SqlWriteIntent(intent.OperationId, intent.ClientSessionId, intent.Kind, intent.Changes,
            intent.Expectations.Append(new(new(SqlWriteEntity.Position, 1, "work_cost"), SqlWriteValue.From(10d))),
            protocolEpoch: cursor.ProtocolEpoch);
        using var protection = gate.AcquireIntentPending(withCost);
        var ticket = gate.TryBegin()!;
        Assert.Contains(ticket.Pending, pending => pending == (1L, SqlPositionFeedFields.WorkCost));
        Assert.Contains(ticket.Pending, pending => pending == (1L, SqlPositionFeedFields.WorkSell));
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, new SqlWriteTarget[] { new(SqlWriteEntity.Position, 1, "work_cost") })).State);
        var incomplete = new SqlNoteFeedPublicationGate(new(7, [1], SqlPositionFeedFields.WorkSell), cursor);
        Assert.Throws<InvalidOperationException>(() => incomplete.AcquireIntentPending(withCost));
        Assert.Empty(incomplete.TryBegin()!.Pending);
    }

    [Fact]
    public void DirectArticleProjectionRejectsForeignAndUnprojectedFields()
    {
        var cursor = Cursor();
        var gate = new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForTotalsArticles(7), cursor);
        SqlWriteIntent Article(long id, string field) => new(Guid.NewGuid(), Guid.NewGuid(), "test_article",
            [new(new(SqlWriteEntity.Contract, id, field), SqlWriteValue.From(1d), SqlWriteValue.From(2d))],
            protocolEpoch: cursor.ProtocolEpoch);
        Assert.Throws<InvalidOperationException>(() => gate.AcquireIntentPending(Article(8, "pnr_cost")));
        Assert.Throws<InvalidOperationException>(() => gate.AcquireIntentPending(Article(7, "smr_amount")));
        Assert.Throws<InvalidOperationException>(() => gate.AcquireIntentPending(Article(7, "smr_mode")));
        using var protection = gate.AcquireIntentPending(Article(7, "pnr_cost"));
        Assert.Equal(new[] { (7L, SqlPositionFeedFields.PnrCost) }, gate.TryBegin()!.Pending);
    }

    [Fact]
    public void OwnedNoteBootstrapRejectsUnrelatedServerCatalogNonceAndAuthenticationBeforeSql()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        const string server = @"(localdb)\GmcSqlConcur_1234abcd";
        const string catalog = "GmcSmetaPilot_SqlConcur_abcdef012345";
        string Cs(string dataSource, string database, bool integrated = true) =>
            new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
            {
                DataSource = dataSource, InitialCatalog = database, IntegratedSecurity = integrated
            }.ConnectionString;
        Assert.Throws<InvalidOperationException>(() => { _ = SqlPositionFeedBootstrap.CaptureOwnedNotesAsync(
            Cs("localhost", catalog), nonce, 7, [1], default); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlPositionFeedBootstrap.CaptureOwnedNotesAsync(
            Cs(server, "GmcSmetaPilot_other"), nonce, 7, [1], default); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlPositionFeedBootstrap.CaptureOwnedNotesAsync(
            Cs(server, catalog), "invalid", 7, [1], default); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlPositionFeedBootstrap.CaptureOwnedNotesAsync(
            Cs(server, catalog, false), nonce, 7, [1], default); });
        Assert.Throws<ArgumentException>(() => { _ = SqlPositionFeedBootstrap.CaptureOwnedNotesAsync(
            Cs(server, catalog), nonce, 7, [], default); });
    }

    [Fact]
    public async Task CancelledOwnedNoteBootstrapNeverOpensSql()
    {
        var cs = @"Data Source=(localdb)\GmcSqlConcur_1234abcd;Initial Catalog=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SqlPositionFeedBootstrap.CaptureOwnedNotesAsync(
            cs, "abcdef0123456789abcdef0123456789", 7, [1], cts.Token));
    }

}
