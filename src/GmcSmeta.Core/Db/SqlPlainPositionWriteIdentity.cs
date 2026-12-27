using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Shared native identity witness for the bounded text and numeric DML batches.</summary>
internal static class SqlPlainPositionWriteIdentity
{
    internal const string Shape = "contract_id bigint,object_id bigint,system_id bigint,parent_id bigint," +
        "after_name nvarchar(max),after_unit nvarchar(max),after_catalog bigint,after_form nvarchar(max)";
    internal const string Columns = "contract_id,object_id,system_id,parent_id,after_name,after_unit,after_catalog,after_form";

    internal static string ExactText(string field, string requestedColumn, string tableAlias = "p") => $"""
        (({tableAlias}.[{field}] COLLATE Latin1_General_100_BIN2=r.{requestedColumn} COLLATE Latin1_General_100_BIN2
          AND DATALENGTH({tableAlias}.[{field}])=DATALENGTH(r.{requestedColumn}))
         OR ({tableAlias}.[{field}] IS NULL AND r.{requestedColumn} IS NULL))
        """;

    // Every member, including no-op rows, retains its identity in the final SELECT.
    // Reuse the desired text parameter when the operation owns name or unit.
    internal static void AppendValues(StringBuilder sql, SqlCommand command, SqlNoteWriteBaseline original,
        string suffix, string? changedField = null, string? changedParameter = null)
    {
        if ((changedField is null) != (changedParameter is null) ||
            changedField is not (null or "name" or "unit"))
            throw new ArgumentException("Only a native identity text field may replace its witness.");
        sql.Append(",@contract").Append(suffix).Append(",@object").Append(suffix)
            .Append(",@system").Append(suffix).Append(",@parent").Append(suffix)
            .Append(',').Append(changedField == "name" ? changedParameter : "@finalName" + suffix)
            .Append(',').Append(changedField == "unit" ? changedParameter : "@finalUnit" + suffix)
            .Append(",@finalCatalog").Append(suffix).Append(",@form").Append(suffix);
        command.Parameters.Add("@contract" + suffix, SqlDbType.BigInt).Value = original.ContractId;
        command.Parameters.Add("@object" + suffix, SqlDbType.BigInt).Value = original.ObjectId;
        command.Parameters.Add("@system" + suffix, SqlDbType.BigInt).Value = original.SystemId;
        command.Parameters.Add("@parent" + suffix, SqlDbType.BigInt).Value = (object?)original.ParentId ?? DBNull.Value;
        if (changedField != "name")
            command.Parameters.Add("@finalName" + suffix, SqlDbType.NVarChar, -1).Value = original.Name.Value ?? DBNull.Value;
        if (changedField != "unit")
            command.Parameters.Add("@finalUnit" + suffix, SqlDbType.NVarChar, -1).Value = original.Unit.Value ?? DBNull.Value;
        command.Parameters.Add("@finalCatalog" + suffix, SqlDbType.BigInt).Value = original.CatalogId.Value ?? DBNull.Value;
        command.Parameters.Add("@form" + suffix, SqlDbType.NVarChar, -1).Value = original.Form.Value ?? DBNull.Value;
    }

    // Final identity witness, not a second admission/read round trip. The existing
    // transaction and domain fences still protect the full dependency graph.
    internal static string FinalJoin(bool requireInEstimate, bool requireUnsigned, bool schema32Fixture,
        bool compareIdentityText = true,bool companyWorkOwner=false) =>
        "JOIN @requested r ON r.id=a.id JOIN dbo.positions p ON p.id=a.id" +
        (requireInEstimate ? " AND ISNULL(p.out_of_kp,0)=0" : "") +
        " AND p.system_id=r.system_id AND p.stage_src IS NULL" +
        " AND (p.parent_id=r.parent_id OR (p.parent_id IS NULL AND r.parent_id IS NULL))" +
        (compareIdentityText ? " AND " + ExactText("name", "after_name") + " AND " + ExactText("unit", "after_unit") +
            " AND (p.catalog_item_id=r.after_catalog OR (p.catalog_item_id IS NULL AND r.after_catalog IS NULL))" : "") +
        " JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=r.contract_id" +
        " JOIN dbo.contracts c ON c.id=sy.contract_id AND c.object_id=r.object_id AND " +
        ExactText("form", "after_form", "c") +
        " AND c.kind=N'kp' AND c.stage_of IS NULL AND c.base_contract_id IS NULL" +
        " AND " + (companyWorkOwner?SqlPlainPositionRead.CompanyWorkOwnerPredicate:"c.company_id IS NULL") + " AND ISNULL(c.stage_rest,0)=0" +
        (requireUnsigned ? " AND c.locked=0" : "") +
        (schema32Fixture ? " AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0" : "") +
        " JOIN dbo.objects o ON o.id=c.object_id AND o.archived=0";
}
