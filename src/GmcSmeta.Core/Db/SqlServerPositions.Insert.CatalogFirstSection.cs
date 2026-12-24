using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    internal sealed record CatalogFirstSectionApplied(long SectionId, IReadOnlyList<long> PositionIds,long[]? CatalogIds=null);

    // One caller-owned transaction: the first section, its selected catalog rows
    // and both history records are created together. The adapter owns admission,
    // exact readback, the protected journal receipt and the inverse operation.
    internal static (CatalogFirstSectionApplied? Applied, string? Error) ApplyAddCatalogFirstSection(
        SqlConnection conn, SqlTransaction tx, long contractId, long objectId, string contractName,
        IReadOnlyList<SqlCatalogRootInsert>? picks, Guid operation,
        IReadOnlyList<CopiedRow>? copies = null, long[]? copyCatalog = null,
        bool witnessNewCatalog=false,string? catalogKeySeek=null)
    {
        var count = picks?.Count ?? copies?.Sum(r=>1+(r.Children?.Count??0)) ?? 0;
        if (contractId is <= 0 or > int.MaxValue || objectId <= 0 || count is 0 or >= SqlPositionOrderOriginal.MaxPositions ||
            (copies is null) != (copyCatalog is null) || copies is not null && (picks is not null || copyCatalog!.Length!=count) ||
            witnessNewCatalog && (copyCatalog is null || !copyCatalog.Contains(0) || catalogKeySeek is null) ||
            copyCatalog is not null && copyCatalog.Any(id=>id<0 || id==0 && !witnessNewCatalog))
            return (null, "Не подтверждены первый раздел или выбранные позиции справочника.");
        if (SqlServerWorkspace.IsKpArchived(conn, tx, contractId))
            return (null, "КП в архиве. Сначала верните его в работу.");

        long actualObjectId;
        string documentName;
        using (var contract = new SqlCommand("""
            SELECT c.locked,c.object_id,c.name FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id
            WHERE c.id=@contract AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0
              AND c.stage_of IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WITH (HOLDLOCK)
                  WHERE d.stage_of=@contract OR d.base_contract_id=@contract);
            """, conn, tx))
        {
            contract.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var reader = contract.ExecuteReader();
            if (!reader.Read())
                return (null, "Документ недоступен для создания первого раздела.");
            if (Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture))
                return (null, "Подписанная смета заблокирована.");
            actualObjectId = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
            documentName = reader.IsDBNull(2) ? "" : reader.GetString(2);
            if (reader.Read()) return (null, "Неоднозначный документ для создания первого раздела.");
        }
        if (actualObjectId != objectId || !string.Equals(documentName, contractName, StringComparison.Ordinal))
            return (null, "Документ изменился. Обновите смету.");

        using (var exists = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE contract_id=@contract", conn, tx))
        {
            exists.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            if (SqlInteger.RequireInt64(exists.ExecuteScalar()) != 0)
                return (null, "В документе уже есть раздел. Обнови смету.");
        }
        if (!TryPlanSectionInsertion([], false, null, out var firstSection, out var planError))
            return (null, planError);
        var section = InsertSectionInTransaction(conn, tx, contractId, FirstSectionName, firstSection);
        if (section.Id is <= 0 or > int.MaxValue)
            return (null, "ID первого раздела вне диапазона сметы.");

        var marker = SqlActLifecycleCommand.CreationMarker(operation);
        var sectionDetails = $"{documentName}: {FirstSectionName}{marker}";
        InsertSectionAudit(conn, tx, contractId, objectId, section.Id, sectionDetails);

        if (copies is not null)
        {
            var actualCatalog = new long[count];
            var copied = InsertCopiedRootsInScopedTransaction(conn,tx,contractId,section.Id,0,copies,actualCatalog,witnessNewCatalog,catalogKeySeek);
            if (actualCatalog.Any(id=>id<=0) || copyCatalog!.Where((id,index)=>id!=0 && id!=actualCatalog[index]).Any() ||
                copied.Count!=count || copied.Any(id=>id is <=0 or >int.MaxValue))
                throw new DBConcurrencyException("Состав первой вставки или записи справочника изменились.");
            LogPositionChanges(conn,tx,contractId,objectId,"create",
                copied.Select(id=>(id,$"{documentName}: добавлена позиция{marker}")));
            return (new CatalogFirstSectionApplied(section.Id,copied,actualCatalog),null);
        }
        var ids = new List<long>(count);
        foreach (var data in picks!)
        {
            var id = InsertCatalogFirstSectionPosition(conn, tx, section.Id, ids.Count, data);
            if (id is <= 0 or > int.MaxValue)
                return (null, "ID новой позиции вне диапазона сметы.");
            using (var log = new SqlCommand(
                "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                "VALUES (@time,@user,N'position',@id,N'create',@details,@contract,@object)", conn, tx))
            {
                log.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
                log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
                log.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                    $"{documentName}: добавлена позиция{marker}";
                log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
                if (SqlDmlCount.Execute(log) != 1)
                    throw new DBConcurrencyException("Не подтверждена запись истории новой позиции.");
            }
            ids.Add(id);
        }
        return (new CatalogFirstSectionApplied(section.Id, ids.AsReadOnly()), null);
    }

    private static long InsertCatalogFirstSectionPosition(SqlConnection conn, SqlTransaction tx,
        long sectionId, int order, SqlCatalogRootInsert data)
    {
        using var insert = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @created table(id bigint NOT NULL);
            INSERT INTO dbo.positions (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,
                purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,
                work_price,cost_note,cost_color,work_sell,work_cost)
            OUTPUT INSERTED.id INTO @created
            VALUES (@system,NULL,@catalog,N'',N'',@name,@unit,@qty,@price,@purchase,N'',N'',NULL,@at,0,N'',
                NULL,NULL,NULL,N'',N'',NULL,NULL);
            SELECT id FROM @created;
            """, conn, tx);
        insert.Parameters.Add("@system", SqlDbType.BigInt).Value = sectionId;
        insert.Parameters.Add("@at", SqlDbType.Int).Value = order;
        SqlRootPositionInsertCommand.BindCatalogInsert(insert, data);
        using var reader = insert.ExecuteReader();
        if (reader.FieldCount != 1 || reader.GetName(0) != "id" ||
            reader.GetFieldType(0) != typeof(long) || !reader.Read() || reader.IsDBNull(0))
            throw new DBConcurrencyException("Не подтверждён ID новой позиции.");
        var id = SqlInteger.ReadInt64(reader, 0);
        if (id <= 0 || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("Неоднозначный ID новой позиции.");
        return id;
    }
}
