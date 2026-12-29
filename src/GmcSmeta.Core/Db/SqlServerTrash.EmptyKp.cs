using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // Restore assigns new IDs. Before moving a standalone KP verify, using
    // the restore routine itself, that every saved m² origin can be remapped.
    // Identity mapping is only a dry run: never rewrite the saved native JSON.
    private static void RequireRestorableKpPositionMetadata(JsonElement snapshot)
    {
        Dictionary<long, long>? systems = null;
        foreach (var row in snapshot.GetProperty("positions").EnumerateArray())
        {
            if (!row.TryGetProperty("extra_json", out var extra) || extra.ValueKind != JsonValueKind.String) continue;
            var metadata = extra.GetString();
            if (string.IsNullOrWhiteSpace(metadata)) continue;
            systems ??= snapshot.GetProperty("systems").EnumerateArray()
                .Select(s => s.GetProperty("id").GetInt64()).ToDictionary(id => id);
            try { _ = AreaCollapsePlan.RemapOriginalLocation(metadata, systems); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                var id = row.GetProperty("id").GetInt64();
                throw new InvalidOperationException($"Перенос КП отменён: корзина не восстановит данные позиции №{id}.", ex);
            }
        }
    }

    // Use the ordinary independently-restorable snapshot, never the discard
    // preview, which deliberately drops data that the trash cannot restore.
    internal static Dictionary<string, object?> CaptureEmptyKpPayload(SqlConnection conn, SqlTransaction tx,
        long document, long owner)
    {
        var dump = BuildContractDump(conn, tx, document, allowStage: false, expectedObjectId: owner);
        RequireEmptyKpPayload(JsonSerializer.SerializeToElement(dump, JsonOptions), document, owner);
        return dump;
    }

    internal static void RequireEmptyKpPayload(JsonElement snapshot, long document, long owner)
    {
        TrashRestoreSafety.ValidateSnapshot(snapshot, "contract");
        var root = snapshot.GetProperty("contracts")[0];
        if (root.GetProperty("id").GetInt64() != document || root.GetProperty("object_id").GetInt64() != owner ||
            snapshot.EnumerateObject().Any(section => section.Name != "contracts" && section.Value.GetArrayLength() != 0))
            throw new SqlWriteDependencyException("В корзину доступно только пустое КП без связанных документов и данных.");
    }

    // Use the lossless standalone snapshot, never the explicit-discard path.
    // The existing restore joins all three native tables and checks every
    // remapped value after recording its receipt.
    internal static Dictionary<string, object?> CapturePopulatedKpPayload(SqlConnection conn, SqlTransaction tx,
        long document, long owner, out RetiredTrashRows rows, bool withProcurement = false, bool legacyArea = false,
        bool batchOrdinaryDeletionScope = false, bool procurementReduction = false)
    {
        var dump = BuildContractDump(conn, tx, document, allowStage: false, expectedObjectId: owner,
            populatedCapture: true, procurementCapture: withProcurement, legacyAreaCapture:legacyArea, batchOrdinaryDeletionScope:batchOrdinaryDeletionScope, procurementReduction:procurementReduction);
        using var shapeTiming=StartupTrace.MeasureOrdinaryKpTrashDetail("payload_retired_shape");
        var snapshot = JsonSerializer.SerializeToElement(dump, JsonOptions);
        rows = RequirePopulatedKpPayload(snapshot, document, owner, withProcurement,legacyArea:legacyArea,procurementReduction:procurementReduction);
        shapeTiming?.Dispose();
        using (StartupTrace.MeasureOrdinaryKpTrashDetail("payload_schema_columns"))
            RequireOrdinaryForgetColumns(conn, tx, snapshot, withProcurement);
        return dump;
    }

    internal static RetiredTrashRows RequirePopulatedKpPayload(JsonElement snapshot, long document, long owner,
        bool withProcurement = false, bool marked = false, bool legacyArea = false, bool procurementReduction = false)
    {
        if (withProcurement || legacyArea) TrashRestoreSafety.ValidatePopulatedKpCapture(snapshot,withProcurement,marked,legacyArea);
        var count = snapshot.GetProperty("positions").GetArrayLength();
        var rows = withProcurement || legacyArea ? ReadRetiredRows(snapshot,"contract",count,withProcurement) :
            ReadOrdinaryForgetRows(snapshot, "contract", count);
        if (rows.Documents.Length != 1 || rows.Documents[0] != document || rows.Systems.Length == 0 ||
            snapshot.GetProperty("contracts")[0].GetProperty("object_id").GetInt64() != owner ||
            snapshot.EnumerateObject().Any(s => s.Name is not ("contracts" or "systems" or "positions") &&
                !(withProcurement && (s.Name == "procurement" || marked && s.Name == TrashRestoreSafety.ProcurementKpMarker)) &&
                !(legacyArea && marked && s.Name==TrashRestoreSafety.LegacyAreaKpMarker) && s.Value.GetArrayLength() != 0))
            throw new SqlWriteDependencyException("Доступно только самостоятельное неподписанное КП без зависимых документов.");
        if (legacyArea)
        {
            _=LegacyAreaTrashProof.Capture(snapshot,document) ??
                throw new SqlWriteDependencyException("Не подтверждены старые свёрнутые группы м² КП.");
            return rows;
        }
        if ((withProcurement || procurementReduction) && LegacyAreaTrashProof.CaptureCopied(snapshot,document) is not null)
            return rows;
        // A reopened S-01 area group carries an operation and original native
        // IDs. Remapping m2_sys alone cannot rebind that protected history.
        // Leave these groups in place instead of restoring an unusable copy.
        if (snapshot.GetProperty("contracts")[0].TryGetProperty("m2_mode",out var mode) &&
            mode.ValueKind==JsonValueKind.String && !string.IsNullOrEmpty(mode.GetString()))
            throw new SqlWriteDependencyException("Перед переносом в корзину разверните группы м².");
        foreach (var row in snapshot.GetProperty("positions").EnumerateArray())
            if (row.TryGetProperty("extra_json",out var extra) && extra.ValueKind==JsonValueKind.String &&
                extra.GetString() is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                using var metadata=JsonDocument.Parse(raw);
                if (metadata.RootElement.ValueKind==JsonValueKind.Object &&
                    metadata.RootElement.EnumerateObject().Any(p=>p.Name is "m2_source" or "m2_sys" or "m2_order" or "m2"))
                    throw new SqlWriteDependencyException("В КП есть свёрнутая позиция м². Сначала разверните её.");
            }
        return rows;
    }

    private sealed record KpReceiptMarker(Guid Operation, Guid Session, Guid Epoch,
        long Version, long TrackingStartVersion, int JournalTableObjectId);

    internal static Dictionary<string,object?> MarkProcurementKpPayload(Dictionary<string,object?> dump,
        SqlServerWorkspace.SqlEmptyKpTrashCommand command) =>
        MarkReviewedKpPayload(dump,command,legacyArea:false);

    internal static Dictionary<string,object?> MarkReviewedKpPayload(Dictionary<string,object?> dump,
        SqlServerWorkspace.SqlEmptyKpTrashCommand command,bool legacyArea)
    {
        if ((legacyArea ? !command.Basis.HasLegacyArea : !command.Basis.HasProcurement) ||
            command.Basis.Digest!=EmptyKpPayloadDigest(dump))
            throw new InvalidDataException("Не подтверждён проверяемый снимок КП перед записью корзины.");
        var cursor=command.Basis.Cursor;
        string name=legacyArea ? TrashRestoreSafety.LegacyAreaKpMarker : TrashRestoreSafety.ProcurementKpMarker;
        return new(dump) { [name] = new KpReceiptMarker(
            command.Intent.OperationId,command.Intent.ClientSessionId,cursor.ProtocolEpoch,cursor.Version,
            cursor.TrackingStartVersion,cursor.JournalTableObjectId) };
    }

    // Use the original NVARCHAR bytes, never a parse/reserialize, for both kinds.
    private static (KpReceiptMarker Marker,string Source) ReadLifecycleMarker(JsonElement snapshot,
        string name,JsonElement markerJson,Guid epoch)
    {
        var marker=markerJson.Deserialize<KpReceiptMarker>(JsonOptions);
        if (marker is null || marker.Operation==Guid.Empty || marker.Session==Guid.Empty || marker.Epoch!=epoch ||
            markerJson.GetRawText()!=JsonSerializer.Serialize(marker,JsonOptions))
            throw new SqlWriteDependencyException("Изменилось основание или поколение переноса КП.");
        string raw=snapshot.GetRawText(), suffix=",\""+name+"\":"+markerJson.GetRawText()+"}";
        if (!raw.EndsWith(suffix,StringComparison.Ordinal))
            throw new InvalidDataException("Нарушена точная форма квитанции КП.");
        return (marker,raw[..^suffix.Length]+"}");
    }

    private static string NativeTrashPayloadDigest(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(raw)));

    // A marker merely names the original immutable typed delete receipt. The
    // exact raw pre-marker snapshot must reconstruct that request fingerprint;
    // a generic or changed trash row never authorizes procurement restoration.
    internal static (SqlServerWorkspace.SqlEmptyKpTrashCommand Command,RetiredTrashRows Rows)
        DecodeProcurementKpPayload(JsonElement snapshot,TrashEntry entry,string nonce,Guid epoch) =>
        DecodeReviewedKpPayload(snapshot,entry,nonce,epoch,legacyArea:false);

    internal static (SqlServerWorkspace.SqlEmptyKpTrashCommand Command,RetiredTrashRows Rows)
        DecodeReviewedKpPayload(JsonElement snapshot,TrashEntry entry,string nonce,Guid epoch,bool legacyArea)
    {
        string name=legacyArea ? TrashRestoreSafety.LegacyAreaKpMarker : TrashRestoreSafety.ProcurementKpMarker;
        if (entry.Kind!="contract" || entry.Id<=0 || !snapshot.TryGetProperty(name,out var markerJson))
            throw new InvalidDataException("Не найдено точное основание восстановления КП.");
        var (marker,source)=ReadLifecycleMarker(snapshot,name,markerJson,epoch);
        var root=snapshot.GetProperty("contracts")[0];
        long document=root.GetProperty("id").GetInt64(), owner=root.GetProperty("object_id").GetInt64();
        var rows=RequirePopulatedKpPayload(snapshot,document,owner,withProcurement:!legacyArea,marked:true,legacyArea:legacyArea);
        if (entry.Rows!=rows.Positions.LongLength) throw new InvalidDataException("Изменилось число позиций корзины.");
        var digest=NativeTrashPayloadDigest(source);
        var cursor=new SqlWriteFeedCursor(marker.Epoch,marker.Version,marker.TrackingStartVersion,marker.JournalTableObjectId);
        var original=new SqlServerWorkspace.SqlEmptyKpTrashCommand.Original(cursor,document,owner,entry.Title,entry.ObjectName,digest)
        { Sections=rows.Systems.Length,Positions=rows.Positions.Length,ProcurementCount=rows.Procurement.Length,HasLegacyArea=legacyArea };
        return (new(nonce,original,marker.Operation,marker.Session),rows);
    }

    internal static RetiredTrashRows RequireProcurementKpTrashReceipt(SqlConnection conn,SqlTransaction tx,
        StageRestoreRecord record,string nonce,Guid epoch,bool forWrite,CancellationToken token,SqlWriteIntent? expected=null) =>
        RequireReviewedKpTrashReceipt(conn,tx,record,nonce,epoch,forWrite,token,legacyArea:false,expected:expected);

    internal static RetiredTrashRows RequireReviewedKpTrashReceipt(SqlConnection conn,SqlTransaction tx,
        StageRestoreRecord record,string nonce,Guid epoch,bool forWrite,CancellationToken token,bool legacyArea,SqlWriteIntent? expected=null)
    {
        var (command,rows)=DecodeReviewedKpPayload(record.Document.RootElement,record.Entry,nonce,epoch,legacyArea);
        if (expected is not null && (expected.OperationId!=command.Intent.OperationId ||
            expected.ClientSessionId!=command.Intent.ClientSessionId || expected.RequestFingerprint!=command.Intent.RequestFingerprint))
            throw new SqlWriteDependencyException("Изменилась собственная квитанция переноса КП.");
        if (legacyArea) SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireLegacyAreaPairAvailable(conn,tx,forWrite,token);
        else SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireProcurementPairAvailable(conn,tx,forWrite,token);
        if (command.DecodeTrashId(SqlWriteGeneratedIds.Read(conn,tx,command.Intent,1,token),null)!=record.Entry.Id)
            throw new SqlWriteDependencyException("Не подтверждён собственный перенос КП в корзину.");
        RequireOrdinaryRowsRetired(conn,tx,rows,forWrite,token);
        if (!legacyArea) SqlKpCopyUndoSql.RequireRetiredProcurement(conn,tx,rows.Procurement,forWrite,token);
        return rows;
    }

    // A trigger in this transaction can change a directory row or an optional
    // archive even though the pre-write capture holds the external read locks.
    // Reuse the same restore guard for the exact snapshot before COMMIT.
    internal static void RecheckEmptyKpRestoreDependencies(SqlConnection conn, SqlTransaction tx,
        Dictionary<string, object?> dump) =>
        _ = RequireNoExternalDependencies(conn, tx, JsonSerializer.SerializeToElement(dump, JsonOptions));

    // dbo.trash.data is native NVARCHAR. Use the same exact bytes as the
    // standard restoration reader; do not hash a reserialized parsed document.
    internal static string EmptyKpPayloadDigest(Dictionary<string, object?> dump) =>
        NativeTrashPayloadDigest(JsonSerializer.Serialize(dump, JsonOptions));

    internal static long KeepEmptyKpPayload(SqlConnection conn, SqlTransaction tx, long document, long owner,
        string title, string objectName, Dictionary<string, object?> dump)
    {
        RequireEmptyKpPayload(JsonSerializer.SerializeToElement(dump, JsonOptions), document, owner);
        return KeepCapturedKpPayload(conn, tx, title, objectName, dump);
    }

    internal static long KeepCapturedKpPayload(SqlConnection conn, SqlTransaction tx, string title,
        string objectName, Dictionary<string, object?> dump) => Store(conn, tx, "contract", title, objectName, dump).Id;
}
