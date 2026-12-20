using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    private const string FirstReceiptShipmentIndexSql = LeadingPositionIndexPrefix +
        "OBJECT_ID(N'dbo.shipment_lines',N'U')" + LeadingPositionIndexSuffix;

    // Inside the caller's S-01 writer transaction only. Caller first proves the
    // displayed physical owner, holds its scopes/row lock and separately proves
    // the native movement and audit images (or their intended deletion).
    // No draft or fixed shipment line, even if not yet backed by a movement.
    internal static void RequireFirstReceiptStock(SqlConnection conn, SqlTransaction tx, long position,
        IndependentMovementLedgerRow? expected)
    {
        if (tx.Connection != conn || tx.IsolationLevel != IsolationLevel.ReadCommitted || position <= 0)
            throw new SqlWriteDependencyException("Требуется исходная позиция и штатная транзакция прихода.");
        string Index(string sql)
        {
            using var lookup = new SqlCommand(sql, conn, tx);
            return lookup.ExecuteScalar() is string { Length: > 0 and <= 128 } name ? name
                : throw new SqlWriteDependencyException("Нет адресного индекса движений или ведомостей по позиции.");
        }
        var shipmentIndex = Index(FirstReceiptShipmentIndexSql);
        var movementIndex = Index(IndependentMovementIndexSql);
        using var identifiers = new SqlCommandBuilder();
        using (var shipment = new SqlCommand($"""
            SELECT TOP (1) 1 FROM dbo.shipment_lines WITH
                (HOLDLOCK,FORCESEEK ({identifiers.QuoteIdentifier(shipmentIndex)} (position_id)))
            WHERE position_id=@position;
            """, conn, tx))
        {
            shipment.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
            if (shipment.ExecuteScalar() is not null)
                throw new SqlWriteDependencyException("Позиция уже в ведомости. Приход или отмена не проведены.");
        }
        if (!MatchesFirstReceiptLedger(ReadIndependentMovementLedger(conn, tx, position, movementIndex, firstReceipt: true), expected))
            throw new SqlWriteDependencyException("Движения позиции изменились. Приход или отмена не проведены.");
    }

    internal static bool MatchesFirstReceiptLedger(IReadOnlyList<IndependentMovementLedgerRow>? current,
        IndependentMovementLedgerRow? expected) => expected is null ? current is { Count: 0 } :
        expected is { Id: > 0, Kind: "in", Shipment: null, QuantityBits: long bits } &&
        BitConverter.Int64BitsToDouble(bits) is > 0 and < double.PositiveInfinity &&
        current is [{ } single] && single == expected.Value;
}
