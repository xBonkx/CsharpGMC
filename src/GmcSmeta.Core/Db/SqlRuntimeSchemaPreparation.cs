using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Finite, lossless storage preparation for the existing Python-exported schema32.
/// Does not relax runtime/fixture admission. The actual final schema is checked unchanged.</summary>
internal static class SqlRuntimeSchemaPreparation
{
    // Exact legacy schema32 storage present in the existing Python export.
    // These are NOT value migrations: all 17 are nullable metadata changes,
    // with one widening (contracts.form). Unknown native shapes stay blocked.
    private sealed record LegacyColumn(string SqlType,int SourceLength,int TargetLength);
    private static readonly IReadOnlyDictionary<string,LegacyColumn> LegacyNonNull =
        new Dictionary<string,LegacyColumn>(StringComparer.Ordinal)
        {
            ["[dbo].[contracts].[locked]"]=new("bit",1,1),
            ["[dbo].[contracts].[locked_by]"]=new("nvarchar(64)",128,128),
            ["[dbo].[contracts].[stage_rest]"]=new("bit",1,1),
            ["[dbo].[contracts].[form]"]=new("nvarchar(32)",32,64),
            ["[dbo].[contracts].[discount_percent]"]=new("float",8,8),
            ["[dbo].[acts].[pnr_amount]"]=new("float",8,8),
            ["[dbo].[acts].[rows_exact]"]=new("bit",1,1),
            ["[dbo].[acts].[gross_adjustment_cents]"]=new("bigint",8,8),
            ["[dbo].[acts].[discount_percent]"]=new("float",8,8),
            ["[dbo].[acts].[section_amounts_json]"]=new("nvarchar(max)",-1,-1),
            ["[dbo].[acts].[discount_override]"]=new("bit",1,1),
            ["[dbo].[acts].[manual_total_cents]"]=new("bigint",8,8),
            ["[dbo].[act_lines].[work_price]"]=new("float",8,8),
            ["[dbo].[act_lines].[qty_formula]"]=new("nvarchar(max)",-1,-1),
            ["[dbo].[objects].[form]"]=new("nvarchar(32)",64,64),
            ["[dbo].[attachments].[role]"]=new("nvarchar(32)",64,64),
            ["[dbo].[attachments].[is_primary]"]=new("bit",1,1)
        };

    internal static readonly IReadOnlyDictionary<string, string> CanonicalStorage = new Dictionary<string, string>
    {
        ["[dbo].[systems].[order]"]="int", ["[dbo].[positions].[order]"]="int",
        ["[dbo].[contracts].[locked_at]"]="datetime2(7)", ["[dbo].[attachments].[added_at]"]="datetime2(7)",
        ["[dbo].[trash].[deleted_at]"]="datetime2(7)", ["[dbo].[change_log].[ts]"]="datetime2(7)",
        ["[dbo].[procurement].[updated_at]"]="datetime2(7)"
    }.Concat(LegacyNonNull.Select(p=>KeyValuePair.Create(p.Key,p.Value.SqlType)))
        .ToDictionary(p=>p.Key,p=>p.Value,StringComparer.Ordinal);

    // Used by both the prospective schema review and the administrative
    // raw-value fingerprint. Accept only the reviewed input or exact result.
    internal static int? LegacyCanonicalLength(string key,string sqlType,string nativeType,int length,
        int precision,int scale,bool nullable)
    {
        if(!LegacyNonNull.TryGetValue(key,out var rule) || sqlType!=rule.SqlType)return null;
        var (expectedType,expectedPrecision)=rule.SqlType switch
        {
            "bit"=>("bit",1), "float"=>("float",53), "bigint"=>("bigint",19),
            _=>("nvarchar",0)
        };
        return nativeType==expectedType && precision==expectedPrecision && scale==0 &&
            length==(nullable?rule.SourceLength:rule.TargetLength)?rule.TargetLength:null;
    }

    private static string Key(SqlWriteSchemaReview.Column c)=>$"[dbo].[{c.Table}].[{c.Name}]";
    private static bool SafeCollation(string? value)=>value is {Length:>0 and <=128} &&
        value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');

