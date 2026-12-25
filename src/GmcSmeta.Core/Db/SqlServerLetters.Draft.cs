using System.Data;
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
        string Raw,DateTime Created,DateTime Updated,IReadOnlyList<DraftHistory> History,bool NumberingReady=false)
    {
        internal LetterDocument Document()
        {
            var d=ReadNativeLetter(Raw,Key.LetterId)??throw Changed();
            d.Revision=Key.Revision;
            return d;
        }
        internal bool SameImage(DraftBasis other)=>Nonce==other.Nonce && other.Cursor.IsCompletedContinuationOf(Cursor) &&
            Key==other.Key && Header==other.Header && NumberingReady==other.NumberingReady &&
            Raw==other.Raw && Created==other.Created && Updated==other.Updated && History.SequenceEqual(other.History);
        internal string Digest=>Hash(Raw);
        internal string HistoryDigest=>Hash(JsonSerializer.Serialize(History));
    }

    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private const int MaxDraftHistory=10_000;

    // Always use the actual native leading letter_id indexes, including the
    // empty file/release ranges, and the same original native child decoder.
    private static DraftBasis ReadDraftImage(SqlConnection conn,SqlTransaction tx,string nonce,SqlWriteFeedCursor cursor,
        CardKey key,CancellationToken token=default,bool write=false)
    {
        if(key.BoundObject!=key.ObjectId || key.BoundContract is <=0 || key.LetterId==Guid.Empty || cursor.IsPartial ||
            (write?tx.IsolationLevel!=IsolationLevel.ReadCommitted:tx.IsolationLevel!=IsolationLevel.Snapshot))throw Changed();
        bool numberingReady;
        // Same initial metadata request: no extra SQL trip on ordinary edits.
        using(var probe=new SqlCommand("SELECT CASE WHEN "+SqlLetterOwnerRanges.NativeOwnerPredicate+
            " THEN CASE WHEN "+DraftNumberingShapeSql+" THEN 2 ELSE 1 END ELSE 0 END;",conn,tx))
        {
            if(SqlReadCancellation.Scalar(probe,token) is not int shape || shape is not (1 or 2))throw Changed();
            numberingReady=shape==2;
        }
        var indexes=SqlCatalogFillWorkRanges.IndexNames(conn,tx,SqlLetterOwnerRanges.RangeProofSql,token);
        if(SqlLetterOwnerRanges.Missing(indexes.Keys).Length!=0)throw Changed();
        string Seek(int slot)=>SqlCatalogFillWorkRanges.Seek(indexes[slot],"letter_id",write);
        var owner=FromObjectLetters;
        if(write)owner=owner.Replace("dbo.gmc_letters AS l","dbo.gmc_letters AS l WITH(UPDLOCK,HOLDLOCK)",StringComparison.Ordinal)
            .Replace("dbo.objects AS o","dbo.objects AS o WITH(HOLDLOCK)",StringComparison.Ordinal)
            .Replace("dbo.contracts AS c","dbo.contracts AS c WITH(HOLDLOCK)",StringComparison.Ordinal);
        using var cmd=new SqlCommand("""
            SELECT l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status,l.object_name,
                   CASE WHEN DATALENGTH(l.payload_json)<=8388608 THEN l.payload_json END,
                   l.revision,l.created_utc,l.updated_utc
            """+"\n"+owner+" AND l.id=@id;\n"+$"""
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
        if(!reader.Read() || reader.IsDBNull(6))throw Changed();
        var header=ReadHeader(reader);
        var raw=reader.GetString(6);
        long revision=SqlInteger.ReadInt64(reader,7);
        var created=reader.GetDateTime(8);var updated=reader.GetDateTime(9);
        var currentKey=key with {Revision=revision};
        var document=ReadCard(raw,header with {Key=currentKey},reader.GetString(5));
        if(revision<=0 || document.Status!="Черновик" || document.Sent is not null || document.Releases.Count!=0 ||
            reader.Read() || !reader.NextResult() || !CardChildrenMatch(reader,document,token,historyTail:true))throw Changed();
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
            latest.Bytes!=raw.Length*2L || latest.Digest!=Hash(raw))throw Changed();
        return new(nonce,cursor,currentKey,header,raw,created,updated,history.AsReadOnly(),numberingReady);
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
        public string Kind=>FixtureKind;
        internal string FixtureNonce=>before.Nonce;
        public SqlWriteIntent Intent {get;}
        private readonly DraftBasis before;
        private readonly string desired;
        private readonly bool numberingChanged,numberingKeyChanged;
        private readonly string desiredDate,desiredNumber;
        internal bool RequiresNumberAllocation {get;}
        internal IReadOnlyList<int> NumberingYears {get;}

        private DraftCommand(DraftBasis basis,string raw,Guid operation,Guid session,bool ownInverse=false)
        {
            before=basis;desired=raw;
            var old=basis.Document();var next=ReadNativeLetter(raw,old.Id)??throw Changed();
            LettersRules.Validate(next);
            numberingChanged=DraftNumberingChanged(old,next);
            RequiresNumberAllocation=numberingChanged && !ownInverse && DraftNumberNeedsAllocation(old,next);
            NumberingYears=Array.AsReadOnly(DraftNumberingYears(old,next));
            desiredDate=next.Date;desiredNumber=next.Number.Trim();
            numberingKeyChanged=NumberingYears.Count>1 || old.Number.Trim()!=desiredNumber;
            // No file DML, send/release, rebind or unproved numbering change.
            // Retain every native old file, body and owner as published.
            if(old.Status!="Черновик" || old.Sent is not null || old.Releases.Count!=0 || next.Status!=old.Status ||
                next.Sent is not null || next.Releases.Count!=0 || !LetterContext.SameContext(old,next) ||
                numberingChanged && !basis.NumberingReady ||
                JsonSerializer.Serialize(old.Files,LettersRules.Json)!=JsonSerializer.Serialize(next.Files,LettersRules.Json) ||
                basis.History.Count>=MaxDraftHistory || raw.Length>4_194_304)
                throw new SqlWriteDependencyException("Доступна только правка реквизитов и текста существующего черновика.");
            Intent=SqlWriteIntent.CreateLetterDraft(operation,session,basis.Cursor.ProtocolEpoch,old.Id,
                basis.Digest,Hash(raw),basis.Key.Revision,basis.HistoryDigest,basis.Created,basis.Updated);
        }

        internal static DraftCommand? Create(DraftBasis basis,LetterDocument proposed,Guid operation,Guid session)
        {
            if(proposed.Revision!=basis.Key.Revision || proposed.Id!=basis.Key.LetterId)throw Changed();
            LettersRules.Validate(proposed);
            var raw=JsonSerializer.Serialize(proposed,LettersRules.Json);
            return JsonSerializer.Serialize(basis.Document(),LettersRules.Json)==raw?null:new(basis,raw,operation,session);
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var id=before.Key.LetterId;
            var requests=new List<SqlWriteScopeRequest>
            {
                new(new(SqlWriteEntity.Letter,id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Letter,id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,before.Key.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared)
            };
            if(before.Key.BoundContract is long contract)
                requests.Add(new(new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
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
                    image.Header.Number==desiredNumber) && image.Key==(before.Key with {Revision=expectedRevision}) && image.Raw==desired && image.Created==before.Created &&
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
            var terminal=ReadDraftImage(conn,tx,FixtureNonce,before.Cursor,before.Key,write:true);
            if(!MatchesPostimage(terminal,historyId))throw Changed();
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[historyId])};
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            if(!terminal.SameImage(ReadDraftImage(conn,tx,FixtureNonce,before.Cursor,before.Key,write:true)) ||
                SqlWriteGeneratedIds.Read(conn,tx,intent,1,default) is not {} persisted ||
                !persisted.AsSpan().SequenceEqual(receipt.GeneratedIdentity!))throw Changed();
            return receipt;
        }

        internal sealed record Confirmed(DraftCommand Command,SqlWriteExecutionResult Result,DraftBasis Basis,long HistoryId);
        internal Task<Confirmed> ReadConfirmedAsync(string connection,SqlWriteExecutionResult result,Guid session,CancellationToken token)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,before.Cursor);
                var payload=SqlWriteGeneratedIds.Read(conn,tx,Intent,1,ct)??throw Changed();
                if(receipt.GeneratedIdentity is {} sent && !sent.AsSpan().SequenceEqual(payload))throw Changed();
                var id=SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,1).Single();
                var observed=ReadDraftImage(conn,tx,FixtureNonce,cursor,before.Key,ct);
                if(!MatchesPostimage(observed,id))throw Changed();
                return new Confirmed(this,result,observed,id);
            },token);
        }

        // Own Undo/Redo restores the previous exact JSON by ANOTHER revision;
        // neither the original nor generated history row is ever overwritten.
        internal DraftCommand CreateInverse(Guid session,Confirmed confirmed,Guid operation)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,confirmed.Result);
            if(!ReferenceEquals(confirmed.Command,this) || !MatchesPostimage(confirmed.Basis,confirmed.HistoryId) ||
                receipt.GeneratedIdentity is {} payload && SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,1).Single()!=confirmed.HistoryId)
                throw Changed();
            return new(confirmed.Basis,before.Raw,operation,session,ownInverse:true);
        }
    }
}
