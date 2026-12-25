using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedStageTransferTests
{
    private const long Full=1,From=20,To=21,Source=100,Child=101,SourceSection=4;
    private static readonly Guid Epoch=Guid.NewGuid();
    private const string Nonce="11111111111111111111111111111111";
    private static SqlStageAllocationCommand.Original Basis(bool existing=true)
    {
        var group=new SqlStageCreationCommand.Original(Epoch,Full,5,null,"КП","header",
            [new(From,1,false,false,"Откуда",false),new(To,2,false,false,"Куда",false),
            new(22,3,false,true,"Чужой подписанный",false)],false,null);
        var root=new SqlStageAllocationCommand.Node(Source,null,null,SourceSection,null,
            SqlWriteValue.From(10d),SqlWriteValue.From("{}"),"root",null);
        var child=root with {Id=Child,ParentId=Source,Quantity=SqlWriteValue.From(6d),CopyDigest="child"};
        var sourceCopy=root with {Id=201,SourceId=Source,SystemId=7,SourceSystem=SourceSection,Quantity=SqlWriteValue.From(3d)};
        var part=child with {Id=202,ParentId=201,SourceId=Child,SystemId=7,SourceSystem=SourceSection,Quantity=SqlWriteValue.From(1.8d)};
        var targetCopy=sourceCopy with {Id=301,SystemId=8,Quantity=SqlWriteValue.From(2d),CopyDigest="target own terms"};
        var targetPart=part with {Id=302,ParentId=301,SystemId=8,Quantity=SqlWriteValue.From(1.2d)};
        var destinations=new Dictionary<long,IReadOnlyList<SqlStageAllocationCommand.Node>>{[From]=[sourceCopy,part]};
        var amounts=new List<SqlStageAllocationCommand.Allocation>{new(From,sourceCopy.Id,sourceCopy.Quantity),new(22,401,SqlWriteValue.From(1d))};
        if(existing){destinations[To]=[targetCopy,targetPart];amounts.Add(new(To,targetCopy.Id,targetCopy.Quantity));}
        var sections=new Dictionary<(long,long),SqlStageAllocationCommand.Section>
        {
            [(Full,SourceSection)]=new(SourceSection,null,"source section"),
            [(From,SourceSection)]=new(7,null,"from section")
        };
        if(existing) sections[(To,SourceSection)]=new(8,null,"to section");
        return new(group,[From,To],[new(Source,[root,child],destinations,amounts)],false,sections);
    }
    private static SqlStageAllocationCommand Create(SqlStageAllocationCommand.Original original) =>
        Assert.IsType<SqlStageAllocationCommand>(SqlStageAllocationCommand.CreateTransferOwnedSchema32(
            Nonce,original,From,To,Guid.NewGuid(),Guid.NewGuid()));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TransfersExactRootAndCanonicalChildVolumesWithoutTouchingOtherStages(bool existing)
    {
        var command=Create(Basis(existing));
        Assert.Equal(1,command.TransferPositionCount);
        Assert.Equal(8,command.Intent.Changes.Count);
        var changes=command.Intent.Changes.ToDictionary(c=>(c.Target.Id,c.Target.Field));
        Assert.Equal(3d,changes[(Source,"stage_20_qty")].Expected.Value);
        Assert.Null(changes[(Source,"stage_20_qty")].Desired.Value);
        Assert.Equal(existing?(double?)2d:null,changes[(Source,"stage_21_qty")].Expected.Value);
        Assert.Equal(existing?5d:3d,changes[(Source,"stage_21_qty")].Desired.Value);
        Assert.Equal(1.8d,changes[(Child,"stage_20_qty")].Expected.Value);
        Assert.Null(changes[(Child,"stage_20_qty")].Desired.Value);
        Assert.Equal(existing?3d:1.8d,changes[(Child,"stage_21_qty")].Desired.Value);
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Field.StartsWith("stage_22_"));
        Assert.NotEmpty(command.Intent.Expectations);
    }

    [Fact]
    public void MoveRejectsNoncanonicalSourceCommitmentShapeFormulasAndRoundingLoss()
    {
        var basis=Basis();
        var row=basis.Rows[0];
        SqlStageAllocationCommand.Original Change(long stage,int index,Func<SqlStageAllocationCommand.Node,SqlStageAllocationCommand.Node> edit)
        {
            var graph=row.Destinations.ToDictionary(p=>p.Key,p=>p.Value);
            graph[stage]=graph[stage].Select((n,i)=>i==index?edit(n):n).ToArray();
            return basis with {Rows=[row with {Destinations=graph}]};
        }
        Assert.Throws<SqlWriteDependencyException>(()=>Create(Change(From,0,n=>n with {CopyDigest="edited"})));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(Change(From,1,n=>n with {ParentId=999})));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(Change(From,1,n=>n with {Quantity=SqlWriteValue.From(1.7d)})));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(Change(To,0,n=>n with {Formulas=SqlWriteValue.From("""{"qty":"=1+1"}""")})));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(basis with {Group=basis.Group with {AgreementId=99}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(basis with {Group=basis.Group with {
            Members=basis.Group.Members.Select(m=>m.Id==To?m with {HasTarget=true}:m).ToArray()}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(basis with {TargetStages=[From,22]}));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageAllocationCommand.CreateTransferOwnedSchema32(Nonce,basis,From,From,Guid.NewGuid(),Guid.NewGuid()));
        // 1/3 + 1/3 rounds to .333 + .333; one canonical 2/3 is .667.
        // Never introduce an extra component amount by merging the source roots.
        var roundedRoot=row.Source[0] with {Quantity=SqlWriteValue.From(3d)};
        var roundedChild=row.Source[1] with {Quantity=SqlWriteValue.From(1d)};
        var graph=row.Destinations.ToDictionary(p=>p.Key,p=>(IReadOnlyList<SqlStageAllocationCommand.Node>)
            p.Value.Select((n,i)=>n with {Quantity=SqlWriteValue.From(i==0?1d:0.333d)}).ToArray());
        var rounded=basis with {Rows=[row with {Source=[roundedRoot,roundedChild],Destinations=graph,
            Allocations=row.Allocations.Select(a=>a.Stage==From||a.Stage==To?a with {Quantity=SqlWriteValue.From(1d)}:a).ToArray()}]};
        Assert.Throws<SqlWriteDependencyException>(()=>Create(rounded));
    }

    [Fact]
    public void MoveUsesExistingOwnerPickerAtomicAllocationAndOwnInverseWithSemanticGuards()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ScopedStages.cs");
        Assert.Contains("new SectionPickerDialog(stages.Select(s=>(s.Id,s.Name))",app);
        Assert.Contains("CaptureOwnedSelectionAsync(_sqlConnectionString,nonce,\n                _contractId,[from,to],selected",app);
        Assert.Contains("MatchesScopedAllocation(snapshot,original,selected)",app);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",app);
        var core=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlStageAllocationCommand.cs");
        var apply=core.Split("private SqlWriteReceipt ApplyCore",2)[1].Split("private static long[] VerifySectionTransitions",2)[0];
        var first=apply.IndexOf("RequireSemanticDeletionEdges(",StringComparison.Ordinal);
        var write=apply.IndexOf("ApplyScopedAllocations(",StringComparison.Ordinal);
        Assert.True(first>=0 && first<write && apply.LastIndexOf("RequireSemanticDeletionEdges(",StringComparison.Ordinal)>write);
        Assert.Contains("batchTransferRemovals:stageTransfer",apply);
        Assert.Contains("stageTransfer:stageTransfer",core.Split("internal SqlStageAllocationCommand CreateInverse",2)[1]);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerStages.ScopedAllocation.cs");
        Assert.Contains("else if(batchTransferRemovals)",sql);
        Assert.Contains("DeleteScopedAllocationBatch(conn,tx,edits.Where",sql);
    }
}