    // Prospective schema ONLY for validating the complete plan before backup/DDL.
    // Admission always re-reads the real catalog after Apply in the caller transaction.
    internal static SqlWriteSchemaReview.Report PlannedShape(SqlWriteSchemaReview.Report report)
    {
        var columns = report.Columns.Select(c =>
        {
            var key=Key(c);
            if (!CanonicalStorage.TryGetValue(key, out var type)) return c;
            if (type == "int" && c is { Type:"bigint", Length:8, Precision:19, Scale:0, Nullable:false, Computed:false, Identity:false })
                return c with { Type="int",Length=4,Precision=10 };
            if (type == "datetime2(7)" && c is { Type:"datetime2",Length:8,Precision:26,Scale:6,Computed:false,Identity:false })
                return c with { Precision=27,Scale=7 };
            if(c is {Nullable:true,Identity:false,Computed:false,HasDefault:true} &&
                (c.Type!="nvarchar" || SafeCollation(c.Collation)) &&
                LegacyCanonicalLength(key,type,c.Type,c.Length,c.Precision,c.Scale,c.Nullable) is int length)
                return c with {Nullable=false,Length=length};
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
            (string? Name,string? Definition,string? Collation) ReadDefault()
            {
                using var lookup=new SqlCommand("""
                    SELECT d.name,d.definition,c.collation_name FROM sys.columns c
                    LEFT JOIN sys.default_constraints d ON d.object_id=c.default_object_id
                    WHERE c.object_id=OBJECT_ID(@table,N'U') AND c.name=@column;
                    """,conn,tx);
                lookup.Parameters.Add("@table",SqlDbType.NVarChar,128).Value="dbo."+column.Table;
                lookup.Parameters.Add("@column",SqlDbType.NVarChar,128).Value=column.Name;
                using var reader=lookup.ExecuteReader();
                if(!reader.Read())throw new InvalidOperationException("Missing original column.");
                var result=(reader.IsDBNull(0)?null:reader.GetString(0),reader.IsDBNull(1)?null:reader.GetString(1),
                    reader.IsDBNull(2)?null:reader.GetString(2));
                if(reader.Read())throw new InvalidOperationException("Ambiguous default constraint.");
                return result;
            }
            var before=ReadDefault();
            bool legacy=LegacyNonNull.ContainsKey(Key(column));
            if(legacy && (before.Name is null || before.Definition is null || before.Collation!=column.Collation))
                throw new InvalidOperationException("Original legacy column default/collation changed.");
            using var command = new SqlCommand(AlterSql(column,before.Name,before.Definition),conn,tx) { CommandTimeout=30 };
            command.ExecuteNonQuery();
            if(legacy && ReadDefault()!=before)
                throw new InvalidOperationException("Legacy column default/collation was not preserved.");
        }
    }

    internal static string AlterSql(SqlWriteSchemaReview.Column column,string? defaultName,string? definition)
    {
        if((defaultName is null)!=(definition is null)||definition is {Length:0})
            throw new InvalidOperationException("Exact original default definition required.");
        static string Id(string name)=>"["+name.Replace("]","]]")+ "]";
        var key=Key(column);
        var type=CanonicalStorage[key];
        var table="dbo."+Id(column.Table); var name=Id(column.Name);
        // Narrowing is allowed only after proving every value fits. Never clamp or renumber.
        var range=type=="int"?$"IF EXISTS(SELECT 1 FROM {table} WHERE {name} NOT BETWEEN -2147483648 AND 2147483647) "+
            "THROW 51006,'Native order exceeds reviewed integer range',1; ":"";
        var collation="";
        if(LegacyNonNull.ContainsKey(key))
        {
            if(column.Nullable || column.Identity || column.Computed || !column.HasDefault || defaultName is null ||
                LegacyCanonicalLength(key,type,column.Type,column.Length,column.Precision,column.Scale,column.Nullable)!=column.Length)
                throw new InvalidOperationException("Exact reviewed non-null legacy column required.");
            if(column.Type=="nvarchar")
            {
                if(!SafeCollation(column.Collation))throw new InvalidOperationException("Exact native collation required.");
                collation=" COLLATE "+column.Collation;
            }
            // The installer holds the complete original tables and protocol barrier.
            // A single SQL NULL refuses the ALTER; no backfill or substitution.
            range+=$"IF EXISTS(SELECT 1 FROM {table} WHERE {name} IS NULL) "+
                "THROW 51006,'Native legacy column contains NULL',1; ";
        }
        var drop=defaultName is null?"":$"ALTER TABLE {table} DROP CONSTRAINT {Id(defaultName)}; ";
        var restore=defaultName is null?"":$" ALTER TABLE {table} ADD CONSTRAINT {Id(defaultName)} DEFAULT {definition} FOR {name};";
        return range+drop+$"ALTER TABLE {table} ALTER COLUMN {name} {type}{collation} "+(column.Nullable?"NULL;":"NOT NULL;")+restore;
    }
}
