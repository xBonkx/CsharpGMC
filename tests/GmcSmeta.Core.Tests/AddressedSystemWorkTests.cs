using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class AddressedSystemWorkTests
{
    private static string Source(string project,string path)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src",project,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src",project,path));
    }
    private static string Core(string name)=>Source("GmcSmeta.Core",Path.Combine("Db",name));
    private static string App(string name)=>Source("GmcSmeta.App",name);

    [Fact]
    public void CompleteSystemNativeMembershipRejectsMissingExtraDuplicateReorderedAndOversizedRows()
    {
        Assert.True(SqlFinancialGraphCommand.ExactSystemWorkMemberIds([4,2,3],[2,3,4]));
        // A phantom hidden child/out-of-KP member still consumes TOP n+1.
        Assert.False(SqlFinancialGraphCommand.ExactSystemWorkMemberIds([2,3,4],[2,3,4,5]));
        Assert.False(SqlFinancialGraphCommand.ExactSystemWorkMemberIds([2,3,4],[2,3]));
        Assert.False(SqlFinancialGraphCommand.ExactSystemWorkMemberIds([2,3,4],[2,2,4]));
        Assert.False(SqlFinancialGraphCommand.ExactSystemWorkMemberIds([2,3,4],[3,2,4]));
        Assert.False(SqlFinancialGraphCommand.ExactSystemWorkMemberIds([2,2,4],[2,2,4]));
        Assert.False(SqlFinancialGraphCommand.ExactSystemWorkMemberIds([0,2],[0,2]));
        Assert.False(SqlFinancialGraphCommand.ExactSystemWorkMemberIds(Enumerable.Range(1,9).Select(i=>(long)i).ToArray(),
            Enumerable.Range(1,9).Select(i=>(long)i).ToArray()));
    }

    [Fact]
    public void CompleteNativeMembershipAndProtectedRangesAreCheckedBeforeAndAfterInSameTransaction()
    {
        var proof=Core("SqlFinancialGraphCommand.AddressedSystemWork.cs");
        foreach(var fence in new[]{
            "k.key_ordinal=1","i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0",
            "c.name=N'system_id' AND c.system_type_id=TYPE_ID(N'bigint')",
            "c.user_type_id=c.system_type_id AND c.max_length=8 AND c.is_computed=0",
            "tx.IsolationLevel!=(snapshot?IsolationLevel.Snapshot:IsolationLevel.ReadCommitted)",
            "ReadMemberIndex(conn,tx,token),index,StringComparison.Ordinal",
            "WITH(HOLDLOCK,FORCESEEK([","SELECT TOP (@take) p.id FROM dbo.positions p",
            "WHERE p.system_id=@system ORDER BY p.id","opening.Members.Length+1",
            "ExactSystemWorkMemberIds(opening.Members,ids)","witness.PlanningWorkOpeningMatches",
            "AddressedRestCopySale.CapturePlanningWork","pair.MatchesPlanningWorkChange(change)",
            "if(writes.Contains(dependency.Target))throw Changed()",
            "!old.Equals(dependency.Expected)","MemberRangeCurrent(conn,tx,opening,memberIndex,snapshot,token)",
            "original.Advance(graph)","current.MatchesReadSnapshot(conn,tx,token)",
            "current.RequireCurrent(conn,tx,terminal:terminal)"
        })Assert.Contains(fence,proof);
        Assert.DoesNotContain("p.parent_id IS NULL",proof);
        Assert.DoesNotContain("out_of_kp",proof);
        var pair=Core("SqlFinancialGraphCommand.AddressedRestCopySale.cs");
        // Preserve the actual named native incoming and protected absence
        // checks from AN even when grouping three members into one intent.
        foreach(var fence in new[]{
            "WHERE stage_src IN(@root,@copy)","WHERE position_id IN(@root,@copy)",
            "WHERE parent_id IN(@root,@copy)","acts","shipment_lines","movements",
            "if(Field is (\"work_cost\" or \"work_sell\")",
            "parent.NativeValues.All(p=>native.TryGetValue(p.Key,out var value)&&value.Equals(p.Value))"
        })Assert.Contains(fence,pair);
        var graph=Core("SqlFinancialGraphCommand.LinkedSystemWork.cs");
        Assert.Contains("addressed.Current(connection,tx,graph,snapshot,token,terminal)",graph);
        Assert.Contains("RestProof.CheckSystemWorkNativeCurrent(connection,tx,Opening.Pairs,graph,Opening.System,Opening.Field,snapshot,token)",graph);
        Assert.Contains("SqlLinkedFinancialGraph.Same(captured.Graph,expected)",graph);
        var writer=Core("SqlFinancialGraphCommand.cs");
        Assert.Contains("systemBefore.NativeCurrent(conn,tx,original.Graph,snapshot:false)",writer);
        Assert.Contains("systemAfter.NativeCurrent(conn,tx,expected,snapshot:false,terminal:true)",writer);
        Assert.Contains("linkedSystemWork?.AddressedScope(writes)",writer);
        Assert.Contains("linkedSystemWork?.IsAddressed!=true && !SqlLinkedFinancialGraph.Same(original.Graph",writer);
        Assert.Contains("linkedSystemWork?.IsAddressed!=true && !SqlLinkedFinancialGraph.Same(expected",writer);
        Assert.Contains("linkedSystemWork?.IsAddressed!=true) SqlLinkedFinancialGraph.Restore",writer);
        Assert.Contains("linkedSystemWork:linkedSystemWork)",writer);
        Assert.Contains("inverse&&SqlLinkedFinancialGraph.Same(original.Graph,After)&&SqlLinkedFinancialGraph.Same(expected,Opening.Summary.Graph)",graph);
        Assert.Contains("witnesses:changes,linkedSystemWork:proof",graph);
    }

    [Fact]
    public void OnlyExactCompletedOpeningMayChooseOptionalAddressedGroupBeforeNativeDispatch()
    {
        var app=App("EstimateView.CostSummary.LinkedSystemWork.cs");
        Assert.Contains("checkpoint.Cursor.IsSameCompletedCheckpoint(offer.Parent.Cursor)",app);
        Assert.Contains("checkpoint.Cursor.IsSameCompletedCheckpoint(offer.Tab.Cursor)",app);
        Assert.Contains("TryPrepareAddressedLinkedSystemWork(conn,tx,offer.Native,offer.Tab.Cursor",app);
        Assert.Contains("_linkedSummaryWorkLane is not null",app);
        var summary=App("EstimateView.CostSummary.cs");
        Assert.Contains("addressedGroup=await TryPrepareLinkedSummarySystemWorkNativeAsync",summary);
        Assert.Contains("addressedGroup??SqlFinancialGraphCommand.CreateLinkedSystemWork",summary);
        // Existing group source and projection tests remain unchanged: equal
        // member witnesses, exact inverse/redo and full mounted Summary.
        var graph=Core("SqlFinancialGraphCommand.LinkedSystemWork.cs");
        Assert.Contains("CreateLinkedSystemWorkCore(opening,input,operation,session,null)",graph);
        Assert.Contains("changes.Where(c=>!c.Expected.Equals(c.Desired))",graph);
        Assert.Contains("witnesses:changes,linkedSystemWork:proof",graph);
    }
}
