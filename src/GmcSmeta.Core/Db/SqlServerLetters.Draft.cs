using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerLetters
{
    internal sealed record DraftHistory(long Id,long Revision,DateTime SavedUtc,long Bytes,string Digest);
    internal sealed record DraftBasis(string Nonce,SqlWriteFeedCursor Cursor,CardKey Key,ObjectLetterHeader Header,
        string Raw,DateTime Created,DateTime Updated,IReadOnlyList<DraftHistory> History,bool NumberingReady=false,
        bool FileMetadataReady=false,bool FileOrderReady=false,bool FileAppendReady=false)
    {
        internal LetterDocument Document()
        {
            var d=ReadNativeLetter(Raw,Key.LetterId)??throw Changed();
            d.Revision=Key.Revision;
            return d;
        }
        internal bool SameImage(DraftBasis other)=>Nonce==other.Nonce && other.Cursor.IsCompletedContinuationOf(Cursor) &&
            Key==other.Key && Header==other.Header && NumberingReady==other.NumberingReady &&
            FileMetadataReady==other.FileMetadataReady && FileOrderReady==other.FileOrderReady && FileAppendReady==other.FileAppendReady &&
            Raw==other.Raw && Created==other.Created && Updated==other.Updated && History.SequenceEqual(other.History);
        internal string Digest=>Hash(Raw);
        internal string HistoryDigest=>Hash(JsonSerializer.Serialize(History));
    }

    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private const int MaxDraftHistory=10_000;

    private const string DraftRootSelectSql="""
        SELECT l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status,l.object_name,
               CASE WHEN DATALENGTH(l.payload_json)<=8388608 THEN l.payload_json END,
               l.revision,l.created_utc,l.updated_utc
        """;
    private sealed record DraftRootImage(CardKey Key,ObjectLetterHeader Header,string Raw,
        DateTime Created,DateTime Updated,LetterDocument Document);

    // The same native root/owner/physical-header proof for draft writes and
    // an addressed read-only historical version. Child membership remains
    // a separate prerequisite on the write path.
    private static DraftRootImage ReadDraftRoot(DbDataReader reader,CardKey key)
    {
        if(!reader.Read() || reader.IsDBNull(6))throw Changed();
        var header=ReadHeader(reader);
        var raw=reader.GetString(6);
        long revision=SqlInteger.ReadInt64(reader,7);
        var created=reader.GetDateTime(8);var updated=reader.GetDateTime(9);
        var currentKey=key with {Revision=revision};
        var document=ReadCard(raw,header with {Key=currentKey},reader.GetString(5));
        if(revision<=0 || document.Status!="Черновик" ||
            document.Sent is not null || document.Releases.Count!=0 || reader.Read())throw Changed();
        return new(currentKey,header,raw,created,updated,document);
    }


    // Always use the actual native leading letter_id indexes, including the
    // empty file/release ranges, and the same original native child decoder.
    private static DraftBasis ReadDraftImage(SqlConnection conn,SqlTransaction tx,string nonce,SqlWriteFeedCursor cursor,
        CardKey key,CancellationToken token=default,bool write=false)
    {
        if(key.BoundObject!=key.ObjectId || key.BoundContract is <=0 || key.LetterId==Guid.Empty || cursor.IsPartial ||
            (write?tx.IsolationLevel!=IsolationLevel.ReadCommitted:tx.IsolationLevel!=IsolationLevel.Snapshot))throw Changed();
        bool numberingReady,fileMetadataReady,fileOrderReady,fileAppendReady;
        // Same initial metadata request: no extra SQL roundtrip on an
        // ordinary edit or when a previously proved file is selected.
        using(var probe=new SqlCommand("SELECT CASE WHEN "+SqlLetterOwnerRanges.NativeOwnerPredicate+
            " THEN 1+CASE WHEN "+DraftNumberingShapeSql+" THEN 2 ELSE 0 END"+
            "+CASE WHEN "+DraftFileMetadataShapeSql+" THEN 4 ELSE 0 END"+
            "+CASE WHEN "+DraftFileOrderShapeSql+" THEN 8 ELSE 0 END"+
            "+CASE WHEN "+DraftFileAppendKindSql+" THEN 16 ELSE 0 END ELSE 0 END;",conn,tx))
        {
            if(SqlReadCancellation.Scalar(probe,token) is not int shape || (shape&1)==0 || shape>31)throw Changed();
            numberingReady=(shape&2)!=0;fileMetadataReady=(shape&4)!=0;
            fileOrderReady=fileMetadataReady && (shape&8)!=0;
            fileAppendReady=fileOrderReady && (shape&16)!=0;
        }
        var indexes=SqlCatalogFillWorkRanges.IndexNames(conn,tx,SqlLetterOwnerRanges.RangeProofSql,token);
        if(SqlLetterOwnerRanges.Missing(indexes.Keys).Length!=0)throw Changed();
        string Seek(int slot)=>SqlCatalogFillWorkRanges.Seek(indexes[slot],"letter_id",write);
        var owner=FromObjectLetters;
        if(write)owner=owner.Replace("dbo.gmc_letters AS l","dbo.gmc_letters AS l WITH(UPDLOCK,HOLDLOCK)",StringComparison.Ordinal)
            .Replace("dbo.objects AS o","dbo.objects AS o WITH(HOLDLOCK)",StringComparison.Ordinal)
            .Replace("dbo.contracts AS c","dbo.contracts AS c WITH(HOLDLOCK)",StringComparison.Ordinal);
        using var cmd=new SqlCommand(DraftRootSelectSql+"\n"+owner+" AND l.id=@id;\n"+$"""
            SELECT id AS file_id,title,kind,relative_path,pages,sha256,included,position,letter_id
                FROM dbo.gmc_letter_files {Seek(1)} WHERE letter_id=@id ORDER BY position,id;
            SELECT relative_path FROM dbo.gmc_letter_releases {Seek(3)} WHERE letter_id=@id ORDER BY id;
            """+"\n"+(write?ReadNativeSending.Replace("FROM dbo.gmc_letter_sending","FROM dbo.gmc_letter_sending WITH(HOLDLOCK)",StringComparison.Ordinal):ReadNativeSending)+"\n"+$"""
            SELECT TOP({MaxDraftHistory+1}) id,letter_id,revision,saved_utc,DATALENGTH(payload_json),
                   HASHBYTES('SHA2_256',CONVERT(varbinary(max),payload_json))
            FROM dbo.gmc_letter_history {Seek(2)} WHERE letter_id=@id ORDER BY id;
            """,conn,tx);
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=key.ObjectId;
        // Existing legal document binding must still match an active main/dop.
        cmd.Parameters.Add("@document",SqlDbType.BigInt).Value=(object?)key.BoundContract??DBNull.Value;
        cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=key.LetterId;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var root=ReadDraftRoot(reader,key);
        if(!reader.NextResult() || !CardChildrenMatch(reader,root.Document,token,historyTail:true))throw Changed();
        var revision=root.Key.Revision;
        var history=new List<DraftHistory>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            long id=SqlInteger.ReadInt64(reader,0),rev=SqlInteger.ReadInt64(reader,2),bytes=SqlInteger.ReadInt64(reader,4);
            if(history.Count>=MaxDraftHistory || id<=0 || !NativeIdMatches(reader,1,key.LetterId) || rev<=0 || rev>revision ||
                bytes<=0 || reader.GetValue(5) is not byte[] {Length:32} digest)throw Changed();
            history.Add(new(id,rev,reader.GetDateTime(3),bytes,Convert.ToHexString(digest)));
        }
        if(reader.NextResult() || history.Select(h=>h.Id).Distinct().Count()!=history.Count ||
            history.Select(h=>h.Revision).Distinct().Count()!=history.Count ||
            history.SingleOrDefault(h=>h.Revision==revision) is not {} latest ||
            latest.Bytes!=root.Raw.Length*2L || latest.Digest!=Hash(root.Raw))throw Changed();
        return new(nonce,cursor,root.Key,root.Header,root.Raw,root.Created,root.Updated,history.AsReadOnly(),numberingReady,fileMetadataReady,fileOrderReady,fileAppendReady);
    }

    private static void RequireDraftHistoryWitness(DraftBasis basis,DraftHistory witness)
    {
        if(basis.Cursor.IsPartial || basis.Key.BoundObject!=basis.Key.ObjectId || basis.Key.BoundContract is <=0 ||
            basis.Key.LetterId==Guid.Empty || witness.Id<=0 || witness.Revision<=0 || witness.Revision>basis.Key.Revision ||
            witness.Bytes<=0 || witness.Bytes>8_388_608)throw Changed();
        var matching=basis.History.Where(h=>h.Id==witness.Id || h.Revision==witness.Revision).Take(2).ToArray();
        if(matching.Length!=1 || matching[0]!=witness)throw Changed();
    }

    internal static HistoricalVersion ConfirmDraftHistoryPayload(DraftBasis basis,DraftHistory witness,string raw)
    {
        RequireDraftHistoryWitness(basis,witness);
        if(raw.Length*2L!=witness.Bytes || Hash(raw)!=witness.Digest ||
            witness.Revision==basis.Key.Revision && raw!=basis.Raw)throw Changed();
        var snapshot=ReadNativeLetter(raw,basis.Key.LetterId)??throw Changed();
        // Historical pre-bind/foreign owner content is not attributed to
        // the currently accessible legal document by name or by guess.
        if(snapshot.ObjectId!=basis.Key.BoundObject || snapshot.ContractId!=basis.Key.BoundContract)throw Changed();
        LettersRules.Validate(snapshot);
        snapshot.Revision=witness.Revision;
        return new(witness.Revision,witness.SavedUtc,snapshot);
    }

    internal static Task<HistoricalVersion> ReadScopedDraftHistoryVersionAsync(string connection,DraftBasis basis,
        DraftHistory witness,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        // Latest payload is already authoritative in this confirmed basis:
        // no duplicate SQL or history body read on first view; the parse
        // and exact digest verification stay off the UI thread.
        if(witness.Revision==basis.Key.Revision)
            return Task.Run(()=>ConfirmDraftHistoryPayload(basis,witness,basis.Raw),token);
        RequireDraftHistoryWitness(basis,witness);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,basis.Nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,basis.Cursor);
            if(!cursor.IsCompletedContinuationOf(basis.Cursor))throw Changed();
            // The requested history PK and exact letter_id, not a full
            // history scan. Verify the current root and the selected raw
            // payload against the retained image in this one snapshot.
            using var cmd=new SqlCommand(DraftRootSelectSql+"\n"+FromObjectLetters+" AND l.id=@id AND l.revision=@revision;\n"+"""
                SELECT id,letter_id,revision,saved_utc,DATALENGTH(payload_json),
                       CASE WHEN DATALENGTH(payload_json)<=8388608 THEN payload_json END
                FROM dbo.gmc_letter_history WHERE id=@history AND letter_id=@id;
                """,conn,tx);
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=basis.Key.ObjectId;
            cmd.Parameters.Add("@document",SqlDbType.BigInt).Value=basis.Key.BoundContract!.Value;
            cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=basis.Key.LetterId;
            cmd.Parameters.Add("@revision",SqlDbType.BigInt).Value=basis.Key.Revision;
            cmd.Parameters.Add("@history",SqlDbType.BigInt).Value=witness.Id;
            using var cancel=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            var root=ReadDraftRoot(reader,basis.Key);
            if(root.Key!=basis.Key || root.Header!=basis.Header || root.Created!=basis.Created ||
                root.Updated!=basis.Updated || root.Raw!=basis.Raw || !reader.NextResult() || !reader.Read() ||
                SqlInteger.ReadInt64(reader,0)!=witness.Id || !NativeIdMatches(reader,1,basis.Key.LetterId) ||
                SqlInteger.ReadInt64(reader,2)!=witness.Revision || reader.GetDateTime(3)!=witness.SavedUtc ||
                SqlInteger.ReadInt64(reader,4)!=witness.Bytes || reader.IsDBNull(5))throw Changed();
            var raw=reader.GetString(5);
            if(reader.Read() || reader.NextResult())throw Changed();
            ct.ThrowIfCancellationRequested();
            return ConfirmDraftHistoryPayload(basis,witness,raw);
        },token);
    }

    // The existing company picker copies literal sender/signatory text.
    // It does not create an agreement/company link or grant company edits.
    internal static Task<IReadOnlyList<SqlServerAgreements.Company>> ReadScopedDraftCompaniesAsync(
        string connection,DraftBasis basis,CancellationToken token=default)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,basis.Nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,basis.Cursor);
            if(!basis.SameImage(ReadDraftImage(conn,tx,basis.Nonce,cursor,basis.Key,ct)))throw Changed();
            return SqlServerAgreements.Companies(conn,tx,ct,sortByName:true);
        },token);

    internal sealed class DraftCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind="runtime_letter_draft";
        internal const string FileAppendFixtureKind="runtime_letter_draft_file_append";
        public string Kind=>fileAppend is null?FixtureKind:FileAppendFixtureKind;
        internal string FixtureNonce=>before.Nonce;
        public SqlWriteIntent Intent {get;}
        private readonly DraftBasis before;
        private readonly string desired;
        private readonly bool numberingChanged,numberingKeyChanged,ownInverse;
        private readonly string desiredDate,desiredNumber;
        private readonly DraftFileMetadataDelta? fileMetadata;
        private readonly DraftFileAppendDelta? fileAppend;
        internal bool AppendsFile=>fileAppend is not null;
        internal void ReleaseFileAppendLease()=>fileAppend?.Release();
        private readonly Lazy<PayloadDelta?> payloadDelta;
        internal bool RequiresNumberAllocation {get;}
        internal IReadOnlyList<int> NumberingYears {get;}

        private DraftCommand(DraftBasis basis,string raw,Guid operation,Guid session,bool ownInverse=false,DraftFileAppendDelta? append=null)
        {
            before=basis;desired=raw;this.ownInverse=ownInverse;
            var old=basis.Document();var next=ReadNativeLetter(raw,old.Id)??throw Changed();
            LettersRules.Validate(next);
            numberingChanged=DraftNumberingChanged(old,next);
            RequiresNumberAllocation=numberingChanged && !ownInverse && DraftNumberNeedsAllocation(old,next);
            NumberingYears=Array.AsReadOnly(DraftNumberingYears(old,next));
            desiredDate=next.Date;desiredNumber=next.Number.Trim();
            numberingKeyChanged=NumberingYears.Count>1 || old.Number.Trim()!=desiredNumber;
            // No file creation/deletion, send/release, rebind or unproved
            // numbering change. Only the exact existing file metadata
            // gesture may differ; its immutable storage is never touched.
            if(old.Status!="Черновик" || old.Sent is not null || old.Releases.Count!=0 || next.Status!=old.Status ||
                next.Sent is not null || next.Releases.Count!=0 || !LetterContext.SameContext(old,next) ||
                numberingChanged && !basis.NumberingReady ||
                basis.History.Count>=MaxDraftHistory || raw.Length>4_194_304)
                throw new SqlWriteDependencyException("Доступна только правка реквизитов и текста существующего черновика.");
            fileAppend=append;
            if(append is not null && (ownInverse || numberingChanged || raw!=append.AppendRaw(basis)))throw Changed();
            fileMetadata=append is null?DraftFileMetadataDelta.Create(basis,old,next,ownInverse):null;
            Intent=append is null?SqlWriteIntent.CreateLetterDraft(operation,session,basis.Cursor.ProtocolEpoch,old.Id,
                basis.Digest,Hash(raw),basis.Key.Revision,basis.HistoryDigest,basis.Created,basis.Updated,fileMetadata?.Changes):
                SqlWriteIntent.CreateLetterFileAppend(operation,session,basis.Cursor.ProtocolEpoch,old.Id,basis.Digest,Hash(raw),
                    basis.Key.Revision,basis.HistoryDigest,basis.Created,basis.Updated,append.File(),append.Position,append.Bytes,append.RootDigest,append.Digest);
            payloadDelta=new(()=>
            {
                if(fileAppend is not null)return null;
                // Manual date/number and the one admitted file delta are exact
                // members of the same receipt. Every inverse still validates
                // both-year locks, native uniqueness and file membership.
                // Allocation, auto numbering and mixed scan/numbering retain one step.
                if(numberingChanged && (!basis.NumberingReady || old.NumberAuto || next.NumberAuto ||
                    RequiresNumberAllocation || old.UseScan!=next.UseScan))return null;
                List<(string Field,string Original,string Changed)> fields=[];
                void Consider(string field,string original,string changed)
                { if(original!=changed)fields.Add((field,original,changed)); }
                Consider(nameof(LetterDocument.Subject),old.Subject,next.Subject);
                Consider(nameof(LetterDocument.Recipient),old.Recipient,next.Recipient);
                Consider(nameof(LetterDocument.Sender),old.Sender,next.Sender);
                Consider(nameof(LetterDocument.Greeting),old.Greeting,next.Greeting);
                Consider(nameof(LetterDocument.Signer),old.Signer,next.Signer);
                if(!numberingChanged)Consider(nameof(LetterDocument.Body),old.Body,next.Body);
                if(numberingChanged)
                {
                    Consider(nameof(LetterDocument.Date),old.Date,next.Date);
                    Consider(nameof(LetterDocument.Number),old.Number,next.Number);
                }
                // Scan mode is an already admitted draft flag, not a file
                // selection, release or sending right. Mixed numbering stays
                // on the prior single-step route even if this flag differs.
                (bool Before,bool After)? scan=!numberingChanged && old.UseScan!=next.UseScan
                    ?(old.UseScan,next.UseScan):null;
                return PayloadDelta.Capture(before.Raw,desired,fields,PayloadChange,scan,
                    fileMetadata is null?null:old.Files,fileMetadata is null?null:next.Files);
            });
        }

        internal static DraftCommand? Create(DraftBasis basis,LetterDocument proposed,Guid operation,Guid session)
        {
            if(proposed.Revision!=basis.Key.Revision || proposed.Id!=basis.Key.LetterId)throw Changed();
            LettersRules.Validate(proposed);
            var raw=JsonSerializer.Serialize(proposed,LettersRules.Json);
            return JsonSerializer.Serialize(basis.Document(),LettersRules.Json)==raw?null:new(basis,raw,operation,session);
        }

        internal static bool CanAppendFile(DraftBasis basis,int fileCount)=>basis.FileAppendReady&&basis.FileMetadataReady&&
            basis.FileOrderReady&&basis.History.Count<MaxDraftHistory&&fileCount is >=0 and <1000&&basis.Raw.Length<=4_190_000;

        internal static DraftCommand CreateFileAppend(DraftBasis basis,IDraftFileAppendEvidence evidence,Guid operation,Guid session)
        {
            var append=new DraftFileAppendDelta(basis,evidence);
            return new(basis,append.AppendRaw(basis),operation,session,append:append);
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var id=before.Key.LetterId;
            var requests=new List<SqlWriteScopeRequest>
            {
                new(new(SqlWriteEntity.Letter,id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Letter,id,SqlWriteScopeRole.Membership),
                    fileAppend is not null || fileMetadata?.IsOrderChange==true?SqlWriteLockMode.Exclusive:SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,before.Key.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared)
            };
            if(before.Key.BoundContract is long contract)
                requests.Add(new(new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
            if(fileMetadata is not null)
                requests.AddRange(fileMetadata.Changes.Select(c=>c.Target.GuidId!.Value).Distinct().Select(file=>
                    new SqlWriteScopeRequest(new(SqlWriteEntity.LetterFile,file,SqlWriteScopeRole.State),SqlWriteLockMode.Shared)));
            if(fileAppend is not null)
                requests.Add(new(new(SqlWriteEntity.LetterFile,fileAppend.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive));
            requests.AddRange(intent.Changes.Select(c=>new SqlWriteScopeRequest(SqlWriteScopeKey.ForField(c.Target),SqlWriteLockMode.Exclusive)));
            return new(requests);
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if(!ReferenceEquals(Intent,intent))throw Changed();
        }

        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireIntent(intent);intent.RequireDurableTargets();
            // The old year allocator's exact exclusion barrier remains in
            // the same transaction, even for an unchanged outgoing number.
            foreach(var year in NumberingYears)Lock(conn,tx,"GMC.Letters.Number."+year);
            if(!before.SameImage(ReadDraftImage(conn,tx,FixtureNonce,before.Cursor,before.Key,write:true)))throw Changed();
            fileAppend?.RequireAbsent(conn,tx);
            if(numberingChanged)
            {
                var proposed=ReadNativeLetter(desired,before.Key.LetterId)??throw Changed();
                if(RequiresNumberAllocation &&
                    Allocate(conn,tx,LettersRules.ParseDate(proposed.Date),proposed.Id,nativeYearRange:true,holdNativeRange:true)!=proposed.Number)
                    throw new SqlWriteDependencyException("Выбранный номер устарел. Откройте черновик заново.");
                // Manual and own inverse/redo restore the exact proposed
                // native key, never allocate a different one on conflict.
                if(numberingKeyChanged)RequireDraftNumberAvailable(conn,tx,proposed);
            }
        }

        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
            throw new InvalidOperationException("Letter draft requires the common terminal journal proof.");

        private bool MatchesPostimage(DraftBasis image,long historyId)
        {
            var expectedRevision=checked(before.Key.Revision+1);
            return image.Nonce==before.Nonce && image.Cursor.IsCompletedContinuationOf(before.Cursor) &&
                (!numberingChanged || image.NumberingReady && image.Header.Date==desiredDate &&
                    image.Header.Number==desiredNumber) &&
                (fileAppend is null || image.FileAppendReady) &&
                (fileMetadata is null || image.FileMetadataReady && (!fileMetadata.IsOrderChange || image.FileOrderReady)) && image.Key==(before.Key with {Revision=expectedRevision}) && image.Raw==desired && image.Created==before.Created &&
                image.History.Count==before.History.Count+1 &&
                image.History.Where(h=>h.Id!=historyId).SequenceEqual(before.History) &&
                image.History.SingleOrDefault(h=>h.Id==historyId) is {} added &&
                added.Revision==expectedRevision && added.Bytes==desired.Length*2L && added.Digest==Hash(desired);
        }

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireIntent(intent);intent.RequireDurableTargets();
            var document=ReadNativeLetter(desired,before.Key.LetterId)??throw Changed();
            var rev=checked(before.Key.Revision+1);
            var historyId=WriteLetterAndHistory(conn,tx,document,LettersRules.ParseDate(document.Date),rev,desired,before.Key.Revision);
            fileMetadata?.Apply(conn,tx);
            fileAppend?.Apply(conn,tx,before.Key.LetterId);
            var terminal=ReadDraftImage(conn,tx,FixtureNonce,before.Cursor,before.Key,write:true);
            if(!MatchesPostimage(terminal,historyId))throw Changed();
            fileAppend?.RequirePhysical();
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[historyId])};
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            if(!terminal.SameImage(ReadDraftImage(conn,tx,FixtureNonce,before.Cursor,before.Key,write:true)) ||
                (AppendsFile?SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(intent),SqlWriteGeneratedIds.PayloadBytes(1),default):
                    SqlWriteGeneratedIds.Read(conn,tx,intent,1,default)) is not {} persisted ||
                !persisted.AsSpan().SequenceEqual(receipt.GeneratedIdentity!))throw Changed();
            fileAppend?.RequirePhysical();
            return receipt;
        }

        internal sealed record Confirmed(DraftCommand Command,SqlWriteExecutionResult Result,DraftBasis Basis,long HistoryId);
        internal Task<Confirmed> ReadConfirmedAsync(string connection,SqlWriteExecutionResult result,Guid session,CancellationToken token)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,before.Cursor);
                var payload=(AppendsFile?SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),ct):
                    SqlWriteGeneratedIds.Read(conn,tx,Intent,1,ct))??throw Changed();
                if(receipt.GeneratedIdentity is {} sent && !sent.AsSpan().SequenceEqual(payload))throw Changed();
                var id=SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,1).Single();
                var observed=ReadDraftImage(conn,tx,FixtureNonce,cursor,before.Key,ct);
                if(!MatchesPostimage(observed,id))throw Changed();
                fileAppend?.RequirePhysical();
                return new Confirmed(this,result,observed,id);
            },token);
        }

        private void RequireOwnConfirmed(Guid session,Confirmed confirmed)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,confirmed.Result);
            if(!ReferenceEquals(confirmed.Command,this) || !MatchesPostimage(confirmed.Basis,confirmed.HistoryId) ||
                receipt.GeneratedIdentity is {} payload && SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,1).Single()!=confirmed.HistoryId)
                throw Changed();
        }

        // Own Undo/Redo restores the previous exact JSON by ANOTHER revision;
        // neither the original nor generated history row is ever overwritten.
        internal DraftCommand CreateInverse(Guid session,Confirmed confirmed,Guid operation)
        {
            if(AppendsFile)throw new InvalidOperationException("Physical attachment creation has no automatic inverse.");
            RequireOwnConfirmed(session,confirmed);
            return new(confirmed.Basis,before.Raw,operation,session,ownInverse:true);
        }

        private SqlWriteChange PayloadChange=>Intent.Changes.Single(c=>c.Target.Field=="payload_digest");
        private static string DigestValue(SqlWriteValue value)=>(string)value.Value!;

        // A single Save can change several ordinary editor fields, including both
        // company picker literals. Retain only their bounded exact changes, not a
        // whole body or attachment list. Unproved bytes retain the single-step route.
        private sealed record PayloadDelta(Patch[] Patches,string BeforeDigest,string AfterDigest,bool Files)
        {
            private const int MaxRetainedLiteralChars=16*1024;
            internal static PayloadDelta? Capture(string beforeRaw,string afterRaw,
                IReadOnlyList<(string Field,string Original,string Changed)> fields,SqlWriteChange proof,
                (bool Before,bool After)? scan,IReadOnlyList<LetterAttachment>? oldFiles,IReadOnlyList<LetterAttachment>? nextFiles)
            {
                bool files=oldFiles is not null;
                if(fields.Count==0 && !files && scan is null)return null;
                // Keep the existing single Subject/Recipient/manual-number capability;
                // all mixed header or file saves share one retention budget.
                bool bounded=files || scan is not null || fields.Count>1 || fields[0].Field is nameof(LetterDocument.Body) or
                    nameof(LetterDocument.Sender) or nameof(LetterDocument.Greeting) or nameof(LetterDocument.Signer);
                if(bounded && fields.Sum(f=>(long)f.Original.Length+f.Changed.Length)>MaxRetainedLiteralChars)return null;
                var members=fields.Select(f=>new EncodedMember(f.Field,JsonSerializer.Serialize(f.Original,LettersRules.Json),
                    JsonSerializer.Serialize(f.Changed,LettersRules.Json),JsonValueKind.String)).ToList();
                if(scan is {} flag)
                    members.Add(new(nameof(LetterDocument.UseScan),flag.Before?"true":"false",flag.After?"true":"false",
                        flag.Before?JsonValueKind.True:JsonValueKind.False));
                if(oldFiles is not null)
                {
                    // The already admitted file delta proves immutable membership,
                    // path/hash and a single scalar or adjacent swap.
                    if(nextFiles is null || oldFiles.Count!=nextFiles.Count || oldFiles.Count>64)return null;
                    members.Add(new(nameof(LetterDocument.Files),JsonSerializer.Serialize(oldFiles,LettersRules.Json),
                        JsonSerializer.Serialize(nextFiles,LettersRules.Json),JsonValueKind.Array));
                }
                if(bounded && members.Sum(m=>(long)m.Before.Length+m.After.Length)>MaxRetainedLiteralChars)return null;
                return CaptureMembers(beforeRaw,afterRaw,members.ToArray(),proof);
            }

            private sealed record EncodedMember(string Field,string Before,string After,JsonValueKind Kind);
            private static PayloadDelta? CaptureMembers(string beforeRaw,string afterRaw,EncodedMember[] members,SqlWriteChange proof)
            {
                using var json=JsonDocument.Parse(beforeRaw);
                if(json.RootElement.ValueKind!=JsonValueKind.Object)return null;
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var patches=new List<Patch>(members.Length);
                int oldEnd=0,newEnd=0;
                foreach(var prop in json.RootElement.EnumerateObject())
                {
                    if(!names.Add(prop.Name))return null;
                    var m=Array.Find(members,m=>m.Field==prop.Name);
                    if(m is null)continue;
                    if(prop.Value.ValueKind!=m.Kind || prop.Value.GetRawText()!=m.Before)return null;
                    var anchor=JsonSerializer.Serialize(m.Field,LettersRules.Json)+":";
                    int start=beforeRaw.IndexOf(anchor,StringComparison.Ordinal);
                    if(start<oldEnd || beforeRaw.IndexOf(anchor,start+anchor.Length,StringComparison.Ordinal)>=0)return null;
                    int oldOffset=start+anchor.Length,unchanged=oldOffset-oldEnd,newOffset=newEnd+unchanged;
                    if(oldOffset+m.Before.Length>beforeRaw.Length || newOffset+m.After.Length>afterRaw.Length ||
                        !beforeRaw.AsSpan(oldEnd,unchanged).SequenceEqual(afterRaw.AsSpan(newEnd,unchanged)) ||
                        !beforeRaw.AsSpan(oldOffset,m.Before.Length).SequenceEqual(m.Before.AsSpan()) ||
                        !afterRaw.AsSpan(newOffset,m.After.Length).SequenceEqual(m.After.AsSpan()))return null;
                    int prefix=0,suffix=0;
                    while(prefix<m.Before.Length && prefix<m.After.Length && m.Before[prefix]==m.After[prefix])prefix++;
                    while(suffix<m.Before.Length-prefix && suffix<m.After.Length-prefix && m.Before[^(suffix+1)]==m.After[^(suffix+1)])suffix++;
                    patches.Add(new(newOffset+prefix,m.Before.Substring(prefix,m.Before.Length-prefix-suffix),
                        m.After.Substring(prefix,m.After.Length-prefix-suffix)));
                    oldEnd=oldOffset+m.Before.Length;newEnd=newOffset+m.After.Length;
                }
                if(patches.Count!=members.Length || !beforeRaw.AsSpan(oldEnd).SequenceEqual(afterRaw.AsSpan(newEnd)))return null;
                return new(patches.ToArray(),DigestValue(proof.Expected),DigestValue(proof.Desired),members.Any(m=>m.Kind==JsonValueKind.Array));
            }

            internal string Restore(string current)
            {
                var restored=new StringBuilder(current.Length);
                int end=0;
                foreach(var patch in Patches)
                {
                    if(patch.Offset<end || patch.Offset+patch.After.Length>current.Length ||
                        !current.AsSpan(patch.Offset,patch.After.Length).SequenceEqual(patch.After.AsSpan()))throw Changed();
                    restored.Append(current,end,patch.Offset-end).Append(patch.Before);
                    end=patch.Offset+patch.After.Length;
                }
                return restored.Append(current,end,current.Length-end).ToString();
            }
        }
        private sealed record Patch(int Offset,string Before,string After);

        // One contiguous own session, naturally bounded by the existing
        // native draft history admission. A historical member step retains only
        // its exact raw delta and receipt/audit witness, not a second full
        // payload or history list. The one current confirmed basis is reused
        // for every new inverse; no older entry is walked/rebased on each save.
        internal sealed class OwnHistory(Guid session)
        {
            private sealed record RetainedStep(PayloadDelta Delta,SqlWriteIntent Intent,SqlWriteExecutionResult Result,int Index,DraftHistory Witness)
            {
                internal bool Owns(Guid owner,DraftBasis current,string digest)
                {
                    return Delta.AfterDigest==digest && Index>=0 && Index<current.History.Count &&
                        current.History[Index]==Witness && Witness.Digest==Delta.AfterDigest &&
                        Intent.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Letter?c.Target.GuidId==current.Key.LetterId:
                            Delta.Files && current.FileMetadataReady && c.Target.Entity==SqlWriteEntity.LetterFile &&
                            c.Target.GuidId is {} file && (c.Target.Field is "title" or "included" || c.Target.Field=="position" && current.FileOrderReady) &&
                            Intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.LetterFile,file,"letter_id") &&
                                e.Expected.MatchesNative(current.Key.LetterId))) &&
                        SqlWriteReceipt.IsConfirmed(owner,Intent,Result) && Result.Receipt!.GeneratedIdentity is {} payload &&
                        SqlWriteGeneratedIds.Decode(payload,Intent,current.Nonce,1).Single()==Witness.Id;
                }
            }
            private sealed record Entry(Confirmed? Single,RetainedStep? Retained)
            {
                internal static Entry From(Confirmed confirmed)
                {
                    var command=confirmed.Command;var rows=confirmed.Basis.History;
                    return command.payloadDelta.Value is {} delta && rows.Count!=0 && rows[^1].Id==confirmed.HistoryId &&
                        confirmed.Result.Receipt!.GeneratedIdentity is not null
                        ?new(null,new(delta,command.Intent,confirmed.Result,rows.Count-1,rows[^1])):new(confirmed,null);
                }
            }
            private readonly List<Entry> undo=[],redo=[];
            internal bool CanUndo=>undo.Count!=0;
            internal bool CanRedo=>redo.Count!=0;
            internal Confirmed? LastAccepted {get;private set;}
            private List<Entry> Steps(bool reverse)=>reverse?undo:redo;
            internal void Clear(){undo.Clear();redo.Clear();LastAccepted=null;}
            internal Guid Session=>session;

            internal DraftCommand? CreateInverse(DraftBasis current,bool reverse,Guid operation)
            {
                var steps=Steps(reverse);
                if(steps.Count==0 || LastAccepted is not {} last || !ReferenceEquals(last.Basis,current))return null;
                var entry=steps[^1];
                if(entry.Single is {} single)
                    return ReferenceEquals(single,last)?single.Command.CreateInverse(session,single,operation):null;
                var text=entry.Retained!;
                SqlWriteReceipt.RequireConfirmed(session,last.Command.Intent,last.Result);
                if(!text.Owns(session,current,DigestValue(last.Command.PayloadChange.Desired)))throw Changed();
                var command=new DraftCommand(current,text.Delta.Restore(current.Raw),operation,session,ownInverse:true);
                if(DigestValue(command.PayloadChange.Expected)!=text.Delta.AfterDigest ||
                    DigestValue(command.PayloadChange.Desired)!=text.Delta.BeforeDigest)throw Changed();
                return command;
            }

            internal void Accept(DraftBasis current,Confirmed confirmed,int direction)
            {
                var command=confirmed.Command;
                command.RequireOwnConfirmed(session,confirmed);
                if(!ReferenceEquals(command.before,current) || LastAccepted is {} last && !ReferenceEquals(last.Basis,current) ||
                    direction is not (-1 or 0 or 1) || (direction!=0)!=command.ownInverse)throw Changed();
                // Physical insertion has no automatic delete/inverse. Later edits
                // start a fresh own chain rather than crossing that membership.
                if(command.AppendsFile){Clear();return;}
                var entry=Entry.From(confirmed);
                if(direction==0)
                {
                    redo.Clear();
                    if(entry.Retained is null || undo.Count!=0 && undo[^1].Retained is null)undo.Clear();
                    undo.Add(entry);
                }
                else
                {
                    var from=Steps(direction<0);var to=Steps(direction>0);
                    if(from.Count==0 || LastAccepted is not {} anchor)throw Changed();
                    var previous=from[^1];
                    if(previous.Single is {} single)
                    {
                        if(!ReferenceEquals(single,anchor) || single.Command.before.Raw!=command.desired)throw Changed();
                    }
                    else if(previous.Retained is not {} text || !text.Owns(session,current,DigestValue(anchor.Command.PayloadChange.Desired)) ||
                        text.Delta.BeforeDigest!=DigestValue(command.PayloadChange.Desired))throw Changed();
                    from.RemoveAt(from.Count-1);
                    // An unretained edit (or unavailable exact generated proof)
                    // never grants a wider history route. Keep one old step.
                    if(entry.Retained is null){from.Clear();to.Clear();}
                    else if(to.Count!=0 && to[^1].Retained is null)to.Clear();
                    to.Add(entry);
                }
                LastAccepted=confirmed;
            }
        }
    }
}
