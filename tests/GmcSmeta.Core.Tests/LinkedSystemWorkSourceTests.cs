using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedSystemWorkSourceTests
{
    private static string Source(string project,string path)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src",project,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src",project,path));
    }
    private static string App(string file)=>Source("GmcSmeta.App",file);
    private static string Core(string file)=>Source("GmcSmeta.Core",Path.Combine("Db",file));

    [Fact]
    public void CompleteSystemProjectionForwardInverseRedoAndRejectOtherShapes()
    {
        SqlWriteTarget P(long id,string f)=>new(SqlWriteEntity.Position,id,f);
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Contract,1,"smr_mode")]=V("sum"),
            [new(SqlWriteEntity.System,2,"contract_id")]=V(1L),
            [new(SqlWriteEntity.System,2,"stage_sys_src")]=V(null),
            [P(3,"system_id")]=V(2L),[P(4,"system_id")]=V(2L),[P(5,"system_id")]=V(2L),
            [P(3,"work_cost")]=V(null),[P(4,"work_cost")]=V(0d),[P(5,"work_cost")]=V(3d),
            [P(6,"system_id")]=V(7L),[P(6,"work_cost")]=V(2d),
            [P(4,"work_sell")]=V(0d)
        };
        var original=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var changes=new[]{new SqlWriteChange(P(3,"work_cost"),V(null),V(4d)),
            new(P(4,"work_cost"),V(0d),V(4d)),new(P(5,"work_cost"),V(3d),V(4d))};
        var after=original.ProjectLinkedSystemWorkCells(2,"work_cost",changes);
        var inverse=changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)).ToArray();
        var undone=after.ProjectLinkedSystemWorkCells(2,"work_cost",inverse);
        Assert.True(SqlLinkedFinancialGraph.Same(original,undone));
        Assert.True(SqlLinkedFinancialGraph.Same(after,undone.ProjectLinkedSystemWorkCells(2,"work_cost",changes)));
        Assert.False(after.HasCompleteNativeSnapshot);
        Assert.Throws<ArgumentException>(()=>original.ProjectCells(changes));
        Assert.Throws<SqlWriteDependencyException>(()=>original.ProjectLinkedSystemWorkCells(2,"work_cost",changes[..2]));
        Assert.Throws<SqlWriteDependencyException>(()=>original.ProjectLinkedSystemWorkCells(2,"work_sell",changes));
        Assert.Throws<SqlWriteDependencyException>(()=>original.ProjectLinkedSystemWorkCells(2,"work_cost",
            [changes[0],changes[1],new(P(6,"work_cost"),V(2d),V(4d))]));
        Assert.Throws<SqlWriteDependencyException>(()=>original.ProjectLinkedSystemWorkCells(2,"work_cost",
            [changes[0] with {Expected=V(0d)},changes[1],changes[2]]));
        Assert.Throws<ArgumentException>(()=>original.ProjectLinkedSystemWorkCells(2,"work_cost",[changes[0],changes[1],changes[2],changes[2]]));
    }

    [Fact]
    public void OneEqualMemberStillOwnsAnExactThreeWitnessForwardAndInverseReceipt()
    {
        SqlWriteTarget P(long id,string f)=>new(SqlWriteEntity.Position,id,f);
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Contract,1,"smr_mode")]=V("sum"),
            [new(SqlWriteEntity.System,2,"contract_id")]=V(1L),
            [new(SqlWriteEntity.System,2,"stage_sys_src")]=V(null),
            [P(3,"system_id")]=V(2L),[P(4,"system_id")]=V(2L),[P(5,"system_id")]=V(2L),
            [P(3,"work_cost")]=V(null),[P(4,"work_cost")]=V(4d),[P(5,"work_cost")]=V(3d)
        };
        var original=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var witnesses=new[]{new SqlWriteChange(P(3,"work_cost"),V(null),V(4d)),
            new(P(4,"work_cost"),V(4d),V(4d)),new(P(5,"work_cost"),V(3d),V(4d))};
        var after=original.ProjectLinkedSystemWorkCells(2,"work_cost",witnesses);
        static SqlWriteChange[] ExactChanges(SqlLinkedFinancialGraph.Snapshot before,SqlLinkedFinancialGraph.Snapshot next,SqlWriteChange[] all)
        {
            var effect=SqlLinkedFinancialGraph.Changes(before,next);var set=effect.Select(c=>c.Target).ToHashSet();
            Assert.Equal(2,effect.Count);
            return effect.Concat(all.Where(c=>!set.Contains(c.Target))).ToArray();
        }
        var session=Guid.NewGuid();
        SqlWriteReceipt Receipt(SqlWriteChange[] all)
        {
            var intent=new SqlWriteIntent(Guid.NewGuid(),session,SqlFinancialGraphCommand.FixtureKind,all);
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            Assert.Equal(3,receipt.Changes.Count);
            var unchanged=Assert.Single(receipt.Changes.Where(c=>c.Target==P(4,"work_cost")));
            Assert.Equal(V(4d),unchanged.Before);Assert.Equal(unchanged.Before,unchanged.After);
            return receipt;
        }
        var forward=Receipt(ExactChanges(original,after,witnesses));
        var reverse=witnesses.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)).ToArray();
        var restored=after.ProjectLinkedSystemWorkCells(2,"work_cost",reverse);
        var inverse=Receipt(ExactChanges(after,restored,reverse));
        Assert.NotEqual(forward.OperationId,inverse.OperationId);
        Assert.True(SqlLinkedFinancialGraph.Same(original,restored));
    }

    [Fact]
    public void CompleteLinkedSystemWorkIsNotTheIndependentGroupOrClearAdapter()
    {
        var proof=Core("SqlFinancialGraphCommand.LinkedSystemWork.cs");
        foreach(var fence in new[]{
            "members.Count is <2 or >8","members.Distinct().Count()!=members.Count",
            "!SqlLinkedFinancialGraph.Same(parent.Graph,summary.Graph)",
            "Is(SqlWriteEntity.System,system,\"stage_sys_src\",null)",
            ".Select(p=>p.Key.Id).ToHashSet().SetEquals(members)",
            "p.IsNativeFor(parent,cursor,p.Root)","topology.Incoming(copy).Count!=0",
            "topology.ActPositions.Contains(p.Root)||topology.ActPositions.Contains(copy)",
            "SqlServerCostSummary.ValidatePlanningInput(input,out var trimmed,out var value)",
            "if(changes.All(c=>c.Expected.Equals(c.Desired)))",
            "original.Graph.ProjectLinkedSystemWorkCells(opening.System,opening.Field,changes)","SqlServerCostSummary.WriteSummaryWorkCore",
            "extraDependencies:proof.Dependencies(),witnesses:changes,linkedSystemWork:proof"
        })Assert.Contains(fence,proof);
        Assert.Contains("inverse&&SqlLinkedFinancialGraph.Same(original.Graph,After)&&SqlLinkedFinancialGraph.Same(expected,Opening.Summary.Graph)",proof);
        Assert.Contains("submitted.OrderBy(c=>c.Target.Id).SequenceEqual(Changes)",proof);
        Assert.Contains("submitted.OrderBy(c=>c.Target.Id).SequenceEqual(Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)))",proof);
        Assert.DoesNotContain("CreateOwnedLogicalGroup(",proof);
        Assert.DoesNotContain("summaryWorkClear:true",proof);
        Assert.DoesNotContain("summaryPlanClear:",proof);
        var ordinary=App("EstimateView.CostSummary.GroupWorkQueue.cs");
        Assert.Contains("!OrdinaryEstimateMoneyOwner",ordinary);
        var native=Core("SqlPlainPositionRead.cs");
        Assert.Contains("IndependentRootWithoutProcurement(lockAbsence:false)",native);
        Assert.Contains("NoIncomingContract",native);
        Assert.Contains("NoIncomingPosition",native);
    }

    [Fact]
    public void NativeWitnessesRecheckFullBeforeAndAfterAndOwnInverse()
    {
        var witness=Core("SqlEstimateIdentityCommand.LinkedRestCopyWitness.cs");
        foreach(var fence in new[]{"CheckSystemWorkNativeCurrent","proofs.Count is <2 or >8",
            "ReferenceEquals(p.basis,proofs[0].basis)","p.FixedStage!=proofs[0].FixedStage",
            "proofs.SelectMany(p=>new[]{p.Root,p.Copy}).Distinct().Count()!=2*proofs.Count",
            "new Dictionary<SqlWriteTarget,SqlWriteValue>(p.NativeValues){[target]=next}",
            "SqlLinkedFinancialGraph.Same(basis.Graph.ProjectLinkedSystemWorkCells(system,field,changes),graph)",
            "MatchCurrent(conn,tx,basis,floor,candidates.ToArray(),indexes,token,lockRanges:!snapshot)"})
            Assert.Contains(fence,witness);
        var writer=Core("SqlFinancialGraphCommand.cs");
        Assert.Contains("systemBefore.NativeCurrent(conn,tx,original.Graph,snapshot:false)",writer);
        Assert.Contains("systemAfter.NativeCurrent(conn,tx,expected,snapshot:false,terminal:true)",writer);
        Assert.Contains("linkedSystemWork:linkedSystemWork)",writer);
        Assert.Contains("linkedSystemWork.MatchesCommand(original,expected,changes,inverse)",writer);
        var read=App("EstimateView.MaterialMarkup.cs");
        Assert.Contains("IsLinkedSystemWorkGroup:false",read);
        Assert.Contains("systemWork.MatchesLinkedSystemWorkReadback(connection,transaction,basis.Original,token)",read);
        Assert.Contains("systemWork.MatchesLinkedSystemWorkSummary(data)",App("EstimateView.ScopedSummaryFeed.cs"));
    }

    [Fact]
    public void ExactMountedCompleteSystemUsesSingleExistingWriterWithoutBorrowingOtherOwners()
    {
        var ui=App("EstimateView.CostSummary.LinkedSystemWork.cs");
        foreach(var fence in new[]{"_linkedSummaryWorkLane is not null","document.SmrMode!=\"sum\"",
            "Kind:\"system\",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierGroupKey:null,MemberIds.Length:>=2 and <=8",
            "membership.Matches(MakeSummaryProjectionInput","group.CaptureMountedDelta(row)",
            "CostViewGroups.SummarySystem.Members(data.Rows,row.SystemId).Select(r=>r.Id).ToHashSet().SetEquals(ids)",
            "NativeProcurementId:null,Fact:false,FactPrice:null,Kids:false,Work:false,NativeCostValues:{} raw",
            "raw is not {SupplierKnown:true,SupplierId:null}",
            "ReferenceEquals(parent,_scopedEstimateFinancial)","ReferenceEquals(tab,_scopedSummaryFinancial)",
            "ReferenceEquals(delta,group.Delta)&&ids.AsSpan().SequenceEqual(row.MemberIds)"})Assert.Contains(fence,ui);
        var summary=App("EstimateView.CostSummary.cs");
        Assert.Contains("CreateLinkedSystemWork(linkedGroup.Native,input,Guid.NewGuid(),session)",summary);
        Assert.Contains("(edit.LinkedSystemWorkGroup is null||edit.LinkedSystemWorkGroup.Owner())",summary);
        Assert.Contains("edit.LinkedSystemWorkGroup is null?BeginAdmittedSummaryGroupRate(edit,rates,groupMoney):BeginAdmittedSummaryGroupRate(edit,rates,null)",summary);
        Assert.Contains("else pricePreview=exact;",summary);
    }
}