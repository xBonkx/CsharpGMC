using System.Buffers.Binary;
using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlExcelAppendCommand
{
    private sealed record SpecStep(string FileHash, string Catalog, bool Removing,
        SqlWriteGeneratedIds.RequestIdentity? Previous, string? PreviousArtifact=null);
    internal sealed record SectionProof(long[] Ids, int Order, long Audit, string Graph, string AuditDigest);
    private readonly SpecStep? spec;
    private readonly string sourceFile;
    internal bool SupportsOwnHistory => spec is not null;
    internal string SpecFileHash => spec!.FileHash;
    internal bool RemovesSection => spec is { Removing:true };
    internal string SectionName => blocks.Single().Sections.Single().Name;
    internal int SectionRows => blocks.Single().Sections.Single().Positions.Count;
    private int IdCount => SectionRows + 1;
    private static int SectionBytes(int count) => checked(SqlWriteGeneratedIds.PayloadBytes(count) + sizeof(int) + sizeof(long) + 2 * Sha256Bytes);
    private int ProofBytes => SectionBytes(IdCount);
    private static SqlWriteDependencyException Stale() => new("Не подтверждены исходный состав КП, каталог или собственная квитанция Excel. Обновите КП.");

    internal static bool IsNewOrdinarySection(ExcelImportBlock block,IReadOnlyList<ExcelExistingDifference> differences,
        IReadOnlyList<ExcelExistingSectionIdentity> native)
    {
        static string Normal(string? value)=>ExcelExistingUpdatePlan.Normalize(value);
        if (block.Sections.Count != 1 || block.Warnings.Count != 0 || block.Checks.Any(x=>!x.Passed) ||
            block.Sections[0] is not { Parent.Length:0, Smr:null } section || section.Positions.Count==0 ||
            section.Positions.Count >= SqlWriteGeneratedIds.MaxCount ||
            section.Positions.Any(p=>p.Children.Count!=0 || p.Extra.Count!=0 || p.SourceRow<=0) ||
            section.Positions.Select(p=>p.SourceRow).Distinct().Count()!=section.Positions.Count ||
            string.IsNullOrWhiteSpace(section.Name) || native.Any(s=>
                Normal(s.Name)==Normal(section.Name) || s.ParentName is { Length:>0 } parent && Normal(parent+" / "+s.Name)==Normal(section.Name))) return false;
        var expected=ExcelExistingUpdatePlan.Flatten([block]);
        var incoming=differences.Where(d=>d.Source is not null).ToArray();
        return incoming.Select(d=>d.Source).OrderBy(r=>r?.Ordinal).SequenceEqual(expected) && incoming.All(d=>d is {
            Existing:null, Kind:ExcelExistingChangeKind.Conflict or ExcelExistingChangeKind.Added,
            Source:{StableId:null,ParentOrdinal:null} }) &&
            incoming.Select(d=>ExcelExistingUpdatePlan.Normalize(d.Source!.Name)+"|"+ExcelExistingUpdatePlan.Normalize(d.Source.Unit,true))
                .Distinct(StringComparer.Ordinal).Count()==incoming.Length &&
            differences.Where(d=>d.Source is null).All(d=>d.Kind==ExcelExistingChangeKind.DeletedInSource);
    }

    internal static SqlExcelAppendCommand? SpecificationPreview(SqlConnection conn,SqlTransaction tx,string nonce,
        SqlSectionIdentity owner,string file,string hash,ExcelImportBlock block,IReadOnlyList<ExcelExistingDifference> differences,
        IReadOnlyList<ExcelExistingSectionIdentity> native,CancellationToken ct)
    {
        if (!IsNewOrdinarySection(block,differences,native))return null;
        var original=ReadOriginal(conn,tx,owner.ContractId,ct);
        if (!original.RequiresProtectedGraph || original.Identity!=owner || !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,ct))
            throw Stale();
        var catalog=CatalogWitness(conn,tx,block,ct);
        var command=new SqlExcelAppendCommand(nonce,original,file,[block],Guid.NewGuid(),Guid.NewGuid(),new(hash,catalog,false,null));
        SqlServerExcelAppend.RequireAudit(conn,tx,owner.ContractId,owner.ObjectId,command.keys,null,ct);
        return command;
    }

    internal SqlExcelAppendCommand PrepareSpecification(Guid session) =>
        spec is { Previous:null,Removing:false } ? new(FixtureNonce,original,sourceFile,blocks,Guid.NewGuid(),session,spec) : throw Stale();

    internal SqlExcelAppendCommand InvertSpecification(Guid session,SqlWriteExecutionResult previous)
    {
        if (spec is null) throw Stale();
        var acknowledgement=SqlWriteReceipt.RequireConfirmed(session,Intent,previous); // stored artifact remains mandatory under the writer fence
        return new(FixtureNonce,original,sourceFile,blocks,Guid.NewGuid(),session,
            new(spec.FileHash,spec.Catalog,!spec.Removing,new SqlWriteGeneratedIds.RequestIdentity(Intent),
                acknowledgement.GeneratedIdentity is { } bytes ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) : null));
    }

    private static string CatalogWitness(SqlConnection conn,SqlTransaction tx,ExcelImportBlock b,CancellationToken ct)
    {
        var keys=b.Sections.Single().Positions.Select(p=>Catalog.Key(p.Name,p.Unit)).Distinct(StringComparer.Ordinal).ToArray();
        using var cmd=new SqlCommand("""
            DECLARE @k table(k nvarchar(600) NOT NULL);
            INSERT @k SELECT value FROM OPENJSON(@keys);
            IF EXISTS (SELECT 1 FROM @k k WHERE
               (SELECT COUNT_BIG(*) FROM dbo.catalog_items c WITH (HOLDLOCK) WHERE c.[key]=k.k)<>1 OR
               NOT EXISTS (SELECT 1 FROM dbo.catalog_items c WITH (HOLDLOCK) WHERE
               CONVERT(varbinary(max),c.[key])=CONVERT(varbinary(max),k.k) AND c.[key]=k.k))
              THROW 51007,N'Отсутствует точное соответствие в каталоге',1;
            SELECT c.* FROM dbo.catalog_items c WITH (HOLDLOCK)
              JOIN @k k ON c.[key]=k.k ORDER BY c.id;
            """,conn,tx);
        cmd.Parameters.Add("@keys",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(keys);
        return DigestRows(cmd,ct);
    }

    private string AuditWitness(SqlConnection conn,SqlTransaction tx,long audit,CancellationToken ct)
    {
        using var cmd=new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM dbo.change_log WITH(HOLDLOCK) WHERE id=@audit AND entity_id=@doc
              AND contract_id=@doc AND object_id=@obj AND entity=N'contract' AND action=N'excel_append'
              AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@key))
              THROW 51007,N'Не подтверждена исходная запись истории Excel',1;
            SELECT * FROM dbo.change_log WITH(HOLDLOCK) WHERE id=@audit;
            """,conn,tx);
        cmd.Parameters.Add("@audit",SqlDbType.BigInt).Value=audit;
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,-1).Value=keys.Single();
        return DigestRows(cmd,ct);
    }

    private SectionProof GeneratedSection(SqlConnection conn,SqlTransaction tx,long? ownAudit)
    {
        using var cmd=new SqlCommand("SELECT id,row_order FROM #excel_sections ORDER BY id; SELECT idx,id FROM #excel_ids ORDER BY idx; "+
            (ownAudit.HasValue ? "SELECT @audit;" : """
                SELECT a.id FROM #excel_append_audit a JOIN dbo.change_log l ON l.id=a.id
                WHERE NOT EXISTS (SELECT a.ts,CONVERT(varbinary(max),a.[user]),CONVERT(varbinary(max),a.entity),
                    a.entity_id,CONVERT(varbinary(max),a.action),CONVERT(varbinary(max),a.details),a.contract_id,a.object_id
                    EXCEPT SELECT l.ts,CONVERT(varbinary(max),l.[user]),CONVERT(varbinary(max),l.entity),
                    l.entity_id,CONVERT(varbinary(max),l.action),CONVERT(varbinary(max),l.details),l.contract_id,l.object_id);
                """),conn,tx);
        if (ownAudit.HasValue)cmd.Parameters.Add("@audit",SqlDbType.BigInt).Value=ownAudit.Value;
        int order; long audit; var ids=new long[IdCount];
        using (var rd=cmd.ExecuteReader())
        {
            if (!rd.Read()) throw Stale();
            ids[0]=SqlInteger.ReadInt64(rd,0);order=SqlInteger.RequireInt32(rd.GetValue(1));
            if (rd.Read() || !rd.NextResult()) throw Stale();
            for(var i=1;i<ids.Length;i++)
            {
                if (!rd.Read() || SqlInteger.RequireInt32(rd.GetValue(0))!=i-1)throw Stale();
                ids[i]=SqlInteger.ReadInt64(rd,1);
            }
            if (rd.Read() || !rd.NextResult() || !rd.Read()) throw Stale();
            audit=SqlInteger.ReadInt64(rd,0);
            if (audit<=0 || rd.Read() || rd.NextResult())throw Stale();
        }
        var graph=ImportedDigest(conn,tx,original.Identity.ContractId,JsonSerializer.Serialize(ids[..1]),default);
        return new(ids,order,audit,graph,AuditWitness(conn,tx,audit,default));
    }

    internal static byte[] PackSection(SqlWriteIntent intent,string nonce,SectionProof p)
    {
        if (p.Ids.Length<2 || p.Ids.Any(id=>id is <=0 or >int.MaxValue) || p.Order<0 || p.Audit<=0 ||
            p.Graph.Length!=2*Sha256Bytes || p.AuditDigest.Length!=2*Sha256Bytes)
            throw new InvalidDataException("Invalid generated Excel section proof.");
        var bytes=SqlWriteGeneratedIds.Encode(intent,nonce,p.Ids,independentParent:true);
        int start=bytes.Length;
        Array.Resize(ref bytes,SectionBytes(p.Ids.Length));
        var tail=bytes.AsSpan(start);
        BinaryPrimitives.WriteInt32LittleEndian(tail,p.Order);
        BinaryPrimitives.WriteInt64LittleEndian(tail[4..],p.Audit);
        Convert.FromHexString(p.Graph).CopyTo(tail[12..]);
        Convert.FromHexString(p.AuditDigest).CopyTo(tail[(12+Sha256Bytes)..]);
        return bytes;
    }

    private SectionProof StoredSection(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity identity,CancellationToken ct,byte[]? acknowledged=null,string? sourceHash=null)
    {
        var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,identity,ProofBytes,ct);
        if (bytes is null || acknowledged is not null && !bytes.AsSpan().SequenceEqual(acknowledged) ||
            sourceHash is not null && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))!=sourceHash)throw Stale();
        return UnpackSection(bytes,identity,FixtureNonce,IdCount);
    }

    internal static SectionProof UnpackSection(byte[] bytes,SqlWriteGeneratedIds.RequestIdentity identity,string nonce,int count)
    {
        if (count<2 || bytes.Length!=SectionBytes(count))throw new InvalidDataException("Invalid generated Excel section proof.");

        int n=SqlWriteGeneratedIds.PayloadBytes(count);
        var ids=SqlWriteGeneratedIds.Decode(bytes[..n],identity,nonce,count,true);
        var tail=bytes.AsSpan(n);
        var p=new SectionProof(ids,BinaryPrimitives.ReadInt32LittleEndian(tail),
            BinaryPrimitives.ReadInt64LittleEndian(tail[4..]),Convert.ToHexString(tail.Slice(12,Sha256Bytes)),
            Convert.ToHexString(tail[(12+Sha256Bytes)..]));
        if (p.Order<0 || p.Audit<=0 || p.Ids.Any(id=>id>int.MaxValue))throw new InvalidDataException("Invalid generated Excel section proof.");
        return p;
    }

    private void VerifySectionState(SqlConnection conn,SqlTransaction tx,Guid marker,SectionProof p,bool absent,CancellationToken ct)
    {
        long doc=original.Identity.ContractId;
        var json=JsonSerializer.Serialize(p.Ids[..1]);
        if (ReadIndependentIdentity(conn,tx,doc,ct,out var protectedGraph)!=original.Identity || !protectedGraph ||
            CatalogWitness(conn,tx,blocks.Single(),ct)!=spec!.Catalog ||
            ReadMarker(conn,tx,ct,false,marker)!=(json,p.Graph) || AuditWitness(conn,tx,p.Audit,ct)!=p.AuditDigest ||
            ExistingDigest(conn,tx,doc,false,ct,absent ? null : p.Ids[0])!=original.Digest ||
            !absent && ImportedDigest(conn,tx,doc,json,ct)!=p.Graph)throw Stale();
        SqlKpCopyUndoSql.ProveAppendedSection(conn,tx,doc,p.Ids[0],p.Order,p.Ids[1..],absent,false,ct);
    }

    internal void RequireSpecOriginal(SqlConnection conn,SqlTransaction tx,CancellationToken ct)
    {
        if (spec is not { Previous:null,Removing:false } || ReadOriginal(conn,tx,original.Identity.ContractId,ct)!=original ||
            !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,ct) || CatalogWitness(conn,tx,blocks.Single(),ct)!=spec.Catalog) throw Stale();
    }

    internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadSpecReceiptValues(SqlConnection conn,SqlTransaction tx,
        int contract,Guid epoch,byte[]? acknowledged,CancellationToken ct)
    {
        if (spec is null || contract!=original.Identity.ContractId || epoch!=Intent.ProtocolEpoch)throw Stale();
        var p=StoredSection(conn,tx,new(Intent),ct,acknowledged);
        VerifySectionState(conn,tx,Intent.OperationId,p,spec.Removing,ct);
        return new Dictionary<SqlWriteTarget,SqlWriteValue>
        { [Intent.Changes.Single().Target]=SqlWriteValue.From(Intent.OperationId.ToString("N")) };
    }

    private SqlWriteReceipt ApplySpecification(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        var step=spec!; long doc=original.Identity.ContractId;
        SectionProof? prior=null;
        if(step.Previous is { } source)
        {
            if(source.ClientSessionId!=intent.ClientSessionId || source.ProtocolEpoch!=intent.ProtocolEpoch)throw Stale();
            prior=StoredSection(conn,tx,source,default,sourceHash:step.PreviousArtifact);
            VerifySectionState(conn,tx,source.OperationId,prior,!step.Removing,default);
        }
        else RequireSpecOriginal(conn,tx,default);
        SectionProof p;
        if(step.Removing)
        {
            p=prior ?? throw Stale();
            SqlKpCopyUndoSql.ProveAppendedSection(conn,tx,doc,p.Ids[0],p.Order,p.Ids[1..],false,true,default);
        }
        else
        {
            SqlServerExcelAppend.ApplyInTransaction(conn,tx,doc,blocks,keys,default,prior?.Audit,captureAudit:prior is null);
            p=GeneratedSection(conn,tx,prior?.Audit);
            if(prior is not null && (p.AuditDigest!=prior.AuditDigest || p.Order!=prior.Order))throw Stale();
        }
        WriteMarker(conn,tx,JsonSerializer.Serialize(p.Ids[..1]),p.Graph);
        var c=intent.Changes.Single();
        var bytes=PackSection(Intent,FixtureNonce,p);
        var receipt=new SqlWriteReceipt(intent,[new(c.Target,c.Expected,c.Desired)]) { GeneratedIdentity=bytes };
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if (!step.Removing)SqlServerExcelPositionBatch.Verify(conn,tx,default);
        var stored=SqlWriteGeneratedIds.ReadPayload(conn,tx,intent,ProofBytes,default);
        if(stored is null || !bytes.AsSpan().SequenceEqual(stored))throw Stale();
        if (step.Previous is { } previous && prior is not null &&
            ReadMarker(conn,tx,default,false,previous.OperationId)!=(JsonSerializer.Serialize(prior.Ids[..1]),prior.Graph))
            throw Stale();
        VerifySectionState(conn,tx,intent.OperationId,p,step.Removing,default);
        return receipt;
    }
}
