using System.Data;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActWholeDeleteNativeProofTests
{
    [Fact]
    public void WholeDeleteRequiresExactOwnVolumeAndProtectsSignedPeer()
    {
        var p=new SqlActExtraCommand.Position(7,0,"extra","m",10d,15d,
            true,true,false,false,false,"",true,6d,"",false);
        var own=new SqlActExtraCommand.Line(8,7,4d,"",15d,0d);
        var peer=new SqlActExtraCommand.PeerLine(9,1,true,new(10,7,6d,"",15d,0d));
        SqlActExtraCommand.RequireExactDeletionCascade([p],[own],[peer]);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionCascade([p],[own with {Qty=3d}],[peer]));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionCascade([p],[],[peer]));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionCascade([p],[own with {PositionId=8}],[peer]));
    }

    [Fact]
    public void DeletionHierarchyProvesActualNativeOrderedParentsIncludingSeparateRoots()
    {
        SqlActExtraCommand.DeletionSection R(long id,long? parent,int? order)=>new(id,parent,order);
        var tree=new[]{R(1,null,0),R(3,0,0),R(2,1,1),R(5,2,2),R(6,3,3)};
        var selected=new HashSet<long>{2,6};
        var digest=SqlActExtraCommand.NativeDeletionHierarchyEvidence(tree,selected);
        Assert.Equal(digest,SqlActExtraCommand.NativeDeletionHierarchyEvidence(tree,new HashSet<long>{3}));
        // Another valid tree is not the captured before/after evidence.
        Assert.NotEqual(digest,SqlActExtraCommand.NativeDeletionHierarchyEvidence(
            tree.Select(row=>row.Id==6?row with {Parent=1}:row).ToArray(),selected));
        Assert.NotEqual(digest,SqlActExtraCommand.NativeDeletionHierarchyEvidence(
            tree.Select(row=>row.Id==1?row with {Parent=0}:row).ToArray(),selected));
        foreach(var damaged in new[]{
            new[]{R(2,1,0),R(1,null,1),R(3,null,1),R(5,2,2),R(6,3,3)}, // child precedes its parent
            new[]{R(3,0,0),R(1,null,0),R(2,1,1),R(5,2,2),R(6,3,3)}, // native tie in wrong ID order
            tree.Select(row=>row.Id==2?row with {Parent=99}:row).ToArray(), // missing/foreign parent
            tree.Select(row=>row.Id==2?row with {Parent=2}:row).ToArray(), // self
            tree.Select(row=>row.Id==1?row with {Parent=5}:row).ToArray(), // cycle
            tree.Append(R(6,null,4)).ToArray(), // repeated native ID
            tree.Select(row=>row.Id==6?row with {Order=null}:row).ToArray(),
            tree.Where(row=>row.Id!=6).ToArray()}) // selected member omitted
            Assert.Throws<SqlWriteDependencyException>(()=>SqlActExtraCommand.NativeDeletionHierarchyEvidence(damaged,selected));
        Assert.True(SqlActExtraCommand.NativeParentBeforeChild(7,3,8,3));
        Assert.False(SqlActExtraCommand.NativeParentBeforeChild(7,3,6,3));
        Assert.False(SqlActExtraCommand.NativeParentBeforeChild(7,3,8,2));
        Assert.False(SqlActExtraCommand.NativeParentBeforeChild(7,3,7,4));
    }

    [Fact]
    public void ProtectedChildReadRejectsMalformedOrBorrowedChildrenWithoutChangingLinkDigest()
    {
        var root=new SqlActExtraCommand.Position(7,4,"extra","m",10d,15d,
            true,true,true,false,false,"",true,6d,"",false,true,5);
        SqlActExtraCommand.ProtectedDeletionEvidence Read(int rank=5,long childSystem=5,long? source=null,
            int invalidShape=0,long? parent=7,bool verify=true,bool rooted=true,string? incomingFormula=null)
        {
            DataTable Empty(string column)
            {
                var t=new DataTable(); t.Columns.Add(column,typeof(long));return t;
            }
            using var dummy=Empty("prior");
            using var proc=Empty("id");
            using var moves=Empty("id");
            using var lines=Empty("id");
            using var children=new DataTable();
            foreach(var name in new[]{"id","system_id","parent_id","stage_src"}) children.Columns.Add(name,typeof(long));
            children.Columns.Add("order",typeof(int));
            if(verify) children.Columns.Add("invalid_extra_child",typeof(int));
            if(verify) children.Rows.Add(8L,childSystem,parent,source,rank,invalidShape);
            else children.Rows.Add(8L,childSystem,parent,source,rank);
            using var shipments=Empty("object_id");
            using var incoming=Empty("id");
            incoming.Columns.Add("qty_formula",typeof(string));
            if(incomingFormula is not null) incoming.Rows.Add(98765L,incomingFormula);
            using var hierarchy=new DataTable();
            hierarchy.Columns.Add("id",typeof(long));
            hierarchy.Columns.Add("parent_id",typeof(long));
            hierarchy.Columns.Add("order",typeof(int));
            hierarchy.Rows.Add(5L,DBNull.Value,0);
            using var reader=new DataTableReader([dummy,proc,moves,lines,children,shipments,incoming,hierarchy]);
            return SqlActExtraCommand.ReadProtectedDeletion(reader,new Dictionary<long,long>{{7,5}},1,default,
                [root with {Root=rooted}],validateChildHierarchy:verify,readHierarchy:verify);
        }
        var good=Read();
        Assert.Equal(1,good.Count); // hierarchy never becomes a retained link
        Assert.NotNull(good.HierarchyDigest);
        Assert.Equal(Read(verify:false).Digest,good.Digest); // eligibility bit omitted from native payload
        Assert.Throws<SqlWriteDependencyException>(()=>Read(rank:3));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(childSystem:99));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(source:42));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(invalidShape:1));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(parent:9));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(rooted:false));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(incomingFormula:"=@000 7+1"));
        Assert.Equal(good,Read(incomingFormula:"=@77+1")); // candidate only, not this ID
    }

    [Fact]
    public void IncomingReferenceProbeUsesExactStoredIdsIncludingWhitespaceAndBrokenExpressions()
    {
        static void Read(IEnumerable<string?> formulas,IReadOnlySet<long> ids)
        {
            using var prior=new DataTable();
            prior.Columns.Add("prior",typeof(int));
            using var candidates=new DataTable();
            candidates.Columns.Add("id",typeof(long));
            candidates.Columns.Add("qty_formula",typeof(string));
            long id=100000; // unrelated line IDs, potentially another owner/act
            foreach(var formula in formulas) candidates.Rows.Add(id++, (object?)formula??DBNull.Value);
            using var reader=new DataTableReader([prior,candidates]);
            SqlActExtraCommand.RequireNoIncomingExtraReferences(reader,ids,default);
        }
        var targets=new HashSet<long>{123,9223372036854775807};
        Read(["=@1234","=@01230+1","=@7123","=@123456789012345678901","=5+23"],targets);
        foreach(var formula in new[]{"=@123+1","=@000123*2","=@ 0 0 1 2 3+7","=@1\t2\u00a03",
            "@123+BROKEN","=@9223372036854775807"})
            Assert.Throws<SqlWriteDependencyException>(()=>Read([formula],targets));
        // A missing/oversized native candidate is not proof of absence.
        Assert.Throws<SqlWriteDependencyException>(()=>Read([null],targets));
        Assert.Throws<SqlWriteDependencyException>(()=>Read([new string(' ',1025)],targets));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(
            Enumerable.Repeat<string?>("=@1234",SqlActExtraCommand.MaxOriginalRows+1),targets));
        Assert.Throws<SqlWriteDependencyException>(()=>Read([],new HashSet<long>()));

        var sql=SqlActExtraCommand.IncomingExtraReferencesQuery("@p0,@p1");
        Assert.Contains("VALUES (@p0),(@p1)",sql);
        Assert.Contains("TOP(@maxOriginalRowsPlusOne)",sql);
        Assert.Contains("DATALENGTH(al.qty_formula)<=2048",sql);
        Assert.Contains("FROM dbo.act_lines al",sql);
        Assert.DoesNotContain("contract_id",sql); // invalid foreign references are possible
        Assert.DoesNotContain("act_id<>",sql);
        Assert.Contains("N'%@%'",sql);
        for(var digit=1;digit<=19;digit++)
            Assert.Contains($"SUBSTRING(d.digits,{digit},1)+N'%'",sql);
        Assert.Contains("AS (SELECT pos FROM @formulaIds WHERE extra=1)",
            SqlActExtraCommand.IncomingExtraReferencesQuery("SELECT pos FROM @formulaIds WHERE extra=1"));
    }

    [Fact]
    public void WholeActAndDependentExtraCannotConfirmChangedButStillValidSectionTree()
    {
        var p=new SqlActExtraCommand.Position(7,0,"extra","m",10d,15d,
            true,true,false,false,false,"",true,6d,"",false,SystemId:5);
        var own=new SqlActExtraCommand.Line(8,7,4d,"",15d,0d);
        var peer=new SqlActExtraCommand.PeerLine(9,1,true,new(10,7,6d,"",15d,0d));
        var selected=new HashSet<long>{5};
        var before=SqlActExtraCommand.NativeDeletionHierarchyEvidence([new(5,null,0),new(6,5,1)],selected);
        var drift=SqlActExtraCommand.NativeDeletionHierarchyEvidence([new(5,null,0),new(6,5,2)],selected);
        var links=new SqlActExtraCommand.ProtectedDeletionEvidence(0,"links",before);
        var cascade=new SqlActExtraCommand.DeletionCascade([7],[p],[peer],[own],links);
        var after=new SqlActExtraCommand.DeletionCascade([7],[p with {Qty=6d}],[peer],ProtectedLinks:links);
        cascade.VerifyAfter(after);
        Assert.Throws<InvalidDataException>(()=>cascade.VerifyAfter(after with {ProtectedLinks=links with {HierarchyDigest=drift}}));
        Assert.Throws<InvalidDataException>(()=>cascade.VerifyAfter(after with {Positions=[]}));
        Assert.Throws<InvalidDataException>(()=>cascade.VerifyAfter(after with {PeerLines=[peer with {ActId=99}]}));
        var evidence=new SqlActExtraCommand.FormulaDeletionEvidence([p],[peer],[8],links);
        Assert.False(SqlActExtraCommand.SameFormulaEvidence(evidence,evidence with {ProtectedLinks=links with {HierarchyDigest=drift}}));
    }

    [Fact]
    public void EveryExtraDeletionReaderSharesTheNativeHierarchyAndRetainedChildProof()
    {
        var extra=Source("SqlActExtraCommand.cs");
        var graph=Source("SqlActExtraCommand.FormulaDeletion.cs");
        Assert.Contains("captureLinkedHierarchy=linkedDeletionTarget.HasValue",extra);
        Assert.Contains("requireDeletionHierarchy:action==Action.Delete || IsCloneUndo",extra);
        Assert.Contains("after.DeletionHierarchyDigest!=current.DeletionHierarchyDigest",extra);
        Assert.Contains("deletionDependencyTarget:IsCloneUndo ? cloneId : action==Action.Delete ? positionId : null",extra);
        Assert.Contains("deletionIds:ids.ToHashSet()",extra);
        Assert.Contains("deletionIds:extraIds",graph);
        Assert.Contains("IncomingExtraReferencesQuery(keys)",graph);
        Assert.Contains("ActQuantityFormulas.ReferencesAnyStoredId(formula,ids)",graph);
        Assert.Contains("after.ProtectedDeletion!=current.ProtectedDeletion",extra);
        Assert.Contains("ReadNativeDeletionHierarchy(reader,systems.Values.ToHashSet(),token,allocationSystems,sectionRows)",extra);
        Assert.Contains("!NativeParentBeforeChild(SqlInteger.ReadInt64(reader,parentId)",extra);
        Assert.Contains("SqlInteger.ReadInt64(r,1)!=contractId",extra); // foreign act rows
        Assert.Contains("nested.parent_id=child.id",graph);
        Assert.Contains("linked.stage_src=child.id",graph);
        Assert.Contains("al.position_id=child.id",graph);
        Assert.Contains("""readHierarchy ? "\n"+DeletionHierarchyQuery""",graph);
        Assert.Contains("after.ProtectedLinks!=Evidence.ProtectedLinks",graph);
        Assert.Contains("if(extraKeys.Length!=0) cmd.CommandText+=ProtectedDeletionQueries(extraKeys)",graph);
        Assert.Contains("ProtectedDeletionQueries(keys)",extra);
        Assert.Contains("after.ProtectedLinks!=ProtectedLinks",extra);
    }

    [Fact]
    public void ScopedAuditIsAfterDmlAndBeforeNativeCollateralReadback()
    {
        var sql=Source("SqlServerActs.cs");
        var entry=sql.IndexOf("internal static void ApplyDelete(",StringComparison.Ordinal);
        Assert.True(entry>=0);
        var legacy=sql.IndexOf("if(expectedLines is null) LogDelete();",entry,StringComparison.Ordinal);
        var delete=sql.IndexOf("DELETE FROM dbo.acts",entry,StringComparison.Ordinal);
        var scoped=sql.IndexOf("if(expectedLines is not null) LogDelete();",entry,StringComparison.Ordinal);
        Assert.True(legacy>entry && delete>legacy && scoped>delete);
        var adapter=Source("SqlActLifecycleCommand.cs");
        var dml=adapter.IndexOf("SqlServerActs.ApplyDelete(",StringComparison.Ordinal);
        var journal=adapter.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,new SqlWriteReceipt",dml,StringComparison.Ordinal);
        var gone=adapter.IndexOf("using(var gone=",dml,StringComparison.Ordinal);
        var reread=adapter.IndexOf("extraCascade.VerifyAfter(extrasAfter)",dml,StringComparison.Ordinal);
        var legal=adapter.IndexOf("var after=SqlServerKsContractScope.Read",dml,StringComparison.Ordinal);
        var exact=adapter.IndexOf("if(!actual.Equals(item.Desired))",dml,StringComparison.Ordinal);
        Assert.True(dml>=0 && journal>dml && gone>journal && reread>gone && legal>reread && exact>legal);
        Assert.Contains("if(IsCreation) throw new InvalidOperationException",adapter);
        var executor=Source("SqlWriteExecutor.cs");
        var dispatch=executor.IndexOf("SqlActLifecycleCommand { IsCreation: false } actDeletion",StringComparison.Ordinal);
        var terminal=executor.IndexOf("actDeletion.ApplyAndRecordDeletion(conn, tx, intent)",StringComparison.Ordinal);
        var fallback=executor.IndexOf("var receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && terminal>dispatch && fallback>terminal);
    }
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db",file))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",file));
    }
}
