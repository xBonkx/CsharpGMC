using System.Data;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerLetters
{
    // Nulls and padding are preserved in the CAS witness even when two snapshots render identically.
    internal sealed record DraftCreateOwner(long ObjectId,long Contract,long Agreement,string ObjectName,
        string Kind,long? Parent,long? Company,string LegalVersion,string? Number,DateTime? AgreementDate,
        string? FullCustomer,string? CustomerOrg,string? Name,string? AnnexNumber,string? DocNumber)
    {
        internal LetterDocument NewLetter(Guid id,DateTime day,string outgoing)
        {
            if(id==Guid.Empty || string.IsNullOrWhiteSpace(outgoing))throw Changed();
            var d=new LetterDocument{Id=id,Date=day.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture),Number=outgoing};
            LetterContext.AttachDraft(d,ObjectId,ObjectName,Contract,"");
            LetterContext.ApplyAgreementSnapshot(d,Agreement,Number??"",AgreementDate?.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture)??"",
                FullCustomer??"",CustomerOrg??"",Kind,Name??"",AnnexNumber??"",DocNumber??"",useAgreementRecipient:true);
            LettersRules.Validate(d);
            return d;
        }
    }

    // A native, leading legal-file owner index is required even if no signed files presently exist.
    // Never scan/hold the entire office file table for a draft. Optional installer can prepare this index.
    internal static readonly string DraftCreateLegalRangesSql=SqlCatalogFillWorkRanges.BuildLeadingRangeProof(
        [("agreement_files","agreement_id"),("contracts","agreement_id"),("acts","contract_id")]);

    private static readonly string ExistingDraftAdapterSql=$"""
        EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE
            DATALENGTH(kind)=DATALENGTH(N'{DraftCommand.FixtureKind}')
            AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),N'{DraftCommand.FixtureKind}')
            AND protocol_version=2 AND enabled=1)
        """;

    internal static bool ReviewedDraftCreatePrerequisites(SqlConnection conn,SqlTransaction tx)
    {
        if(!ReadDraftCreateBaseShape(conn,tx) || !SqlLetterOwnerRanges.ReadStatus(conn,tx).Ready)return false;
        return SqlCatalogFillWorkRanges.IndexNames(conn,tx,DraftCreateLegalRangesSql,default).Count==3;
    }

    private static bool ReadDraftCreateBaseShape(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        using var probe=new SqlCommand("SELECT CASE WHEN ("+SqlLetterOwnerRanges.NativeOwnerPredicate+
            ") AND ("+DraftNumberingShapeSql+") AND ("+ExistingDraftAdapterSql+
            ") AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND contract_version=2) THEN 1 ELSE 0 END;",conn,tx);
        return Equals(SqlReadCancellation.Scalar(probe,token),1);
    }

    // Only the missing legal-file range, on explicit administrative activation under the existing backup/idle barrier.
    // The other owner ranges are already provisioned by the common legal installer. No index replacement.
    internal static void PrepareDraftCreateLegalRange(SqlConnection conn,SqlTransaction tx)
    {
        if(!ReadDraftCreateBaseShape(conn,tx) || !SqlLetterOwnerRanges.ReadStatus(conn,tx).Ready)
            throw Changed();
        var found=SqlCatalogFillWorkRanges.IndexNames(conn,tx,DraftCreateLegalRangesSql,default);
        if(!found.ContainsKey(2) || !found.ContainsKey(3))throw Changed();
        if(found.ContainsKey(1))return;
        using var create=new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreement_files',N'U')
              AND name=N'agreement_id' AND user_type_id=system_type_id AND system_type_id=TYPE_ID(N'bigint')
              AND max_length=8 AND is_computed=0 AND is_nullable=0)
              OR EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.agreement_files',N'U')
                AND name=N'IX_s1_letter_create_legal_file_owner')
              THROW 51006,'Cannot prepare the exact letter creation legal file range',1;
            CREATE INDEX IX_s1_letter_create_legal_file_owner ON dbo.agreement_files(agreement_id);
            """,conn,tx){CommandTimeout=30};
        create.ExecuteNonQuery();
    }

    private static DraftCreateOwner? ReadDraftCreationOffer(SqlConnection conn,SqlTransaction tx,long obj,long contract,CancellationToken token)
    {
        if(!ReadDraftCreateBaseShape(conn,tx,token) ||
            SqlLetterOwnerRanges.Missing(SqlCatalogFillWorkRanges.IndexNames(conn,tx,SqlLetterOwnerRanges.RangeProofSql,token).Keys).Length!=0)
            return null;
        return ReadCreateOwner(conn,tx,obj,contract,false,token);
    }

    private static DraftCreateOwner? ReadCreateOwner(SqlConnection conn,SqlTransaction tx,long obj,long contract,
        bool write,CancellationToken token)
    {
        var indexes=SqlCatalogFillWorkRanges.IndexNames(conn,tx,DraftCreateLegalRangesSql,token);
        if(!indexes.ContainsKey(1) || !indexes.ContainsKey(2) || !indexes.ContainsKey(3))return null;
        string ByOwner(int slot,string field)=>SqlCatalogFillWorkRanges.Seek(indexes[slot],field,write);
        var row=write?" WITH(HOLDLOCK,FORCESEEK)":" WITH(FORCESEEK)";
        var archive=write?SqlServerWorkspace.KpArchiveExistsForContractSql:SqlServerWorkspace.KpArchiveExistsInSnapshotSql;
        var parentArchive=archive.Replace("c.id","b.id",StringComparison.Ordinal);
        using var cmd=new SqlCommand($"""
            SELECT o.name,c.kind,c.base_contract_id,c.company_id,g.id,{SqlSectionOrderOriginal.AgreementVersionHexSql},
                   g.number,g.agreement_date,g.customer_full,g.cust_org,c.name,c.annex_number,c.number
            FROM dbo.objects o{row} JOIN dbo.contracts c{row} ON c.object_id=o.id
            JOIN dbo.agreements g{row} ON g.id=c.agreement_id AND g.object_id=o.id
            WHERE o.id=@obj AND c.id=@contract AND o.archived=0 AND g.archived=0 AND c.locked=0
              AND (c.company_id=g.company_id OR c.company_id IS NULL AND g.company_id IS NULL)
              AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_rest=0 AND NOT {archive}
              AND ((DATALENGTH(c.kind)=8 AND c.kind COLLATE Latin1_General_100_BIN2=N'main' AND c.base_contract_id IS NULL)
                OR (DATALENGTH(c.kind)=6 AND c.kind COLLATE Latin1_General_100_BIN2=N'dop' AND EXISTS(
                  SELECT 1 FROM dbo.contracts b{row} WHERE b.id=c.base_contract_id AND b.object_id=o.id
                    AND b.agreement_id=g.id AND DATALENGTH(b.kind)=8 AND b.kind COLLATE Latin1_General_100_BIN2=N'main'
                    AND b.base_contract_id IS NULL AND b.stage_of IS NULL AND b.stage_no IS NULL AND b.stage_rest=0
                    AND b.locked=0 AND (b.company_id=g.company_id OR b.company_id IS NULL AND g.company_id IS NULL) AND NOT {parentArchive})))
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml{row}
                WHERE ml.document_id=c.id AND (ml.agreement_id IS NULL OR ml.agreement_id<>g.id))
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_files f {ByOwner(1,"agreement_id")}
                WHERE f.agreement_id=g.id AND (f.signed IS NULL OR f.signed<>0 OR f.role=N'signed_contract'))
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts peer {ByOwner(2,"agreement_id")}
                JOIN dbo.acts a {ByOwner(3,"contract_id")} ON a.contract_id=peer.id
                WHERE peer.agreement_id=g.id AND (a.signed IS NULL OR a.signed<>0));
            """,conn,tx);
        cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=obj;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
        using var reg=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!r.Read())return null;
        string? S(int i)=>r.IsDBNull(i)?null:r.GetString(i);
        var owner=new DraftCreateOwner(obj,contract,SqlInteger.ReadInt64(r,4),r.GetString(0),r.GetString(1),
            r.IsDBNull(2)?null:SqlInteger.ReadInt64(r,2),r.IsDBNull(3)?null:SqlInteger.ReadInt64(r,3),
            r.GetString(5),S(6),r.IsDBNull(7)?null:r.GetDateTime(7),S(8),S(9),S(10),S(11),S(12));
        if(r.Read() || r.NextResult() || owner.LegalVersion.Length!=16)throw Changed();
        return owner;
    }

    // The operator's approval is of one immutable date, number, recipient, GUID and legal owner.
    // Preparation never grants access to old Create/SaveCore or creates native rows.
    internal static Task<DraftCreateCommand?> PrepareFirstDraftAsync(string connection,string nonce,
        SqlWriteFeedCursor floor,DraftCreateOwner offered,Guid session,Guid operation,Guid letter,DateTime day,CancellationToken token)
    {
        if(!SqlRuntimeAdmission.GuidReaderReady || floor.IsPartial || offered.ObjectId<=0 || offered.Contract<=0 ||
            session==Guid.Empty || operation==Guid.Empty || letter==Guid.Empty)
            return Task.FromResult<DraftCreateCommand?>(null);
        return SqlFeedSnapshot.RunOwnedSchema32Async<DraftCreateCommand?>(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            if(!cursor.IsCompletedContinuationOf(floor))throw Changed();
            var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct);
            if(!kinds.Contains(DraftCreateCommand.FixtureKind) || !kinds.Contains(DraftCommand.FixtureKind))return null;
            var owner=ReadCreateOwner(conn,tx,offered.ObjectId,offered.Contract,false,ct);
            if(owner is null || owner!=offered)return null;
            RequireVirginDraft(conn,tx,letter,false,ct);
            var proposed=owner.NewLetter(letter,day,Allocate(conn,tx,day,letter,nativeYearRange:true,token:ct));
            return DraftCreateCommand.FromPrepared(nonce,cursor,owner,proposed,operation,session);
        },token);
    }

    private static void RequireVirginDraft(SqlConnection conn,SqlTransaction tx,Guid id,bool write,CancellationToken token)
    {
        if(id==Guid.Empty || tx.IsolationLevel!=(write?IsolationLevel.ReadCommitted:IsolationLevel.Snapshot))throw Changed();
        using var probe=new SqlCommand("SELECT CASE WHEN "+SqlLetterOwnerRanges.NativeOwnerPredicate+
            " AND "+DraftNumberingShapeSql+" THEN 1 ELSE 0 END;",conn,tx);
        if(!Equals(SqlReadCancellation.Scalar(probe,token),1))throw Changed();
        var idx=SqlCatalogFillWorkRanges.IndexNames(conn,tx,SqlLetterOwnerRanges.RangeProofSql,token);
        if(SqlLetterOwnerRanges.Missing(idx.Keys).Length!=0)throw Changed();
        string Seek(int slot)=>SqlCatalogFillWorkRanges.Seek(idx[slot],"letter_id",write);
        var pk=write?" WITH (UPDLOCK,HOLDLOCK,FORCESEEK)":" WITH (FORCESEEK)";
        using var cmd=new SqlCommand($"""
            SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.gmc_letters{pk} WHERE id=@id)
              AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_files {Seek(1)} WHERE letter_id=@id)
              AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_history {Seek(2)} WHERE letter_id=@id)
              AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_releases {Seek(3)} WHERE letter_id=@id)
              AND NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_sending{pk} WHERE letter_id=@id) THEN 1 ELSE 0 END;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
        if(!Equals(SqlReadCancellation.Scalar(cmd,token),1))throw Changed();
    }

    internal sealed class DraftCreateCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind="runtime_letter_draft_create";
        public string Kind=>FixtureKind;
        internal string FixtureNonce{get;}
        internal SqlWriteFeedCursor Cursor{get;}
        private readonly DraftCreateOwner owner;
        private readonly CardKey key;
        private readonly string raw;
        private readonly DateTime day;
        internal string Number{get;}
        internal Guid LetterId=>key.LetterId;
        internal bool ForDocument(long objectId,long contract)=>owner.ObjectId==objectId && owner.Contract==contract;
        public SqlWriteIntent Intent{get;}

        private DraftCreateCommand(string nonce,SqlWriteFeedCursor cursor,DraftCreateOwner owner,LetterDocument d,
            Guid operation,Guid session)
        {
            this.owner=owner;FixtureNonce=nonce;Cursor=cursor;day=LettersRules.ParseDate(d.Date);
            key=new(d.Id,1,owner.ObjectId,owner.Contract,owner.ObjectId,owner.Contract);
            Number=d.Number;raw=JsonSerializer.Serialize(d,LettersRules.Json);
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
                cursor.IsPartial || d.Revision!=0 || raw.Length>4_194_304 ||
                raw!=JsonSerializer.Serialize(owner.NewLetter(d.Id,day,Number),LettersRules.Json))throw Changed();
            Intent=SqlWriteIntent.CreateFirstLetterDraft(operation,session,cursor.ProtocolEpoch,d.Id,
                owner.ObjectId,owner.Contract,owner.Agreement,Hash(JsonSerializer.Serialize(owner)),Hash(raw));
        }
        internal static DraftCreateCommand FromPrepared(string nonce,SqlWriteFeedCursor cursor,DraftCreateOwner owner,
            LetterDocument d,Guid operation,Guid session)=>new(nonce,cursor,owner,d,operation,session);
        private void Exact(SqlWriteIntent intent)
        { if(!ReferenceEquals(intent,Intent))throw Changed(); intent.RequireDurableTargets(); }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            Exact(intent);
            var locks=new List<SqlWriteScopeRequest>{
                new(new(SqlWriteEntity.Object,owner.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Contract,owner.Contract,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,owner.Agreement,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Letter,key.LetterId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Letter,key.LetterId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)};
            locks.AddRange(intent.Changes.Select(c=>new SqlWriteScopeRequest(SqlWriteScopeKey.ForField(c.Target),SqlWriteLockMode.Exclusive)));
            return new(locks);
        }
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            Exact(intent);
            if(!ReadDraftCreateBaseShape(conn,tx))throw Changed();
            Lock(conn,tx,"GMC.Letters.Number."+day.Year);
            if(ReadCreateOwner(conn,tx,owner.ObjectId,owner.Contract,true,default)!=owner)throw Changed();
            RequireVirginDraft(conn,tx,key.LetterId,true,default);
            if(Allocate(conn,tx,day,key.LetterId,nativeYearRange:true,holdNativeRange:true)!=Number)throw Changed();
            RequireDraftNumberAvailable(conn,tx,owner.NewLetter(key.LetterId,day,Number));
        }
        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
            throw new InvalidOperationException("Letter creation requires its generated history proof and terminal journal.");
        private DraftBasis Prove(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,long historyId,bool write,CancellationToken token)
        {
            var image=ReadDraftImage(conn,tx,FixtureNonce,cursor,key,token,write);
            if(image.Key!=key || image.Raw!=raw || !image.NumberingReady || image.History.Count!=1 ||
                image.History[0] is not {Revision:1} item || item.Id!=historyId || item.Digest!=Hash(raw) ||
                item.Bytes!=raw.Length*2L)throw Changed();
            return image;
        }
        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            Exact(intent);
            var d=owner.NewLetter(key.LetterId,day,Number);
            var id=WriteLetterAndHistory(conn,tx,d,day,1,raw,previousRevision:null);
            var terminal=Prove(conn,tx,Cursor,id,true,default);
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[id])};
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            if(!terminal.SameImage(Prove(conn,tx,Cursor,id,true,default)) ||
                ReadCreateOwner(conn,tx,owner.ObjectId,owner.Contract,true,default)!=owner ||
                SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(intent),SqlWriteGeneratedIds.PayloadBytes(1),default) is not {} saved ||
                !saved.AsSpan().SequenceEqual(receipt.GeneratedIdentity!))throw Changed();
            return receipt;
        }
        internal Task<DraftBasis> ReadConfirmedAsync(string connection,SqlWriteExecutionResult result,Guid session,CancellationToken token)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,Cursor);
                if(!cursor.IsCompletedContinuationOf(Cursor))throw Changed();
                var payload=SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),ct)??throw Changed();
                if(receipt.GeneratedIdentity is {} sent && !sent.AsSpan().SequenceEqual(payload))throw Changed();
                return Prove(conn,tx,cursor,SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,1).Single(),false,ct);
            },token);
        }
    }
}
