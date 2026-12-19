using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSummaryMarkupHistoryBoundaryTests
{
    private const long PeerId = 17;
    private static readonly SqlWriteTarget PeerQty = new(SqlWriteEntity.Position, PeerId, "qty");
    private static readonly SqlWriteTarget PeerSell = new(SqlWriteEntity.Position, PeerId, "work_sell");
    private static readonly SqlWriteTarget ActAmount = new(SqlWriteEntity.Act, 11, "smr_amount");
    private static SqlWriteTarget P(long id, string field) => new(SqlWriteEntity.Position, id, field);
    private static SqlWriteValue V(object? value) => SqlWriteValue.From(value);

    [Theory]
    [InlineData("pos")]
    [InlineData("sum")]
    public void OwnUndoAndRedoPreserveIndependentUnselectedPosition(string mode)
    {
        var forward = Forward(mode);
        var session = forward.Intent.ClientSessionId;
        var source = Confirm(forward);
        var current = With(Performed(forward), PeerQty, 4d);
        current = With(current, PeerSell, 9d);
        var undo = forward.CreateSummaryMarkupHistoryInverse(session, source, Guid.NewGuid(),
            new SqlFinancialGraphCommand.SummaryHistoryBasis(current));

        Assert.True(forward.IsSummaryMarkupHistory && undo.IsSummaryMarkupHistory);
        Assert.Equal(V(4d), undo.Original.Graph.Cells[PeerQty]);
        Assert.Equal(V(9d), undo.Original.Graph.Cells[PeerSell]);
        Assert.Equal(V(4d), undo.ExpectedGraph.Cells[PeerQty]);
        Assert.Equal(V(9d), undo.ExpectedGraph.Cells[PeerSell]);
        Assert.Equal(V(7.25d), undo.ExpectedGraph.Cells[P(3, "work_sell")]);
        Assert.Equal(V(18d), undo.ExpectedGraph.Cells[P(4, "work_sell")]);
        Assert.Equal(V(15d), undo.Original.Graph.Cells[P(3, "work_sell")]);
        Assert.Equal(V(30d), undo.Original.Graph.Cells[P(4, "work_sell")]);
        Assert.Equal(V(mode == "pos" ? 8d : 5.25d), undo.Original.Graph.Cells[ActAmount]);
        Assert.Equal(V(5.25d), undo.ExpectedGraph.Cells[ActAmount]);
        Assert.DoesNotContain(undo.Intent.Changes, change => change.Target == PeerQty || change.Target == PeerSell);
        Assert.Contains(undo.Intent.Changes, change => change.Target == P(3, "work_sell") &&
            change.Expected.Equals(V(15d)) && change.Desired.Equals(V(7.25d)));
        Assert.Equal(undo.Intent.Changes.Count, undo.Intent.Changes.Select(change => change.Target).Distinct().Count());
        Assert.Equal(V(SqlLinkedFinancialGraph.Digest(current.Graph)),
            undo.Intent.Expectations.Single(x => x.Target.Field == "financial_graph").Expected);

        var undoReceipt = Confirm(undo);
        var stored = SqlWriteReceiptCodec.Encode(undoReceipt.Receipt!);
        var recovered = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            SqlWriteReceiptCodec.Decode(stored, undo.Intent));
        var afterUndo = undo.Original with { Graph = undo.ExpectedGraph };
        var redo = undo.CreateSummaryMarkupHistoryInverse(session, recovered, Guid.NewGuid(),
            new SqlFinancialGraphCommand.SummaryHistoryBasis(afterUndo));

        Assert.True(redo.IsSummaryMarkupHistory);
        Assert.Equal(V(4d), redo.ExpectedGraph.Cells[PeerQty]);
        Assert.Equal(V(9d), redo.ExpectedGraph.Cells[PeerSell]);
        Assert.Equal(V(15d), redo.ExpectedGraph.Cells[P(3, "work_sell")]);
        Assert.Equal(V(30d), redo.ExpectedGraph.Cells[P(4, "work_sell")]);
        Assert.Equal(V(mode == "pos" ? 8d : 5.25d), redo.ExpectedGraph.Cells[ActAmount]);
        var final = With(forward.ExpectedGraph, PeerQty, 4d);
        final = With(final, PeerSell, 9d);
        Assert.True(SqlLinkedFinancialGraph.Same(final, redo.ExpectedGraph));
        Assert.True(undo.MatchesReadback(undo.Original with { Graph = undo.ExpectedGraph }));
        Assert.False(undo.MatchesReadback(undo.Original with { Graph = With(undo.ExpectedGraph, P(3, "work_sell"), 16d) }));
        Assert.False(undo.MatchesReadback(undo.Original with { Graph = With(undo.ExpectedGraph, PeerQty, 5d) }));
        Assert.NotNull(SqlWriteExecutor.Prepare(redo.Intent, redo));
    }

    [Theory]
    [InlineData("pos")]
    [InlineData("sum")]
    public void PublishedReadbackAllowsIndependentUnselectedDriftOnly(string mode)
    {
        var forward = Forward(mode);
        var source = Confirm(forward);
        var forwardReceipt = source.Receipt!;
        var current = With(Performed(forward), PeerQty, 4d);
        current = With(current, PeerSell, 9d);
        Assert.True(forward.MatchesSummaryMarkupHistoryEvidence(current, forwardReceipt));
        Assert.False(forward.MatchesSummaryMarkupHistoryEvidence(
            With(current, P(3, "work_sell"), 16d), forwardReceipt));
        Assert.False(forward.MatchesSummaryMarkupHistoryEvidence(
            With(current, P(4, "work_sell"), 31d), forwardReceipt));
        Assert.False(forward.MatchesSummaryMarkupHistoryEvidence(
            With(current, new(SqlWriteEntity.Contract, 1, "smr_mode"), mode == "pos" ? "sum" : "pos"),
            forwardReceipt));
        Assert.Equal(mode == "sum", forward.MatchesSummaryMarkupHistoryEvidence(
            With(current, ActAmount, 7d), forwardReceipt));

        var undo = forward.CreateSummaryMarkupHistoryInverse(forward.Intent.ClientSessionId, source,
            Guid.NewGuid(), new SqlFinancialGraphCommand.SummaryHistoryBasis(current));
        var undoReceipt = Confirm(undo).Receipt!;
        var afterUndo = undo.Original with { Graph = undo.ExpectedGraph };
        var laterPeer = With(afterUndo, PeerQty, 5d);
        Assert.True(undo.MatchesSummaryMarkupHistoryEvidence(laterPeer, undoReceipt));
        Assert.False(undo.MatchesSummaryMarkupHistoryEvidence(
            With(laterPeer, P(4, "work_sell"), 19d), undoReceipt));
        Assert.Equal(mode == "sum", undo.MatchesSummaryMarkupHistoryEvidence(
            With(laterPeer, new(SqlWriteEntity.ActLine, 21, "qty"), 9d), undoReceipt));
        Assert.False(forward.MatchesSummaryMarkupHistoryEvidence(current, undoReceipt));
    }

    [Theory]
    [InlineData("pos")]
    [InlineData("sum")]
    public void SelectedRowChangesRemainConflicts(string mode)
    {
        var forward = Forward(mode);
        foreach (var (target, value) in new (SqlWriteTarget, object?)[]
                 {
                     (P(3, "work_sell"), 16d),
                     (P(3, "work_cost"), 11d),
                     (P(3, "qty"), 9d),
                     (P(4, "work_sell"), 31d),
                     (P(4, "out_of_kp"), true)
                 })
        {
            var current = With(Performed(forward), PeerQty, 4d);
            current = With(current, target, value);
            Assert.Throws<SqlWriteDependencyException>(() => Undo(forward, current));
        }
    }

    [Fact]
    public void RealCalculationDependenciesRemainConflictsInPositionalMode()
    {
        var forward = Forward("pos");
        var lineQty = new SqlWriteTarget(SqlWriteEntity.ActLine, 21, "qty");
        var linePrice = new SqlWriteTarget(SqlWriteEntity.ActLine, 21, "work_price");
        var lineAct = new SqlWriteTarget(SqlWriteEntity.ActLine, 21, "act_id");
        var linePosition = new SqlWriteTarget(SqlWriteEntity.ActLine, 21, "position_id");
        var actSigned = new SqlWriteTarget(SqlWriteEntity.Act, 11, "signed");
        var actContract = new SqlWriteTarget(SqlWriteEntity.Act, 11, "contract_id");
        var mode = new SqlWriteTarget(SqlWriteEntity.Contract, 1, "smr_mode");
        foreach (var (target, value) in new (SqlWriteTarget, object?)[]
                 {
                     (lineQty, 3d),
                     (linePrice, 4d),
                     (lineAct, 12L),
                     (linePosition, PeerId),
                     (actSigned, true),
                     (ActAmount, 9d),
                     (actContract, 2L),
                     (mode, "sum")
                 })
        {
            var current = With(Performed(forward), PeerQty, 4d);
            current = With(current, target, value);
            Assert.Throws<SqlWriteDependencyException>(() => Undo(forward, current));
        }
    }

    [Fact]
    public void UnrelatedUnselectedActAndPositionChangesArePreserved()
    {
        var forward = Forward("pos");
        var current = With(Performed(forward), PeerQty, 4d);
        current = With(current, PeerSell, 9d);
        // An independent colleague edit may update its own unrelated act,
        // act-line, contract total or system total; none are owned here.
        current = With(current, new(SqlWriteEntity.Act, 12, "smr_amount"), 77d);
        current = With(current, new(SqlWriteEntity.ActLine, 31, "work_price"), 6d);
        current = With(current, new(SqlWriteEntity.ActLine, 31, "qty"), 2d);
        current = With(current, new(SqlWriteEntity.Contract, 1, "smr_amount"), 123d);
        current = With(current, new(SqlWriteEntity.System, 2, "smr_amount"), 45d);
        var undo = Undo(forward, current);
        Assert.Equal(V(4d), undo.ExpectedGraph.Cells[PeerQty]);
        Assert.Equal(V(9d), undo.ExpectedGraph.Cells[PeerSell]);
        Assert.Equal(V(77d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.Act, 12, "smr_amount")]);
        Assert.Equal(V(6d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, 31, "work_price")]);
        Assert.Equal(V(123d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.Contract, 1, "smr_amount")]);
        Assert.Equal(V(45d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.System, 2, "smr_amount")]);
        Assert.Equal(V(7.25d), undo.ExpectedGraph.Cells[P(3, "work_sell")]);
        Assert.Equal(V(5.25d), undo.ExpectedGraph.Cells[ActAmount]);
    }

    [Fact]
    public void SignedAndUnrelatedActLinesAreNotCalculationDependencies()
    {
        var forward = Forward("pos");
        var current = With(Performed(forward), PeerQty, 4d);
        // A signed act line on a selected position is not summed or updated.
        // An unrelated unsigned act line on another position is also untouched.
        current = With(current, new(SqlWriteEntity.ActLine, 32, "qty"), 5d);
        current = With(current, new(SqlWriteEntity.ActLine, 32, "work_price"), 12d);
        current = With(current, new(SqlWriteEntity.ActLine, 31, "qty"), 8d);
        current = With(current, new(SqlWriteEntity.Act, 12, "smr_amount"), 76d);
        var undo = Undo(forward, current);
        Assert.Equal(V(5d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, 32, "qty")]);
        Assert.Equal(V(12d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, 32, "work_price")]);
        Assert.Equal(V(8d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, 31, "qty")]);
        Assert.Equal(V(76d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.Act, 12, "smr_amount")]);
        Assert.Equal(V(7.25d), undo.ExpectedGraph.Cells[P(3, "work_sell")]);

        // Turning that signed act unsigned makes its selected-position line
        // enter the real positional calculation set, so undo must conflict.
        Assert.Throws<SqlWriteDependencyException>(() =>
            Undo(forward, With(current, new(SqlWriteEntity.Act, 13, "signed"), false)));
    }

    [Theory]
    [InlineData("sum")]
    public void SummaryModeDoesNotDependOnUnrelatedActs(string mode)
    {
        var forward = Forward(mode);
        var current = With(Performed(forward), PeerQty, 4d);
        current = With(current, new(SqlWriteEntity.ActLine, 21, "qty"), 8d);
        current = With(current, ActAmount, 99d);
        var undo = Undo(forward, current);
        Assert.Equal(V(4d), undo.ExpectedGraph.Cells[PeerQty]);
        Assert.Equal(V(8d), undo.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, 21, "qty")]);
        Assert.Equal(V(99d), undo.ExpectedGraph.Cells[ActAmount]);
        Assert.Equal(V(7.25d), undo.ExpectedGraph.Cells[P(3, "work_sell")]);
    }

    [Fact]
    public void WrongOwnerNonceAndNonSummaryReceiptCannotEnterTypedHistory()
    {
        var forward = Forward("pos");
        var current = With(Performed(forward), PeerQty, 4d);
        var session = forward.Intent.ClientSessionId;
        var ack = Confirm(forward);
        var basis = new SqlFinancialGraphCommand.SummaryHistoryBasis(current);
        Assert.Throws<SqlWriteDependencyException>(() => forward.CreateSummaryMarkupHistoryInverse(session, ack,
            Guid.NewGuid(), new SqlFinancialGraphCommand.SummaryHistoryBasis(current with { FixtureNonce = Guid.NewGuid().ToString("N") })));
        Assert.Throws<SqlWriteDependencyException>(() => forward.CreateSummaryMarkupHistoryInverse(session, ack,
            Guid.NewGuid(), new SqlFinancialGraphCommand.SummaryHistoryBasis(current with { Identity = current.Identity with { ObjectId = 77 } })));
        Assert.Throws<InvalidOperationException>(() => forward.CreateSummaryMarkupHistoryInverse(session,
            new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid(), basis));
        Assert.Throws<ArgumentException>(() => forward.CreateSummaryMarkupHistoryInverse(session, ack,
            forward.Intent.OperationId, basis));
        var ordinary = SqlFinancialGraphCommand.CreateSummaryMarkup(forward.Original, [3, 4], 50m,
            Guid.NewGuid(), session, group: null);
        Assert.True(ordinary.IsSummaryMarkupHistory);
        var other = SqlFinancialGraphCommand.CreateInline(forward.Original, 3, "purchase_price", "51",
            Guid.NewGuid(), Guid.NewGuid());
        Assert.False(other.IsSummaryMarkupHistory);
        Assert.Throws<SqlWriteDependencyException>(() => other.CreateSummaryMarkupHistoryInverse(
            other.Intent.ClientSessionId, Confirm(other), Guid.NewGuid(), basis));
    }

    [Fact]
    public void SummaryHistoryHelperOnlyPreparesAndHandsOffTheSameOwner()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.SummaryMarkupHistory.cs"));
        Assert.Contains("PrepareScopedSummaryMarkupHistoryAsync", app);
        Assert.Contains("ReadSummaryMarkupHistoryBasis", app);
        Assert.Contains("CreateSummaryMarkupHistoryInverse", app);
        Assert.Contains("CaptureOwnedProjectionCheckpoint", app);
        Assert.Contains("SqlLinkedFinancialGraph.Same(basis.Original.Graph, fresh.Original.Graph)", app);
        Assert.Contains("if (!ScopedHistoryReady(undo) || !Current())", app);
        Assert.Contains("handoffOwner(Current)", app);
        Assert.DoesNotContain("SubmitScopedEstimateAsync(", app);
        Assert.DoesNotContain("Reserve(", app);
        Assert.DoesNotContain("ExecutePrepared(", app);
        var discount = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedDiscount.cs"));
        Assert.Contains("SqlFinancialGraphCommand { IsSummaryMarkupHistory: true } summary", discount);
        Assert.Contains("await PrepareScopedSummaryMarkupHistoryAsync(undo, previous, summary, operation", discount);
        var publish = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.MaterialMarkup.cs"));
        Assert.Contains("MatchesSummaryMarkupHistoryReadback(connection, transaction, basis.Original, confirmedSummary.Receipt)", publish);
        Assert.Contains("SummaryMarkupHistoryReadbackOperation = confirmedSummary.Receipt.OperationId", publish);
        Assert.Contains("loaded.Financial?.SummaryMarkupHistoryReadbackOperation == pending.Receipt.OperationId", discount);
        var feed = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedSummaryFeed.cs"));
        Assert.Contains("financial.MaterialsPlannedPurchasePositionId is not null || financial.IsSummaryMarkupHistory", feed);
    }

    private static SqlFinancialGraphCommand Undo(SqlFinancialGraphCommand forward, SqlFinancialGraphOriginal current) =>
        forward.CreateSummaryMarkupHistoryInverse(forward.Intent.ClientSessionId, Confirm(forward), Guid.NewGuid(),
            new SqlFinancialGraphCommand.SummaryHistoryBasis(current));

    private static SqlFinancialGraphOriginal Performed(SqlFinancialGraphCommand command) =>
        command.Original with { Graph = command.ExpectedGraph };

    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command) =>
        new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(change => new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));

    private static SqlLinkedFinancialGraph.Snapshot With(SqlLinkedFinancialGraph.Snapshot graph,
        SqlWriteTarget target, object? value)
    {
        var cells = graph.Cells.ToDictionary(pair => pair.Key, pair => pair.Value);
        cells[target] = V(value);
        return new SqlLinkedFinancialGraph.Snapshot(graph.OwnerId, cells);
    }

    private static SqlFinancialGraphOriginal With(SqlFinancialGraphOriginal original,
        SqlWriteTarget target, object? value) => original with { Graph = With(original.Graph, target, value) };

    private static SqlFinancialGraphCommand Forward(string mode)
    {
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Set(SqlWriteEntity entity, long id, string field, object? value) =>
            cells[new(entity, id, field)] = V(value);
        Set(SqlWriteEntity.Contract, 1, "smr_mode", mode);
        Set(SqlWriteEntity.Contract, 1, "smr_amount", 100d);
        Set(SqlWriteEntity.Contract, 1, "locked", false);
        Set(SqlWriteEntity.System, 2, "contract_id", 1L);
        Set(SqlWriteEntity.System, 2, "smr_amount", 20d);
        foreach (var (id, cost, sell, qty, price, workPrice) in new (long, double, double, double, double, double)[]
                 {
                     (3, 10d, 7.25d, 2d, 4d, 2.5d),
                     (4, 20d, 18d, 1d, 5d, 3d),
                     (PeerId, 2d, 5d, 3d, 4d, 1.25d)
                 })
        {
            Set(SqlWriteEntity.Position, id, "system_id", 2L);
            Set(SqlWriteEntity.Position, id, "parent_id", null);
            Set(SqlWriteEntity.Position, id, "out_of_kp", false);
            Set(SqlWriteEntity.Position, id, "stage_src", null);
            Set(SqlWriteEntity.Position, id, "name", $"Позиция {id}");
            Set(SqlWriteEntity.Position, id, "unit", "шт");
            Set(SqlWriteEntity.Position, id, "qty", qty);
            Set(SqlWriteEntity.Position, id, "price", price);
            Set(SqlWriteEntity.Position, id, "purchase_price", 2d);
            Set(SqlWriteEntity.Position, id, "formulas", null);
            Set(SqlWriteEntity.Position, id, "work_price", workPrice);
            Set(SqlWriteEntity.Position, id, "work_cost", cost);
            Set(SqlWriteEntity.Position, id, "work_sell", sell);
        }
        Set(SqlWriteEntity.Act, 11, "contract_id", 1L);
        Set(SqlWriteEntity.Act, 11, "signed", false);
        Set(SqlWriteEntity.Act, 11, "smr_amount", 5.25d);
        Set(SqlWriteEntity.ActLine, 21, "act_id", 11L);
        Set(SqlWriteEntity.ActLine, 21, "position_id", 3L);
        Set(SqlWriteEntity.ActLine, 21, "qty", 2d);
        Set(SqlWriteEntity.ActLine, 21, "work_price", 2.5d);
        Set(SqlWriteEntity.ActLine, 21, "price", 4d);
        Set(SqlWriteEntity.ActLine, 22, "act_id", 11L);
        Set(SqlWriteEntity.ActLine, 22, "position_id", 4L);
        Set(SqlWriteEntity.ActLine, 22, "qty", 1d);
        Set(SqlWriteEntity.ActLine, 22, "work_price", 3d);
        Set(SqlWriteEntity.ActLine, 22, "price", 5d);
        // Unrelated unsigned act used only by the independent-edit test.
        Set(SqlWriteEntity.Act, 12, "contract_id", 1L);
        Set(SqlWriteEntity.Act, 12, "signed", false);
        Set(SqlWriteEntity.Act, 12, "smr_amount", 44d);
        Set(SqlWriteEntity.ActLine, 31, "act_id", 12L);
        Set(SqlWriteEntity.ActLine, 31, "position_id", 99L);
        Set(SqlWriteEntity.ActLine, 31, "qty", 1d);
        Set(SqlWriteEntity.ActLine, 31, "work_price", 5d);
        Set(SqlWriteEntity.ActLine, 31, "price", 3d);
        // Signed act line contains a selected position but is never recalculated.
        Set(SqlWriteEntity.Act, 13, "contract_id", 1L);
        Set(SqlWriteEntity.Act, 13, "signed", true);
        Set(SqlWriteEntity.Act, 13, "smr_amount", 33d);
        Set(SqlWriteEntity.ActLine, 32, "act_id", 13L);
        Set(SqlWriteEntity.ActLine, 32, "position_id", 3L);
        Set(SqlWriteEntity.ActLine, 32, "qty", 1d);
        Set(SqlWriteEntity.ActLine, 32, "work_price", 10d);
        Set(SqlWriteEntity.ActLine, 32, "price", 15d);

        var identity = new SqlSectionIdentity(1, 99, Guid.NewGuid(), "", "kp", null, null, null, "",
            null, null, null, false, true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity,
            new SqlLinkedFinancialGraph.Snapshot(1, cells));
        return SqlFinancialGraphCommand.CreateSummaryMarkup(original, [3, 4], 50m, Guid.NewGuid(), Guid.NewGuid());
    }
}
