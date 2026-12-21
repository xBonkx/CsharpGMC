using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    // Same prepared numeric row DML as numeric paste, in the scoped caller's
    // transaction. No per-position provider command and no revision/COMMIT.
    internal static void ApplyFinancialCellsCore(SqlConnection conn,SqlTransaction tx,long contract,long objectId,string field,
        IReadOnlyList<SqlWriteChange> direct,SqlLinkedFinancialGraph.Snapshot before,SqlLinkedFinancialGraph.Snapshot after,bool nullActPriceIsZero=true,bool materialMarkup=false,bool summaryMainSaleClear=false)
    {
        if(field is not ("price" or "purchase_price" or "work_price")) throw new ArgumentOutOfRangeException(nameof(field));
        using var rows=new DataTable();
        rows.Columns.Add("id",typeof(long));rows.Columns.Add("val",typeof(double));rows.Columns.Add("formulas",typeof(string));
        rows.Columns.Add("old_value",typeof(string));rows.Columns.Add("new_value",typeof(string));
        foreach(var c in direct.Where(c=>c.Target.Field==field))
        {
            var raw=after.Cells[new(SqlWriteEntity.Position,c.Target.Id,"formulas")];
            rows.Rows.Add(c.Target.Id,c.Desired.Value??DBNull.Value,raw.Value??DBNull.Value,
                c.Expected.Value is null?"":Convert.ToDecimal(c.Expected.Value,CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                c.Desired.Value is null?"":Convert.ToDecimal(c.Desired.Value,CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
        }
        if(rows.Rows.Count==0) return;
        using(var create=new SqlCommand("CREATE TABLE #financial_cells(id bigint PRIMARY KEY,val float NULL,formulas nvarchar(max) NULL,old_value nvarchar(64),new_value nvarchar(64))",conn,tx)) create.ExecuteNonQuery();
        try
        {
            using(var bulk=new SqlBulkCopy(conn,SqlBulkCopyOptions.KeepNulls|SqlBulkCopyOptions.CheckConstraints,tx)
                {DestinationTableName="#financial_cells",BatchSize=1000,BulkCopyTimeout=120})
            {
                foreach(DataColumn column in rows.Columns) bulk.ColumnMappings.Add(column.ColumnName,column.ColumnName);
                bulk.WriteToServer(rows);
            }
            WriteNumericRows(conn,tx,"#financial_cells",field,rows.Rows.Count);
            WriteNumericActRows(conn,tx,"#financial_cells",field,contract,nullActPriceIsZero,
                filterOwner:materialMarkup || summaryMainSaleClear, changedOnly:summaryMainSaleClear);
            if(field=="work_price") SyncNumericActRows(conn,tx,"#financial_cells",contract);
            var title=before.Cells.TryGetValue(new(SqlWriteEntity.Contract,contract,"name"),out var name)?name.Value as string??"":"";
            WriteNumericRowsAudit(conn,tx,"#financial_cells",field,contract,objectId,title,rows.Rows.Count,materialMarkup);

        }
        finally {using var drop=new SqlCommand("DROP TABLE #financial_cells",conn,tx);drop.ExecuteNonQuery();}
    }

    internal static void WriteFinancialRestoreAudit(SqlConnection conn,SqlTransaction tx,long contract,long objectId,IReadOnlyList<SqlWriteChange> changes)
    {
        foreach(var chunk in changes.Chunk(500))
        {
            using var log=new SqlCommand {Connection=conn,Transaction=tx};
            log.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;log.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
            log.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
            var values=new string[chunk.Length];
            for(var i=0;i<chunk.Length;i++)
            {
                var c=chunk[i];values[i]=$"(@entity{i},@id{i},@details{i})";
                log.Parameters.Add("@entity"+i,SqlDbType.NVarChar,40).Value=c.Target.Entity.ToString().ToLowerInvariant();
                log.Parameters.Add("@id"+i,SqlDbType.BigInt).Value=c.Target.Id;
                log.Parameters.Add("@details"+i,SqlDbType.NVarChar,-1).Value=$"Собственная отмена: {c.Target.Field}: «{Convert.ToString(c.Expected.Value,CultureInfo.InvariantCulture)}» → «{Convert.ToString(c.Desired.Value,CultureInfo.InvariantCulture)}»";
            }
            log.CommandText="INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) SELECT SYSDATETIME(),@user,v.entity,v.id,N'update',v.details,@contract,@object FROM (VALUES "+string.Join(",",values)+") v(entity,id,details)";
            log.ExecuteNonQuery();
        }
    }
}
