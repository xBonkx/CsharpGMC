using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMaterialMarkupHistoryBoundaryTests
{
    private static readonly SqlWriteTarget Peer = P(17, "qty");
    private static readonly SqlWriteTarget Ks = new(SqlWriteEntity.ActLine, 101, "price");
    private static SqlWriteTarget P(long id, string field) => new(SqlWriteEntity.Position, id, field);
    private static SqlWriteValue V(object? value) => SqlWriteValue.From(value);

    [Theory]
    [InlineData("same",true)]
    [InlineData("advanced",false)]
    [InlineData("lost",false)]
    [InlineData("generation",false)]
    [InlineData("kinds",false)]
    [InlineData("missing-kind",false)]
    [InlineData("nonce",false)]
    [InlineData("owner",false)]
    [InlineData("linked-graph",false)]
    public void OnlyTheSameCompleteDisplayedGraphCanSpareAnUndoPreparationScan(string shape,bool expected)
    {
        var (command, _) = Markup();
        var retained = command.Original with { Graph = command.ExpectedGraph };
        var epoch = retained.Identity.ProtocolEpoch;
        var displayed = new SqlWriteFeedCursor(epoch,10,1,7);
        var kinds = new HashSet<string>{command.Kind};
        var enabled = shape == "missing-kind" ? new HashSet<string>() : shape == "kinds"
            ? new HashSet<string>{command.Kind,"other_adapter"} : kinds;
        var checkpoint = new SqlFeedSnapshot.OwnedProjectionCheckpoint(new(
            shape == "generation" ? Guid.NewGuid() : epoch,shape == "advanced" ? 11 : 10,1,7),
            enabled,false,shape == "lost");
        if (shape == "owner") retained = retained with { Identity = retained.Identity with { ObjectId = 99 } };
        if (shape == "linked-graph")
        {
            var cells = retained.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
            cells[new(SqlWriteEntity.Contract,18,"object_id")] = V(13L);
            retained = retained with { Graph = new(retained.Graph.OwnerId,cells) };
        }
        Assert.Equal(expected,command.CanReuseMaterialMarkupHistoryGraph(
            shape == "nonce" ? Guid.NewGuid().ToString("N") : command.FixtureNonce,
            retained,displayed,checkpoint,kinds));
    }

    [Theory]
    [InlineData("same",true)]
    [InlineData("foreign-session",false)]
    [InlineData("other-event",false)]
    [InlineData("other-target",false)]
    [InlineData("silent",false)]
    [InlineData("lost",false)]
    [InlineData("partial",false)]
    [InlineData("changed-native-basis",false)]
    [InlineData("acts",false)]
    public void PostMarkupGraphReuseRequiresTheExactOwnOnlyJournalAndNativeSource(string shape,bool expected)
    {
        var (command, _) = Markup(includeAct:shape=="acts");
        var retained = command.Original with { EstimateCells=true };
        var receipt = Confirm(command).Receipt!;
        var epoch = retained.Identity.ProtocolEpoch;
        var displayed = new SqlWriteFeedCursor(epoch,10,1,7);
        var end = new SqlWriteFeedCursor(epoch,11,1,7);
        var kinds = new HashSet<string>{command.Kind};
        var notification = new SqlWriteNotification(shape=="other-event"?Guid.NewGuid():receipt.OperationId,
            receipt.ClientSessionId,epoch,receipt.RequestFingerprint,11,
            shape=="other-target"?[P(99,"price")]:receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray());
        var page = new SqlWriteFeedPage(end,[notification],more:shape=="partial",silentJournalEntries:shape=="silent");
        var checkpoint = new SqlFeedSnapshot.OwnedProjectionCheckpoint(end,kinds,false,shape=="lost"){Window=page};
        if (shape=="changed-native-basis")
        {
            var cells = retained.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
            cells[Peer]=V(999d);
            retained=retained with {Graph=new(retained.Graph.OwnerId,cells)};
        }
        Assert.Equal(expected,command.CanAdvanceMaterialMarkupPublication(command.FixtureNonce,retained,displayed,
            checkpoint,kinds,receipt,shape=="foreign-session"?Guid.NewGuid():receipt.ClientSessionId));
    }

    [Fact]
    public void PostMarkupOperandsIncludeNativeQuantityBothPricesAndExactFormulaMap()
    {
        var (command,rows)=Markup(includeAct:false);
        var graph=command.ExpectedGraph;
        var current = rows.Select(row =>
        {
            SqlWriteValue Field(string name)=>graph.Cells[P(row.PositionId,name)];
            return row with {Quantity=Field("qty"),
                Sale=new(row.Sale.Identity,Field("price"),Field("formulas"),row.Sale.Field),
                Plan=new(row.Plan.Identity,Field("purchase_price"),Field("formulas"),row.Plan.Field)};
        }).ToArray();
        Assert.True(SqlFinancialGraphCommand.MatchesMaterialMarkupTerminalOperands(graph,current));
        var old = current[0];
        current[0]=old with {Quantity=null};
        Assert.False(SqlFinancialGraphCommand.MatchesMaterialMarkupTerminalOperands(graph,current));
        current[0]=old with {Quantity=V(Math.BitIncrement((double)old.Quantity!.Value!))};
        Assert.False(SqlFinancialGraphCommand.MatchesMaterialMarkupTerminalOperands(graph,current));
        current[0]=old with {Sale=rows[0].Sale};
        Assert.False(SqlFinancialGraphCommand.MatchesMaterialMarkupTerminalOperands(graph,current));
        current[0]=old with {Plan=new(old.Plan.Identity,V(999d),old.Plan.Formulas,old.Plan.Field)};
        Assert.False(SqlFinancialGraphCommand.MatchesMaterialMarkupTerminalOperands(graph,current));
    }

    [Fact]
    public void OwnUndoAndRedoCarryTheExactIndependentQuantityAndHistoricalActPrice()
    {
        var (forward, rows) = Markup();
        var session = forward.Intent.ClientSessionId;
        var source = Confirm(forward);
        var current = With(forward, Peer, 4d);
        var undo = Undo(forward, rows, current);
        Assert.True(forward.IsMaterialMarkupHistory && undo.IsMaterialMarkupHistory);
        Assert.Equal(60m, Total(current.Graph));
        Assert.Equal(53m, Total(undo.ExpectedGraph));
        Assert.Equal(V(42.25d), undo.ExpectedGraph.Cells[Ks]);
        Assert.Equal(forward.Original.Graph.Cells[P(15, "formulas")], undo.ExpectedGraph.Cells[P(15, "formulas")]);
        Assert.Equal(V(4d), undo.ExpectedGraph.Cells[Peer]);
        Assert.DoesNotContain(undo.Intent.Changes, change => change.Target == Peer);
        Assert.True(SqlLinkedFinancialGraph.Same(undo.Original.Graph, current.Graph));
        Assert.Equal(V(SqlLinkedFinancialGraph.Digest(current.Graph)),
            undo.Intent.Expectations.Single(x => x.Target.Field == "financial_graph").Expected);
        Assert.Contains(new SqlWriteScopeRequest(SqlPlainPositionRead.FieldScope(Peer, SqlWriteLockMode.Shared).Key,
            SqlWriteLockMode.Shared), SqlWriteExecutor.Prepare(undo.Intent, undo).DomainScope.Requests);

        var stored = SqlWriteReceiptCodec.Encode(Confirm(undo).Receipt!);
        var recovered = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, SqlWriteReceiptCodec.Decode(stored, undo.Intent));
        var redo = undo.CreateMaterialMarkupHistoryInverse(session, recovered, Guid.NewGuid(),
            Basis(rows, undo.Original with { Graph = undo.ExpectedGraph }));
        Assert.NotEqual(source.Receipt!.OperationId, undo.Intent.OperationId);
        Assert.NotEqual(undo.Intent.OperationId, redo.Intent.OperationId);
        Assert.False(SqlWriteReceipt.IsConfirmed(session, redo.Intent, recovered));
        Assert.Equal(60m, Total(redo.ExpectedGraph));
        Assert.True(SqlLinkedFinancialGraph.Same(current.Graph, redo.ExpectedGraph));
        Assert.Equal(V(0d), redo.ExpectedGraph.Cells[Ks]);
        Assert.True(undo.MatchesReadback(undo.Original with { Graph = undo.ExpectedGraph }));
        Assert.False(undo.MatchesReadback(With(undo, Peer, 5d)));
        Assert.False(undo.MatchesReadback(With(undo, Ks, 15d)));

        var old = forward.CreateInverse(session, source, Guid.NewGuid());
        Assert.False(old.IsMaterialMarkupHistory);
        Assert.True(SqlLinkedFinancialGraph.Same(old.Original.Graph, forward.ExpectedGraph));
        Assert.False(SqlLinkedFinancialGraph.Same(old.Original.Graph, current.Graph));
    }

    [Theory]
    [InlineData(15, "qty", 7d)]
    [InlineData(17, "formulas", "{\"qty\":\"=@15+1\"}")]
    [InlineData(16, "formulas", "{\"purchase_price\":\"=2*5\"}")]
    [InlineData(17, "parent_id", 15L)]
    [InlineData(17, "system_id", 99L)]
    [InlineData(17, "qty", null)]
    public void ExactSharedOperandsCannotBeRebased(long pos, string field, object? value)
    {
        var (forward, rows) = Markup();
        Assert.Throws<SqlWriteDependencyException>(() => Undo(forward, rows, With(forward, P(pos, field), value)));
    }

    [Fact]
    public void QuantitySpliceRejectsSharedGroupAndBothKindsOfHistoricalDependency()
    {
        var (oldFormula, r1) = Markup(aFormula: "{\"price\":\"=[17]+1\"}");
        Assert.False(oldFormula.ExpectedGraph.Cells[P(15, "formulas")].Value!.ToString()!.Contains("[17]"));
        Assert.Throws<SqlWriteDependencyException>(() => Undo(oldFormula, r1, With(oldFormula, Peer, 4d)));
        var (sameGroup, r2) = Markup(peerName: " КЛАПАН ");
        Assert.Throws<SqlWriteDependencyException>(() => Undo(sameGroup, r2, With(sameGroup, Peer, 4d)));
        var (linkedAct, r3) = Markup(bindPeerToAct: true);
        Assert.Throws<SqlWriteDependencyException>(() => Undo(linkedAct, r3, With(linkedAct, Peer, 4d)));
    }

    [Fact]
    public void FreshOperandsDoNotReplaceExactReceiptOrPermitWrongOwnerAndNativeRole()
    {
        var (f, rows) = Markup();
        var current = With(f, Peer, 4d);
        var basis = Basis(rows, current);
        var session = f.Intent.ClientSessionId;
        var ack = Confirm(f);
        foreach (var bad in new[]
        {
            basis with { PlainPeer = null },
            basis with { PlainPeer = new(P(17,"extra_json"), V("{\"m2\":1}")) },
            basis with { Operands = [rows[0], rows[1] with { Fact = V(0d) }] },
            basis with { Operands = [rows[0], rows[1] with { ProcurementId = 999 }] },
            basis with { Operands = [rows[0]] },
            basis with { Original = current with { FixtureNonce = Guid.NewGuid().ToString("N") } },
            basis with { Original = current with { Identity = current.Identity with { ObjectId = 77 } } }
        })
            Assert.Throws<SqlWriteDependencyException>(() => f.CreateMaterialMarkupHistoryInverse(session, ack, Guid.NewGuid(), bad));
        Assert.Throws<InvalidOperationException>(() => f.CreateMaterialMarkupHistoryInverse(session, new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid(), basis));
        Assert.Throws<InvalidOperationException>(() => f.CreateMaterialMarkupHistoryInverse(Guid.NewGuid(), ack, Guid.NewGuid(), basis));
        Assert.Throws<ArgumentException>(() => f.CreateMaterialMarkupHistoryInverse(session, ack, f.Intent.OperationId, basis));
    }

    [Fact]
    public void NonMaterialsReceiptCannotEnterTypedFactory()
    {
        var (f, rows) = Markup();
        var ordinary = SqlFinancialGraphCommand.CreateInline(f.Original, 15, "purchase_price", "51", Guid.NewGuid(), Guid.NewGuid());
        Assert.False(ordinary.IsMaterialMarkupHistory);
        Assert.Throws<SqlWriteDependencyException>(() => Undo(ordinary, rows, ordinary.Original with { Graph = ordinary.ExpectedGraph }));
        var old = ordinary.CreateInverse(ordinary.Intent.ClientSessionId, Confirm(ordinary), Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(ordinary.Original.Graph, old.ExpectedGraph));
    }

    [Fact]
    public void PeerRoleReadIsVersionedInSnapshotAndKeepsProtectionUnderTheWriter()
    {
        var visible = SqlFinancialGraphCommand.MaterialHistoryPeerSql(System.Data.IsolationLevel.Snapshot);
        var writer = SqlFinancialGraphCommand.MaterialHistoryPeerSql(System.Data.IsolationLevel.ReadCommitted);
        Assert.DoesNotContain("HOLDLOCK", visible);
        Assert.Contains("WITH(HOLDLOCK)", writer);
        Assert.Equal(visible, writer.Replace(" WITH(HOLDLOCK)", "", StringComparison.Ordinal));
        Assert.Contains("p.id=@position AND sy.contract_id=@owner", visible);
        Assert.Throws<InvalidOperationException>(() => SqlFinancialGraphCommand.MaterialHistoryPeerSql(System.Data.IsolationLevel.ReadUncommitted));
        var visibleOperands = SqlMaterialMarkupOriginal.MaterialOperandSql(snapshotRead: true);
        var writerOperands = SqlMaterialMarkupOriginal.MaterialOperandSql(snapshotRead: false);
        Assert.DoesNotContain("HOLDLOCK", visibleOperands);
        Assert.Contains("LEFT JOIN dbo.procurement pr WITH (HOLDLOCK)", writerOperands);
        Assert.Equal(visibleOperands, writerOperands.Replace(" WITH (HOLDLOCK)", "", StringComparison.Ordinal));
    }

    [Fact]
    public void MaterialsHistoryHelperOnlyPreparesAndHandsOffTheSameOwner()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.MaterialMarkup.cs"));
        var prepare = app[app.IndexOf("private async Task<SqlWritePreparedCommand> PrepareScopedMaterialMarkupHistoryAsync(", StringComparison.Ordinal)..
            app.IndexOf("private static ScopedFinancialBasis? ReadScopedFinancialBasisForMarkupPublication(", StringComparison.Ordinal)];
        Assert.Contains("CaptureMaterialsScalarHistoryOwner", prepare);
        Assert.Contains("ReferenceEquals(stack[^1].Result, previous.Result)", prepare);
        Assert.Contains("checkpoint.HistoryLost", prepare);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(displayed, observed), materialsObserved", prepare);
        Assert.Contains("checkpoint.Cursor.IsCompletedContinuationOf(floor)", prepare);
        Assert.Contains("basis.Original, displayed, checkpoint, displayedKinds, token",prepare);
        var history = File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlFinancialGraphCommand.MaterialMarkupHistory.cs"));
        Assert.Contains("TryReuseMaterialMarkupHistoryGraph(conn, tx, nonce, retained, displayed, checkpoint, displayedKinds, token)",history);
        Assert.Contains("?? SqlFinancialGraphOriginal.Capture(conn, tx, original.Identity.ContractId, nonce, token: token)",history);
        Assert.Contains("UnchangedCompanySummaryTermsSql",history);
        Assert.Contains("MatchesUnchangedCompanySummaryNative(reader, retained, token)",history);
        Assert.Contains("return new(current, ReadMaterialHistoryOperands(conn, tx, key)",history);
        Assert.Contains("peer is long id ? ReadMaterialHistoryPeer(conn, tx, id) : null",history);
        Assert.Contains("SqlLinkedFinancialGraph.Same(basis.Original.Graph, fresh.Original.Graph)", prepare);
        Assert.Contains("if (!ScopedHistoryReady(undo) || !Current())", prepare);
        Assert.Contains("handoffOwner(Current)", prepare);
        Assert.DoesNotContain("SubmitScopedEstimateAsync(", prepare);
        Assert.DoesNotContain("Reserve(", prepare);
        Assert.DoesNotContain("ExecutePrepared(", prepare);
        var publish = app[app.IndexOf("private static ScopedFinancialBasis? ReadScopedFinancialBasisForMarkupPublication(", StringComparison.Ordinal)..];
        Assert.Contains("ReadScopedFinancialBasis(connection, transaction", publish);
        Assert.Contains("MatchesMaterialMarkupHistoryReadback(connection, transaction, basis.Original, confirmed.Receipt)", publish);
        var fast = publish.IndexOf("tryOwnMarkup() is { } ownMarkup",StringComparison.Ordinal);
        Assert.True(fast>=0 && fast < publish.IndexOf("var basis = ReadScopedFinancialBasis(",StringComparison.Ordinal));
        var parent = File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.ScopedDiscount.cs"));
        Assert.Contains("probeCursor: checkCells || checkMarkup || checkWorkHistory || checkOrdinaryWork || checkGroupLabel ? requiredDisplayed",parent);
        Assert.Contains("ownMarkup.TryReadOwnMaterialMarkupPublicationGraph",parent);
        Assert.Contains("ReadMaterialHistoryOperands(conn,tx,materialMarkup!,includeQuantity:true,token:token)",history);
        Assert.Contains("MatchesMaterialMarkupTerminalOperands(expected,rows)",history);

    }

    private static SqlFinancialGraphCommand.MaterialHistoryBasis Basis(SqlMaterialMarkupOriginal[] rows,
        SqlFinancialGraphOriginal current) => new(current, rows, new(P(17,"extra_json"), V(null)));

    private static SqlFinancialGraphCommand Undo(SqlFinancialGraphCommand f, SqlMaterialMarkupOriginal[] rows,
        SqlFinancialGraphOriginal current) => f.CreateMaterialMarkupHistoryInverse(f.Intent.ClientSessionId,
            Confirm(f), Guid.NewGuid(), Basis(rows,current));

    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(c.Intent, c.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));

    private static SqlFinancialGraphOriginal With(SqlFinancialGraphCommand f, SqlWriteTarget target, object? value)
    {
        var cells = f.ExpectedGraph.Cells.ToDictionary(p => p.Key, p => p.Value);
        cells[target] = V(value);
        return f.Original with { Graph = new(f.ExpectedGraph.OwnerId, cells) };
    }

    private static decimal Total(SqlLinkedFinancialGraph.Snapshot g) => MaterialsTileTotals.Count(
        new[] { 15L, 16L, 17L }.Select(id => new CostMaterialsPosition(id, 14, null, "Материал", "шт",
            Convert.ToDecimal(g.Cells[P(id, "qty")].Value), Convert.ToDecimal(g.Cells[P(id, "price")].Value),
            null, null, "", "", "", false))).Rev;

    private static (SqlFinancialGraphCommand, SqlMaterialMarkupOriginal[]) Markup(string peerName = "Решётка",
        string aFormula = " { \"price\" : \"=10+5\" } ", bool bindPeerToAct = false, bool includeAct=true)
    {
        var epoch = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        const string plan = "{\"purchase_price\":\"=5+5\"}";
        SqlMaterialMarkupOriginal Row(long id, double retail, double expected, double? fact, string formula)
        {
            var native = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string field, object value) => typeof(SqlNoteWriteBaseline).GetField(
                "<" + field + ">k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(native, value);
            Set("ProtocolEpoch", epoch); Set("Schema32Fixture", true); Set("ContractId", 12L); Set("ObjectId", 13L);
            Set("SystemId", 14L); Set("PositionId", id); Set("Field", "note"); Set("Name", V("Клапан"));
            Set("Unit", V("шт")); Set("Form", V(null)); Set("CatalogId", V(null));
            return new(new(native, V(retail), V(formula), SqlPositionNumericField.SalePrice),
                new(native, V(expected), V(formula), SqlPositionNumericField.PurchasePrice), id + 100, V(fact));
        }

        SqlMaterialMarkupOriginal[] rows = [Row(15, 15, 50, 0, aFormula), Row(16, 9, 10, null, plan)];
        var key = SqlPurchasePriceKeyCommand.CreateOwnedMaterialMarkup(nonce, rows, Guid.NewGuid(), Guid.NewGuid(),
            2m, true, false, false, out var skipped, fullRootMembership: [15, 16, 17])!;
        Assert.Equal(0, skipped);
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Set(SqlWriteEntity e, long id, string f, object? v) => cells[new(e, id, f)] = V(v);
        foreach (var (id, name, qty, price, purchase, formulas) in new[]
            { (15L,"Клапан",1d,15d,50d,aFormula), (16L,"Клапан",2d,9d,10d,plan), (17L,peerName,3d,5d,2d,"{}") })
        {
            Set(SqlWriteEntity.Position,id,"name",name);
            Set(SqlWriteEntity.Position,id,"unit","шт");
            Set(SqlWriteEntity.Position,id,"system_id",14L);
            Set(SqlWriteEntity.Position,id,"qty",qty);
            Set(SqlWriteEntity.Position,id,"price",price);
            Set(SqlWriteEntity.Position,id,"purchase_price",purchase);
            Set(SqlWriteEntity.Position,id,"formulas",formulas);
            Set(SqlWriteEntity.Position,id,"parent_id",null);
            Set(SqlWriteEntity.Position,id,"out_of_kp",false);
            Set(SqlWriteEntity.Position,id,"stage_src",null);
        }
        Set(SqlWriteEntity.System,14,"contract_id",12L);
        Set(SqlWriteEntity.Contract,12,"object_id",13L);
        if (includeAct)
        {
            Set(SqlWriteEntity.Act,100,"signed",false);
            Set(SqlWriteEntity.Act,100,"contract_id",12L);
            Set(SqlWriteEntity.ActLine,101,"act_id",100L);
            Set(SqlWriteEntity.ActLine,101,"position_id",bindPeerToAct ? 17L : 15L);
            Set(SqlWriteEntity.ActLine,101,"price",42.25d);
        }
        else Set(SqlWriteEntity.Object,13,"archived",false);
        var identity = new SqlSectionIdentity(12,13,epoch,"КП","kp",null,null,null,"",null,null,null,false,true,null);
        var forward = SqlFinancialGraphCommand.CreateMaterialMarkup(new(nonce, identity, new(12,cells)), key);
        return (forward, rows);
    }
}
