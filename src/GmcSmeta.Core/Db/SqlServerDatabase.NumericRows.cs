using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    private static void RequireNumericRowsTable(string table,string field)
    {
        if(table is not ("#paste_changes" or "#financial_cells") || field is not ("qty" or "price" or "purchase_price" or "work_price"))
            throw new ArgumentOutOfRangeException(nameof(table));
    }

    internal static void WriteNumericRows(SqlConnection conn,SqlTransaction tx,string table,string field,int count)
    {
        RequireNumericRowsTable(table,field);
        using var update=new SqlCommand($"UPDATE p SET [{field}]=s.val, formulas=s.formulas FROM dbo.positions AS p JOIN {table} AS s ON s.id=p.id",conn,tx) {CommandTimeout=120};
        if(update.ExecuteNonQuery()!=count) throw new DBConcurrencyException("Часть позиций исчезла при записи. Вся вставка отменена.");
    }

    internal static void WriteNumericActRows(SqlConnection conn,SqlTransaction tx,string table,string field,long contract,bool nullAsZero,bool filterOwner,bool changedOnly=false)
    {
        RequireNumericRowsTable(table,field);
        if(field is not ("price" or "work_price")) return;
        var value = nullAsZero ? "ISNULL(s.val,0)" : "s.val";
        var changed = changedOnly
            ? $" AND (al.[{field}]<>{value} OR (al.[{field}] IS NULL AND {value} IS NOT NULL) OR (al.[{field}] IS NOT NULL AND {value} IS NULL))"
            : "";
        using var update=new SqlCommand($"UPDATE al SET [{field}]={value} FROM dbo.act_lines AS al JOIN {table} AS s ON s.id=al.position_id JOIN dbo.acts AS a ON a.id=al.act_id WHERE a.signed=0"+
            (filterOwner?" AND a.contract_id=@contract":"")+changed,conn,tx) {CommandTimeout=120};
        update.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;update.ExecuteNonQuery();
    }

    internal static void SyncNumericActRows(SqlConnection conn,SqlTransaction tx,string table,long contract)
    {
        RequireNumericRowsTable(table,"work_price");
        var acts=new List<long>();
        using(var read=new SqlCommand($"SELECT DISTINCT al.act_id FROM dbo.act_lines AS al JOIN {table} AS s ON s.id=al.position_id JOIN dbo.acts AS a ON a.id=al.act_id WHERE a.signed=0 AND a.contract_id=@contract",conn,tx) {CommandTimeout=120})
        {
            read.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
            using var reader=read.ExecuteReader();while(reader.Read()) acts.Add(SqlInteger.ReadInt64(reader,0));
        }
        SyncActWork(conn,tx,acts);
    }

    internal static void WriteNumericRowsAudit(SqlConnection conn,SqlTransaction tx,string table,string field,long contract,long objectId,string title,int count,bool materialMarkup=false)
    {
        RequireNumericRowsTable(table,field);
        using var log=new SqlCommand("INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) "+
            "SELECT @ts,@user,N'position',p.id,N'update',CONCAT(@title,N' / ',sy.name,N' / ',p.name,N': ',@field,N': «',s.old_value,N'» → «',s.new_value,N'» (Excel)'),@contract,@object "+
            $"FROM {table} AS s JOIN dbo.positions AS p ON p.id=s.id JOIN dbo.systems AS sy ON sy.id=p.system_id",conn,tx) {CommandTimeout=120};
        if(materialMarkup)
        {
            log.CommandText="INSERT INTO dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) "+
                $"SELECT SYSDATETIME(),@user,N'position',s.id,N'update',@details,@contract,@object FROM {table} s";
            log.Parameters.Add("@details",SqlDbType.NVarChar,-1).Value="Себестоимость: массовое изменение "+(field=="price"?"розницы":"закупа");
        }
        log.Parameters.Add("@ts",SqlDbType.DateTime2).Value=DateTime.Now;log.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        log.Parameters.Add("@title",SqlDbType.NVarChar,-1).Value=title;log.Parameters.Add("@field",SqlDbType.NVarChar,32).Value=field;
        log.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;log.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
        if(log.ExecuteNonQuery()!=count) throw new DBConcurrencyException("История массовой вставки записана не полностью.");
    }
}
