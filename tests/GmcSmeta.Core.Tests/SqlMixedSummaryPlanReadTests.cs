using System.Xml.Linq;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMixedSummaryPlanReadTests
{
    private static readonly string[] Names = ["epoch","system_id","object_id","name","unit","catalog_item_id",
        "price","contract_name","system_name","form","purchase_price","formulas","procurement_id","fact","id"];
    private static object?[] Row(Guid epoch, long id, long? purchase, double? fact = null) =>
        [epoch, 2L, 3L, "Деталь", "шт", null, 2d, "КП", "Раздел", "kp", Math.BitIncrement(1d), "{}", purchase, fact, id];


    [Theory]
    [InlineData("positive")]
    [InlineData("sql-null")]
    [InlineData("uncaptured")]
    public void SummarySharedPacketReadsNativeQuantityForAbsentAndRetainedProcurement(string mode)
    {
        Guid epoch=Guid.NewGuid();long[] shown=[20,10,30];
        var selection=new SqlMaterialMarkupOriginal.SummarySelection(null!,1,shown,
            new Dictionary<long,long>{[10]=71},includeQuantity:true);
        Assert.True(selection.IncludeQuantity);
        using var cmd=new SqlCommand(SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,selection.IncludesIndependent,
            summaryQuantity:selection.IncludeQuantity));
        var quantity=cmd.CommandText;selection.AppendPurchased(cmd);
        // Same first statement and all native absence ranges, with one column
        // after extra_json; retained-procurement suffix still reads its own qty.
        Assert.Equal(SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,summaryOperands:true)
            .Replace("p.id,p.extra_json","p.id,p.extra_json,p.qty"),quantity);
        Assert.Equal(quantity+"\n"+SqlMaterialMarkupOriginal.MaterialOperandSql(true,includeQuantity:true),cmd.CommandText);
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,summaryQuantity:true));
        var selected=XElement.Parse((string)cmd.Parameters["@targets"].Value).Elements("t").ToArray();
        Assert.Equal(10L,(long)Assert.Single(selected).Attribute("id")!);
        string[] qtyNames=[..Names,"qty"];
        object?[] purchased=[..Row(epoch,10,71),Math.BitIncrement(8d)];
        string[] absentNames=mode=="uncaptured"?[..Names,"extra_json"]:[..Names,"extra_json","qty"];
        double? absentQty=mode=="positive"?Math.BitIncrement(6d):null;
        object?[] absent=mode=="uncaptured"?[..Row(epoch,20,null),"{}"]:[..Row(epoch,20,null),"{}",absentQty];
        using var prior=ScriptedReader.Of((absentNames,[absent]),(qtyNames,[purchased]));
        var operands=new SqlMaterialMarkupOriginal.OperandReader(1);
        var found=new Dictionary<long,SqlMaterialMarkupOriginal>();
        Assert.True(prior.Read());
        Assert.True(SqlFinancialGraphCommand.IsOrdinaryQuantityRow(prior,new SqlFeedProjectionBudget(),SqlMaterialMarkupOriginal.OperandColumns));
        if(mode=="uncaptured")
        {
            Assert.Throws<SqlWriteDependencyException>(()=>selection.ReadIndependent(prior,20,operands));
            // Even a previously decoded legacy operand with no raw quantity
            // cannot lend its map or enter the partial-completion handoff.
            found.Add(20,operands.Read(prior,20));
        }
        else found.Add(20,selection.ReadIndependent(prior,20,operands));
        Assert.False(prior.Read());
        Assert.True(selection.ReadPurchased(prior,found,operands,default));Assert.False(prior.NextResult());
        selection.Finish(found,epoch,operands);
        Assert.Null(selection.Complete);
        if(mode=="uncaptured") { Assert.Null(selection.MissingPositions(epoch));return; }
        Assert.Equal(new[]{30L},selection.MissingPositions(epoch));
        object?[] missing=[..Row(epoch,30,null),null];
        using var tail=ScriptedReader.Of((qtyNames,[missing]));
        var completed=selection.DecodeMissing(tail,[30],epoch,default);Assert.NotNull(completed);
        Assert.Same(found[20],completed[0]);Assert.Same(found[10],completed[1]);
        Assert.Equal(SqlWriteValue.From(absentQty),completed[0].Quantity);
        Assert.Equal(SqlWriteValue.From(Math.BitIncrement(8d)),completed[1].Quantity);
        Assert.Equal(SqlWriteValue.From(null),completed[2].Quantity); // SQL NULL, not an uncaptured scalar
        Assert.Equal(2,prior.MaterialOperandEpochReads);Assert.Equal(1,tail.MaterialOperandEpochReads);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("wrong-procurement")]
    [InlineData("missing-independent")]
    [InlineData("fact-even-zero")]
    [InlineData("wrong-epoch")]
    [InlineData("duplicate")]
    [InlineData("missing-purchased")]
    [InlineData("reordered")]
    public void MixedSelectionReadsOnlyPurchasedRemainderAndPublishesOnlyExactOrderedNativeSet(string mode)
    {
        var epoch = Guid.NewGuid();
        long[] shown = [20, 10, 30, 40];
        var purchases = new Dictionary<long,long> { [10] = 71, [40] = 79 };
        // Transport-free test of the command/result-set codec. Production only
        // enters it after Matches(actualSnapshotTransaction, owner) succeeds.
        var selection = new SqlMaterialMarkupOriginal.SummarySelection(null!, 1, shown, purchases);
        Assert.True(selection.IncludesIndependent);
        using var cmd = new SqlCommand(SqlFinancialGraphCommand.DirectCompanyQuantitySql(false, selection.IncludesIndependent));
        var quantityStatement = cmd.CommandText;
        selection.AppendPurchased(cmd);
        Assert.Equal(quantityStatement + "\n" + SqlMaterialMarkupOriginal.MaterialOperandSql(true), cmd.CommandText);
        var selected = XElement.Parse((string)cmd.Parameters["@targets"].Value)
            .Elements("t").Select(x => ((long)x.Attribute("id")!, (int)x.Attribute("n")!)).ToArray();
        Assert.Equal(new[] { (10L, 0), (40L, 1) }, selected);
        Assert.Equal(1L, cmd.Parameters["@contract"].Value);

        var first = Row(epoch, 10, mode == "wrong-procurement" ? 7 : 71, mode == "fact-even-zero" ? 0d : null);
        var last = Row(mode == "wrong-epoch" ? Guid.NewGuid() : epoch, 40, 79);
        object?[][] purchased = mode switch
        { "duplicate" => [first, first], "missing-purchased" => [first], "reordered" => [last,first], _ => [first,last] };
        using var reader = ScriptedReader.Of((Names, [Row(epoch, 30, null), Row(epoch, 20, null)]), (Names, purchased));
        var operands = new SqlMaterialMarkupOriginal.OperandReader(1);
        var found = new Dictionary<long,SqlMaterialMarkupOriginal>();
        while (reader.Read())
        {
            var id = reader.GetInt64(14);
            if (mode != "missing-independent" || id != 30) found.Add(id, operands.Read(reader, id));
        }
        if (mode is "duplicate" or "missing-purchased" or "reordered")
        {
            Assert.Throws<SqlWriteDependencyException>(() => selection.ReadPurchased(reader, found, operands, default));
            Assert.Null(selection.Complete);
            return;
        }
        Assert.True(selection.ReadPurchased(reader, found, operands, default));
        Assert.False(reader.NextResult());
        selection.Finish(found, epoch);
        if (mode != "ok") { Assert.Null(selection.Complete); return; }
        Assert.Equal(shown, selection.Complete!.Select(r => r.PositionId));
        Assert.Equal(4, reader.MaterialOperandEpochReads); // each native operand was decoded once across both sets
        Assert.All(selection.Complete, r => Assert.Equal(Math.BitIncrement(1d), r.Plan.Price.Value));
        Assert.Equal(new long?[] { null, 71, null, 79 }, selection.Complete.Select(r => r.ProcurementId));
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("wrong-procurement")]
    [InlineData("fact-even-zero")]
    [InlineData("wrong-epoch")]
    [InlineData("missing-purchased")]
    public void AllPurchasedKeepsQuantityReadNarrowAndJoinsTheExactPlanSet(string mode)
    {
        var epoch = Guid.NewGuid();
        long[] shown = [20,10];
        var selection = new SqlMaterialMarkupOriginal.SummarySelection(null!, 1, shown,
            new Dictionary<long,long> { [20] = 71, [10] = 79 });
        Assert.False(selection.IncludesIndependent);
        var quantity = SqlFinancialGraphCommand.DirectCompanyQuantitySql(false, selection.IncludesIndependent);
        Assert.Equal(SqlFinancialGraphCommand.DirectCompanyQuantitySql(false), quantity);
        Assert.Contains("SELECT p.id,p.extra_json FROM dbo.positions", quantity);
        Assert.DoesNotContain("@epoch", quantity);
        using var cmd = new SqlCommand(quantity);
        selection.AppendPurchased(cmd);
        Assert.Equal(quantity + "\n" + SqlMaterialMarkupOriginal.MaterialOperandSql(true), cmd.CommandText);
        var selected = XElement.Parse((string)cmd.Parameters["@targets"].Value)
            .Elements("t").Select(x => ((long)x.Attribute("id")!, (int)x.Attribute("n")!)).ToArray();
        Assert.Equal(new[] { (20L, 0), (10L, 1) }, selected);
        var first = Row(epoch, 20, mode == "wrong-procurement" ? 70L : 71L, mode == "fact-even-zero" ? 0d : null);
        var second = Row(mode == "wrong-epoch" ? Guid.NewGuid() : epoch, 10, 79);
        object?[][] purchased = mode == "missing-purchased" ? [first] : [first, second];
        using var reader = ScriptedReader.Of((["id","extra_json"], [[30L,"{}"]]), (Names, purchased));
        Assert.True(reader.Read());
        Assert.Equal(30L, reader.GetInt64(0)); // independent quantity outside the plan selection survives
        Assert.False(reader.Read());
        var found = new Dictionary<long,SqlMaterialMarkupOriginal>();
        var operands = new SqlMaterialMarkupOriginal.OperandReader(1);
        if (mode == "missing-purchased")
        {
            Assert.Throws<SqlWriteDependencyException>(() => selection.ReadPurchased(reader, found, operands, default));
            Assert.Null(selection.Complete);
            return;
        }
        Assert.True(selection.ReadPurchased(reader, found, operands, default));
        Assert.False(reader.NextResult());
        selection.Finish(found, epoch);
        if (mode != "ok") { Assert.Null(selection.Complete); return; }
        Assert.Equal(shown, selection.Complete!.Select(r => r.PositionId));
        Assert.Equal(2, reader.MaterialOperandEpochReads);
        Assert.All(selection.Complete, r => Assert.Equal(Math.BitIncrement(1d), r.Plan.Price.Value));
        Assert.Equal(new long?[] {71,79}, selection.Complete.Select(r => r.ProcurementId));
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("wrong-procurement")]
    [InlineData("fact-even-zero")]
    [InlineData("wrong-epoch")]
    [InlineData("missing-row")]
    [InlineData("duplicate-row")]
    [InlineData("extra-result")]
    public void ExactMixedCaptureCompletesOnlyTheMissingIndependentNativeRoot(string mode)
    {
        Guid epoch=Guid.NewGuid();
        long[] shown=[30,10,20,40];
        var selection=new SqlMaterialMarkupOriginal.SummarySelection(null!,1,shown,new Dictionary<long,long>{[10]=71,[40]=79});
        var operands=new SqlMaterialMarkupOriginal.OperandReader(1);
        using var prior=ScriptedReader.Of((Names,[Row(epoch,20,null)]),(Names,[Row(epoch,10,71),Row(epoch,40,79)]));
        var found=new Dictionary<long,SqlMaterialMarkupOriginal>();
        Assert.True(prior.Read());found.Add(20,operands.Read(prior,20));
        Assert.False(prior.Read());Assert.True(selection.ReadPurchased(prior,found,operands,default));
        Assert.False(prior.NextResult());
        selection.Finish(found,epoch,operands);
        Assert.Null(selection.Complete);
        Assert.Equal(new[]{30L},selection.MissingPositions(epoch));
        Assert.Null(selection.MissingPositions(Guid.NewGuid()));
        var missingRow=Row(mode=="wrong-epoch"?Guid.NewGuid():epoch,30,mode=="wrong-procurement"?81L:null,mode=="fact-even-zero"?0d:null);
        object?[][] missing=mode switch {"missing-row"=>[], "duplicate-row"=>[missingRow,missingRow], _=>[missingRow]};
        using var tail=mode=="extra-result"?ScriptedReader.Of((Names,missing),(Names,[])):ScriptedReader.Of((Names,missing));
        if(mode is "missing-row" or "duplicate-row")
            Assert.Throws<SqlWriteDependencyException>(()=>selection.DecodeMissing(tail,[30],epoch,default));
        else
        {
            var completed=selection.DecodeMissing(tail,[30],epoch,default);
            if(mode=="ok")
            {
                Assert.NotNull(completed);
                Assert.Equal(shown,completed.Select(r=>r.PositionId));
                Assert.Equal(new long?[]{null,71,null,79},completed.Select(r=>r.ProcurementId));
                Assert.Same(found[20],completed[2]);Assert.Same(found[10],completed[1]);Assert.Same(found[40],completed[3]);
                Assert.All(completed,r=>Assert.True(r.Plan.Price.MatchesNative(Math.BitIncrement(1d))));
                Assert.Equal(3,prior.MaterialOperandEpochReads);Assert.Equal(1,tail.MaterialOperandEpochReads);
                Assert.Same(completed,selection.Complete);
            }
            else Assert.Null(completed);
        }
        Assert.Null(selection.MissingPositions(epoch)); // native budget already consumed
        if(mode!="ok") Assert.Null(selection.Complete);
    }

    [Fact]
    public void LargeExactMixedCaptureReadsOnlyOneMissingOf2500NativeOperands()
    {
        Guid epoch=Guid.NewGuid();
        long[] shown=Enumerable.Range(1,2500).Select(id=>(long)id).ToArray();
        const long missingId=2499;
        var purchases=shown.Where(id=>id%2==0).ToDictionary(id=>id,id=>id+10000);
        var selection=new SqlMaterialMarkupOriginal.SummarySelection(null!,1,shown,purchases);
        var operands=new SqlMaterialMarkupOriginal.OperandReader(1);
        using var prior=ScriptedReader.Of(
            (Names,shown.Where(id=>id%2!=0 && id!=missingId).Select(id=>Row(epoch,id,null)).ToArray()),
            (Names,shown.Where(purchases.ContainsKey).Select(id=>Row(epoch,id,purchases[id])).ToArray()));
        var found=new Dictionary<long,SqlMaterialMarkupOriginal>();
        while(prior.Read())
        {
            long id=prior.GetInt64(14);
            found.Add(id,operands.Read(prior,id));
        }
        Assert.True(selection.ReadPurchased(prior,found,operands,default));
        Assert.False(prior.NextResult());
        Assert.Equal(2499,found.Count);
        selection.Finish(found,epoch,operands);
        Assert.Null(selection.Complete);
        Assert.Equal(new[]{missingId},selection.MissingPositions(epoch));
        using var tail=ScriptedReader.Of((Names,[Row(epoch,missingId,null)]));
        var complete=selection.DecodeMissing(tail,[missingId],epoch,default);
        Assert.NotNull(complete);
        Assert.Equal(shown,complete.Select(row=>row.PositionId));
        Assert.Equal(2499,prior.MaterialOperandEpochReads);
        Assert.Equal(1,tail.MaterialOperandEpochReads);
        foreach(var entry in complete)
        {
            Assert.True(entry.Plan.Price.MatchesNative(Math.BitIncrement(1d)));
            if(entry.PositionId!=missingId) Assert.Same(found[entry.PositionId],entry);
            Assert.Equal(purchases.TryGetValue(entry.PositionId,out var pr)?(long?)pr:null,entry.ProcurementId);
        }
        Assert.Null(selection.MissingPositions(epoch));
    }

    [Theory]
    [InlineData("wrong-procurement")]
    [InlineData("fact-zero")]
    [InlineData("epoch")]
    [InlineData("missing-purchased")]
    [InlineData("foreign")]
    public void IncompleteContradictoryOrMissingPurchasedProofNeverLendsItsSubset(string mode)
    {
        var epoch=Guid.NewGuid();var selection=new SqlMaterialMarkupOriginal.SummarySelection(null!,1,[10,20,30],
            new Dictionary<long,long>{[10]=71});
        var operands=new SqlMaterialMarkupOriginal.OperandReader(1);
        var independent=Row(mode=="epoch"?Guid.NewGuid():epoch,mode=="foreign"?50:20,null,mode=="fact-zero"?0d:null);
        object?[][] rows=mode=="missing-purchased"?[independent]:[independent,Row(epoch,10,mode=="wrong-procurement"?72:71)];
        using var reader=ScriptedReader.Of((Names,rows));
        var found=new Dictionary<long,SqlMaterialMarkupOriginal>();
        while(reader.Read())
        {
            var id=reader.GetInt64(14);found.Add(id,operands.Read(reader,id));
        }
        selection.Finish(found,epoch,operands);
        Assert.Null(selection.Complete);Assert.Null(selection.MissingPositions(epoch));
    }

    [Fact]
    public void MissingPlanOperandsShareTheOriginalCumulativeTextBudget()
    {
        var epoch=Guid.NewGuid();var ids=Enumerable.Range(1,10).Select(i=>(long)i).ToArray();
        var selection=new SqlMaterialMarkupOriginal.SummarySelection(null!,1,ids);
        var operands=new SqlMaterialMarkupOriginal.OperandReader(1);
        var large=new string(' ',900000)+"{}";
        object?[] Big(long id) { var row=Row(epoch,id,null);row[11]=large;return row; }
        using var prior=ScriptedReader.Of((Names,ids.Take(9).Select(Big).ToArray()));
        var found=new Dictionary<long,SqlMaterialMarkupOriginal>();
        while(prior.Read())
        {
            var id=prior.GetInt64(14);found.Add(id,operands.Read(prior,id));
        }
        selection.Finish(found,epoch,operands);
        Assert.Equal(new[]{10L},selection.MissingPositions(epoch));
        using var tail=ScriptedReader.Of((Names,[Big(10)]));
        Assert.Throws<SqlWriteDependencyException>(()=>selection.DecodeMissing(tail,[10],epoch,default));
        Assert.Null(selection.Complete);Assert.Null(selection.MissingPositions(epoch));
    }

    [Fact]
    public void AChangedDisplayedSelectionCannotConsumeEvenCompletedOrPartialNativePlanOperands()
    {
        var epoch=Guid.NewGuid();var selection=new SqlMaterialMarkupOriginal.SummarySelection(null!,1,[20,10],
            new Dictionary<long,long>{{10,71}});
        CostSummaryRow Shown(long id,long? procurement)=>new CostSummaryRow(id,2,"Деталь","шт",1m,"",1m,2m,0m,0m,
            false,false,false,false,1m,2m,null,null,false,1m,false,false)
            {ProcurementIdentityKnown=true,NativeProcurementId=procurement};
        CostSummaryRow[] shown=[Shown(20,null),Shown(10,71)];
        var operands=new SqlMaterialMarkupOriginal.OperandReader(1);
        using var prior=ScriptedReader.Of((Names,[Row(epoch,10,71)]));
        Assert.True(prior.Read());var found=new Dictionary<long,SqlMaterialMarkupOriginal>{{10,operands.Read(prior,10)}};
        selection.Finish(found,epoch,operands);
        Assert.Equal(new[]{20L},selection.MissingPositions(epoch));
        void ExactDisplayedOnly()
        {
            Assert.True(selection.MatchesDisplayedSelection(shown));
            Assert.False(selection.MatchesDisplayedSelection([shown[1],shown[0]]));
            Assert.False(selection.MatchesDisplayedSelection([shown[0]]));
            Assert.False(selection.MatchesDisplayedSelection([shown[0] with {Id=21},shown[1]]));
            Assert.False(selection.MatchesDisplayedSelection([shown[0] with {NativeProcurementId=72},shown[1]]));
            Assert.False(selection.MatchesDisplayedSelection([shown[0],shown[1] with {NativeProcurementId=72}]));
            Assert.False(selection.MatchesDisplayedSelection([shown[0],shown[1] with {ProcurementIdentityKnown=false}]));
            Assert.False(selection.MatchesDisplayedSelection([shown[0],shown[1] with {Fact=true,FactPrice=0m}]));
            Assert.False(selection.MatchesDisplayedSelection([shown[0],shown[1] with {FactPrice=0m}]));
        }
        ExactDisplayedOnly();
        using var tail=ScriptedReader.Of((Names,[Row(epoch,20,null)]));
        Assert.NotNull(selection.DecodeMissing(tail,[20],epoch,default));
        ExactDisplayedOnly();
    }

    [Fact]
    public void MixedNativePartialCompletionRunsInSameSnapshotBeforeCompleteFallback()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        Assert.NotNull(root);
        var summary=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.ScopedSummaryFeed.cs"));
        int paint=summary.IndexOf("displayReady?.Invoke(summary,borrowedAmounts,raw)",StringComparison.Ordinal);
        int shared=summary.IndexOf("shared?.ReadComplete(conn,tx,owner.ContractId,owner.ProtocolEpoch,candidates,token)",StringComparison.Ordinal);
        int fallback=summary.IndexOf("SqlMaterialMarkupOriginal.ReadCurrent(conn, tx, owner.ContractId",shared,StringComparison.Ordinal);
        Assert.True(paint>=0 && shared>paint && fallback>shared);
        var core=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlMaterialMarkupOriginal.cs"));
        Assert.Contains("!ReferenceEquals(current.Connection,connection) || captureEpoch!=epoch",core);
        Assert.Contains("!MatchesDisplayedSelection(displayed)",core);
        Assert.Contains("!ReferenceEquals(financial.Cursor,cursor)",summary);
        Assert.Contains("SqlMaterialMarkupOriginal.BindSummaryPlans(financial.Original,candidates,retained,token)",summary);
        Assert.Contains("SqlMaterialMarkupOriginal.BindSummaryPlans(financial.Original,candidates,rows,token)",summary);
        Assert.Contains("CreateOperandCommand(connection,current,owner,missing,snapshotRead:true,includeQuantity:includeQuantity,includeWork:includeWork)",core);
        Assert.Contains("ReadOperands(reader,missing,operands,token,includeQuantity,includeWork)",core);
        Assert.Contains("return Complete=OrderComplete(ids,found,procurements)",core);
        var admission=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlFinancialGraphCommand.CompanyQuantity.cs"));
        Assert.Contains("plans?.Finish(found, identity.ProtocolEpoch, operands)",admission);
        Assert.Contains("if(joined) plans!.Reset()",admission);
    }

    [Fact]
    public void AllIndependentDoesNotAppendAnEmptyPlanQuery()
    {
        var selection = new SqlMaterialMarkupOriginal.SummarySelection(null!, 1, [1L], null);
        Assert.True(selection.IncludesIndependent);
        using var cmd = new SqlCommand("quantity");
        selection.AppendPurchased(cmd);
        Assert.Equal("quantity", cmd.CommandText);
        Assert.Empty(cmd.Parameters.Cast<SqlParameter>());
    }
}
