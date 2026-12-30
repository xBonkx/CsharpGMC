using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // Metadata-only opt-in for the already reviewed, bounded empty-destination
    // legal transfer. Reuse the legal creation indices and the ordinary typed
    // range proof. No adapter registration, grant, DDL or data repair here.
    private static readonly string TransferActivationRanges =
        SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
        [
            ("objects","id",127,true),("agreements","id",127,true),
            ("contracts","id",127,true),("companies","id",127,true),
            ("agreement_migration_links","document_id",127,false),
            ("systems","contract_id",127,false),("positions","system_id",127,false),
            ("shipment_lines","position_id",127,false),("movements","position_id",127,false),
            ("access_lists","object_id",127,false),("access_lists","id",127,true),("change_log","id",127,true),("meta","key",231,true)
        ],minimumNvarcharBytes:128);

    // The full legal-card shape is AGR10/v32: exactly the 19 cloned native
    // values, owner/identity, archival flag, creation time and row version.
    // Unknown business fields or foreign membership/cascade cannot disappear
    // when the original agreement is left in its original object.
    internal static string TransferNativeAvailabilitySql => "SELECT CASE WHEN "+
        SqlServerWorkspace.SqlEmptyKpTrashCommand.IncomingMetadataVisiblePredicate+" AND "+
        SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate+"""
         AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U'))=24
         AND NOT EXISTS(SELECT 1 FROM (VALUES
            (N'id',N'bigint',8,0),(N'object_id',N'bigint',8,0),(N'company_id',N'bigint',8,1),
            (N'number',N'nvarchar',400,0),(N'agreement_date',N'date',3,1),
            (N'subject',N'nvarchar',4000,0),(N'works_start',N'date',3,1),(N'works_end',N'date',3,1),
            (N'customer_address',N'nvarchar',4000,0),(N'contractor_full',N'nvarchar',4000,0),
            (N'contractor_post',N'nvarchar',4000,0),(N'contractor_name',N'nvarchar',4000,0),
            (N'customer_full',N'nvarchar',4000,0),(N'cust_org',N'nvarchar',4000,0),
            (N'cust_post',N'nvarchar',4000,0),(N'cust_name',N'nvarchar',4000,0),
            (N'second_role',N'nvarchar',4000,0),(N'second_org',N'nvarchar',4000,0),
            (N'second_post',N'nvarchar',4000,0),(N'second_name',N'nvarchar',4000,0),
            (N'work_title',N'nvarchar',4000,0),(N'archived',N'bit',1,0),
            (N'created_utc',N'datetime2',8,0),(N'row_version',N'timestamp',8,0)
         ) w(col,typ,len,nullable) WHERE NOT EXISTS(
            SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.agreements',N'U')
              AND c.name COLLATE Latin1_General_100_BIN2=w.col
              AND c.system_type_id=TYPE_ID(w.typ) AND c.user_type_id=c.system_type_id
              AND c.max_length=w.len AND c.is_nullable=w.nullable AND c.is_computed=0
              AND c.is_hidden=0 AND c.generated_always_type=0
              AND (w.col<>N'id' OR c.is_identity=1)
              AND (w.col<>N'created_utc' OR c.scale=7 AND c.default_object_id<>0)))
         AND NOT EXISTS(SELECT 1 FROM (VALUES
            (N'contracts',N'object_id',N'bigint',8,0),(N'contracts',N'agreement_id',N'bigint',8,1),
            (N'contracts',N'base_contract_id',N'bigint',8,1),(N'contracts',N'stage_of',N'bigint',8,1),
            (N'contracts',N'stage_no',N'bigint',8,1),(N'contracts',N'stage_rest',N'bit',1,0),
            (N'contracts',N'locked',N'bit',1,0),(N'contracts',N'locked_at',N'datetime2',8,1),
            (N'contracts',N'annex_number',N'nvarchar',400,0),
            (N'objects',N'archived',N'bit',1,0),(N'access_lists',N'kind',N'nvarchar',32,0),(N'access_lists',N'data',N'nvarchar',-1,0)
         ) w(tbl,col,typ,len,nullable) WHERE NOT EXISTS(
            SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.'+w.tbl,N'U')
              AND c.name COLLATE Latin1_General_100_BIN2=w.col
              AND c.system_type_id=TYPE_ID(w.typ) AND c.user_type_id=c.system_type_id
              AND c.max_length=w.len AND c.is_nullable=w.nullable AND c.is_computed=0
              AND (w.col<>N'locked_at' OR c.scale=7)))
         AND EXISTS(SELECT 1 FROM sys.foreign_keys f
              JOIN sys.foreign_key_columns k1 ON k1.constraint_object_id=f.object_id AND k1.constraint_column_id=1
              JOIN sys.foreign_key_columns k2 ON k2.constraint_object_id=f.object_id AND k2.constraint_column_id=2
              JOIN sys.columns p1 ON p1.object_id=k1.parent_object_id AND p1.column_id=k1.parent_column_id
              JOIN sys.columns r1 ON r1.object_id=k1.referenced_object_id AND r1.column_id=k1.referenced_column_id
              JOIN sys.columns p2 ON p2.object_id=k2.parent_object_id AND p2.column_id=k2.parent_column_id
              JOIN sys.columns r2 ON r2.object_id=k2.referenced_object_id AND r2.column_id=k2.referenced_column_id
              WHERE f.parent_object_id=OBJECT_ID(N'dbo.contracts',N'U')
                AND f.referenced_object_id=OBJECT_ID(N'dbo.agreements',N'U')
                AND p1.name=N'agreement_id' AND r1.name=N'id'
                AND p2.name=N'object_id' AND r2.name=N'object_id'
                AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0
                AND f.update_referential_action=0 AND f.delete_referential_action=0
                AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns more WHERE more.constraint_object_id=f.object_id
                    AND more.constraint_column_id>2))
         AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys f
            JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
            JOIN sys.columns r ON r.object_id=k.referenced_object_id AND r.column_id=k.referenced_column_id
            WHERE f.referenced_object_id=OBJECT_ID(N'dbo.contracts',N'U')
              AND r.name IN(N'object_id',N'agreement_id',N'order'))
         AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys f WHERE f.referenced_object_id=OBJECT_ID(N'dbo.agreements',N'U')
              AND f.parent_object_id NOT IN(OBJECT_ID(N'dbo.contracts',N'U'),OBJECT_ID(N'dbo.agreement_files',N'U')))
         AND HAS_PERMS_BY_NAME(N'dbo.agreements',N'OBJECT',N'INSERT')=1
         AND HAS_PERMS_BY_NAME(N'dbo.contracts',N'OBJECT',N'UPDATE')=1
         AND HAS_PERMS_BY_NAME(N'dbo.change_log',N'OBJECT',N'INSERT')=1
         THEN 1 ELSE 0 END;
        """;

    internal static bool ReviewedOwnedLegalTransferShape(SqlConnection conn,SqlTransaction tx) =>
        ReviewedOwnedLegalTransferShape(conn,tx,default);
    private static bool ReviewedOwnedLegalTransferShape(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(!SqlExcelCreateCommand.ReviewedLegalShape(conn,tx,token,ds:true,firstMain:true) ||
            !SqlLegalHistoryRanges.ReadStatus(conn,tx,token).Ready) return false;
        using var shape=new SqlCommand(TransferNativeAvailabilitySql,conn,tx) {CommandTimeout=5};
        if(!Equals(SqlReadCancellation.Scalar(shape,token),1)) return false;
        using var ranges=new SqlCommand(TransferActivationRanges,conn,tx) {CommandTimeout=5};
        return SqlReadCancellation.Scalar(ranges,token) is null;
    }
    private static void RequireOwnedLegalTransferShape(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(!ReviewedOwnedLegalTransferShape(conn,tx,token))
            throw new SqlWriteDependencyException("Не подтверждены нативные поля, связи, индексы или журнал переноса приложения.");
    }

    // Preserve all independent owner contexts. A direct DOP cannot itself be
    // the parent of an outside member, a stage or a signed document. Movement
    // history follows the old owner, not a new inferred legal identity.
    private static void RequireAdditionalOwnedTransferHistory(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<TransferDocument> documents,long source,long destination,IReadOnlyList<long> agreements,CancellationToken token)
    {
        if(documents.Count is <1 or >MaxOwnedTransferMembers)
            throw new SqlWriteDependencyException("Состав договора превышает предел одного переноса.");
        var hint=TransferRangeHint(tx);
        foreach(var document in documents)
        {
            using var cmd=new SqlCommand($"""
                SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts{hint} WHERE id=@id
                        AND (stage_of IS NOT NULL OR stage_no IS NOT NULL OR stage_rest<>0 OR locked<>0))
                   OR (@child=1 AND EXISTS(SELECT 1 FROM dbo.contracts{hint} WHERE base_contract_id=@id))
                   OR EXISTS(SELECT 1 FROM dbo.movements m{hint} JOIN dbo.positions p{hint} ON p.id=m.position_id
                        JOIN dbo.systems sy{hint} ON sy.id=p.system_id WHERE sy.contract_id=@id)
                   THEN 1 ELSE 0 END;
                """,conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=document.Id;
            cmd.Parameters.Add("@child",SqlDbType.Bit).Value=document.BaseContractId.HasValue;
            if(!Equals(SqlReadCancellation.Scalar(cmd,token),0))
                throw new SqlWriteDependencyException("Есть этап, входящая связь, подпись или движение позиций. Перенос отменён.");
        }
        // Orders may retain the original document/legal context in JSON,
        // including a historical mismatched owner. Native owner absence alone
        // is not proof; inspect the bounded order IDs and their frozen context.
        var ids=documents.Select(d=>d.Id).ToArray();
        var scope=TrashDependencyScope.FromSnapshot(JsonSerializer.SerializeToElement(new
        {
            objects=new[] {new {id=source},new {id=destination}},
            contracts=ids.Select(id=>new {id}).ToArray(),
            agreements=agreements.Select(id=>new {id}).ToArray()
        }));
        RequireNoOwnedTransferOrderHistory(conn,tx,scope,token);
        SqlServerTrash.RequireNoIncomingLegalTransferArchive(conn,tx,source,destination,ids,agreements);
    }

    private static void RequireNoOwnedTransferOrderHistory(SqlConnection conn,SqlTransaction tx,
        TrashDependencyScope scope,CancellationToken token)
    {
        const int maxRows=10000;
        using var orders=new SqlCommand($"""
            SELECT TOP({maxRows+1}) id,object_id,CASE WHEN DATALENGTH([data])<=2000000 THEN [data] END
            FROM dbo.access_lists{TransferRangeHint(tx)} WHERE kind COLLATE Latin1_General_100_CI_AS=N'order'
            ORDER BY id;
            """,conn,tx);
        using var cancellation=SqlReadCancellation.Register(orders,token);
        using var row=SqlReadCancellation.ExecuteReader(orders,token);
        var budget=new SqlFeedProjectionBudget();
        var count=0; long previous=0;
        while(row.Read())
        {
            var id=SqlInteger.ReadInt64(row,0);
            var owner=SqlInteger.ReadInt64(row,1);
            if(++count>maxRows || id<=previous || owner<=0 || row.IsDBNull(2) || scope.MatchesObject(owner))
                throw new SqlWriteDependencyException("Не подтверждена история приказов. Перенос отменён.");
            previous=id;
            budget.Charge(row,2);
            if(TransferOrderReferences(scope,row.GetString(2)))
                throw new SqlWriteDependencyException("История приказа связана с приложением или договором. Перенос отменён.");
        }
        if(row.NextResult()) throw new SqlWriteDependencyException("Неоднозначная история приказов.");
    }

    internal static bool TransferOrderReferences(TrashDependencyScope scope,string payload)
    {
        // Reuse the strict archived object/contract/agreement decoder. Orders
        // additionally use DocumentId rather than ContractId. Reject ambiguous
        // aliases or nonnative IDs rather than assuming a foreign order is safe.
        if(SqlServerTrash.MatchExternalTrashPayload(scope,payload,typedDependency:true)) return true;
        using var json=JsonDocument.Parse(payload);
        long? document=null,contract=null;
        bool seenDocument=false;
        foreach(var field in json.RootElement.EnumerateObject())
        {
            var key=field.Name.Replace("_","",StringComparison.Ordinal).ToLowerInvariant();
            if(key is not ("documentid" or "contractid")) continue;
            if(key=="documentid" && seenDocument) throw new SqlWriteDependencyException("Неоднозначный ID документа приказа.");
            if(key=="documentid") seenDocument=true;
            if(field.Value.ValueKind==JsonValueKind.Null) continue;
            if(field.Value.ValueKind!=JsonValueKind.Number || !field.Value.TryGetInt64(out var id) || id<=0)
                throw new SqlWriteDependencyException("Некорректный ID документа приказа.");
            if(key=="documentid") document=id; else contract=id;
        }
        if(document.HasValue && contract.HasValue && document!=contract)
            throw new SqlWriteDependencyException("Неоднозначные ссылки приказа на документ.");
        return scope.MatchesDocument(document);
    }
}
