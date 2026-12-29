using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Source-only precondition for a KP copy. Not adapter admission,
/// destination membership/ordering, selected company proof, a receipt or Undo.</summary>
internal static class SqlKpCopySourceSnapshot
{
    internal const int MaxSystems = 384;
    internal const int MaxPositions = 4096;
    internal const long MaxNativeTextBytes = 16 * 1024 * 1024;

    internal sealed record AnnexSource(long Agreement, long Company, string Number, long? Parent);
    internal sealed record Evidence(string Nonce, long ObjectId, long SourceId,
        SqlWriteFeedCursor Cursor, string NativeDigest, int? FullId = null, bool RegularStage = false, AnnexSource? Annex = null);

    internal static Task<Evidence> CaptureAsync(string connection, string nonce, long objectId, long sourceId,
        SqlWriteFeedCursor displayed, CancellationToken token = default)
    {
        if (objectId <= 0 || sourceId <= 0 || displayed.IsPartial)
            throw Changed();
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            if (!cursor.IsCompletedContinuationOf(displayed)) throw Changed();
            return CaptureWithinSnapshot(conn, tx, nonce, objectId, sourceId, cursor, ct);
        }, token);
    }

    // Only the admitted writer may call this, inside its existing transaction
    // and after the canonical write scope. Serializable protects the same
    // narrow physical source ranges needed by CopyContractInTransaction.
    internal static void RequireUnchanged(SqlConnection conn, SqlTransaction tx, string nonce,
        Evidence expected, CancellationToken token = default)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Serializable ||
            !StringComparer.Ordinal.Equals(expected.Nonce, nonce) || expected.Cursor.IsPartial ||
            expected.ObjectId <= 0 || expected.SourceId <= 0 ||
            !StringComparer.Ordinal.Equals(expected.NativeDigest,
                Read(conn, tx, expected.ObjectId, expected.SourceId, token, expected.FullId, expected.RegularStage, expected.Annex)))
            throw Changed();
    }

    internal static Evidence CaptureWithinSnapshot(SqlConnection conn, SqlTransaction tx, string nonce,
        long objectId, long sourceId, SqlWriteFeedCursor cursor, CancellationToken token, int? fullId = null, bool regularStage = false, AnnexSource? annex = null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (objectId <= 0 || sourceId <= 0 || cursor.IsPartial || regularStage && fullId is not > 0) throw Changed();
        return new(nonce, objectId, sourceId, cursor, Read(conn, tx, objectId, sourceId, token, fullId, regularStage, annex), fullId, regularStage, annex);
    }

    private static string Read(SqlConnection conn, SqlTransaction tx, long objectId, long sourceId, CancellationToken token, int? fullId, bool regularStage, AnnexSource? annex)
    {
        if(regularStage && fullId is not >0 || annex is not null && fullId.HasValue) throw Changed();
        var native = ReadNative(conn, tx, objectId, sourceId, token, fullId, regularStage, annex);
        if (fullId is not int full) return native;
        var allocation = regularStage ? ReadRegularStageProof(conn,tx,objectId,sourceId,full,token) :
            SqlServerStages.RestCopyDigest(conn, tx, full, sourceId, token);
        return SqlActSignatureCommand.Digest(new { native, full, allocation });
    }

    // A regular stage is its saved physical copy, not a recalculated remainder.
    // Reuse the same native owner and allocation witness as stage section copy;
    // prove the complete parent's allocation cohort both before and after the
    // existing copy journal. The new KP never acquires these source links.
    private static string ReadRegularStageProof(SqlConnection conn,SqlTransaction tx,long objectId,
        long sourceId,long fullId,CancellationToken token)
    {
        var stage=ReadRegularStageIdentity(conn,tx,sourceId,token);
        var parent=ReadRegularStageIdentity(conn,tx,fullId,token);
        RequireRegularStageOwner(stage,parent,objectId,sourceId,fullId);
        using var cmd=new SqlCommand("""
            SELECT id,object_id,company_id,stage_of,stage_no,stage_rest,locked,stage_sum,form,smr_mode,smr_percent,
                smr_amount,transport_amount,pnr_amount,vat_rate,discount_percent
            FROM dbo.contracts WHERE id=@full OR stage_of=@full ORDER BY id;
            """,conn,tx);
        SqlSystemCopyCommand.AppendAllocationsRead(cmd,stage);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var allocations=SqlStageCreationCommand.ReadRestDigestResults(reader,token);
        reader.Close();
        var acts=SqlActLifecycleCommand.ReadNativeStageCopyActs(conn,tx,fullId,token);
        return SqlActSignatureCommand.Digest(new {stage,parent,allocations,acts});
    }

    // Read-only identity has the same owner/structure/foreign-link guard,
    // but deliberately not the mutating signed-state gate. No structural
    // writer can acquire that permission by reading a protected source.
    private static SqlSectionIdentity ReadRegularStageIdentity(SqlConnection conn,SqlTransaction tx,long id,CancellationToken token)
    {
        if(!ReferenceEquals(conn,tx.Connection) || tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.Serializable))
            throw Changed();
        using var cmd=new SqlCommand(SqlSectionOrderOriginal.RegularStageCopyIdentitySql,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var identity=SqlSectionIdentity.ReadOwned(reader,id,token);
        if(reader.NextResult()) throw Changed();
        return identity;
    }

    internal static void RequireRegularStageOwner(SqlSectionIdentity stage,SqlSectionIdentity parent,long objectId,long sourceId,long fullId)
    {
        if(fullId<=0 || sourceId==fullId || stage.ContractId!=sourceId || parent.ContractId!=fullId ||
            stage.ObjectId!=objectId || parent.ObjectId!=objectId || stage.StageOf!=fullId ||
            stage.ProtocolEpoch!=parent.ProtocolEpoch || stage.CompanyId!=parent.CompanyId ||
            stage is not {Schema32Fixture:true,Kind:"kp",BaseContractId:null,AgreementId:null,AnnexNumber:"",ParentKind:"kp",ParentBaseId:null} ||
            parent is not {Schema32Fixture:true,Kind:"kp",StageOf:null,BaseContractId:null,AgreementId:null,AnnexNumber:""})
            throw Changed();
    }

    private static string ReadNative(SqlConnection conn, SqlTransaction tx, long objectId, long sourceId,
        CancellationToken token, int? fullId,bool regularStage, AnnexSource? annex)
    {
        // TOP is inside each range read, before the presentation order. FORCESEEK
        // rejects a missing usable range access path instead of broadening the writer.
        using var cmd = new SqlCommand("""
            SELECT c.id,CONVERT(bigint,0)+COALESCE(DATALENGTH(o.name),0)+COALESCE(DATALENGTH(c.kind),0)
                    +COALESCE(DATALENGTH(c.number),0)+COALESCE(DATALENGTH(c.[date]),0)+COALESCE(DATALENGTH(c.name),0)
                    +COALESCE(DATALENGTH(c.smr_mode),0)+COALESCE(DATALENGTH(c.m2_mode),0)+COALESCE(DATALENGTH(c.transport_note),0)
                    +COALESCE(DATALENGTH(c.ks_site_part),0)+COALESCE(DATALENGTH(c.form),0) AS payload_bytes,
                o.name,c.object_id,c.company_id,c.vat_rate,c.kind,c.number,c.[date],c.name,c.smr_mode,
                c.smr_percent,c.smr_amount,c.transport_amount,c.m2_mode,c.pnr_amount,c.transport_cost,
                c.transport_note,c.ks_site_part,c.form,c.discount_percent,c.locked
            """ + (regularStage ? ",c.stage_no,c.stage_rest,c.stage_sum\n" : "\n") + """
            FROM dbo.contracts c WITH (FORCESEEK)
            JOIN dbo.objects o WITH (FORCESEEK) ON o.id=c.object_id
            WHERE c.id=@source AND o.id=@object AND o.archived=0
                AND ((@agreement IS NULL AND c.kind COLLATE Latin1_General_100_BIN2=N'kp' AND DATALENGTH(c.kind)=DATALENGTH(N'kp')
                    AND c.base_contract_id IS NULL AND c.agreement_id IS NULL
                    AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WITH (FORCESEEK) WHERE ml.document_id=c.id))
                  OR (c.agreement_id=@agreement AND c.company_id=@company AND @parent IS NULL
                    AND ((@base IS NULL AND c.kind=N'main' AND c.base_contract_id IS NULL)
                      OR (@base IS NOT NULL AND c.kind=N'dop' AND c.base_contract_id=@base))
                    AND CONVERT(varbinary(max),ISNULL(c.annex_number,N''))=CONVERT(varbinary(max),@annex)))
                AND ((@parent IS NULL AND c.stage_of IS NULL AND c.stage_rest=0 AND (c.stage_no IS NULL OR c.stage_no=0))
                    OR (c.stage_of=@parent AND c.stage_no>0 AND
                        ((@regularStage=0 AND c.stage_rest=1 AND c.locked=1 AND c.stage_sum IS NULL) OR
                         (@regularStage=1 AND c.stage_rest=0 AND c.locked IN (0,1)))))
                AND NOT
            """ + "\n" + SqlServerWorkspace.KpArchiveExistsInSnapshotSql + """
            ;
            SELECT bounded.* FROM (
                SELECT TOP(@systems) sy.id,CONVERT(bigint,0)+COALESCE(DATALENGTH(sy.name),0)
                        +COALESCE(DATALENGTH(sy.heading),0)+COALESCE(DATALENGTH(sy.source_num),0) AS payload_bytes,
                    sy.parent_id,sy.[order],sy.name,sy.heading,sy.smr_amount,sy.source_num
                FROM dbo.systems sy WITH (FORCESEEK) WHERE sy.contract_id=@source
            ) bounded ORDER BY bounded.id;
            SELECT bounded.* FROM (
                SELECT TOP(@positions) p.id,CONVERT(bigint,0)+COALESCE(DATALENGTH(p.num),0)
                        +COALESCE(DATALENGTH(p.basis),0)+COALESCE(DATALENGTH(p.name),0)+COALESCE(DATALENGTH(p.unit),0)
                        +COALESCE(DATALENGTH(p.note),0)+COALESCE(DATALENGTH(p.extra_json),0)
                        +COALESCE(DATALENGTH(p.formulas),0)+COALESCE(DATALENGTH(p.cost_note),0)
                        +COALESCE(DATALENGTH(p.cost_color),0) AS payload_bytes,
                    p.system_id,p.parent_id,p.out_of_kp,p.[order],p.catalog_item_id,p.num,p.basis,p.name,p.unit,
                    p.qty,p.price,p.purchase_price,p.note,p.extra_json,p.source_row,p.formulas,p.area_manual,
                    p.work_price,p.cost_note,p.cost_color,p.work_sell,p.work_cost
                FROM (SELECT TOP(@systems) id FROM dbo.systems WITH (FORCESEEK) WHERE contract_id=@source) sy
                JOIN dbo.positions p WITH (FORCESEEK) ON p.system_id=sy.id
            ) bounded ORDER BY bounded.id OPTION (FORCE ORDER, LOOP JOIN);
            """, conn, tx);
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = (object?)annex?.Agreement ?? DBNull.Value;
        cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = (object?)annex?.Company ?? DBNull.Value;
        cmd.Parameters.Add("@base", SqlDbType.BigInt).Value = (object?)annex?.Parent ?? DBNull.Value;
        cmd.Parameters.Add("@annex", SqlDbType.NVarChar, -1).Value = (object?)annex?.Number ?? DBNull.Value;
        cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)fullId ?? DBNull.Value;
        cmd.Parameters.Add("@regularStage",SqlDbType.Bit).Value=regularStage;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceId;
        cmd.Parameters.Add("@systems", SqlDbType.Int).Value = MaxSystems + 1;
        cmd.Parameters.Add("@positions", SqlDbType.Int).Value = MaxPositions + 1;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token, CommandBehavior.SequentialAccess);
        try { return ReadDigest(reader, sourceId, token,regularStage); }
        catch
        {
            // Do not drain a potentially oversized sequential result after a
            // rejected byte budget or incompatible shape.
            try { cmd.Cancel(); }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException) { }
            throw;
        }
    }

    internal static string ReadDigest(DbDataReader reader, long sourceId, CancellationToken token = default,bool regularStage=false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1); // shape version, distinct from the SQL write protocol version
        long textBytes = 0;
        if (ReadRows(regularStage ? 25 : 22, 1, sourceId) != 1 || !reader.NextResult())
            throw Changed();
        ReadRows(8, MaxSystems);
        if (!reader.NextResult()) throw Changed();
        ReadRows(24, MaxPositions);
        if (reader.NextResult()) throw Changed();
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0, checked((int)stream.Length))));

        int ReadRows(int columns, int limit, long? onlyId = null)
        {
            if (reader.FieldCount != columns) throw Changed();
            writer.Write(columns);
            for (var col = 0; col < columns; col++) writer.Write(reader.GetFieldType(col).Name);
            long previous = 0;
            var count = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > limit) throw Changed();
                var id = SqlInteger.RequireInt64(reader.GetValue(0));
                var bytes = SqlInteger.RequireInt64(reader.GetValue(1));
                if (id <= previous || onlyId.HasValue && id != onlyId.Value ||
                    bytes < 0 || bytes > MaxNativeTextBytes - textBytes)
                    throw Changed();
                previous = id;
                textBytes += bytes;
                writer.Write(id);
                for (var col = 2; col < columns; col++)
                    SqlNativeValueWitness.WriteEvidence(writer, reader, col, token);
            }
            writer.Write(0L); // IDs are strictly positive; delimit the next result shape.
            return count;
        }
    }

    private static SqlWriteDependencyException Changed() =>
        new("Не подтверждён неизменный источник копии КП или превышен лимит проверки.");
}
