using System.Data;
using System.Globalization;
using System.Numerics;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>Legacy whole-estimate price discount ("На расценки"): shared DML core
/// and exact SQL FLOAT ROUND prediction for the scoped financial graph.</summary>
internal static class SqlEstimatePriceDiscount
{
    // SQL Server ROUND(float, digits): exact binary value rounded half away
    // from zero to decimal digits, then the nearest IEEE double. .NET
    // Math.Round(double, digits) rounds the shortest decimal text instead.
    internal static double RoundSqlFloat(double value, int digits)
    {
        if (!double.IsFinite(value)) throw new SqlWriteDependencyException("Скидка выходит за допустимый предел цены.");
        if (digits < 0) throw new ArgumentOutOfRangeException(nameof(digits));
        if (value == 0d) return 0d;
        var bits = BitConverter.DoubleToInt64Bits(value);
        var negative = bits < 0;
        var exponent = (int)((bits >> 52) & 0x7FF);
        var fraction = bits & 0xFFFFFFFFFFFFFL;
        long mantissa;
        int shift;
        if (exponent == 0) { mantissa = fraction; shift = -1074; }
        else { mantissa = fraction | (1L << 52); shift = exponent - 1023 - 52; }
        if (mantissa == 0) return 0d;
        var numerator = new BigInteger(mantissa);
        if (digits > 0) numerator *= BigInteger.Pow(10, digits);
        BigInteger rounded;
        if (shift >= 0)
        {
            rounded = numerator << shift;
        }
        else
        {
            var denominator = BigInteger.One << -shift;
            rounded = BigInteger.DivRem(numerator, denominator, out var remainder);
            if ((remainder << 1) >= denominator) rounded += 1;
        }
        if (rounded.IsZero) return 0d;
        var text = rounded.ToString(CultureInfo.InvariantCulture);
        if (digits > 0)
            text = text.Length <= digits
                ? "0." + new string('0', digits - text.Length) + text
                : text[..^digits] + "." + text[^digits..];
        if (negative) text = "-" + text;
        return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    internal static double Scale(double value, double factor, int digits)
    {
        if (!double.IsFinite(value) || !double.IsFinite(factor))
            throw new SqlWriteDependencyException("Скидка выходит за допустимый предел цены.");
        var product = value * factor;
        if (!double.IsFinite(product))
            throw new SqlWriteDependencyException("Скидка выходит за допустимый предел цены.");
        return RoundSqlFloat(product, digits);
    }

    // Same DML/audit as legacy SqlServerEditorOps.ApplyDiscount, inside the
    // caller's scoped transaction. No meta.rev, COMMIT or pilot guard here.
    internal static int ApplyCore(SqlConnection conn, SqlTransaction tx, long contractId, long objectId,
        string title, string smrMode, decimal percent, bool smr, bool wholeRubles)
    {
        var k = (double)(1m - percent / 100m);
        var digits = wholeRubles ? 0 : 2;
        var changed = 0;
        using (var update = new SqlCommand(
            "UPDATE p SET p.price = CAST(ROUND(p.price * @k, @digits) AS FLOAT) " +
            "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0 " +
            "AND ISNULL(p.price,0) <> 0", conn, tx))
        {
            update.Parameters.AddWithValue("@k", k);
            update.Parameters.AddWithValue("@digits", digits);
            update.Parameters.AddWithValue("@cid", contractId);
            changed += update.ExecuteNonQuery();
        }
        SqlServerEditorOps.ClearFormula(conn, tx, contractId, "price");

        if (smr && smrMode == "pos")
            using (var update = new SqlCommand(
                "UPDATE p SET p.work_price = CAST(ROUND(p.work_price * @k, @digits) AS FLOAT) " +
                "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
                "WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0 " +
                "AND ISNULL(p.work_price,0) <> 0", conn, tx))
            {
                update.Parameters.AddWithValue("@k", k);
                update.Parameters.AddWithValue("@digits", digits);
                update.Parameters.AddWithValue("@cid", contractId);
                update.ExecuteNonQuery();
                SqlServerEditorOps.ClearFormula(conn, tx, contractId, "work_price");
            }

        if (smr && smrMode == "systems")
            using (var update = new SqlCommand(
                "UPDATE sy SET sy.smr_amount = CAST(ROUND(sy.smr_amount * @k, @digits) AS FLOAT) " +
                "FROM dbo.systems sy WHERE sy.contract_id=@cid AND ISNULL(sy.smr_amount,0) <> 0", conn, tx))
            {
                update.Parameters.AddWithValue("@k", k);
                update.Parameters.AddWithValue("@digits", digits);
                update.Parameters.AddWithValue("@cid", contractId);
                update.ExecuteNonQuery();
            }
        else if (smr && smrMode != "percent")
            using (var update = new SqlCommand(
                "UPDATE dbo.contracts SET smr_amount = CAST(ROUND(smr_amount * @k, 2) AS FLOAT) " +
                "WHERE id=@id AND ISNULL(smr_amount,0) <> 0", conn, tx))
            {
                update.Parameters.AddWithValue("@k", k);
                update.Parameters.AddWithValue("@id", contractId);
                update.ExecuteNonQuery();
            }

        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'contract',@id,N'discount',@details,@contract,@object)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", contractId);
            log.Parameters.AddWithValue("@details",
                $"{title}: скидка {percent.ToString("0.##", CultureInfo.InvariantCulture)}% ({changed} строк)");
            log.Parameters.AddWithValue("@contract", contractId);
            log.Parameters.AddWithValue("@object", objectId);
            log.ExecuteNonQuery();
        }
        return changed;
    }
}
