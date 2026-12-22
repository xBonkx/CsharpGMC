using System.Data;
using System.Collections.ObjectModel;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class PreparedBulkEstimateGroupTests
{
    private readonly string nonce = Guid.NewGuid().ToString("N");
    private readonly Guid epoch = Guid.NewGuid(), session = Guid.NewGuid();
    private const int Other = 20_000;
    private const SqlPositionNumericField Buy = SqlPositionNumericField.PurchasePrice, Qty = SqlPositionNumericField.Quantity,
        Sale = SqlPositionNumericField.SalePrice, Work = SqlPositionNumericField.WorkPrice;
    private static readonly string key = EstimateGroups.Key("Группа","шт");
    private static SqlWriteValue V(object? v) => SqlWriteValue.From(v);
    private static string Name(long id) => id != Other ? "Группа" : "Другая строка";
    private Row Root(long id) => new(id,3,null,null,false,V(Name(id)),V("шт"),V(null),V(0.5d),V(null),V(null),V(null));
    private SqlSectionIdentity Owner => new(5,2,epoch,"","kp",null,null,null,"",null,null,null,false,true);
    private SqlEstimateIdentityOriginal Snapshot(IEnumerable<Row> roots, SqlSectionIdentity? owner = null) =>
        new(nonce,owner ?? Owner,roots);
    private SqlScopedNumericCell Cell(long id, SqlPositionNumericField field, double? value, string? formula = null)
    {
        using var table = new DataTable();
        Type[] schema = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for (var i = 0; i < schema.Length; i++) table.Columns.Add($"c{i}",schema[i]);
        table.Rows.Add(epoch,3L,2L,Name(id),"шт",DBNull.Value,"","КП","Раздел","");
        using var reader = table.CreateDataReader(); reader.Read();
        return new(new(reader,5,id,schema32Fixture: true),field,V(value),V(formula));
    }
    private static SqlWriteExecutionResult Confirm(SqlWriteIntent i) => new(SqlWriteExecutionState.ConfirmedApplied,
        new(i,i.Changes.Select(w => new SqlWriteAppliedChange(w.Target,w.Expected,w.Desired))));

    private EstimateDocument Document(int count, bool roundRows)
    {
        var section = new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,0m,null,false,"") { SystemId = 3 };
        var rows = Enumerable.Range(1,count).Append(Other).Select(i => new EstimateRow(RowKind.Position,1,i,i,false,"",
            Name(i),"шт",0.5m,2m,1m,null,false,"") { SystemId = 3, WorkPrice = 4m }).ToArray();
        var doc = new EstimateDocument(5,"","","","","",0m,false,false,"",1,rows.Length,[section,..rows],rows,
            new ContractTotals(5,"kp","",0m,0m,0m,0m,0m,0m,rows.Length)) { RoundRows = roundRows, SmrMode = "pos" };
        return EstimateDeletePreview.Calculate(doc,doc.Rows,roundRows);
    }

    [Theory]
    [InlineData(33,Sale,Qty,true,false)]
    [InlineData(127,Work,Sale,false,false)]
    [InlineData(257,Buy,Work,false,false)]
    [InlineData(128,Sale,Work,false,true)]
    public async Task EntireBulkGroupAndOneIndependentLeafShareTheRealFifo(
        int count,SqlPositionNumericField field,SqlPositionNumericField nextField,bool roundRows,bool unknown)
    {
        var ids = Enumerable.Range(1,count).Select(i => (long)i).ToArray();
        var roots = ids.Append(Other).Select(Root).ToArray();
        var snapshot = Snapshot(roots);
        var doc = Document(count,roundRows);
        var native = new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach (var id in ids.Append(Other))
        {
            var qty = Cell(id,Qty,0.5);
            native[(id,"qty")] = qty;
            foreach (var (f,value) in new (SqlPositionNumericField,double?)[] {
                (Sale,2d),(Work,4d),(Buy,null),(SqlPositionNumericField.ManualArea,null) })
                native[(id,SqlPositionNumericPolicy.Column(f))] = new(qty.Identity,f,V(value),V(null));
        }
        var published = new ReadOnlyDictionary<(long,string),SqlScopedNumericCell>(native);
        var column = SqlPositionNumericPolicy.Column(field);
        var originals = ids.Select(id => native[(id,column)]).ToArray();
        var initial = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,originals,Guid.NewGuid(),session,
            ids.ToDictionary(id => id,_ => "2.00999951"),Guid.NewGuid(),SqlCostGroupOriginal.FromOwnedEstimate(originals,key),
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        SqlPurchasePriceKeyCommand.PreparedEstimateGroup? Compute(SqlEstimateIdentityOriginal owner,decimal header) =>
            SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromBulk(initial,owner,key,doc,header,published);
        Assert.True(initial.IsOwnedFinancialSelection);
        Assert.Null(Compute(Snapshot(roots[..^2].Append(roots[^1])),count));
        Assert.Null(Compute(Snapshot(roots,Owner with { Locked = true }),count));
        Assert.Null(Compute(snapshot,count+0.01m));
        var proof = Assert.IsType<SqlPurchasePriceKeyCommand.PreparedEstimateGroup>(Compute(snapshot,count));
        var group = proof.Command;
        Assert.True(group.PreparedBulkChanged);
        Assert.True(group.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(2.01m,proof.Price);
        Assert.Equal(initial.Intent.OperationId,group.Intent.OperationId);
        Assert.Equal(initial.Intent.AtomicGroupId,group.Intent.AtomicGroupId);
        Assert.NotNull(group.Intent.AtomicGroupId);
        Assert.Contains(group.Intent.Expectations,e => e.Target.Field == "locked" && Equals(e.Expected.Value,false));
        var nextColumn = SqlPositionNumericPolicy.Column(nextField);
        var leaf = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,native[(Other,nextColumn)],Guid.NewGuid(),session,"8.00999951",
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        Assert.True(group.TryComposeIndependentEstimateNumber(leaf,[],published,out var following,out var shown,proof));
        Assert.Equal(8.01m,shown);
        Assert.False(group.TryComposeIndependentEstimateNumber(leaf,[],new ReadOnlyDictionary<(long,string),SqlScopedNumericCell>(native),out _,out _,proof));
        var overlap = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,native[(count,nextColumn)],Guid.NewGuid(),session,"8",
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        Assert.False(group.TryComposeIndependentEstimateNumber(overlap,[],published,out _,out _,proof));
        if (field == Buy) Assert.Null(proof.MoneyPreview);
        else
        {
            Assert.Equal(field == Sale ? 1.01m*count : count,proof.Amount);
            var expected = ids.Select(id => new EstimateEditPreview.Edit((int)id,column,"2.01")).ToList();
            var tail = new EstimateEditPreview.Edit(Other,nextColumn,"8.01");
            expected.Add(tail);
            var composed = EstimateEditPreview.TryCreate(proof.MoneyPreview!,[tail]);
            var reference = EstimateEditPreview.TryCreate(doc,expected);
            Assert.NotNull(composed);
            Assert.NotNull(reference);
            Assert.Equal(reference.Totals,composed.Totals);
            Assert.Equal(reference.Rows[0].Amount,composed.Rows[0].Amount);
            Assert.Equal(reference.PositionsInOrder.Select(r => r.Amount),composed.PositionsInOrder.Select(r => r.Amount));
        }
        var queueCalls = new List<Guid>();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,prepared =>
        {
            queueCalls.Add(prepared.Intent.OperationId);
            return Task.FromResult(unknown ? new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed) : Confirm(prepared.Intent));
        }));
        var first = queue.EnqueueScoped(SqlWriteExecutor.Prepare(group.Intent,group),gate.Reserve());
        var second = queue.EnqueueScoped(SqlWriteExecutor.Prepare(leaf.Intent,leaf),gate.Reserve());
        Assert.Equal(2,queue.PendingCount);
        Assert.Empty(queueCalls);
        hold.Dispose();
        var result = await Task.WhenAll(first,second).WaitAsync(TimeSpan.FromSeconds(10));
        if (unknown)
        {
            Assert.Equal(new[]{group.Intent.OperationId},queueCalls);
            Assert.True(result[0].UnknownCommit);
            Assert.Null(result[1].ScopedResult);
            Assert.Throws<InvalidOperationException>(() => group.CreateInverse(session,result[0].ScopedResult!,Guid.NewGuid()));
            return;
        }
        Assert.Equal(new[]{group.Intent.OperationId,leaf.Intent.OperationId},queueCalls);
        Assert.All(result,r => Assert.True(r.Saved));
        var groupResult = result[0].ScopedResult!;
        var leafResult = result[1].ScopedResult!;
        var receipt = groupResult.Receipt!;
        var after = new Dictionary<(long,string),SqlScopedNumericCell>(native);
        foreach (var (f,r) in new[] { (field,receipt),(nextField,leafResult.Receipt!) })
        foreach (var c in r.Changes.Where(c => c.Target.Field == SqlPositionNumericPolicy.Column(f)))
            after[(c.Target.Id,c.Target.Field)] = new(native[(c.Target.Id,c.Target.Field)].Identity,f,c.After,V(null));
        Assert.True(group.MatchesPreparedBulkReadback(snapshot,receipt,after));
        Assert.True(proof.Matches(after));
        Assert.True(following.Matches(after));
        SqlWriteNotification Event(SqlWriteReceipt r,int v) => SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,v);
        var page = new SqlWriteFeedPage(new(epoch,12,1,7),[Event(receipt,11),Event(leafResult.Receipt!,12)]);
        Assert.True(page.ProvesCellWrites(new(epoch,10,1,7),[receipt,leafResult.Receipt!]));
        var inverse = group.CreateInverse(session,groupResult,Guid.NewGuid());
        Assert.True(inverse.IsPreparedBulkEstimate);
        Assert.Equal(ids,inverse.Intent.Changes.Where(c => c.Target.Field == column).Select(c => c.Target.Id));
        Assert.All(leaf.CreateInverse(session,leafResult,Guid.NewGuid()).Intent.Changes,c => Assert.Equal(Other,c.Target.Id));
        after[(count,column)] = new(native[(count,column)].Identity,field,V(2.01d),V(null)); // same presentation, not exact SQL
        Assert.False(group.MatchesPreparedBulkReadback(snapshot,receipt,after));
        if (field != Buy)
        {
            after[(count,"qty")] = new(native[(count,"qty")].Identity,Qty,V(0.50000001d),V(null));
            Assert.False(proof.Matches(after));
        }
    }
}
