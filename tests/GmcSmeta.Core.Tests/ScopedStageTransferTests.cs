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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfirmedTransferUndoRestoresNativeSourceEdgesAndRedoUsesOnlyNewOwnRows(bool existing)
    {
        var session=Guid.NewGuid();
        var basis=Basis(existing);
        var row=basis.Rows[0];
        var sections=basis.Sections.ToDictionary();
        sections[(Full,SourceSection)]=sections[(Full,SourceSection)] with {CopyDigest="canonical section"};
        basis=basis with {Sections=sections,Rows=[row with {Allocations=row.Allocations.OrderBy(a=>a.Stage).ToArray()}]};
        row=basis.Rows[0];
        var command=Assert.IsType<SqlStageAllocationCommand>(SqlStageAllocationCommand.CreateTransferOwnedSchema32(
            Nonce,basis,From,To,Guid.NewGuid(),session));
        SqlWriteExecutionResult Confirm(SqlStageAllocationCommand c,SqlStageAllocationCommand.Original image)
        {
            // Supply the already verified transactional native image just as
            // ConfirmedHistoryRestoresPhysicalNativeQuantityAndFormula does.
            typeof(SqlStageAllocationCommand).GetField("confirmedReadback",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(c,image);
            var receipt=new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
            return new(SqlWriteExecutionState.ConfirmedApplied,SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),c.Intent));
        }
        SqlStageAllocationCommand.Node Apply(SqlStageAllocationCommand.Node n,SqlStageAllocationCommand c,long stage)=>n with
        {
            Quantity=c.Intent.Changes.Single(x=>x.Target.Id==n.SourceId && x.Target.Field==$"stage_{stage}_qty").Desired,
            Formulas=c.Intent.Changes.Single(x=>x.Target.Id==n.SourceId && x.Target.Field==$"stage_{stage}_formulas").Desired
        };
        var movedRoot=existing?row.Destination(To)[0]:row.Source[0] with {Id=301,SourceId=Source,SystemId=8,SourceSystem=SourceSection};
        var movedChild=existing?row.Destination(To)[1]:row.Source[1] with {Id=302,SourceId=Child,ParentId=301,SystemId=8,SourceSystem=SourceSection};
        movedRoot=Apply(movedRoot,command,To); movedChild=Apply(movedChild,command,To);
        var movedSections=sections.ToDictionary();
        if(!existing) movedSections[(To,SourceSection)]=new(8,null,"new target") {CopyDigest="canonical section",EmptySourceNumber=true};
        var peer=row.Allocations.Single(a=>a.Stage==22);
        var moved=basis with {Sections=movedSections,Rows=[row with {
            Destinations=new Dictionary<long,IReadOnlyList<SqlStageAllocationCommand.Node>>{[To]=[movedRoot,movedChild]},
            Allocations=[new(To,movedRoot.Id,movedRoot.Quantity),peer]}]};
        var ack=Confirm(command,moved);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var undo=command.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Equal(1,undo.TransferPositionCount);
        Assert.Equal(2,undo.Intent.Changes.Select(c=>c.Target.Id).Distinct().Count());
        foreach(var change in undo.Intent.Changes)
        {
            var forward=command.Intent.Changes.Single(c=>c.Target==change.Target);
            Assert.Equal(forward.Desired,change.Expected); Assert.Equal(forward.Expected,change.Desired);
        }
        // Undo reinstates the same full position/section identities but never
        // resurrects the removed physical stage IDs; existing target IDs stay.
        var restoredRoot=Apply(row.Destination(From)[0] with {Id=501},undo,From);
        var restoredChild=Apply(row.Destination(From)[1] with {Id=502,ParentId=501},undo,From);
        var restoredGraphs=row.Destinations.ToDictionary(); restoredGraphs[From]=[restoredRoot,restoredChild];
        var restored=basis with {Rows=[row with {Destinations=restoredGraphs,Allocations=row.Allocations.Select(a=>a.Stage==From?
            a with {Id=restoredRoot.Id}:a).ToArray()}]};
        Assert.Equal(Source,restoredRoot.SourceId); Assert.Equal(Child,restoredChild.SourceId);
        Assert.Equal(restoredRoot.Id,restoredChild.ParentId); Assert.Equal(SourceSection,restoredChild.SourceSystem);
        Assert.Equal(peer,restored.Rows[0].Allocations.Single(a=>a.Stage==22));
        var redo=undo.CreateInverse(session,Confirm(undo,restored),Guid.NewGuid());
        Assert.Equal(command.Intent.Changes.ToArray(),redo.Intent.Changes.ToArray());
        // The native evidence includes the new own physical source row IDs;
        // a redo cannot be replayed against the pre-move physical image.
        Assert.NotEqual(command.Intent.Expectations.Single(x=>x.Target.Field=="stage_allocation_original").Expected,
            redo.Intent.Expectations.Single(x=>x.Target.Field=="stage_allocation_original").Expected);
        Assert.DoesNotContain(redo.Intent.Changes,c=>c.Target.Field.StartsWith("stage_22_"));
    }

    [Fact]
    public void SignedGroupKeepsEveryActualPercentTagInTheSameAllocationAuthority()
    {
        var basis=Basis();
        basis=basis with{Group=basis.Group with{Members=basis.Group.Members.Select(m=>m.Id==22?m with{HasTarget=true}:m).ToArray()},
            MaterialTags=[new(From,"first",71,"first","{}",false),new(22,"fixed",72,"fixed","{}",false)]};
        var command=Create(basis);
        var scope=command.PrepareScope(command.Intent);
        foreach(var tag in basis.MaterialTags)
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Tag,tag.Id!.Value,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),scope.Requests);
        var changed=Create(basis with{MaterialTags=[basis.MaterialTags[0],basis.MaterialTags[1] with{Rules="{\"round_rows\":true}"}]});
        Assert.NotEqual(command.Intent.Expectations.Single(x=>x.Target.Field=="stage_group").Expected,
            changed.Intent.Expectations.Single(x=>x.Target.Field=="stage_group").Expected);
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Field.StartsWith("stage_22_"));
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
        var app=AppResourceSource.ReadSource("EstimateView.ScopedStages.cs").ReplaceLineEndings("\n");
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
        Assert.Contains("!before.Source.SequenceEqual(saved.Source)",apply);
        Assert.Contains("!before.Allocations.Where(q => !touched.Contains(q.Stage)).SequenceEqual(saved.Allocations.Where(q => !touched.Contains(q.Stage)))",apply);
        Assert.Contains("RequireCreatedIdentity(createdPhysicalIds, input.StageId, node.Id, next.Id)",apply);
        Assert.Contains("next.Id != previous.Id",apply);
        Assert.Contains("d[0].SourceId != id",core);
        Assert.Contains("n.SourceSystem != a[0].SystemId",core);
        Assert.Contains("n.ParentId != d[0].Id || !children.Contains(n.SourceId!.Value)",core);
        Assert.Contains("stageTransfer:stageTransfer",core.Split("internal SqlStageAllocationCommand CreateInverse",2)[1]);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerStages.ScopedAllocation.cs");
        Assert.Contains("else if(batchTransferRemovals)",sql);
        Assert.Contains("DeleteScopedAllocationBatch(conn,tx,edits.Where",sql);
        Assert.Contains("CopyStageRow(conn, tx, stage, system, root.Id, wantedRoot.NativeQuantity, null, wantedRoot)",sql);
        Assert.Contains("CopyStageRow(conn, tx, stage, system, child.Id, value.NativeQuantity, parent, value)",sql);
        Assert.Contains("onCreated?.Invoke(stage, child.Id, id)",sql);
    }
}
