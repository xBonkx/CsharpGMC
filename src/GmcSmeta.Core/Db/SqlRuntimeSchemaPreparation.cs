using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Finite, lossless storage preparation for the existing Python-exported schema32.
/// Does not relax runtime/fixture admission. The actual final schema is checked unchanged.</summary>
internal static class SqlRuntimeSchemaPreparation
{
    internal static readonly IReadOnlyDictionary<string, string> CanonicalStorage = new Dictionary<string, string>
    {
        ["[dbo].[systems].[order]"]="int", ["[dbo].[positions].[order]"]="int",
        ["[dbo].[contracts].[locked_at]"]="datetime2(7)", ["[dbo].[attachments].[added_at]"]="datetime2(7)",
        ["[dbo].[trash].[deleted_at]"]="datetime2(7)", ["[dbo].[change_log].[ts]"]="datetime2(7)",
        ["[dbo].[procurement].[updated_at]"]="datetime2(7)"
    };

    // Prospective schema ONLY for validating the complete plan before backup/DDL.
    // Admission always re-reads the real catalog after Apply in the caller transaction.
    internal static SqlWriteSchemaReview.Report PlannedShape(SqlWriteSchemaReview.Report report)
    {
        var columns = report.Columns.Select(c =>
        {
            if (!CanonicalStorage.TryGetValue($"[dbo].[{c.Table}].[{c.Name}]", out var type)) return c;
            if (type == "int" && c is { Type:"bigint", Length:8, Precision:19, Scale:0, Nullable:false, Computed:false, Identity:false })
                return c with { Type="int",Length=4,Precision=10 };
            if (type == "datetime2(7)" && c is { Type:"datetime2",Length:8,Precision:26,Scale:6,Computed:false,Identity:false })
                return c with { Precision=27,Scale=7 };
            return c; // Unknown shapes remain blockers in the existing structural validator.
        }).ToArray();
        var planned = report with { Columns=columns };
        SqlWriteSchemaReview.RequireRuntimeInstallShape(planned, runtimeOptionsReady:false);
        return planned;
    }

    internal static void Apply(SqlConnection conn, SqlTransaction tx, SqlWriteSchemaReview.Report actual)
    {
        var planned = PlannedShape(actual);
        foreach (var column in planned.Columns.Where(c => !actual.Columns.Contains(c)))
        {
            string? defaultName=null,definition=null;
            using(var lookup=new SqlCommand("""
                SELECT d.name,d.definition FROM sys.default_constraints d JOIN sys.columns c
                  ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
                WHERE d.parent_object_id=OBJECT_ID(@table,N'U') AND c.name=@column;
                """,conn,tx))
            {
                lookup.Parameters.Add("@table",SqlDbType.NVarChar,128).Value="dbo."+column.Table;
                lookup.Parameters.Add("@column",SqlDbType.NVarChar,128).Value=column.Name;
                using var reader=lookup.ExecuteReader();
                if(reader.Read()){defaultName=reader.GetString(0);definition=reader.GetString(1);}
                if(reader.Read())throw new InvalidOperationException("Ambiguous default constraint.");
            }
            using var command = new SqlCommand(AlterSql(column,defaultName,definition),conn,tx) { CommandTimeout=30 };
            command.ExecuteNonQuery();
        }
    }

    internal static string AlterSql(SqlWriteSchemaReview.Column column,string? defaultName,string? definition)
    {
        if((defaultName is null)!=(definition is null)||definition is {Length:0})
            throw new InvalidOperationException("Exact original default definition required.");
        static string Id(string name)=>"["+name.Replace("]","]]")+ "]";
        var type=CanonicalStorage[$"[dbo].[{column.Table}].[{column.Name}]"];
        var table="dbo."+Id(column.Table); var name=Id(column.Name);
        // Narrowing is allowed only after proving every value fits. Never clamp or renumber.
        var range=type=="int"?$"IF EXISTS(SELECT 1 FROM {table} WHERE {name} NOT BETWEEN -2147483648 AND 2147483647) "+
            "THROW 51006,'Native order exceeds reviewed integer range',1; ":"";
        var drop=defaultName is null?"":$"ALTER TABLE {table} DROP CONSTRAINT {Id(defaultName)}; ";
        var restore=defaultName is null?"":$" ALTER TABLE {table} ADD CONSTRAINT {Id(defaultName)} DEFAULT {definition} FOR {name};";
        return range+drop+$"ALTER TABLE {table} ALTER COLUMN {name} {type} "+(column.Nullable?"NULL;":"NOT NULL;")+restore;
    }
}
