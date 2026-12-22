using System.Reflection;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActIssuedQuantityTests
{
    private static SqlActQuantityCommand.Original Graph()
    {
        const long act=10; var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v","MAIN","","1",
            date,date,date,"sum","main",null,"",null,false);
        var header=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(
            BindingFlags.Instance|BindingFlags.NonPublic).Single().Invoke(
            [scope,act,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
        SqlActQuantityCommand.Row Line(long id,double q,string f="")=>new(act,id,3,SqlWriteValue.From(q),
            SqlWriteValue.From(20d),SqlWriteValue.From(15d),SqlWriteValue.From(12d),f,15d,12d);
        return new(header,[Line(31,2),Line(32,4,"@31*2"),Line(33,1)],
            [new(111,11,31,SqlWriteValue.From(3d))],true);
    }

    [Fact]
    public void FillFromShipmentPreservesFormulaOtherActsAndGuardThroughOwnUndo()
    {
        var graph=Graph();
        var session=Guid.NewGuid();
        var source=new[]{new SqlActQuantityCommand.IssuedMovement(31,1,"out",BitConverter.DoubleToInt64Bits(9d)),
            new(31,2,"back",BitConverter.DoubleToInt64Bits(2d))};
        var cmd=Assert.IsType<SqlActQuantityCommand>(SqlActQuantityCommand.MakeIssuedCommand(
            Guid.NewGuid().ToString("N"),graph,new Dictionary<long,decimal>{{31,7},{33,0}},source,session));
        Assert.True(cmd.RequiresTerminalGraph);
        var qty=cmd.Intent.Changes.ToDictionary(c=>c.Target);
        Assert.Equal(4d,qty[graph.Rows[0].Target].Desired.Value); // 7 issued - 3 in another act
        Assert.Equal(8d,qty[graph.Rows[1].Target].Desired.Value); // existing formula follows 31
        Assert.Null(qty[graph.Rows[2].Target].Desired.Value); // selected, nothing issued
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Field=="issued_source");
        var proof=Assert.Single(cmd.Intent.Expectations,e=>e.Target.Field=="issued_source");
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
        var undo=cmd.CreateInverse(session,result,Guid.NewGuid());
        Assert.True(undo.RequiresTerminalGraph);
        Assert.Contains(proof,undo.Intent.Expectations);
        Assert.Equal(2d,undo.Intent.Changes.Single(c=>c.Target==graph.Rows[0].Target).Desired.Value);
    }

    [Fact]
    public void ExactMovementEvidenceDistinguishesEqualNetsRowReplacementAndChangedSelection()
    {
        var row=new SqlActQuantityCommand.IssuedMovement(31,100,"out",BitConverter.DoubleToInt64Bits(5d));
        string Witness(long[] ids,params SqlActQuantityCommand.IssuedMovement[] rows)=>SqlActQuantityCommand.IssuedDigest(ids,rows);
        Assert.NotEqual(Witness([31],row),Witness([31],row with {Id=101}));
        Assert.NotEqual(Witness([31],row),Witness([31],row with {Kind="back"}));
        Assert.NotEqual(Witness([31],row),Witness([31],row with {QuantityBits=row.QuantityBits+1}));
        Assert.NotEqual(Witness([31],row),Witness([31,33],row));
    }

    [Fact]
    public void InvalidOrLinkedSelectionDoesNotPartiallyWriteAndUnchangedDoesNotSubmit()
    {
        var g=Graph();
        SqlActQuantityCommand? Build(params (long Position,decimal Qty)[] input)=>SqlActQuantityCommand.MakeIssuedCommand(
            Guid.NewGuid().ToString("N"),g,input.ToDictionary(i=>i.Position,i=>i.Qty),[],Guid.NewGuid());
        Assert.Throws<SqlWriteDependencyException>(()=>Build((31,5),(1000,1)));
        Assert.Throws<SqlWriteDependencyException>(()=>Build((31,5),(32,1)));
        Assert.Null(Build((31,5)));
    }

    [Fact]
    public async Task PresentsTheSameNativeIssuedEditsBeforeConnectingAndCanAbandonAStaleView()
    {
        var g=Graph();
        var shown=new Dictionary<long,decimal> { [31]=7m,[33]=0m };
        var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var expected=SqlActQuantityCommand.MakeIssuedCommand(nonce,g,shown,[],session)!;
        bool presented=false;
        var result=await SqlActQuantityCommand.PrepareIssuedAsync("not a connection string",nonce,g,shown,
            new(g.Header.Identity.Epoch,1,1,1),session,present:edits=>
            {
                presented=true;
                Assert.Equal(new[]{(31L,4m),(33L,0m)},edits);
                foreach(var (id,qty) in edits)
                {
                    var target=g.Rows.Single(r=>r.PositionId==id).Target;
                    Assert.Equal(qty==0 ? null : (double?)qty,
                        expected.Intent.Changes.Single(c=>c.Target==target).Desired.Value as double?);
                }
                return false;
            });
        Assert.True(presented);
        Assert.Null(result);
    }

    [Fact]
    public void GuardReadsSelectedMovementRangeBeforeMutationAndAfterProvisionalJournal()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var db=Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db");
        var query=File.ReadAllText(Path.Combine(db,"SqlActQuantityCommand.Issued.cs"));
        Assert.Contains("SqlServerProcurement.IndependentMovementIndexSql",query);
        Assert.Contains("FORCESEEK ({indexId} (position_id))",query);
        Assert.Contains("locked?\"HOLDLOCK,\":",query);
        Assert.True(query.IndexOf("SELECT TOP (@cap)",StringComparison.Ordinal)<
            query.IndexOf("SUM(CASE direction",StringComparison.Ordinal));
        Assert.Contains("sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0",query);
        Assert.Contains("WHEN m.kind=N'out' THEN 1 WHEN m.kind=N'back' THEN -1",query);
        var writer=File.ReadAllText(Path.Combine(db,"SqlActQuantityCommand.cs"));
        var apply=writer[writer.IndexOf("private SqlWriteReceipt ApplyCore",StringComparison.Ordinal)..];
        const string guard="issued?.RequireCurrent(conn,tx,header.Identity.ContractId)";
        var before=apply.IndexOf(guard,StringComparison.Ordinal);
        var write=apply.IndexOf("SqlServerActs.TryApplyPlainQuantityBatch",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal);
        var terminal=apply.LastIndexOf(guard,StringComparison.Ordinal);
        Assert.True(before>=0 && before<write && write<journal && journal<terminal);
    }
}
