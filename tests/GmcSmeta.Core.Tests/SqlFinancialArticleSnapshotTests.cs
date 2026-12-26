using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFinancialArticleSnapshotTests
{
    private static SqlWriteFeedCursor Cursor() => new(Guid.NewGuid(), 10, 2, 1);

    private static SqlWriteFeedPage Page(SqlWriteFeedCursor cursor, params SqlWriteTarget[] targets)
    {
        var next = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 11, cursor.TrackingStartVersion, cursor.JournalTableObjectId);
        return new(next, [new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(), cursor.ProtocolEpoch,
            new string('A', 64), 11, targets)]);
    }

    [Theory]
    [InlineData("sum",true)]
    [InlineData("percent",false)]
    [InlineData("pos",false)]
    [InlineData("systems",true)]
    public void ColdArticleOpeningProvesFreshRootSetAndNativeOperandsTogether(string mode,bool vatTop)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,mode,1);
        var native=f.Write(SqlTotalsArticle.PnrAmount,20m);
        var nonce=native.Command.FixtureNonce!;
        var doc=native.Document!;
        decimal V(SqlTotalsArticle a)=>Money.FromDouble((double)f.Before[(int)a].Value!);
        var terms=new TotalsContract(doc.Id,"kp",doc.Form,doc.VatRate,mode,V(SqlTotalsArticle.SmrAmount),
            V(SqlTotalsArticle.SmrPercent),doc.Transport,doc.Pnr,doc.DiscountPercent);
        Totals.ClientRow Client(long id,double q,double p,double w)=>new(id,5,Money.FromDouble(q),Money.FromDouble(p),Money.FromDouble(w))
            {Native=Totals.NativeClientValues.Read(q,p,w)};
        var client=Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(terms,vatTop,vatTop,23.385m,2,
            [Client(42,3d,25.225d,1.53d),Client(43,2.5d,15.125d,2.337d)],doc));
        CostSummaryRow Row(long id,double q,double p)=>new CostSummaryRow(id,5,"M","pc",Money.FromDouble(q),"",
            0m,Money.Amount(Money.FromDouble(q),Money.FromDouble(p)),0m,0m,true,false,true,true,
            null,Money.FromDouble(p),null,null,false,null,false,false){ProcurementIdentityKnown=true}.CaptureNativeSaleInputs(q,p);
        var extras=new List<(string,decimal,decimal,string)>{("materials",12.005m,0m,"mat"),("works",4.337m,0m,"works")};
        var notes=new List<string>();
        CostArticleProjection.Append(extras,notes,V(SqlTotalsArticle.PnrCost),doc.Pnr,V(SqlTotalsArticle.TransportCost),doc.Transport,
            V(SqlTotalsArticle.ConsumablesCost),V(SqlTotalsArticle.OtherCost),V(SqlTotalsArticle.ReserveCost));
        SqlFinancialArticleSnapshot? Open(IReadOnlyList<CostSummaryRow> rows,bool headerOnly)
        {
            var summary=new CostSummaryData([(5L,"Section",false)],rows,extras,notes,doc.Smr)
                {DocumentTotals=doc,RoundClientRows=vatTop};
            var amounts=CostSummaryAmounts.PrepareSnapshot(summary);
            var opening=new SqlServerCostTotals.SummaryOpening(nonce,summary,new TagRules(),null);
            var owned=new SqlServerCostTotals.OwnedTotals(f.Grid,native.Before,native.Published,native.Kinds,false)
                {Document=doc,Opening=opening};
            return SqlFinancialArticleSnapshot.FromOpening(owned,amounts,client,nonce,default,headerOnly);
        }
        var a=Row(42,3d,25.225d);var b=Row(43,2.5d,15.125d);
        var drift=Row(42,3d,Math.BitIncrement(25.225d));
        Assert.Equal(a.UPrice,drift.UPrice);
        Assert.NotEqual(a.NativeSaleValues,drift.NativeSaleValues);
        foreach(var headerOnly in new[]{true,false})
        {
            var exact=Assert.IsType<SqlFinancialArticleSnapshot>(Open([a,b],headerOnly));
            Assert.True(exact.View.FinancialRows!.SetEquals([42L,43L]));
            Assert.Same(doc,exact.Summary.DocumentTotals);
            Assert.Same(a,exact.Summary.Rows[0]);
            Assert.Null(Open([a,a],headerOnly));
            Assert.Null(Open([a],headerOnly));
            Assert.Null(Open([a,Row(44,2.5d,15.125d)],headerOnly));
            Assert.Null(Open([drift,b],headerOnly));
        }
    }

    [Fact]
    public void SelectedFinancialFormulaOnlyChangeUsesSamePendingFence()
    {
        var cursor=Cursor();
        var gate=new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForFinancialRows(7,[7L,9L],includeClientAmounts:true),cursor);
        var selected=new Dictionary<long,SqlPositionFeedFields>{[7]=SqlPositionFeedFields.Numeric};
        var page=Page(cursor,new(SqlWriteEntity.Position,7,"formula_qty"),new(SqlWriteEntity.Position,9,"work_cost"));
        using(var lease=gate.AcquireFinancialRowPending(7))
        {
            var pending=gate.TryBegin()!;
            Assert.Null(SqlOwnedFinancialCells.ChangedCells(pending,page,selected,default));
            gate.Release(pending);
        }
        var ticket=gate.TryBegin()!;
        var changed=SqlOwnedFinancialCells.ChangedCells(ticket,page,selected,default)!;
        Assert.Single(changed);
        Assert.Equal(SqlPositionFeedFields.Quantity,changed[7]);
        Assert.True(SqlFinancialArticleSnapshot.TryPlanWindow(cursor,page,new HashSet<long>{7,9},out var amounts,
            includeClientAmounts:true));
        Assert.Single(amounts);
        Assert.Equal(SqlPositionFeedFields.WorkCost,amounts[9]);
        Assert.Same(cursor,gate.Cursor);
        gate.Release(ticket);
    }

    [Fact]
    public void SelectedFormulaKeysPreserveMissingNullAndTextWithoutForeignValues()
    {
        var map=SqlWriteValue.From("""{"qty":"2*5","price":null,"private":"retain in SQL only"}""");
        var keys=SqlFormulaKeyEvidence.ReadSelected(map,["qty","price","purchase_price"]);
        Assert.Equal(3,keys.Count);
        Assert.Equal("2*5",SqlScopedNumericCell.DisplayEvidence(SqlWriteValue.From(10d),keys["qty"]));
        Assert.Equal("null",keys["price"].Value);
        Assert.Null(keys["purchase_price"].Value);
        Assert.Equal("12.5",SqlScopedNumericCell.DisplayEvidence(SqlWriteValue.From(12.5d),keys["price"]));
        Assert.Equal("",SqlScopedNumericCell.DisplayEvidence(SqlWriteValue.From(null),keys["purchase_price"]));
        Assert.DoesNotContain("private",keys.Keys);
        Assert.Throws<InvalidDataException>(()=>SqlFormulaKeyEvidence.ReadSelected(SqlWriteValue.From("""{"qty":"1","QTY":"2"}"""),["qty"]));
    }

    [Fact]
    public void FinancialSelectionRefusesOrdinaryTargetBeforeNetwork()
    {
        const string cs="Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        const string nonce="abcdef0123456789abcdef0123456789";
        Assert.Throws<InvalidOperationException>(() => { _ = SqlOwnedFinancialCells.CaptureAsync(cs,nonce,7,[1L],SqlPositionFeedFields.Numeric,default); });
    }

    [Fact]
    public void FinancialEditableSelectionIsBoundedBeforeTransport()
    {
        const string cs=@"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        const string nonce="abcdef0123456789abcdef0123456789";
        var visited=0;
        IEnumerable<long> TooMany()
        {
            while(true) yield return ++visited;
        }
        Assert.Throws<ArgumentException>(() => { _ = SqlOwnedFinancialCells.CaptureAsync(cs,nonce,7,TooMany(),SqlPositionFeedFields.Numeric,default); });
        Assert.Equal(33,visited);
        Assert.Throws<ArgumentException>(() => { _ = SqlOwnedFinancialCells.CaptureAsync(cs,nonce,7,[1L,1L],SqlPositionFeedFields.Numeric,default); });
        Assert.Throws<ArgumentException>(() => { _ = SqlOwnedFinancialCells.CaptureAsync(cs,nonce,7,[1L],SqlPositionFeedFields.Note,default); });
    }

    [Fact]
    public void CompleteWindowAcceptsOnlyInternalArticlesAndNonfinancialNotes()
    {
        var cursor = Cursor();
        Assert.True(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, Page(cursor,
            new(SqlWriteEntity.Contract, 7, "transport_cost"),
            new(SqlWriteEntity.Contract, 8, "reserve_cost"),
            new(SqlWriteEntity.Position, 9, "note"),
            new(SqlWriteEntity.Procurement, 10, "note"))));
        Assert.True(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(cursor, [])));
        Assert.True(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Trash, 17, "snapshot"))));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Trash, 17, "unknown"))));
        foreach (var field in new[] { "pnr_amount", "transport_amount", "smr_amount", "smr_percent" })
        {
            var foreign = Page(cursor, new SqlWriteTarget(SqlWriteEntity.Contract, 8, field));
            Assert.True(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, foreign, null, out var rows,
                contractId: 7));
            Assert.Empty(rows);
            // Without exact identity, or for the displayed contract, fail closed.
            Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, foreign));
            Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, foreign, null, out _,
                contractId: 8));
        }
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Contract, 8, "smr_mode")), null, out _,
            contractId: 7));
    }

    [Theory]
    [InlineData(SqlWriteEntity.Position, "purchase_price")]
    [InlineData(SqlWriteEntity.Position, "qty")]
    [InlineData(SqlWriteEntity.Position, "cost_note")]
    [InlineData(SqlWriteEntity.Procurement, "cost_price")]
    [InlineData(SqlWriteEntity.Procurement, "supplier_id")]
    [InlineData(SqlWriteEntity.Contract, "smr_amount")]
    [InlineData(SqlWriteEntity.Contract, "locked")]
    [InlineData(SqlWriteEntity.Contract, "discount_percent")]
    public void AnyDependentTargetForcesFullRefresh(SqlWriteEntity entity, string field)
    {
        var cursor = Cursor();
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor,
            Page(cursor, new(SqlWriteEntity.Contract, 7, "pnr_cost"), new(entity, 9, field))));
    }

    [Fact]
    public void PartialOrStaleWindowCannotPublishFinancialSnapshot()
    {
        var cursor = Cursor();
        var partial = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 10, 2, 1, 12, 11, Guid.NewGuid());
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(partial, [], more: true)));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(partial, Page(partial, new SqlWriteTarget(SqlWriteEntity.Contract, 7, "pnr_cost"))));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(new SqlWriteFeedCursor(cursor.ProtocolEpoch, 9, 2, 1), [])));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(new SqlWriteFeedCursor(cursor.ProtocolEpoch, 11, 3, 1), [])));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(Cursor(), [])));
        Assert.False(SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(cursor, [], reason: "GuardChanged")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SqlFinancialArticleSnapshot.IsCompleteArticleWindow(cursor, new(cursor, []), cts.Token));
    }

    [Fact]
    public void CanonicalArticleLayoutRetainsOrderAndDistinguishesNullTransportFromZero()
    {
        var extra = new List<(string Name, decimal Cost, decimal Sell, string Kind)> {
            ("Прочие затраты на монтаж", 7m, 0m, "works"), ("Куплено вне КП", 8m, 0m, "mat")
        };
        var notes = new List<string>();
        CostArticleProjection.Append(extra, notes, 0m, 20m, null, 30m, 2m, 0m, 3m);
        Assert.Equal(new[] { "works", "mat", "pnr", "consumables", "reserve", "trans" }, extra.Select(e => e.Kind));
        Assert.Equal((0m, 20m), (extra[2].Cost, extra[2].Sell));
        Assert.Equal((0m, 30m), (extra[^1].Cost, extra[^1].Sell));
        Assert.Equal(CostArticleProjection.MissingTransportNote, Assert.Single(notes));
        extra.Clear(); notes.Clear();
        CostArticleProjection.Append(extra, notes, null, 0m, 0m, 30m, null, null, null);
        Assert.Equal("trans", Assert.Single(extra).Kind);
        Assert.Empty(notes);
        Assert.Null(CostArticleProjection.DisplayCost(null));
        Assert.Null(CostArticleProjection.DisplayCost(0m));
        Assert.Equal(1.234m, CostArticleProjection.DisplayCost(1.234m));
    }

    [Fact]
    public async Task CancelledFinancialBootstrapDoesNotOpenSql()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlFinancialArticleSnapshot.CaptureAsync("must not connect", 7, cts.Token));
    }
    [Fact]
    public void OptInFinancialWindowDeduplicatesPlanningGroupsAndRejectsUnknownRoot()
    {
        var cursor = Cursor();
        var roots = new HashSet<long> { 7, 9 };
        Assert.True(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, Page(cursor,
            new(SqlWriteEntity.Position, 7, "purchase_price"),
            new(SqlWriteEntity.Position, 7, "formula_purchase_price"),
            new(SqlWriteEntity.Position, 7, "work_cost"),
            new(SqlWriteEntity.Position, 9, "work_sell"),
            new(SqlWriteEntity.Contract, 7, "pnr_cost")), roots, out var rows));
        Assert.Equal(2, rows.Count);
        Assert.Equal(SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.WorkCost, rows[7]);
        Assert.Equal(SqlPositionFeedFields.WorkSell, rows[9]);
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Position, 8, "purchase_price")), roots, out _));
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Position, 7, "formulas")), roots, out _));
        var large = Enumerable.Range(1, 257).Select(i => (long)i).ToHashSet();
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, Page(cursor, large
            .Select(id => new SqlWriteTarget(SqlWriteEntity.Position, id, "work_cost")).ToArray()), large, out _));
    }

    [Fact]
    public void FinancialRowPendingUsesExistingOwnerFenceWithoutContractIdCollision()
    {
        var view = SqlNoteFeedView.ForFinancialRows(7, [7, 9]);
        var gate = new SqlNoteFeedPublicationGate(view, Cursor());
        gate.SetFinancialRowPending(7, true);
        var ticket = gate.TryBegin()!;
        Assert.Contains((7L, SqlPositionFeedFields.PurchasePrice), ticket.Pending.ToArray());
        Assert.DoesNotContain((7L, SqlPositionFeedFields.PnrCost), ticket.Pending.ToArray());
        gate.SetPending(7, SqlPositionFeedFields.PnrCost, true);
        Assert.Null(gate.TryBegin());
        Assert.False(gate.CanPublish(new(ticket, Page(ticket.Cursor), SqlNoteFeedRefreshState.Ready, [])));
        gate.Release(ticket);
        gate.SetFinancialRowPending(7, false);
        var next = gate.TryBegin()!;
        Assert.Contains((7L, SqlPositionFeedFields.PnrCost), next.Pending.ToArray());
        Assert.DoesNotContain((7L, SqlPositionFeedFields.PurchasePrice), next.Pending.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => gate.SetFinancialRowPending(8, true));
    }

    [Fact]
    public void FinancialProcurementWindowRoutesActualIdsAndKeepsUnknownScopesConservative()
    {
        var cursor = Cursor();
        var roots = new HashSet<long> { 7, 9 };
        var map = new Dictionary<long, long> { [99] = 7, [7] = 9 };
        Assert.True(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, Page(cursor,
            new(SqlWriteEntity.Position, 7, "work_cost"),
            new(SqlWriteEntity.Procurement, 99, "cost_price"),
            new(SqlWriteEntity.Procurement, 99, "supplier_id"),
            new(SqlWriteEntity.Procurement, 99, "source"),
            new(SqlWriteEntity.Procurement, 7, "invoice_ref")), roots, out var rows, procurements: map));
        Assert.Single(rows);
        Assert.Equal(SqlPositionFeedFields.WorkCost | SqlPositionFeedFields.FactCost | SqlPositionFeedFields.Supplier, rows[7]);
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Procurement, 9, "cost_price")), roots, out _, procurements: map));
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Procurement, 99, "position_id")), roots, out _, procurements: map));
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Supplier, 99, "name")), roots, out _, procurements: map));
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor,
            Page(cursor, new SqlWriteTarget(SqlWriteEntity.Procurement, 99, "cost_price")), roots, out _));
    }

    [Fact]
    public void FinancialProcurementMembershipAndPendingAreExact()
    {
        Assert.Throws<ArgumentException>(() => SqlNoteFeedView.ForFinancialRows(7, [7, 9],
            new Dictionary<long, long> { [99] = 8 }));
        Assert.Throws<ArgumentException>(() => SqlNoteFeedView.ForFinancialRows(7, [7, 9],
            new Dictionary<long, long> { [99] = 7, [100] = 7 }));
        var map = new Dictionary<long, long> { [99] = 7 };
        var view = SqlNoteFeedView.ForFinancialRows(7, [7, 9], map);
        map[99] = 9;
        Assert.Equal(7L, view.FinancialProcurements![99]);
        Assert.Equal(99L, view.FinancialProcurementsByRow![7]);
        var gate = new SqlNoteFeedPublicationGate(view, Cursor());
        gate.SetFinancialRowPending(7, true);
        var ticket = gate.TryBegin()!;
        Assert.Contains((7L, SqlPositionFeedFields.FactCost), ticket.Pending.ToArray());
        Assert.Contains((7L, SqlPositionFeedFields.Supplier), ticket.Pending.ToArray());
        Assert.DoesNotContain((99L, SqlPositionFeedFields.FactCost), ticket.Pending.ToArray());
        Assert.DoesNotContain((7L, SqlPositionFeedFields.PnrCost), ticket.Pending.ToArray());
    }

    [Fact]
    public void ClientWindowRequiresOptInAndIgnoresOnlyExactFormulaKeyChanges()
    {
        var cursor = Cursor();
        var roots = new HashSet<long> { 7, 9 };
        var client = Page(cursor,
            new(SqlWriteEntity.Position, 7, "qty"),
            new(SqlWriteEntity.Position, 7, "formula_qty"),
            new(SqlWriteEntity.Position, 7, "price"),
            new(SqlWriteEntity.Position, 9, "work_price"));
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, client, roots, out _));
        Assert.True(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, client, roots, out var rows, includeClientAmounts: true));
        Assert.Equal(SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice, rows[7]);
        Assert.Equal(SqlPositionFeedFields.WorkPrice, rows[9]);
        Assert.True(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, Page(cursor,
            new(SqlWriteEntity.Position, 7, "formula_price"),
            new(SqlWriteEntity.Position, 9, "formula_work_price"),
            new(SqlWriteEntity.Position, 9, "formula_purchase_price")), roots, out var formulaOnly, includeClientAmounts: true));
        Assert.Empty(formulaOnly);
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, Page(cursor,
            new SqlWriteTarget(SqlWriteEntity.Position, 7, "formulas")), roots, out _, includeClientAmounts: true));
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(cursor, Page(cursor,
            new SqlWriteTarget(SqlWriteEntity.Position, 8, "formula_qty")), roots, out _, includeClientAmounts: true));
    }

    [Fact]
    public void Schema32FinancialCaptureRefusesNonOwnedTargetsBeforeNetwork()
    {
        const string cs = "Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        const string nonce = "abcdef0123456789abcdef0123456789";
        Assert.Throws<InvalidOperationException>(() => { _ = SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async(cs,nonce,7); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async(cs,nonce,0); });
    }

    [Fact]
    public async Task ClientPendingUsesSameGateAndRejectsClientModeWithoutRoots()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => SqlFinancialArticleSnapshot.CaptureAsync("must not connect", 7,
            includeClientAmounts: true));
        var view = SqlNoteFeedView.ForFinancialRows(7, [7, 9], includeClientAmounts: true);
        var gate = new SqlNoteFeedPublicationGate(view, Cursor());
        gate.SetFinancialRowPending(7, true);
        var ticket = gate.TryBegin()!;
        Assert.Contains((7L, SqlPositionFeedFields.Quantity), ticket.Pending.ToArray());
        Assert.Contains((7L, SqlPositionFeedFields.SalePrice), ticket.Pending.ToArray());
        Assert.Contains((7L, SqlPositionFeedFields.WorkPrice), ticket.Pending.ToArray());
        Assert.DoesNotContain((7L, SqlPositionFeedFields.PnrCost), ticket.Pending.ToArray());
        gate.Release(ticket);
        gate.SetFinancialRowPending(7, false);
        Assert.Empty(gate.TryBegin()!.Pending.ToArray());
    }

}
