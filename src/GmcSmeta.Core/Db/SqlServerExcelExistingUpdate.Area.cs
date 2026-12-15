using System.Data;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerExcelExistingUpdate
{
    private static string ReadSpecificationAreaMode(System.Data.Common.DbDataReader reader, int ordinal)
    {
        var mode = reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        if (!Area.IsCollapseMode(mode))
            throw new InvalidOperationException("Неизвестный режим свёртки м².");
        return mode!;
    }

    private static ExcelExistingAreaProjection ReadSpecificationRows(
        SqlConnection conn, SqlTransaction tx, long contractId, string areaMode,
        CancellationToken token)
    {
        var systems = new Dictionary<long, string>();
        var nativeSections = new List<ExcelExistingSectionIdentity>();
        using (var cmd = new SqlCommand(
            @"SELECT s.name,parent.name,s.id,s.parent_id FROM dbo.systems s
              LEFT JOIN dbo.systems parent ON parent.id=s.parent_id
              WHERE s.contract_id=@contract", conn, tx))
        {
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var name = r.GetString(0);
                var parent = r.IsDBNull(1) ? null : r.GetString(1);
                var id = SqlInteger.ReadInt64(r, 2);
                var parentId = r.IsDBNull(3) ? (long?)null : SqlInteger.ReadInt64(r, 3);
                nativeSections.Add(new ExcelExistingSectionIdentity(id, parentId, name, parent));
                systems.Add(id, string.IsNullOrEmpty(parent) ? name : parent + " / " + name);
            }
        }
        // A duplicate section name is not a safe insertion target.
        var unique = systems.Values.GroupBy(x => ExcelExistingUpdatePlan.Normalize(x))
            .Where(g => g.Count() == 1).Select(g => g.First()).ToArray();

        var rows = new List<ExcelExistingDbRow>();
        using (var cmd = new SqlCommand(
            @"SELECT p.id,p.system_id,p.parent_id,ISNULL(parent_system.name,N''),
                s.name,ISNULL(parent_position.name,N''),ISNULL(p.num,N''),
                p.name,p.unit,p.qty,p.price,p.purchase_price,p.work_price,
                ISNULL(p.note,N''),ISNULL(p.formulas,N''),p.source_row,ISNULL(p.extra_json,N''),
                CASE WHEN p.out_of_kp=1 OR p.area_manual IS NOT NULL
                    OR EXISTS(SELECT 1 FROM dbo.act_lines l WHERE l.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.shipment_lines l WHERE l.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.procurement q WHERE q.position_id=p.id AND " + ProtectedProcurement + @")
                    OR EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.positions stage WHERE stage.stage_src=p.id)
                    OR p.stage_src IS NOT NULL THEN 1 ELSE 0 END,
                CASE WHEN EXISTS(
                    SELECT 1 FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id
                    WHERE l.position_id=p.id AND a.signed=1) THEN 1 ELSE 0 END,
                CASE WHEN EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)
                    THEN 1 ELSE 0 END
              FROM dbo.positions p
              JOIN dbo.systems s ON s.id=p.system_id
              LEFT JOIN dbo.systems parent_system ON parent_system.id=s.parent_id
              LEFT JOIN dbo.positions parent_position ON parent_position.id=p.parent_id
              WHERE s.contract_id=@contract
              ORDER BY s.[order],p.[order],p.id", conn, tx))
        {
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            cmd.CommandTimeout = 180;
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var src = r.IsDBNull(15) ? (int?)null : SqlInteger.ReadInt32(r, 15);
                var extra = r.GetString(16);
                var imported = src > 0;
                if (!imported && extra.Length > 0)
                {
                    try
                    {
                        using var json = JsonDocument.Parse(extra);
                        imported = json.RootElement.ValueKind == JsonValueKind.Object &&
                            json.RootElement.TryGetProperty("src", out var value) &&
                            value.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(value.GetString());
                    }
                    catch (JsonException) { /* Malformed provenance is never trusted. */ }
                }
                var systemName = r.GetString(4);
                var parentName = r.GetString(3);
                var path = parentName.Length == 0 ? systemName : parentName + " / " + systemName;
                rows.Add(new ExcelExistingDbRow(
                    SqlInteger.ReadInt64(r, 0),
                    SqlInteger.ReadInt64(r, 1),
                    r.IsDBNull(2) ? null : SqlInteger.ReadInt64(r, 2),
                    path, r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8),
                    Convert.ToDecimal(r.GetValue(9), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(r.GetValue(10), CultureInfo.InvariantCulture),
                    r.IsDBNull(11) ? null : Convert.ToDecimal(r.GetValue(11), CultureInfo.InvariantCulture),
                    r.IsDBNull(12) ? null : Convert.ToDecimal(r.GetValue(12), CultureInfo.InvariantCulture),
                    r.GetString(13), r.GetString(14), src, extra,
                    SqlFlag.Read(r, 17),
                    SqlFlag.Read(r, 18), imported) { HasChildren = SqlFlag.Read(r, 19) });
            }
        }
        return new ExcelExistingAreaProjection(areaMode, rows, systems, unique) { NativeSections = nativeSections };
    }

    private static int AreaRole(string areaMode, ExcelExistingQuantityUndoRow row) =>
        areaMode == "" ? 0 : row.ParentId is not null ? 1 :
        AreaCollapsePlan.ExistingKey(row.ExtraJson).Length > 0 ? 2 : 0;

    private static ExcelExistingQuantityUndoRow QuantityEdit(ExcelExistingDbRow old, decimal quantity) =>
        new(old.Id, old.SystemId, old.ParentId, old.Name, old.Unit, old.Quantity,
            quantity, old.Price, old.PurchasePrice, old.WorkPrice, old.Note,
            old.Formulas, old.SourceRow, old.ExtraJson);

    private static ExcelExistingQuantityUndoRow[] PrepareAreaEdits(SqlConnection conn, SqlTransaction tx,
        long contractId, string areaMode, IReadOnlyList<ExcelExistingDifference> edits, CancellationToken token,
        Action<ExcelExistingAreaProjection>? captureAdditionTargets,
        ExcelExistingAreaProjection? compatibilityProjection)
    {
        if (areaMode == "")
            return edits.Select(d => WithSourceIdentity(QuantityEdit(d.Existing!, d.Source!.Quantity), d)).ToArray();
        var projection = compatibilityProjection ?? ReadSpecificationRows(conn, tx, contractId, areaMode, token);
        captureAdditionTargets?.Invoke(projection);
        var live = projection.Rows.ToDictionary(r => r.Id);
        if (edits.Any(d => !live.TryGetValue(d.Existing!.Id, out var current) || current != d.Existing))
            throw new DBConcurrencyException("Состав или значения свёрнутого КП изменились. Повтори сравнение.");
        var selected = edits.ToDictionary(d => d.Existing!.Id);
        return projection.QuantityEdits(edits.ToDictionary(d => d.Existing!.Id, d => d.Source!.Quantity),
            allowUnchanged: true).Select(row => selected.TryGetValue(row.Id, out var edit)
                ? WithSourceIdentity(row, edit) : row).ToArray();
    }

    private static ExcelExistingQuantityUndoRow WithSourceIdentity(
        ExcelExistingQuantityUndoRow row, ExcelExistingDifference edit) =>
        row with { AppliedExtraJson = ExcelSourceIdentity.Applied(row.ExtraJson,
            edit.Source!.Name, edit.Source.Quantity) };

    private static void ValidateAreaUndo(SqlConnection conn, SqlTransaction tx, long contractId,
        string areaMode, ExcelExistingUndoSnapshot snapshot, CancellationToken token)
    {
        if (areaMode == "") return;
        var projection = ReadSpecificationRows(conn, tx, contractId, areaMode, token);
        var inverse = projection.QuantityEdits(snapshot.QuantityEdits
            .Where(r => AreaRole(areaMode, r) != 2)
            .ToDictionary(r => r.Id, r => r.BeforeQuantity), allowUnchanged: true);
        var expected = snapshot.QuantityEdits.Select(r => r with
        {
            BeforeQuantity = r.AppliedQuantity,
            AppliedQuantity = r.BeforeQuantity,
            ExtraJson = r.AppliedExtraJson ?? r.ExtraJson,
            AppliedExtraJson = null
        }).OrderBy(r => r.Id);
        if (!inverse.OrderBy(r => r.Id).SequenceEqual(expected))
            throw new DBConcurrencyException("Состав или площадь свёртки изменились. Undo отменён.");
    }
}
