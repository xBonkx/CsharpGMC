using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    public sealed record TransferDocument(long Id,long ObjectId,string Kind,long? StageOf)
    {
        internal long? BaseContractId { get; init; }
        internal int? Order { get; init; }
        internal long? LegalId { get; init; }
        internal TransferNativeHeader? NativeHeader { get; init; }
    }

    internal sealed record TransferNativeHeader(SqlWriteValue Number, SqlWriteValue Date, SqlWriteValue Company,
        SqlWriteValue Vat, SqlWriteValue Form, SqlWriteValue Locked, SqlWriteValue LockedBy, SqlWriteValue LockedAt)
    {
        // Absent projection means pre-legal schema; a projected SQL NULL is native evidence, not absence.
        internal SqlWriteValue? AnnexNumber { get; init; }
    }

    internal static TransferNativeHeader ReadTransferNativeHeader(DbDataReader row, int start, bool legalAnnex = false)
    {
        if (row.FieldCount != start + (legalAnnex ? 9 : 8))
            throw new DataException("Неизвестный состав реквизитов приложения.");
        SqlWriteValue At(int offset) => SqlWriteValue.From(row.IsDBNull(start + offset) ? null : row.GetValue(start + offset));
        return new(At(0), At(1), At(2), At(3), At(4), At(5), At(6), At(7))
        {
            AnnexNumber = legalAnnex ? At(8) : null
        };
    }

    public sealed record ContractTransferSnapshot(long SourceId,string SourceName,string Revision,IReadOnlyList<long> DocumentIds)
    {
        public string LegalCaption { get; init; } = "";
    }

    private static List<TransferDocument> ReadTransferGroup(SqlConnection conn,SqlTransaction tx,long contractId,
        bool readLegal = false, bool validate = true, bool captureNativeHeader = false,
        bool lockForWrite = true, CancellationToken token = default,bool bounded=false)
    {
        // The pre-legal projection must not name optional agreement columns.
        var header = captureNativeHeader ? ",number,[date],company_id,vat_rate,form,locked,locked_by,locked_at" +
            (readLegal ? ",annex_number" : "") : "";
        using var cmd=new SqlCommand(
            "SELECT "+(bounded?$"TOP({MaxOwnedTransferMembers+1}) ":"")+"id,object_id,kind,stage_of,base_contract_id,[order]" +
            (readLegal ? ",agreement_id" : "") + header + " FROM dbo.contracts" +
            (lockForWrite ? " WITH (UPDLOCK,HOLDLOCK)" : "") + " "+
            "WHERE id=@id OR base_contract_id=@id ORDER BY CASE WHEN id=@id THEN 0 ELSE 1 END,[order],id",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        var result=new List<TransferDocument>();
        while(r.Read()) result.Add(new(SqlInteger.ReadInt64(r, 0),SqlInteger.ReadInt64(r, 1),
            r.GetString(2),r.IsDBNull(3)?null:SqlInteger.ReadInt64(r, 3))
        {
            BaseContractId = r.IsDBNull(4) ? null : SqlInteger.ReadInt64(r, 4),
            Order = r.IsDBNull(5) ? null : SqlInteger.ReadInt32(r, 5),
            LegalId = !readLegal || r.IsDBNull(6) ? null : SqlInteger.ReadInt64(r, 6),
            NativeHeader = captureNativeHeader ? ReadTransferNativeHeader(r, readLegal ? 7 : 6, readLegal) : null
        });
        if(bounded && result.Count>MaxOwnedTransferMembers) throw new SqlWriteDependencyException("Состав договора превышает предел одного переноса.");
        if (validate) ValidateTransferGroup(contractId,result);
        return result;
    }

    public static void ValidateTransferGroup(long contractId,IReadOnlyList<TransferDocument> group)
    {
        if(group.Count==0||group[0].Id!=contractId||group[0].Kind!="main")
            throw new InvalidOperationException("Договор больше не доступен для переноса.");
        if(group.Select(d=>d.Id).Distinct().Count()!=group.Count||
            group.Skip(1).Any(d=>d.Kind!="dop"||d.ObjectId!=group[0].ObjectId))
            throw new InvalidOperationException("У договора есть некорректные связи с другими документами.");
        var ids=group.Select(d=>d.Id).ToHashSet();
        if(group.Any(d=>d.StageOf is long id&&!ids.Contains(id)))
            throw new InvalidOperationException("Договор связан с этапами другого документа.");
    }

    // Never infer legal identity from a legacy contract number or the first card.
    public static long ValidateTransferLegalGroup(IReadOnlyList<long?> links,IReadOnlyCollection<long> activeSourceIds)
    {
        if(links.Count==0||links[0] is not long id||id<=0||
            !activeSourceIds.Contains(id)||links.Any(link=>link!=id))
            throw new InvalidOperationException("Приложение и ДС должны принадлежать одному действующему юридическому договору исходного объекта. Проверьте связи.");
        return id;
    }

    // A transfer must not silently split one legal agreement into two cards.
    public static void ValidateTransferCoverage(IReadOnlyCollection<long> movingIds,
        IReadOnlyCollection<long> linkedIds)
    {
        if (movingIds.Count == 0 || movingIds.Distinct().Count() != movingIds.Count ||
            !movingIds.ToHashSet().SetEquals(linkedIds))
            throw new InvalidOperationException("Юридический договор связан с другими приложениями или этапами. Частичный перенос без согласования запрещён.");
    }

    private static SqlServerAgreements.Values ReadTransferLegalContext(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<TransferDocument> group)
    {
        // The same transaction has already locked every member and read its legal link.
        var cards=group[0].LegalId is long legalId
            ? SqlServerAgreements.ReadEnabled(conn,group[0].ObjectId,tx,agreementId:legalId)
            : Array.Empty<SqlServerAgreements.Values>();
        var links=group.Select(d=>d.LegalId).ToArray();
        var id=ValidateTransferLegalGroup(links,cards.Select(c=>c.Id).ToArray());
        var linkedIds = new List<long>();
        using (var linked = new SqlCommand("SELECT id FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE agreement_id=@legal", conn, tx))
        {
            linked.Parameters.Add("@legal", SqlDbType.BigInt).Value = id;
            using var r = linked.ExecuteReader();
            while (r.Read()) linkedIds.Add(SqlInteger.ReadInt64(r, 0));
        }
        ValidateTransferCoverage(group.Select(d => d.Id).ToArray(), linkedIds);
        if (SqlServerKsExplicitGroups.Read(conn, tx, id).Groups.Length != 0)
            throw new InvalidOperationException("Юридический договор содержит сохранённую КС-3. Перенос запрещён до разъединения.");
        using (var files = new SqlCommand("SELECT TOP(1) id FROM dbo.agreement_files WITH (UPDLOCK,HOLDLOCK) WHERE agreement_id=@legal", conn, tx))
        {
            files.Parameters.Add("@legal", SqlDbType.BigInt).Value = id;
            SqlServerAgreements.ValidateTransferDestination(0, files.ExecuteScalar() is not null);
        }
        using (var signed = new SqlCommand(
            "SELECT TOP(1) c.id FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE c.agreement_id=@legal AND (c.locked=1 OR EXISTS(SELECT 1 FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) WHERE a.contract_id=c.id AND a.signed=1))", conn, tx))
        {
            signed.Parameters.Add("@legal", SqlDbType.BigInt).Value = id;
            if (signed.ExecuteScalar() is not null)
                throw new InvalidOperationException("Договор содержит подписанные документы или КС. Перенос юридического контекста запрещён.");
        }
        return cards.Single(c=>c.Id==id);
    }

    public static ContractTransferSnapshot DescribeContractTransfer(string cs,long contractId)
    {
        RequirePilotDatabase(cs);
        using var conn=SqlServerDatabase.Open(cs);
        using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
        var revision=SqlServerDatabase.LockRevision(conn,tx);
        if(string.IsNullOrWhiteSpace(revision)) throw new InvalidOperationException("Нет ревизии базы.");
        var readLegal=SqlServerAgreements.Enabled(conn,tx);
        var group=ReadTransferGroup(conn,tx,contractId,readLegal:readLegal);
        var source=ReadObjectName(conn,tx,group[0].ObjectId);
        if(source.Archived) throw new InvalidOperationException("Архивный объект нельзя изменять.");
        var legal=readLegal ? ReadTransferLegalContext(conn,tx,group) : null;
        tx.Commit();
        return new(group[0].ObjectId,source.Name,revision,group.Select(d=>d.Id).ToArray())
            { LegalCaption=legal?.Caption??"" };
    }

    internal static void RequireTransferDocumentPostimage(IReadOnlyList<TransferDocument> expected,
        IReadOnlyList<TransferDocument> actual)
    {
        if (!expected.SequenceEqual(actual))
            throw new DBConcurrencyException("Состав или реквизиты перенесённых документов не подтверждены.");
    }

    private static void VerifyTransferPostimage(SqlConnection conn, SqlTransaction tx, long contractId,
        long sourceId, long targetId, long? sourceLegal, long? targetLegal, IReadOnlyList<TransferDocument> expected, TransferLegalProof? print,bool scoped=false)
    {
        RequireTransferDocumentPostimage(expected, ReadTransferGroup(conn, tx, contractId,
            readLegal: sourceLegal.HasValue, validate: false, captureNativeHeader: true,
            lockForWrite: tx.IsolationLevel != IsolationLevel.Snapshot,bounded:scoped));

        const string endpoints = """
            (SELECT COUNT_BIG(*) FROM dbo.objects o WHERE o.id IN (@source,@target) AND o.archived=0)=2
            """;
        const string legal = """
            AND EXISTS(SELECT 1 FROM dbo.agreements WHERE id=@sourceLegal AND object_id=@source AND archived=0)
            AND EXISTS(SELECT 1 FROM dbo.agreements WHERE id=@targetLegal AND object_id=@target AND archived=0)
            AND NOT EXISTS(SELECT 1 FROM dbo.agreements WHERE object_id=@target AND id<>@targetLegal)
            AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE agreement_id=@sourceLegal)
            AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE agreement_id=@targetLegal AND id<>@id
                AND (base_contract_id IS NULL OR base_contract_id<>@id))
            """;
        // Pre-legal installations never reference the optional agreement schema.
        using var proof = new SqlCommand("SELECT CASE WHEN " + endpoints +
            (sourceLegal.HasValue ? "\n" + legal : "") + "\nTHEN 1 ELSE 0 END;" +
            (sourceLegal.HasValue ? "SELECT " + SqlEmptyObjectAgreementCreate.NativeColumns +
                " FROM dbo.agreements a WHERE (a.id=@sourceLegal AND a.object_id=@source OR a.id=@targetLegal AND a.object_id=@target)" +
                " AND a.archived=0 ORDER BY CASE WHEN a.id=@sourceLegal THEN 0 ELSE 1 END;" : ""), conn, tx);
        proof.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceId;
        proof.Parameters.Add("@target", SqlDbType.BigInt).Value = targetId;
        if (sourceLegal is long oldLegal)
        {
            if (print is null || targetLegal is null) throw new DBConcurrencyException("Нет исходных реквизитов переноса.");
            proof.Parameters.Add("@sourceLegal", SqlDbType.BigInt).Value = oldLegal;
            proof.Parameters.Add("@targetLegal", SqlDbType.BigInt).Value = (object?)targetLegal ?? DBNull.Value;
            proof.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        }
        using var row = proof.ExecuteReader();
        if (!row.Read() || SqlInteger.ReadInt64(row,0) != 1)
            throw new DBConcurrencyException("Объекты или юридические связи переноса не подтверждены.");
        if (print is not null)
        {
            if (!row.NextResult()) throw new DBConcurrencyException("Нет подтверждения реквизитов перенесённого договора.");
            RequireTransferLegalPostimages(row, print.SourceValues, print.CloneValues);
        }
    }

    // The preview mapper maps nullable text to "" and integer widths to long.
    // Compare its logical fields when obtaining locks, but keep the exact provider
    // values for the end-of-transaction proof of the unchanged source card.
    internal static void RequireTransferSource(IReadOnlyList<SqlWriteValue> native,SqlServerAgreements.Values shown)
    {
        var projected=SqlEmptyObjectAgreementCreate.NativeValues(shown);
        if(native.Count!=projected.Count) throw new DBConcurrencyException("Состав реквизитов договора изменился.");
        for(int i=0;i<native.Count;i++)
        {
            var current=native[i].Value;
            if(projected[i].MatchesNative(current) || (current is null && projected[i].Value is "") ||
                (i==2 && current is not null && projected[i].Value is long company && SqlInteger.RequireInt64(current)==company)) continue;
            throw new DBConcurrencyException("Реквизиты исходного договора изменились до переноса.");
        }
    }

    internal static void RequireTransferLegalPostimages(DbDataReader row,IReadOnlyList<SqlWriteValue> source,
        IReadOnlyList<SqlWriteValue> clone)
    {
        bool Matches(IReadOnlyList<SqlWriteValue> expected)
        {
            if(row.FieldCount!=expected.Count || !row.Read()) return false;
            for(var i=0;i<expected.Count;i++)
                if(!expected[i].MatchesNative(row.IsDBNull(i)?null:row.GetValue(i))) return false;
            return true;
        }
        if (!Matches(source) || !Matches(clone) || row.Read())
            throw new DBConcurrencyException("Реквизиты исходного договора или его копии изменились при переносе.");
    }

    public static void TransferContract(string cs,long contractId,long sourceId,long targetId,
        IReadOnlyList<long> expectedIds,string expectedRevision)
    {
        RequirePilotDatabase(cs);
        if(sourceId==targetId||targetId<=0) throw new ArgumentException("Выберите другой действующий объект.");
        using var conn=SqlServerDatabase.Open(cs);
        using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn,tx,expectedRevision);
        var applied = ApplyContractTransferInTransaction(conn, tx, contractId, sourceId, targetId, expectedIds);
        BumpRevision(conn,tx);
        VerifyTransferPostimage(conn, tx, applied.ContractId, applied.SourceId, applied.TargetId,
            applied.SourceLegalId, applied.TargetLegalId, applied.Documents, applied.LegalProof);
        tx.Commit();
    }

    private sealed record AppliedContractTransfer(long ContractId, long SourceId, long TargetId,
        long? SourceLegalId, long? TargetLegalId, IReadOnlyList<TransferDocument> Documents, TransferLegalProof? LegalProof);
    private sealed record TransferLegalProof(IReadOnlyList<SqlWriteValue> SourceValues, IReadOnlyList<SqlWriteValue> CloneValues);

    // One business mutation/audit body. The caller owns admission, its transaction and finally
    // verifies the returned physical IDs and document images after its revision/journal write.
    private static AppliedContractTransfer ApplyContractTransferInTransaction(SqlConnection conn, SqlTransaction tx,
        long contractId, long sourceId, long targetId, IReadOnlyList<long> expectedIds, TransferOriginal? owned = null,
        List<WorkspaceAuditEvidence>? audit = null)
    {
        var readLegal=SqlServerAgreements.Enabled(conn,tx);
        var group=ReadTransferGroup(conn,tx,contractId,readLegal:readLegal,captureNativeHeader:true,bounded:owned is not null);
        var ids=group.Select(d=>d.Id).ToHashSet();
        if(group[0].ObjectId!=sourceId||ids.Count!=expectedIds.Count||!ids.SetEquals(expectedIds))
            throw new DBConcurrencyException("Объект или состав документов изменился. Откройте перенос заново.");
        string sourceName, targetName;
        SqlServerAgreements.Values? legal;
        if (owned is null)
        {
            var source=ReadObjectName(conn,tx,sourceId);
            var target=ReadObjectName(conn,tx,targetId);
            if(source.Archived||target.Archived) throw new InvalidOperationException("Выберите другой действующий объект.");
            sourceName=source.Name;
            targetName=target.Name;
            legal=readLegal ? ReadTransferLegalContext(conn,tx,group) : null;
        }
        else
        {
            var current=ReadOwnedTransfer(conn,tx,owned.Cursor,contractId,sourceId,targetId,group);
            owned.RequireSame(current);
            sourceName=current.Source.Name.Value as string ?? "";
            targetName=current.Destination.Name.Value as string ?? "";
            legal=current.Legal;
        }
        RequireTransferStageAndShipment(conn,tx,ids,scoped:owned is not null);
        using var max=new SqlCommand("SELECT COALESCE(MAX([order]),0) FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE object_id=@target",conn,tx);
        max.Parameters.Add("@target",SqlDbType.BigInt).Value=targetId;
        var order=SqlInteger.RequireInt32(max.ExecuteScalar());
        var hasLegal=legal is not null;
        long? targetLegal=null;
        TransferLegalProof? legalProof=null;
        if(legal is not null)
        {
            targetLegal=SqlServerAgreements.TransferTarget(conn,tx,legal,targetId,out var original,owned?.LegalSourceValues);
            var cloned=SqlEmptyObjectAgreementCreate.NativeValues(SqlServerAgreements.Validate(legal)).ToArray();
            cloned[2]=original[2]; // same native company_id column, including legacy integer widths
            legalProof=new(original,cloned);
        }
        var expectedPostimage = new List<TransferDocument>(group.Count);
        foreach(var doc in group)
        {
            using var update=new SqlCommand(
                "UPDATE dbo.contracts SET object_id=@target,[order]=@order"+(hasLegal?",agreement_id=@legal":"")+
                " WHERE id=@id AND object_id=@source"+
                " AND ([order]=@oldOrder OR ([order] IS NULL AND @oldOrder IS NULL))"+
                " AND (base_contract_id=@base OR (base_contract_id IS NULL AND @base IS NULL))"+
                " AND (stage_of=@stage OR (stage_of IS NULL AND @stage IS NULL))"+
                (hasLegal ? " AND agreement_id=@sourceLegal" : ""),conn,tx);
            if (legal is not null)
            {
                update.Parameters.Add("@legal",SqlDbType.BigInt).Value=(object?)targetLegal ?? DBNull.Value;
                update.Parameters.Add("@sourceLegal",SqlDbType.BigInt).Value=legal.Id;
            }
            update.Parameters.Add("@oldOrder",SqlDbType.Int).Value=(object?)doc.Order ?? DBNull.Value;
            update.Parameters.Add("@base",SqlDbType.BigInt).Value=(object?)doc.BaseContractId ?? DBNull.Value;
            update.Parameters.Add("@stage",SqlDbType.BigInt).Value=(object?)doc.StageOf ?? DBNull.Value;
            update.Parameters.Add("@target",SqlDbType.BigInt).Value=targetId;
            update.Parameters.Add("@source",SqlDbType.BigInt).Value=sourceId;
            update.Parameters.Add("@id",SqlDbType.BigInt).Value=doc.Id;
            update.Parameters.Add("@order",SqlDbType.Int).Value=checked(++order);
            if(update.ExecuteNonQuery()!=1) throw new DBConcurrencyException("Документ изменился при переносе.");
            expectedPostimage.Add(doc with { ObjectId = targetId, Order = order, LegalId = targetLegal });
            var captured=Log(conn,tx,"contract",doc.Id,"move",$"Из «{sourceName}» в «{targetName}»",doc.Id,targetId,
                captureExact:audit is not null);
            if(audit is not null)
                audit.Add(captured??throw new DBConcurrencyException("Не получен ID записи переноса."));
        }
        return new(contractId, sourceId, targetId, legal?.Id, targetLegal, expectedPostimage, legalProof);
    }

    private static void RequireTransferStageAndShipment(SqlConnection conn,SqlTransaction tx,
        IReadOnlySet<long> ids,CancellationToken token=default,bool scoped=false)
    {
        var hint=tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH (UPDLOCK,HOLDLOCK)";
        var ownedHint=scoped ? hint : "";
        // Query each ID rather than creating an unbounded IN parameter list.
        foreach(var id in ids)
        {
            using(var stages=new SqlCommand("SELECT id FROM dbo.contracts"+hint+" WHERE stage_of=@id",conn,tx))
            {
                stages.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
                using var cancellation=SqlReadCancellation.Register(stages,token);
                using var r=SqlReadCancellation.ExecuteReader(stages,token);
                while(r.Read()) if(!ids.Contains(SqlInteger.ReadInt64(r, 0)))
                    throw new InvalidOperationException("Перенос разорвёт группу этапов.");
            }
            using var shipments=new SqlCommand(
                 "SELECT TOP(1) sl.id FROM dbo.shipment_lines sl"+hint+
                " JOIN dbo.positions p"+ownedHint+" ON p.id=sl.position_id JOIN dbo.systems s"+
                ownedHint+" ON s.id=p.system_id WHERE s.contract_id=@id",conn,tx);
            shipments.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            if(SqlReadCancellation.Scalar(shipments,token) is not null)
                throw new InvalidOperationException("Позиции входят в ведомости выдачи. Перенос недоступен.");
        }
    }
}
