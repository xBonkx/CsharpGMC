using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKpCopyOwnUndoTests
{
    [Fact]
    public void FullDestinationProofDistinguishesEditsNullEmptyAndTypedMembership()
    {
        var baseline=Proof("same",9,2);
        Assert.Equal(baseline,Proof("same",9,2));
        Assert.NotEqual(baseline,Proof("changed",9,2));
        Assert.NotEqual(baseline,Proof("same ",9,2));
        Assert.NotEqual(baseline,Proof("same",9,2.01)); // same IDs, colleague changed only the price
        Assert.NotEqual(Proof(null,9,2),Proof("",9,2));
        // DataTable normalizes signed zero before the reader sees it. Check
        // actual numeric changes through the row witness and raw signed zero
        // separately through the same scalar codec used by WriteEvidence.
        Assert.NotEqual(Proof("same",9,0d),Proof("same",9,double.Epsilon));
        Assert.False(NativeDouble(0d).AsSpan().SequenceEqual(NativeDouble(BitConverter.Int64BitsToDouble(long.MinValue))));
        Assert.Throws<SqlWriteDependencyException>(()=>Proof("same",99,2));
        Assert.Throws<SqlWriteDependencyException>(()=>Proof("same",9,2,add:true));

        string Proof(string? note,long position,double amount,bool add=false)
        {
            using var c=Rows(78,"contract");
            using var s=Rows(9,"section",stageLink:"stage_sys_src");
            using var p=Rows(position,note,amount,stageLink:"stage_src");
            if(add)p.Rows.Add(122,"new child",2d);
            using var reader=new DataTableReader([c,s,p]);
            return SqlKpCopyDestinationProof.ReadDigest(reader,new SqlKpCopyReceiptMap(77,78,[new(7,9)],[new(8,9)]),default);
        }
    }

    [Fact]
    public void UndoCannotTreatAChangedCompanyVatOrSignatureAsItsUntouchedDestination()
    {
        var before = Proof(12L,20d,false);
        Assert.Equal(before,Proof(12L,20d,false));
        Assert.NotEqual(before,Proof(34L,20d,false));
        Assert.NotEqual(before,Proof(null,20d,false));
        Assert.NotEqual(before,Proof(12L,double.BitIncrement(20d),false));
        Assert.NotEqual(before,Proof(12L,20d,true));

        string Proof(long? company,double vat,bool signed)
        {
            using var header = new DataTable();
            header.Columns.Add("witness_id",typeof(long));
            header.Columns.Add("company_id",typeof(long));
            header.Columns.Add("vat_rate",typeof(double));
            header.Columns.Add("locked",typeof(bool));
            header.Rows.Add(78L,(object?)company ?? DBNull.Value,vat,signed);
            using var sections = Rows(9,"section",stageLink:"stage_sys_src");
            using var positions = Rows(9,"position",2d,stageLink:"stage_src");
            using var reader = new DataTableReader([header,sections,positions]);
            return SqlKpCopyDestinationProof.ReadDigest(reader,new SqlKpCopyReceiptMap(77,78,[new(7,9)],[new(8,9)]),default);
        }
    }

    [Theory]
    [InlineData("stage_sys_src",0L)]
    [InlineData("stage_sys_src",41L)]
    [InlineData("stage_src",0L)]
    [InlineData("stage_src",41L)]
    public void DestinationProofRejectsNativeStageBacklinks(string column,long value)
    {
        using var c=Rows(78,"contract");
        using var s=Rows(9,"section",stageLink:"stage_sys_src");
        using var p=Rows(9,"position",stageLink:"stage_src");
        (column=="stage_sys_src" ? s : p).Rows[0][column]=value;
        using var reader=new DataTableReader([c,s,p]);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyDestinationProof.ReadDigest(reader,
            new SqlKpCopyReceiptMap(77,78,[new(7,9)],[new(8,9)]),default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DestinationProofRequiresNativeBacklinkColumnsEvenForEmptyCollections(bool wrongType)
    {
        using var c=Rows(78,"contract");
        using var s=Rows(9,"section",stageLink:"stage_sys_src");
        using var p=Rows(9,"position",stageLink:"stage_src");
        s.Clear();
        p.Clear();
        using (var complete = new DataTableReader([c,s,p]))
            Assert.NotEmpty(SqlKpCopyDestinationProof.ReadDigest(complete,new SqlKpCopyReceiptMap(77,78,[],[]),default));
        p.Columns.Remove("stage_src");
        if(wrongType) p.Columns.Add("stage_src",typeof(int));
        using var reader=new DataTableReader([c,s,p]);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyDestinationProof.ReadDigest(reader,
            new SqlKpCopyReceiptMap(77,78,[],[]),default));
    }

    [Fact]
    public void OwnUndoRequiresActualOwnAckAndDestinationReceipt()
    {
        var forward=Sample();
        var receipt=new SqlWriteReceipt(forward.Intent,forward.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var map=new SqlKpCopyReceiptMap(77,78,[new(7,9)],[new(8,9)]);
        var encoded=map.WithDestinationProof(new string('A',64)).Encode(forward.Intent,forward.FixtureNonce);
        var owner=forward.Intent.ClientSessionId;
        var operation=Guid.NewGuid();
        var undo=forward.CreateUndo(owner,ack,operation,encoded,78);
        Assert.Equal(SqlWriteReceiptStore.LookupSql,SqlWriteReceiptStore.LookupSqlForExactCopy(undo,undo.Intent));
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateUndo(owner,ack,operation,encoded,77));
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateUndo(owner,ack,operation,encoded,79));
        Assert.Equal(78L,undo.Intent.Changes.Single().Target.Id);
        var scope=undo.PrepareScope(undo.Intent);
        Assert.True(undo.OwnsExecutionPlan(scope.WithExecutorPrefix(undo.Intent.OperationId)));
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,78,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
            scope.Requests);
        Assert.DoesNotContain(scope.Requests,r=>r.Key.Resource.Contains("00000000000000000077"));
        Assert.Throws<InvalidOperationException>(()=>forward.CreateUndo(Guid.NewGuid(),ack,operation,encoded,78));
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateUndo(owner,ack,forward.Intent.OperationId,encoded,78));
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateUndo(owner,ack,operation,map.Encode(forward.Intent,forward.FixtureNonce),78));
        Assert.Throws<InvalidOperationException>(()=>forward.CreateUndo(owner,new(SqlWriteExecutionState.Unconfirmed),operation,encoded,78));
        Assert.Throws<InvalidDataException>(()=>forward.CreateUndo(owner,ack,operation,[..encoded,0],78));

        var directReceipt=new SqlWriteReceipt(forward.Intent,receipt.Changes) { GeneratedIdentity=encoded };
        var directAck=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,directReceipt);
        var changed=encoded.ToArray(); changed[^1]^=1;
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateUndo(owner,directAck,operation,changed,78));
    }

    [Fact]
    public void DependencyAndRemovalBatchesFencePhysicalAndSoftEdgesWithoutGenericDelete()
    {
        var schema=SqlKpCopyUndoSql.SchemaSql();
        Assert.Contains("fk.delete_referential_action<>0",schema);
        Assert.Contains("fk.is_not_trusted=1",schema);
        Assert.Contains("k.key_ordinal=1 AND k.is_included_column=0",schema);
        Assert.Contains("sys.security_policies",schema);
        var before=SqlKpCopyUndoSql.DependencySql(false);
        var after=SqlKpCopyUndoSql.DependencySql(true);
        foreach(var e in SqlKpCopyUndoSql.Incoming)
        {
            Assert.Contains($"N'{e.Table}',N'{e.Column}'",schema);
            Assert.Contains($"dbo.{e.Table} d WITH (HOLDLOCK,FORCESEEK)",before);
            Assert.Contains($"d.[{e.Column}]",after);
        }
        Assert.Contains("WHERE [key]=@archive",before);
        Assert.Equal(2,SqlKpCopyUndoSql.Incoming.Count(e=>e.AllowOwnChildren));
        Assert.Contains("own.id=d.id",before);
        Assert.DoesNotContain("own.id=d.id",after);
        Assert.Contains("ON d.id=m.id",after);
        var delete=SqlKpCopyUndoSql.RemovalSql;
        Assert.Contains("@positions m JOIN dbo.positions p ON p.id=m.id",delete);
        Assert.Contains("@systems m JOIN dbo.systems sy ON sy.id=m.id",delete);
        Assert.Contains("id=@target AND object_id=@owner",delete);
        Assert.DoesNotContain("UPDATE ",delete);
        Assert.DoesNotContain("DELETE FROM dbo.price_history",delete);
        Assert.DoesNotContain("DELETE FROM dbo.change_log",delete);
    }

    [Fact]
    public void ExecutorReplaysReceiptBeforeInverseAndUnchangedDestinationIsProvedBeforeDeletion()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db")))
            root=root.Parent;
        Assert.NotNull(root);
        var db=Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db");
        var executor=File.ReadAllText(Path.Combine(db,"SqlWriteExecutor.cs"));
        var route=executor.Split("internal static SqlWriteExecutionResult ExecutePrepared(")[1];
        Assert.True(route.IndexOf("return (prior, prior.State == SqlWriteJournalState.Recorded);",StringComparison.Ordinal) <
            route.IndexOf("kpCopy.ApplyAndRecord",StringComparison.Ordinal));
        var inverse=File.ReadAllText(Path.Combine(db,"SqlKpCopyCommand.OwnUndo.cs"))
            .Split("private SqlWriteReceipt ApplyUndo(")[1].Split("public static partial class SqlServerWorkspace")[0];
        var postImage=inverse.IndexOf("SqlKpCopyDestinationProof.Read",StringComparison.Ordinal);
        var fence=inverse.IndexOf("removed:false",StringComparison.Ordinal);
        var delete=inverse.IndexOf("RemoveOnlyMappedRows",StringComparison.Ordinal);
        var record=inverse.IndexOf("RecordKpCopy",StringComparison.Ordinal);
        var post=inverse.IndexOf("removed:true",StringComparison.Ordinal);
        Assert.True(postImage>=0&&postImage<fence&&fence<delete&&delete<record&&record<post);
        Assert.DoesNotContain("SourceSnapshot",inverse);
        Assert.DoesNotContain("SourceId",inverse);
    }

    private static SqlKpCopyCommand Sample()
    {
        var nonce=Guid.NewGuid().ToString("N");
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),5,1,12);
        var source=new SqlKpCopySourceSnapshot.Evidence(nonce,9,77,cursor,"source-proof");
        var destination=new SqlEmptyKpCreateCommand.Basis(9,"Object","",[new(77,1,null)],[],cursor);
        var doc=new DocRow(77,9,"kp","КП","Источник","Источник","","",true,0m,0m,0m,0)
            { LegalIdentity=new(null,false,"","",null,"") };
        return new(nonce,new(source,destination,doc),
            new SqlServerWorkspace.NewContractData("kp","8","19.12.2026","Вариант",null,null),Guid.NewGuid(),Guid.NewGuid());
    }

    private static byte[] NativeDouble(double n)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(n));
        return buffer.ToArray();
    }

    private static DataTable Rows(long id,string? text,double amount=2,string? stageLink=null)
    {
        var result=new DataTable();
        result.Columns.Add("witness_id",typeof(long));
        result.Columns.Add("note",typeof(string));
        result.Columns.Add("price",typeof(double));
        if(stageLink is not null) result.Columns.Add(stageLink,typeof(long));
        result.Rows.Add(id,(object?)text??DBNull.Value,amount);
        return result;
    }
}
