using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerLetters
{
    // An opaque reader-only view of the exact native draft history. A
    // disabled writer must not leak its DraftBasis as edit admission.
    internal sealed class ReadOnlyDraftHistory
    {
        private readonly DraftBasis basis;
        private ReadOnlyDraftHistory(DraftBasis basis)=>this.basis=basis;
        internal IReadOnlyList<DraftHistory> History=>basis.History;
        internal bool Owns(LetterDocument snapshot)=>!basis.Cursor.IsPartial &&
            basis.Key is {Revision:>0,BoundContract:>0} key && key.LetterId!=Guid.Empty &&
            key.BoundObject==key.ObjectId && basis.Header.Status=="Черновик" &&
            snapshot.Id==key.LetterId && snapshot.Revision==key.Revision &&
            snapshot.ObjectId==key.BoundObject && snapshot.ContractId==key.BoundContract &&
            snapshot.Status=="Черновик" && snapshot.Sent is null && snapshot.Releases.Count==0;

        internal static ReadOnlyDraftHistory Create(DraftBasis exact,LetterDocument snapshot)
        {
            var result=new ReadOnlyDraftHistory(exact);
            if(!result.Owns(snapshot) || exact.History.SingleOrDefault(h=>h.Revision==exact.Key.Revision) is not {} latest ||
                latest.Bytes!=exact.Raw.Length*2L || latest.Digest!=exact.Digest)throw Changed();
            return result;
        }

        internal Task<HistoricalVersion> ReadVersionAsync(string connection,DraftHistory witness,CancellationToken token)
            =>ReadScopedDraftHistoryVersionAsync(connection,basis,witness,token);
        internal bool FileMetadataReady=>basis.FileMetadataReady;
        internal LetterAttachment ConfirmFile(LetterAttachment selected)=>ConfirmDraftAttachment(basis,basis,selected);
        internal LetterAttachment ConfirmPriorFile(DraftBasis before,LetterAttachment selected)=>ConfirmDraftAttachment(before,basis,selected);
        internal Task<LetterAttachment> ReadCurrentFileAsync(string connection,LetterAttachment selected)
            =>ReadCurrentDraftAttachmentAsync(connection,basis,selected,readOnly:true);
        internal LetterDocument ConfirmCurrentDocument(ReadOnlyDraftHistory current)
        {
            if(!basis.SameImage(current.basis))throw Changed();
            var document=current.basis.Document();
            if(!Owns(document) || !current.Owns(document))throw Changed();
            return document;
        }
        internal async Task<LetterDocument> ReadCurrentDocumentAsync(string connection)
        {
            var card=await ReadCurrentDraftCardAsync(connection,basis).ConfigureAwait(false);
            return ConfirmCurrentDocument(card.History??throw Changed());
        }
    }

    internal static Task<(LetterDocument Letter, SqlWriteFeedCursor Cursor,DraftBasis? Draft,ReadOnlyDraftHistory? History)> ObjectLetterCardAsync(
        string connection, string nonce, SqlWriteFeedCursor floor, ObjectLetterHeader header, CancellationToken token)
    {
        if (header.Key is not { Revision: > 0, ObjectId: > 0 } key || key.LetterId == Guid.Empty ||
            key.DocumentFilter is <= 0 || floor.IsPartial)
            throw new SqlWriteDependencyException("Не подтверждён источник письма.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, floor);
            if(SqlRuntimeAdmission.GuidReaderReady && header.Status=="Черновик")
            {
                var writable=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(DraftCommand.FixtureKind);
                try
                {
                    // Same native owner/range/children/history proof even when
                    // the writer kind is disabled. ReadDraftImage uses this
                    // Snapshot only, not the writer's locked transaction.
                    var exact=ReadDraftImage(conn,tx,nonce,cursor,key,ct);
                    if(exact.Key==key && exact.Header==(header with {ObjectName="",Key=null}))
                    {
                        var document=exact.Document();
                        if(writable)return (document,cursor,(DraftBasis?)exact,(ReadOnlyDraftHistory?)null);
                        return (document,cursor,(DraftBasis?)null,(ReadOnlyDraftHistory?)ReadOnlyDraftHistory.Create(exact,document));
                    }
                }
                catch(SqlWriteDependencyException) { /* preserve actual read-only card fallback */ }
            }
            using var cmd = new SqlCommand("""
                SELECT l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status,l.object_name,
                       CASE WHEN DATALENGTH(l.payload_json)<=8388608 THEN l.payload_json END
                """ + "\n" + FromObjectLetters + " AND l.id=@id AND l.revision=@rev;", conn, tx);
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = key.ObjectId;
            cmd.Parameters.Add("@document", SqlDbType.BigInt).Value = (object?)key.DocumentFilter ?? DBNull.Value;
            cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = key.LetterId;
            cmd.Parameters.Add("@rev", SqlDbType.BigInt).Value = key.Revision;
            using var cancel = SqlReadCancellation.Register(cmd, ct);
            LetterDocument letter;
            using (var r = SqlReadCancellation.ExecuteReader(cmd, ct))
            {
                if (!r.Read() || r.IsDBNull(6) || ReadHeader(r) != (header with { ObjectName = "", Key = null }))
                    throw Changed();
                letter = ReadCard(r.GetString(6), header, r.GetString(5));
                if (r.Read()) throw Changed();
            }
            // Read only this admitted letter's metadata. Do not resolve paths or access the archive.
            cmd.CommandText = """
                SELECT id AS file_id,title,kind,relative_path,pages,sha256,included,position,letter_id
                FROM dbo.gmc_letter_files WHERE letter_id=@id ORDER BY position,id;
                SELECT relative_path FROM dbo.gmc_letter_releases WHERE letter_id=@id ORDER BY id;
                """ + "\n" + ReadNativeSending;
            using var rows = SqlReadCancellation.ExecuteReader(cmd, ct);
            if (!CardChildrenMatch(rows, letter, ct)) throw Changed();
            return (letter, cursor,(DraftBasis?)null,(ReadOnlyDraftHistory?)null);
        }, token);
    }

    internal static bool DraftAttachmentMatches(LetterAttachment a,LetterAttachment b)=>
        a.Id==b.Id && a.Path==b.Path && a.Sha256==b.Sha256 && a.Title==b.Title &&
        a.Kind==b.Kind && a.Pages==b.Pages && a.Included==b.Included;

    internal static LetterAttachment ConfirmDraftAttachment(DraftBasis before,DraftBasis current,LetterAttachment selected)
    {
        if(!before.SameImage(current) || !current.FileMetadataReady || current.Cursor.IsPartial ||
            current.Key.LetterId==Guid.Empty || current.Key.Revision<=0 ||
            current.Key.BoundObject!=current.Key.ObjectId || current.Key.BoundContract is <=0)throw Changed();
        var document=current.Document();
        if(document.Id!=current.Key.LetterId || document.Revision!=current.Key.Revision ||
            document.ObjectId!=current.Key.BoundObject || document.ContractId!=current.Key.BoundContract ||
            document.Status!="Черновик" || document.Sent is not null || document.Releases.Count!=0)throw Changed();
        var file=document.Files.SingleOrDefault(f=>f.Id==selected.Id);
        if(file is null || !DraftAttachmentMatches(file,selected))throw Changed();
        return file;
    }

    private static Task<(LetterDocument Letter,SqlWriteFeedCursor Cursor,DraftBasis? Draft,ReadOnlyDraftHistory? History)> ReadCurrentDraftCardAsync(
        string connection,DraftBasis basis)=>ObjectLetterCardAsync(connection,basis.Nonce,basis.Cursor,basis.Header with {Key=basis.Key},default);

    internal static async Task<LetterAttachment> ReadCurrentDraftAttachmentAsync(string connection,DraftBasis basis,
        LetterAttachment selected,bool readOnly=false)
    {
        var card=await ReadCurrentDraftCardAsync(connection,basis).ConfigureAwait(false);
        return readOnly?(card.History??throw Changed()).ConfirmPriorFile(basis,selected):
            ConfirmDraftAttachment(basis,card.Draft??throw Changed(),selected);
    }

    private static SqlWriteDependencyException Changed() => new("Состав или владелец письма изменился. Откройте список заново.");

    internal static LetterDocument ReadCard(string payload, ObjectLetterHeader header, string objectName)
    {
        var key = header.Key ?? throw Changed();
        var d = ReadNativeLetter(payload, key.LetterId) ?? throw Changed();
        if (d.ObjectId != key.BoundObject || d.ContractId != key.BoundContract ||
            d.ObjectId is null && d.ContractId is null ||
            d.ObjectId is not null && d.ObjectId != key.ObjectId ||
            key.DocumentFilter is not null && d.ContractId != key.DocumentFilter ||
            d.Number.Trim() != header.Number || d.Date != header.Date || d.Recipient != header.Recipient ||
            d.Subject != header.Subject || d.Status != header.Status || d.Object != objectName)
            throw Changed();
        LettersRules.Validate(d);
        d.Revision = key.Revision;
        return d;
    }

    internal static bool CardChildrenMatch(DbDataReader r, LetterDocument d, CancellationToken ct = default,bool historyTail=false)
    {
        if (r.FieldCount != 9 || !NativeIdColumn(r, 0, "file_id") || !NativeIdColumn(r, 8, "letter_id")) return false;
        for (var i = 0; i < d.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = d.Files[i];
            if (!r.Read() || !NativeIdMatches(r, 0, file.Id) || !NativeIdMatches(r, 8, d.Id) ||
                r.GetString(1) != file.Title || r.GetString(2) != file.Kind ||
                r.GetString(3) != file.Path || SqlInteger.ReadInt64(r, 4) != file.Pages || r.GetString(5) != file.Sha256 ||
                SqlFlag.Read(r, 6) != file.Included || SqlInteger.ReadInt64(r, 7) != i) return false;
        }
        if (r.Read() || !r.NextResult()) return false;
        // A restored archive may assign new PKs: compare exact membership, not insert order.
        var releases = d.Releases.ToHashSet(StringComparer.Ordinal);
        if (releases.Count != d.Releases.Count) return false;
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (!releases.Remove(r.GetString(0))) return false;
        }
        return releases.Count == 0 && r.NextResult() &&
            (d.Sent is null || d.Releases.Contains(d.Sent.Release)) &&
            HasExactSendingAfterImage(r, d.Id, d.Sent) && (historyTail?r.NextResult():!r.NextResult());
    }
}
