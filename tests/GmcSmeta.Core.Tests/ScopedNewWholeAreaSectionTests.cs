using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedNewWholeAreaSectionTests
{
    private const string Nonce = "11223344556677889900aabbccddeeff";

    private static SqlAreaBySystemCommand.Original Basis(bool schema = true, string? problem = null)
    {
        var identity = new SqlSectionIdentity(1,21,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        Dictionary<string,object?> System(long id, int order) => new()
        {
            ["id"]=id, ["contract_id"]=1L, ["name"]="П"+id, ["order"]=order, ["parent_id"]=null,
            ["smr_amount"]=null, ["heading"]="", ["source_num"]="", ["stage_sys_src"]=null
        };
        Dictionary<string,object?> Position(long id,long section,int order,string name)
        {
            var row=SqlServerDatabase.ProjectAreaSummary(id,section,order,new(section,"dummy",name,[]),new(1m,1m,null));
            row["unit"]="м"; row["qty"]=2d; row["price"]=15d; row["extra_json"]=" { \"custom\": 7 } ";
            return row;
        }
        var a=System(3,1);
        var b=System(4,4);
        if (problem=="shape") b["unreviewed"]=7;
        if (problem=="stage") b["stage_sys_src"]=8L;
        if (problem=="order") b["order"]=int.MaxValue;
        if (problem=="foreign") b["contract_id"]=9L;
        var image=new UndoSnapshot(1,new()
        {
            ["contract"]=[new() { ["id"]=1L,["name"]="КП",["m2_mode"]="" }],
            ["systems"]=[a,b],
            ["positions"]=[
                Position(31,3,7,"Воздуховод 200x100 b=0.5"), Position(32,4,8,"Воздуховод 200x100 b=0.5"),
                Position(33,4,6,"Воздуховод 200x100 b=0.7"), Position(34,3,2,"Решётка")]
        });
        return new(identity,new(image,"observed"),()=>schema);
    }

    private static SqlWriteExecutionResult Ack(SqlAreaBySystemCommand command, params long[] wire)
    {
        var intent=command.Intent;
        return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,intent.Changes.Select(x=>
            new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
        { GeneratedIdentity=wire.Length==0?null:SqlWriteGeneratedIds.Encode(intent,Nonce,wire,independentParent:true) });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstWholeAreaUsesSqlSectionIdentityAndNativeGroupOrderInBothModes(bool rectangular)
    {
        var seed=Basis();
        var basis=Assert.IsType<SqlAreaBySystemCommand.Original>(rectangular?seed.WholeRectangularVariant:seed.WholeVariant);
        Assert.Null(basis.ExistingWholeSystemId);
        Assert.Equal(5,basis.NewWholeSystemOrder);
        Assert.Equal(rectangular?"all_rect":"all",basis.Mode);
        Assert.Equal(2,basis.Groups.Count);
        // Same numeric ID is legal in the section and position namespaces.
        var projected=basis.ProjectCollapsed([90,91,90]);
        var section=projected.Snapshot.Rows("systems").Single(r=>Equals(r["id"],90L));
        Assert.Equal(Area.AllSystems,section["name"]);
        Assert.Equal(5,section["order"]);
        Assert.Null(section["parent_id"]);
        var rows=projected.Snapshot.Rows("positions").ToDictionary(r=>SqlInteger.RequireInt64(r["id"]));
        Assert.Equal(0,rows[90]["order"]);
        Assert.Equal(1+basis.Groups[0].Rows.Max(x=>x.Order),rows[91]["order"]);
        foreach (var (group,i) in basis.Groups.Select((g,i)=>(g,i)))
            foreach (var child in group.Rows)
            {
                Assert.Equal(90L,rows[child.Id]["system_id"]);
                Assert.Equal(90L+i,rows[child.Id]["parent_id"]);
                Assert.Equal((child.SystemId,child.Order),AreaCollapsePlan.OriginalLocation((string)rows[child.Id]["extra_json"]!));
            }
        Assert.Equal(3L,rows[34]["system_id"]);
        Assert.Throws<InvalidDataException>(()=>basis.ProjectCollapsed([90,91]));
        Assert.Throws<InvalidDataException>(()=>basis.ProjectCollapsed([90,90,92]));
        Assert.Throws<InvalidDataException>(()=>basis.ProjectCollapsed([90,91,3]));
        Assert.Throws<SqlWriteDependencyException>(()=>basis.ProjectExpanded([90,91,90],0));
    }

    [Fact]
    public void WholeUndoAndRedoRequireOwnDurableOrderedSectionAndSummaryIds()
    {
        var basis=Assert.IsType<SqlAreaBySystemCommand.Original>(Basis().WholeVariant);
        var owner=Guid.NewGuid();
        var forward=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),owner);
        var ack=Ack(forward,90,90,91);
        var collapsed=basis.ProjectCollapsed([90,91,90]);
        Assert.True(forward.MatchesReadback(new(basis.Identity,collapsed),ack));
        Assert.False(forward.MatchesReadback(new(basis.Identity,collapsed),Ack(forward,90,91,90)));
        Assert.False(forward.HasOwnSummary(ack,owner,90));
        Assert.True(forward.HasOwnUnexpandedGroups(ack,owner));
        Assert.Throws<SqlWriteDependencyException>(()=>forward.PrepareOwnExpand(ack,Guid.NewGuid(),owner,90));
        Assert.Throws<InvalidOperationException>(()=>forward.PrepareOwnExpand(ack,Guid.NewGuid(),Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(()=>forward.PrepareOwnExpand(Ack(forward),Guid.NewGuid(),owner));
        var undo=forward.PrepareOwnExpand(ack,Guid.NewGuid(),owner);
        var undone=Ack(undo,90,90,91);
        Assert.True(undo.MatchesReadback(new(basis.Identity,basis.Image),undone));
        Assert.False(undo.MatchesReadback(new(basis.Identity,collapsed),undone));
        Assert.False(undo.MatchesReadback(new(basis.Identity,basis.Image),Ack(undo,96,90,91)));
        Assert.Throws<InvalidDataException>(()=>undo.PrepareOwnRedo(Ack(undo),Guid.NewGuid(),owner));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.PrepareOwnRedo(Ack(undo,96,90,91),Guid.NewGuid(),owner));
        var redo=undo.PrepareOwnRedo(undone,Guid.NewGuid(),owner);
        Assert.Contains(redo.Intent.Expectations,e=>e.Target.Field=="m2_source_operation" && Equals(e.Expected.Value,undo.Intent.OperationId));
        Assert.True(redo.MatchesReadback(new(basis.Identity,basis.ProjectCollapsed([112,113,111])),Ack(redo,111,112,113)));
        Assert.False(redo.MatchesReadback(new(basis.Identity,collapsed),Ack(redo,111,112,113)));
        Assert.Throws<InvalidOperationException>(()=>forward.PrepareOwnExpand(new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid(),owner));
        collapsed.Snapshot.Rows("systems").Single(r=>Equals(r["id"],90L))["heading"]="другая редакция";
        Assert.False(forward.MatchesReadback(new(basis.Identity,collapsed),ack));
    }

    [Theory]
    [InlineData(false,null)]
    [InlineData(true,"shape")]
    [InlineData(true,"stage")]
    [InlineData(true,"order")]
    [InlineData(true,"foreign")]
    public void DoesNotEnableFirstWholeAreaWithoutNativeCreationProof(bool eligible,string? problem)
    {
        var original=Basis(eligible,problem);
        Assert.NotEmpty(original.Groups);
        Assert.Null(original.WholeVariant);
        Assert.Null(original.WholeRectangularVariant);
    }
}
