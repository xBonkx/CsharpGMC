using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One native bulk-markup operand set, captured with the displayed snapshot.</summary>
internal sealed record SqlMaterialMarkupOriginal(SqlPurchasePriceOriginal Sale,
    SqlPurchasePriceOriginal Plan, long? ProcurementId, SqlWriteValue Fact)
{
    internal long PositionId => Sale.PositionId;
    internal SqlPurchasePriceOriginal Target(bool priceFromCost) => priceFromCost ? Sale : Plan;

    internal static long[] ReadRootMembership(SqlConnection connection, SqlTransaction transaction, long contractId)
        => ReadRootMembership(connection, transaction, contractId, out _);

    internal static long[] ReadRootMembership(SqlConnection connection, SqlTransaction transaction, long contractId,
        out string selectionDigest)
    {
        using var command = new SqlCommand("""
            SELECT TOP(10002) p.id,p.system_id,p.name,p.unit FROM dbo.positions p
            JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@contract AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0
            ORDER BY p.id
            """, connection, transaction);
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var reader = command.ExecuteReader();
        var ids = new List<long>();
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true);
        while (reader.Read())
        {
            var id = SqlInteger.ReadInt64(reader, 0);
            ids.Add(id);
            writer.Write(id); writer.Write(SqlInteger.ReadInt64(reader, 1));
            for (var ordinal = 2; ordinal <= 3; ordinal++)
            {
                writer.Write(!reader.IsDBNull(ordinal));
                if (!reader.IsDBNull(ordinal)) writer.Write(reader.GetString(ordinal));
            }
            if (buffer.Length > SqlWriteBinaryCodec.MaxPayloadBytes)
                throw new SqlWriteDependencyException("Material selection coordinate budget exceeded.");
        }
        if (ids.Count > SqlPurchasePriceKeyCommand.MaxOwnedPositions) throw new SqlWriteDependencyException("Material membership exceeds the atomic budget.");
        writer.Flush();
        selectionDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buffer.ToArray()));
        return ids.ToArray();
    }

    private const string MaterialOperandsCommand = """
            SELECT pm.epoch,p.system_id,c.object_id,p.name,p.unit,p.catalog_item_id,p.price,
                   c.name,sy.name,c.form,p.purchase_price,p.formulas,pr.id,pr.cost_price,p.id
            FROM @targets.nodes('/targets/t') x(t)
            JOIN dbo.positions p ON p.id=x.t.value('@id','bigint')
            JOIN dbo.systems sy ON sy.id=p.system_id
            JOIN dbo.contracts c ON c.id=sy.contract_id
            JOIN dbo.objects o ON o.id=c.object_id
            CROSS JOIN dbo.gmc_write_protocol pm
            LEFT JOIN dbo.procurement pr WITH (HOLDLOCK) ON pr.position_id=p.id
            WHERE c.id=@contract AND pm.id=1 AND pm.protocol_version=2
              AND EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32')
              AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 AND o.archived=0
              AND NOT EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)
            ORDER BY x.t.value('@n','int')
            """;

    internal static string MaterialOperandSql(bool snapshotRead) => snapshotRead
        ? MaterialOperandsCommand.Replace("LEFT JOIN dbo.procurement pr WITH (HOLDLOCK)",
            "LEFT JOIN dbo.procurement pr", StringComparison.Ordinal)
        : MaterialOperandsCommand;

    internal static IReadOnlyList<SqlMaterialMarkupOriginal> ReadCurrent(SqlConnection connection,
        SqlTransaction transaction, long contractId, IReadOnlyList<long> ids, bool snapshotRead = false)
    {
        if (snapshotRead && (!ReferenceEquals(transaction.Connection, connection) || transaction.IsolationLevel != IsolationLevel.Snapshot))
            throw new InvalidOperationException("Снимок исходных закупок требует активный SNAPSHOT.");
        if (contractId <= 0 || ids.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count)
            throw new ArgumentException("Exact bounded material selection required.");
        var xml = new XElement("targets", ids.Select((id, ordinal) =>
            new XElement("t", new XAttribute("id", id), new XAttribute("n", ordinal)))).ToString(SaveOptions.DisableFormatting);
        using var command = new SqlCommand(MaterialOperandSql(snapshotRead), connection, transaction);
        command.Parameters.Add("@targets", SqlDbType.Xml).Value = xml;
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        var result = new List<SqlMaterialMarkupOriginal>(ids.Count);
        long bytes = 0;
        var textBudget = new SqlFeedProjectionBudget();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (result.Count >= ids.Count) throw new SqlWriteDependencyException("Duplicate material procurement membership.");
            if (SqlInteger.ReadInt64(reader, 14) != ids[result.Count])
                throw new SqlWriteDependencyException("Material selection changed order or membership.");
            textBudget.ChargeIdentity(reader);
            var formulaLength = reader.IsDBNull(11) ? 0 : reader.GetChars(11, 0, null, 0, 0);
            if (formulaLength > SqlWriteBinaryCodec.MaxTextLength || formulaLength * 2 > SqlWriteBinaryCodec.MaxPayloadBytes - bytes)
                throw new SqlWriteDependencyException("Material formula budget exceeded.");
            bytes += formulaLength * 2;
            textBudget.Charge(formulaLength);
            var identity = new SqlNoteWriteBaseline(reader, contractId, ids[result.Count], schema32Fixture: true);
            var formulas = SqlWriteValue.From(reader.IsDBNull(11) ? null : reader.GetString(11));
            SqlWriteValue Number(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal));
            result.Add(new(new(identity, Number(6), formulas, SqlPositionNumericField.SalePrice),
                new(identity, Number(10), formulas, SqlPositionNumericField.PurchasePrice),
                reader.IsDBNull(12) ? null : SqlInteger.ReadInt64(reader, 12), Number(13)));
        }
        if (result.Count != ids.Count) throw new SqlWriteDependencyException("Material selection changed ownership or membership.");
        return result;
    }

    internal static decimal? Decimal(SqlWriteValue value) => value.Value switch
    {
        null => null,
        double number when double.IsFinite(number) => Convert.ToDecimal(number, CultureInfo.InvariantCulture),
        _ => throw new SqlWriteDependencyException("Finite native material price required.")
    };
}
