using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlPositionTransferReadbackTests
{
    [Fact]
    public void TransferReadbackChecksUntouchedMembershipBeforeReturningReceiptValues()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlPositionTransferCommand.cs"));
        var entry=source.IndexOf("ReadReceiptValues(SqlConnection conn",StringComparison.Ordinal);
        var capture=source.IndexOf("CaptureReadbackValues(SqlPositionTransferOriginal current)",StringComparison.Ordinal);
        var write=source.IndexOf("public SqlWriteReceipt Apply",StringComparison.Ordinal);
        Assert.True(entry>=0 && capture>entry && write>capture,"The native receipt reload must validate untouched scope.");
        Assert.Contains("CaptureReadbackValues(SqlPositionTransferOriginal.Read(conn, tx, original.Identity.ContractId, token))",source[entry..capture]);
        var readback=source[capture..write];
        Assert.Contains("if (!original.MatchesReadbackScope(current))",readback);
        Assert.Contains("throw new SqlWriteDependencyException",readback);
    }

    [Theory]
    [InlineData("kp", false)]
    [InlineData("kp", true)]
    [InlineData("main", true)]
    [InlineData("dop", true)]
    public void SameDocumentTransferRetainsLegalOwnerAndOriginalInverse(string kind, bool linked)
    {
        const int contract = 41;
        var identity = new SqlSectionIdentity(contract, 8, Guid.NewGuid(), "", kind, linked ? 7L : null,
            linked ? 9L : null, kind == "dop" ? 40L : null, kind == "dop" ? "1" : "",
            linked ? "0000000000000001" : null, "N", kind == "dop" ? "B" : null, false, true);
        Position[] rows = [new(21,10,null,0,false),new(22,10,21,1,false),new(33,20,null,0,false)];
        var original = SqlPositionTransferOriginal.FromDisplayed(identity, Project(contract, rows));
        var session = Guid.NewGuid();
        var command = SqlPositionTransferCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),
            original, Guid.NewGuid(), session, Guid.NewGuid(), [22], 20, 33);
        var scope = command.PrepareScope(command.Intent).Requests;
        Assert.Contains(scope, r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Contract, contract, SqlWriteScopeRole.Structure) &&
            r.Mode == SqlWriteLockMode.Exclusive);
        if (linked)
        {
            Assert.Contains(scope, r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Agreement, 9, SqlWriteScopeRole.Identity) &&
                r.Mode == SqlWriteLockMode.Shared);
            Assert.Contains(command.Intent.Expectations, e => e.Target == new SqlWriteTarget(SqlWriteEntity.Agreement, 9, "row_version") &&
                e.Expected.Equals(SqlWriteValue.From(identity.AgreementVersion)));
        }
        if (kind == "dop")
            Assert.Contains(scope, r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Contract, 40, SqlWriteScopeRole.Structure) &&
                r.Mode == SqlWriteLockMode.Shared);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var confirmed = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        var inverse = command.CreateInverse(session, confirmed, Guid.NewGuid());
        var values = inverse.CaptureReadbackValues(original);
        Assert.All(inverse.Intent.Changes, c => Assert.Equal(c.Desired, values[c.Target]));
        Assert.False(SqlPositionTransferOriginal.SupportsOwner(identity with { Locked = true }));
        Assert.False(SqlPositionTransferOriginal.SupportsOwner(identity with { StageOf = 99 }));
        Assert.False(SqlPositionTransferOriginal.SupportsOwner(identity with { Schema32Fixture = false }));
        if (kind is "main" or "dop")
            Assert.False(SqlPositionTransferOriginal.SupportsOwner(identity with { AgreementId = null }));
    }

    [Fact]
    public void MaterialsProjectionMatchesNativeVisibleMembershipAndOrderWithoutLosingOutsideRows()
    {
        const int contract = 41;
        var identity = new SqlSectionIdentity(contract,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        Position[] rows = [new(21,10,null,0,false),new(22,10,21,1,null),
            new(23,10,null,2,true),new(33,20,null,0,false)];
        var original = SqlPositionTransferOriginal.FromDisplayed(identity, Project(contract, rows));
        CostMaterialsPosition Material(Position p) => new(p.Id,p.Section,p.Parent,"","",1,1,null,null,"","","",false);
        var visible = rows.Where(p => p.Outside != true).Select(Material).ToArray();
        var data = new CostMaterialsData([(10,"A",false,null),(20,"B",false,null)],visible,0,null,false);
        Assert.True(original.MatchesMaterialsProjection(data));
        Assert.False(original.MatchesMaterialsProjection(data with { Positions = visible.Reverse().ToArray() }));
        Assert.False(original.MatchesMaterialsProjection(data with { Positions = [..visible,Material(rows[2])] }));
        Assert.False(original.MatchesMaterialsProjection(data with { Positions = visible[..^1] }));
        Assert.False(original.MatchesMaterialsProjection(data with { Positions = [visible[0],visible[1] with { ParentId = 33 },visible[2]] }));
        Assert.False(original.MatchesMaterialsProjection(data with { Systems = data.Systems.Reverse().ToArray() }));
        Assert.False(original.MatchesMaterialsProjection(data with { Locked = true }));
        // Hidden outside rows are still included in the underlying transfer CAS.
        Assert.Contains(original.Rows, p => p.Id == 23 && p.Outside == true);
    }

    [Fact]
    public void TransferRejectsOversizedDisplayedMembershipWithoutTruncation()
    {
        const int contract=41;
        var identity=new SqlSectionIdentity(contract,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var rows=Enumerable.Range(1,EstimateDragPlan.MaxPositions+1)
            .Select(i=>new Position(i+100,10,null,i,false)).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPositionTransferOriginal.FromDisplayed(identity,Project(contract,rows)));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("peer-price-and-name")]
    [InlineData("order")]
    [InlineData("extra-row")]
    [InlineData("missing-row")]
    [InlineData("different-id")]
    [InlineData("parent")]
    [InlineData("native-outside")]
    [InlineData("section-order")]
    [InlineData("owner")]
    public void TransferReadbackReturnsNativeAssignmentsOnlyForTheOriginalStructure(string change)
    {
        const int contract=41, from=10, to=20;
        var identity=new SqlSectionIdentity(contract,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        Position[] before=[new(21,from,null,0,false),new(22,from,21,1,false),
            new(23,from,null,2,false),new(33,to,null,0,false)];
        var original=SqlPositionTransferOriginal.FromDisplayed(identity,Project(contract,before));
        var owner=Guid.NewGuid();
        var command=SqlPositionTransferCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),
            original,Guid.NewGuid(),owner,Guid.NewGuid(),[22],to,33);
        Position[] moved=[new(21,to,null,1,false),new(22,to,21,2,false),
            new(23,from,null,0,false),new(33,to,null,0,false)];
        Position[] currentRows=change switch
        {
            "extra-row" => [..moved,new(99,from,null,1,false)],
            "missing-row" => moved.Where(p=>p.Id!=23).ToArray(),
            "different-id" => moved.Select(p=>p.Id==23?p with { Id=24 }:p).ToArray(),
            "parent" => moved.Select(p=>p.Id==22?p with { Parent=33 }:p).ToArray(),
            "native-outside" => moved.Select(p=>p.Id==22?p with { Outside=null }:p).ToArray(),
            "order" => moved.Select(p=>p.Id==23?p with { Order=2 }:p).ToArray(),
            _ => moved
        };
        var current=SqlPositionTransferOriginal.FromDisplayed(change=="owner"?identity with { ObjectId=9 }:identity,
            Project(contract,currentRows,change=="section-order"?2:1,change=="peer-price-and-name"));
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        if (change is not ("exact" or "peer-price-and-name" or "order"))
        {
            Assert.Throws<SqlWriteDependencyException>(()=>command.CaptureReadbackValues(current));
            // Projection rejection cannot change the prior durable confirmation.
            Assert.True(SqlWriteReceipt.IsConfirmed(owner,command.Intent,confirmed));
            return;
        }
        var values=command.CaptureReadbackValues(current);
        Assert.Equal(command.Intent.Changes.Count,values.Count);
        Assert.Equal(change!="order",receipt.Changes.All(c=>c.After.Equals(values[c.Target])));
        if (change=="order") return;

        var inverse=command.CreateInverse(owner,confirmed,Guid.NewGuid());
        var inverseValues=inverse.CaptureReadbackValues(original);
        Assert.All(inverse.Intent.Changes,c=>Assert.Equal(c.Desired,inverseValues[c.Target]));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MaterialsTransferPreviewUsesWriterPostimageWithoutChangingTheOriginal(bool entireSection, bool append)
    {
        const int contract = 41;
        var identity = new SqlSectionIdentity(contract,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        Position[] rows = [new(21,10,null,0,false),new(22,10,null,1,false),new(23,10,null,2,false),new(33,20,null,0,false)];
        var original = SqlPositionTransferOriginal.FromDisplayed(identity, Project(contract, rows));
        var data = new CostMaterialsData([(10,"A",false,null),(20,"B",false,null)],
            rows.Select(p => new CostMaterialsPosition(p.Id,p.Section,p.Parent,"A","шт",1.3m,p.Id,3.8m,null,"S","Note","",false)).ToArray(),12,3,false);
        Assert.True(original.MatchesMaterialsProjection(data));
        long[] moving = entireSection ? [23,21,22] : [23,21];
        var owner = Guid.NewGuid();
        var command = SqlPositionTransferCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), owner, Guid.NewGuid(), moving, 20, append ? 33 : null);
        var draft = MaterialsProjection.PreviewTransfer(data, command.Intent.Changes);
        var moved = moving.Select(id => data.Positions.Single(p => p.Id == id)).ToList();
        var expected = data.Positions.Where(p => p.SystemId==10 && !moving.Contains(p.Id))
            .Concat(append ? data.Positions.Skip(3).Concat(moved) : moved.Concat(data.Positions.Skip(3)));
        Assert.Equal(expected.Select(p => p.Id), draft.Positions.Select(p => p.Id));
        Assert.Equal(new long[] {10,10,10,20}, data.Positions.Select(p => p.SystemId));
        Assert.Equal(data, draft with { Positions = data.Positions });
        foreach (var row in draft.Positions)
        {
            var old = data.Positions.Single(p => p.Id == row.Id);
            if (moving.Contains(row.Id)) Assert.Equal(old with { SystemId = 20 }, row);
            else Assert.Same(old, row);
        }
        var totals = MaterialsTileTotals.CountBySystem(draft.Positions);
        Assert.Equal(MaterialsTileTotals.Count(data.Positions), totals.Total);
        Assert.Equal(MaterialsTileTotals.Count(moved.Concat(data.Positions.Skip(3))), totals.BySystem[20]);
        Assert.Equal(!entireSection, totals.BySystem.ContainsKey(10));
        var receipt = new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo = command.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.Equal(data.Positions.ToArray(), MaterialsProjection.PreviewTransfer(draft, undo.Intent.Changes).Positions.ToArray());
    }

    private sealed class CountedRoots(params long[] ids) : IReadOnlyList<long>
    {
        internal int Walks { get; private set; }
        public int Count => ids.Length;
        public long this[int index] => ids[index];
        public IEnumerator<long> GetEnumerator() { Walks++; return ((IEnumerable<long>)ids).GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void TransferOfFamilyIn2500RowsUsesExactlyTheWriterPlacementForTheVisiblePreview()
    {
        const int contract=41;
        var identity=new SqlSectionIdentity(contract,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var positions=Enumerable.Range(0,2500).Select(i=>new Position(100+i,i<2000?10:20,i==1?100:null,5+2*i,false)).ToArray();
        var doc=Project(contract,positions);
        var rows=doc.Rows.Select((r,i)=>r with { SortKey=i, Level=r.IsSystem?0:r.IsSub?2:1 }).ToArray();
        doc=doc with { Rows=rows, PositionsInOrder=rows.Where(r=>!r.IsSystem).ToArray(), PrintManualNumbering=true };
        var nonce=Guid.NewGuid().ToString("N"); var owner=Guid.NewGuid();var op=Guid.NewGuid();var group=Guid.NewGuid();
        var splitRoots=new CountedRoots(100);
        var basis=SqlPositionTransferOriginal.FromDisplayed(identity,doc);
        var old=SqlPositionTransferCommand.CreateOwnedSchema32(nonce,basis,op,owner,group,splitRoots,20,2100);
        var expected=EstimateMovePreview.TryCreate(doc,splitRoots,20,2100,true,out var oldPending)!;
        var once=new CountedRoots(100);
        var command=SqlPositionTransferCommand.FromDisplayedPlacement(nonce,identity,doc,op,owner,group,once,20,2100,
            out var projected,out var pending);
        Assert.True(pending && oldPending);
        Assert.Equal(expected.Rows.ToArray(),projected!.Rows.ToArray());
        Assert.Same(doc.Totals,projected.Totals);
        Assert.Equal(20,projected.PositionsInOrder.Single(r=>r.Id==101).SystemId);
        Assert.Equal(100,projected.PositionsInOrder.Single(r=>r.Id==101).ParentPositionId);
        Assert.Equal(old.Intent.RequestFingerprint,command.Intent.RequestFingerprint);
        Assert.True(once.Walks>0);
        Assert.Equal(once.Walks*2,splitRoots.Walks); // old UI supplied its gesture to two planners
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var inverse=command.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var native=inverse.CaptureReadbackValues(basis);
        Assert.All(inverse.Intent.Changes,c=>Assert.Equal(c.Desired,native[c.Target]));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(owner,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var missing=doc.NativePositionOrders!.Where(kv=>kv.Key!=101).ToDictionary(kv=>kv.Key,kv=>kv.Value);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPositionTransferCommand.FromDisplayedPlacement(nonce,identity,
            doc with {NativePositionOrders=missing},op,owner,group,once,20,2100,out _,out _));
    }

    private sealed record Position(int Id,int Section,int? Parent,int Order,bool? Outside);

    private static EstimateDocument Project(int contract,Position[] positions,int targetOrder=1,bool peerEdit=false)
    {
        var native=positions.ToDictionary(p=>p.Id,p=>(p.Section,p.Parent,(int?)p.Order,(long?)null,p.Outside));
        var ordered=new List<EstimateRow>();
        foreach(var section in new[]{10,20})
        {
            ordered.Add(new(RowKind.System,0,500,section,false,"","Section","",0,0,0,null,false,"") { SystemId=section });
            var children=positions.Where(p=>p.Section==section).ToLookup(p=>p.Parent);
            foreach(var root in children[null].OrderBy(p=>p.Order).ThenBy(p=>p.Id))
                foreach(var pos in new[]{root}.Concat(children[root.Id].OrderBy(p=>p.Order).ThenBy(p=>p.Id)))
                    ordered.Add(new(RowKind.Position,1,500,pos.Id,pos.Parent!=null,"",peerEdit?"Peer":"Position","шт",
                        1,peerEdit?9:0,0,null,pos.Outside==true,"") { SystemId=section,ParentPositionId=pos.Parent });
        }
        return new EstimateDocument(contract,"","","","","",22,false,false,"",2,positions.Length,ordered,
            ordered.Where(r=>!r.IsSystem).ToArray(),new(contract,"kp","",22,0,0,0,0,0,positions.Length))
        {
            NativeSectionOrders=new Dictionary<int,int?> { [10]=0,[20]=targetOrder },
            NativeSectionSources=new Dictionary<int,long?> { [10]=null,[20]=null },
            NativePositionOrders=native
        };
    }

}
