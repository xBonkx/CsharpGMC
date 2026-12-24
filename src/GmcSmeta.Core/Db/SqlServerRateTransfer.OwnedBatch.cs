using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerRateTransfer
{
    internal sealed partial class OwnedCommand
    {
        private void UpdateRateBatch(SqlConnection conn, SqlTransaction tx,OwnedOriginal current,
            IReadOnlyList<KeyValuePair<long,Dictionary<string,SqlWriteChange>>> changed)
        {
            // Different work selections may change only one of the two prices.
            // Keep the UPDATE column mask exact; a trigger must not see an
            // untouched price as written, and both prices on one row move together.
            using var rows = new DataTable();
            rows.Columns.Add("id", typeof(long));
            rows.Columns.Add("mask", typeof(byte));
            rows.Columns.Add("price", typeof(double));
            rows.Columns.Add("work_cost", typeof(double));
            rows.Columns.Add("work_sell", typeof(double));
            rows.Columns.Add("purchase_price", typeof(double));
            rows.Columns.Add("formulas",typeof(string));
            var counts = new int[25];
            foreach (var (position, changes) in changed)
            {
                var price = changes.GetValueOrDefault("price");
                var cost = changes.GetValueOrDefault("work_cost");
                var sell = changes.GetValueOrDefault("work_sell");
                var purchase = changes.GetValueOrDefault("purchase_price");
                var formula=FormulaChange(changes);
                var mask = (formula is null ? 0 : 16) | (cost is null ? 0 : 1) | (sell is null ? 0 : 2) | (price is null ? 0 : 4) |
                    (purchase is null ? 0 : 8);
                counts[mask]++;
                rows.Rows.Add(position, (byte)mask, price?.Desired.Value ?? DBNull.Value,
                    cost?.Desired.Value ?? DBNull.Value, sell?.Desired.Value ?? DBNull.Value,
                    purchase?.Desired.Value ?? DBNull.Value,
                    formula is null ? DBNull.Value : NextFormulas(current.Rows[position],formula).Value ?? DBNull.Value);
            }
            using (var stage = new SqlCommand("""
                CREATE TABLE #gmc_owned_rate_batch(id bigint PRIMARY KEY,mask tinyint NOT NULL,
                    price float NULL,work_cost float NULL,work_sell float NULL,purchase_price float NULL,formulas nvarchar(max) NULL);
                """, conn, tx))
                stage.ExecuteNonQuery();
            using (var copy = new SqlBulkCopy(conn, SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.CheckConstraints, tx)
                { DestinationTableName = "#gmc_owned_rate_batch" })
            {
                foreach (DataColumn column in rows.Columns) copy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                copy.WriteToServer(rows);
            }

            // Fixed set-based UPDATE shapes in one command and
            // one executor transaction. No branch can commit a partial set.
            using var write = new SqlCommand("""
                IF @cost>0 BEGIN
                    UPDATE p WITH (ROWLOCK) SET work_cost=v.work_cost FROM dbo.positions p
                    JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                    JOIN #gmc_owned_rate_batch v ON v.id=p.id AND v.mask=1 WHERE sy.contract_id=@contract;
                    IF @@ROWCOUNT<>@cost THROW 51007,N'Неполный набор себестоимости СМР',1;
                END;
                IF @sell>0 BEGIN
                    UPDATE p WITH (ROWLOCK) SET work_sell=v.work_sell FROM dbo.positions p
                    JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                    JOIN #gmc_owned_rate_batch v ON v.id=p.id AND v.mask=2 WHERE sy.contract_id=@contract;
                    IF @@ROWCOUNT<>@sell THROW 51007,N'Неполный набор цен СМР',1;
                END;
                IF @both>0 BEGIN
                    UPDATE p WITH (ROWLOCK) SET work_cost=v.work_cost,work_sell=v.work_sell FROM dbo.positions p
                    JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                    JOIN #gmc_owned_rate_batch v ON v.id=p.id AND v.mask=3 WHERE sy.contract_id=@contract;
                    IF @@ROWCOUNT<>@both THROW 51007,N'Неполный набор расценок СМР',1;
                END;
                IF @price>0 BEGIN
                    UPDATE p WITH (ROWLOCK) SET price=v.price FROM dbo.positions p
                    JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                    JOIN #gmc_owned_rate_batch v ON v.id=p.id AND v.mask=4 WHERE sy.contract_id=@contract;
                    IF @@ROWCOUNT<>@price THROW 51007,N'Неполный набор клиентских цен',1;
                END;
                IF @purchase>0 BEGIN
                    UPDATE p WITH (ROWLOCK) SET purchase_price=v.purchase_price FROM dbo.positions p
                    JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                    JOIN #gmc_owned_rate_batch v ON v.id=p.id AND v.mask=8 WHERE sy.contract_id=@contract;
                    IF @@ROWCOUNT<>@purchase THROW 51007,N'Неполный набор закупочных цен',1;
                END;
                IF @priceFormula>0 BEGIN
                    UPDATE p WITH (ROWLOCK) SET price=v.price,formulas=v.formulas FROM dbo.positions p
                    JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                    JOIN #gmc_owned_rate_batch v ON v.id=p.id AND v.mask=20 WHERE sy.contract_id=@contract;
                    IF @@ROWCOUNT<>@priceFormula THROW 51007,N'Неполный набор клиентских цен и формул',1;
                END;
                IF @purchaseFormula>0 BEGIN
                    UPDATE p WITH (ROWLOCK) SET purchase_price=v.purchase_price,formulas=v.formulas FROM dbo.positions p
                    JOIN dbo.systems sy WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ON sy.id=p.system_id
                    JOIN #gmc_owned_rate_batch v ON v.id=p.id AND v.mask=24 WHERE sy.contract_id=@contract;
                    IF @@ROWCOUNT<>@purchaseFormula THROW 51007,N'Неполный набор закупочных цен и формул',1;
                END;
                """, conn, tx);
            write.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Data.Target.Id;
            write.Parameters.Add("@cost", SqlDbType.Int).Value = counts[1];
            write.Parameters.Add("@sell", SqlDbType.Int).Value = counts[2];
            write.Parameters.Add("@both", SqlDbType.Int).Value = counts[3];
            write.Parameters.Add("@price", SqlDbType.Int).Value = counts[4];
            write.Parameters.Add("@purchase", SqlDbType.Int).Value = counts[8];
            write.Parameters.Add("@priceFormula",SqlDbType.Int).Value=counts[20];
            write.Parameters.Add("@purchaseFormula",SqlDbType.Int).Value=counts[24];
            write.ExecuteNonQuery();
        }
    }
}
