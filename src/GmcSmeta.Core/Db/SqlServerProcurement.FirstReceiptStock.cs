using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    internal const string FirstReceiptShipmentIndexSql = LeadingPositionIndexPrefix +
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
        if (!MatchesFirstReceiptStock(conn, tx, position, expected, lockRows: true))
            throw new SqlWriteDependencyException("Изменились движения или ведомости позиции. Приход или отмена не проведены.");
    }

    private static string? ReadFirstReceiptIndex(SqlConnection conn, SqlTransaction tx, string sql)
    {
        using var lookup = new SqlCommand(sql, conn, tx);
        return lookup.ExecuteScalar() is string { Length: > 0 and <= 128 } name ? name : null;
    }

    private static bool MatchesFirstReceiptStock(SqlConnection conn, SqlTransaction tx, long position,
        IndependentMovementLedgerRow? expected, bool lockRows) =>
        MatchesFirstReceiptLedger(ReadReceiptStock(conn,tx,position,lockRows,firstReceipt:true),expected);

    // Keep the exact same shipment exclusion and native index selection for both
    // cases. Only the explicit third-arrival or independent-return proof may request a bounded triple.
    private static IReadOnlyList<IndependentMovementLedgerRow>? ReadReceiptStock(
        SqlConnection conn,SqlTransaction tx,long position,bool lockRows,bool firstReceipt,bool thirdReceipt=false)
    {
        if(firstReceipt && thirdReceipt)throw new ArgumentException("Conflicting receipt bounds.");
        var shipmentIndex = ReadFirstReceiptIndex(conn,tx,FirstReceiptShipmentIndexSql);
        var movementIndex = ReadFirstReceiptIndex(conn,tx,IndependentMovementIndexSql);
        if (shipmentIndex is null || movementIndex is null)
            throw new SqlWriteDependencyException("Нет адресного индекса движений или ведомостей по позиции.");
        using var identifiers = new SqlCommandBuilder();
        using (var shipment = new SqlCommand($"""
            SELECT TOP (1) 1 FROM dbo.shipment_lines WITH
                ({(lockRows ? "HOLDLOCK," : "")}FORCESEEK ({identifiers.QuoteIdentifier(shipmentIndex)} (position_id)))
            WHERE position_id=@position;
            """, conn, tx))
        {
            shipment.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
            if (shipment.ExecuteScalar() is not null) return null;
        }
        return ReadIndependentMovementLedger(conn, tx, position, movementIndex,
            firstReceipt: firstReceipt, lockRows: lockRows, receiptRows: firstReceipt ? 1 : thirdReceipt ? 3 : 2);
    }

    internal static bool MatchesFirstReceiptLedger(IReadOnlyList<IndependentMovementLedgerRow>? current,
        IndependentMovementLedgerRow? expected) => expected is null ? current is { Count: 0 } :
        expected is { Id: > 0, Kind: "in", Shipment: null, QuantityBits: long bits } &&
        BitConverter.Int64BitsToDouble(bits) is > 0 and < double.PositiveInfinity &&
        current is [{ } single] && single == expected.Value;
}
