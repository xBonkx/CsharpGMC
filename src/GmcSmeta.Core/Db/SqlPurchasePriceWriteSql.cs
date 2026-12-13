using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static class SqlPurchasePriceWriteSql
{
    private const string ExactBefore = """
        id=@id AND ((purchase_price=@before_price) OR (purchase_price IS NULL AND @before_price IS NULL))
        AND ((formulas COLLATE Latin1_General_100_BIN2=@before_formulas COLLATE Latin1_General_100_BIN2
              AND DATALENGTH(formulas)=DATALENGTH(@before_formulas))
             OR (formulas IS NULL AND @before_formulas IS NULL))
        """;

    internal static SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, SqlPurchasePriceOriginal original, string details)
    {
        var price = intent.Changes.Single(c => c.Target == original.Target("purchase_price"));
        var formulas = intent.Changes.Single(c => c.Target == original.Target("formulas"));
        var changed = !price.Expected.Equals(price.Desired) || !formulas.Expected.Equals(formulas.Desired);
        using var cmd = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.PositionId;
        cmd.Parameters.Add("@before_price", SqlDbType.Float).Value = price.Expected.Value ?? DBNull.Value;
        cmd.Parameters.Add("@before_formulas", SqlDbType.NVarChar, -1).Value = formulas.Expected.Value ?? DBNull.Value;
        cmd.CommandText = "SET NOCOUNT ON; DECLARE @actual TABLE(bp float,ap float,bf nvarchar(max),af nvarchar(max)); ";
        if (changed)
        {
            cmd.Parameters.Add("@after_price", SqlDbType.Float).Value = price.Desired.Value ?? DBNull.Value;
            cmd.Parameters.Add("@after_formulas", SqlDbType.NVarChar, -1).Value = formulas.Desired.Value ?? DBNull.Value;
            cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.ContractId;
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
            cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
            cmd.CommandText += "UPDATE dbo.positions SET purchase_price=@after_price,formulas=@after_formulas " +
                "OUTPUT deleted.purchase_price,inserted.purchase_price,deleted.formulas,inserted.formulas INTO @actual WHERE " +
                ExactBefore + "; IF @@ROWCOUNT<>1 THROW 51007,'Guarded purchase price changed',1; " +
                "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                "VALUES(@ts,@user,N'position',@id,N'update',@details,@contract,@object); " +
                "IF @@ROWCOUNT<>1 THROW 51007,'Guarded purchase audit incomplete',1; ";
        }
        else
            cmd.CommandText += "INSERT @actual SELECT purchase_price,purchase_price,formulas,formulas FROM dbo.positions WHERE " +
                ExactBefore + "; IF @@ROWCOUNT<>1 THROW 51007,'Guarded purchase price changed',1; ";
        cmd.CommandText += "SELECT bp,ap,bf,af FROM @actual;";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException("Missing actual purchase price evidence.");
        SqlWriteValue Value(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal));
        var receipt = new SqlWriteReceipt(intent,
            [new(price.Target, Value(0), Value(1)), new(formulas.Target, Value(2), Value(3))]);
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Unexpected purchase price evidence.");
        return receipt;
    }
}
