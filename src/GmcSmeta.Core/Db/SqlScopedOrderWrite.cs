using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One set-based CAS, audit and native receipt for the two reviewed
/// order-only adapters. Call only after full membership proof and scope locks.
/// Table and membership predicates are fixed in code, never supplied by input.</summary>
internal static class SqlScopedOrderWrite
{
    internal static SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,
        SqlWriteEntity entity,long membershipId,long contractId,long objectId)
    {
        if(intent.Changes.Any(c=>c.Target.Entity!=entity || c.Target.Field!="order" ||
            c.Expected.Value is not int || c.Desired.Value is not int))
            throw new ArgumentException("Exact native order targets required.");
        var updateSql=entity switch
        {
            SqlWriteEntity.System => " UPDATE sy SET [order]=v.next_order OUTPUT inserted.id,deleted.[order],inserted.[order] INTO @actual FROM dbo.systems sy JOIN @v v ON sy.id=v.id WHERE sy.contract_id=@membership AND sy.[order]=v.old_order; ",
            SqlWriteEntity.Position => " UPDATE p SET [order]=v.next_order OUTPUT inserted.id,deleted.[order],inserted.[order] INTO @actual FROM dbo.positions p JOIN @v v ON p.id=v.id JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.system_id=@membership AND sy.contract_id=@contract AND p.[order]=v.old_order; ",
            _=>throw new ArgumentOutOfRangeException(nameof(entity))
        };
        var changed=intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)).ToArray();
        if(changed.Length==0) return new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Expected)));
        using var cmd=new SqlCommand { Connection=conn,Transaction=tx };
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@membership",SqlDbType.BigInt).Value=membershipId;
        cmd.Parameters.Add("@entity",SqlDbType.NVarChar,32).Value=entity==SqlWriteEntity.System ? "system" : "position";
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
        cmd.Parameters.Add("@time",SqlDbType.DateTime2).Value=DateTime.Now;
        cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        cmd.Parameters.Add("@op",SqlDbType.NVarChar,32).Value=intent.OperationId.ToString("N");
        var values=new string[changed.Length];
        for(var i=0;i<changed.Length;i++)
        {
            var c=changed[i];
            values[i]=$"(@id{i},@old{i},@next{i})";
            cmd.Parameters.Add($"@id{i}",SqlDbType.BigInt).Value=c.Target.Id;
            cmd.Parameters.Add($"@old{i}",SqlDbType.Int).Value=Convert.ToInt32(c.Expected.Value);
            cmd.Parameters.Add($"@next{i}",SqlDbType.Int).Value=Convert.ToInt32(c.Desired.Value);
        }
        cmd.CommandText="SET NOCOUNT ON; DECLARE @v TABLE(id bigint PRIMARY KEY,old_order int,next_order int); INSERT @v VALUES " +
            string.Join(",",values) + ";" + """
            DECLARE @actual TABLE(id bigint PRIMARY KEY,before_order int,after_order int);
            """ + updateSql + """
            IF @@ROWCOUNT<>(SELECT COUNT(*) FROM @v) THROW 51007,'Scoped order CAS incomplete',1;
            
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
            SELECT @time,@user,@entity,id,N'reorder',CONCAT(before_order,N' -> ',after_order,N'; op=',@op),@contract,@object FROM @actual;
            IF @@ROWCOUNT<>(SELECT COUNT(*) FROM @v) THROW 51007,'Section order audit incomplete',1;
            SELECT id,before_order,after_order FROM @actual ORDER BY id;
            """;
        var actual=new List<SqlWriteAppliedChange>(intent.Changes.Count);
        using(var reader=cmd.ExecuteReader())
        {
            while(reader.Read())
                actual.Add(new(new(entity,SqlInteger.ReadInt64(reader,0),"order"),
                    SqlWriteValue.From(SqlInteger.ReadInt32(reader,1)),SqlWriteValue.From(SqlInteger.ReadInt32(reader,2))));
            if(reader.NextResult() || actual.Count!=changed.Length) throw new InvalidDataException("Incomplete section reorder receipt.");
        }
        actual.AddRange(intent.Changes.Where(c=>c.Expected.Equals(c.Desired)).Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Expected)));
        return new(intent,actual);
    }
}
