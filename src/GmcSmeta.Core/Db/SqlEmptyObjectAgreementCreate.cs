using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// New isolated legal card only, no copies, associations, or historical files.
// This has no fixture/production registration: an owned caller must persist
// the generated receipt/operation witness before acknowledging success.
internal static class SqlEmptyObjectAgreementCreate
{
    internal sealed record Created(long Id,long ObjectId,string NativeDigest);
    internal static SqlWriteScopePlan Scope(long objectId)=>new([
        new(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
        // The owned original contains the exact object name and form.
        new(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
        // Tag deletion uses shared object Identity and exclusive form Field.
        SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Object,objectId,"form"),SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)]);

    internal static long Apply(SqlConnection conn,SqlTransaction tx,long objectId,SqlServerAgreements.Values raw)
    {
        if(raw.Id!=0 || raw.ObjectId!=objectId || raw.Print.ObjectId!=objectId || objectId<=0 ||
            !string.IsNullOrEmpty(raw.Print.SitePart))
            throw new SqlWriteDependencyException("Юридический договор должен быть новым и принадлежать выбранному объекту.");
        using(var guard=new SqlCommand("""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.objects WITH (UPDLOCK,HOLDLOCK)
                WHERE id=@object AND archived=0)
                AND NOT EXISTS(SELECT 1 FROM dbo.agreements WITH (UPDLOCK,HOLDLOCK) WHERE object_id=@object)
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH (HOLDLOCK) WHERE object_id=@object)
                THEN 1 ELSE 0 END;
            """,conn,tx))
        {
            guard.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
            if(Convert.ToInt32(guard.ExecuteScalar())!=1)
                throw new SqlWriteDependencyException("В объекте уже есть документы или юридическая история.");
        }
        var v=SqlServerAgreements.Validate(raw);
        return SqlServerAgreements.Save(conn,tx,v,captureWithTrigger:true);
    }

    // Physical values written by SqlServerAgreements.Save, in NativeValues order.
    internal const string NativeColumns = "a.number,a.agreement_date,a.company_id,a.subject,a.works_start,a.works_end," +
        "a.customer_address,a.contractor_full,a.contractor_post,a.contractor_name,a.customer_full," +
        "a.cust_org,a.cust_post,a.cust_name,a.second_role,a.second_org,a.second_post,a.second_name,a.work_title";

    internal static string CreatedProofSql(bool requireEmptyObject, bool withMain = false, bool lockMain = false, bool batch = false)
    {
        string Seek(string index, string key) => !withMain ? "" : " WITH(FORCESEEK(" + index + "(" + key + "))" +
            (lockMain ? ",HOLDLOCK)" : ")");
        var outside = batch ? " AND id NOT IN (SELECT id FROM @docs)" : withMain ? " AND id<>@main" : "";
        var setup = batch ? """
            DECLARE @docs TABLE(id bigint PRIMARY KEY);
            INSERT @docs SELECT d.value('(@id)[1]','bigint') FROM @members.nodes('/d') x(d);

            """ : "";
        return setup + $$"""
            SELECT a.id,a.object_id,a.archived,{{NativeColumns}},
              CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts{{Seek("IX_s1_subject_member","agreement_id")}} WHERE agreement_id=a.id{{outside}})
                  {{(withMain?"OR NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=@main AND object_id=@object AND agreement_id=a.id) " +
                      "OR EXISTS(SELECT 1 FROM dbo.contracts"+Seek("IX_s1_subject_object_docs","object_id")+" WHERE object_id=@object"+outside+") ":"")}}
                  {{(requireEmptyObject?"OR EXISTS(SELECT 1 FROM dbo.contracts WHERE object_id=@object) ":"")}}OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links{{Seek("IX_s1_subject_migration","agreement_id")}} WHERE agreement_id=a.id)
                  OR EXISTS(SELECT 1 FROM dbo.agreement_files{{Seek("IX_s1_agreement_files_history","agreement_id")}} WHERE agreement_id=a.id)
                  {{(batch ? "OR EXISTS(SELECT 1 FROM @docs d LEFT JOIN dbo.contracts c ON c.id=d.id WHERE c.id IS NULL OR c.object_id<>@object OR c.agreement_id IS NULL OR c.agreement_id<>a.id OR c.stage_no IS NOT NULL) " +
                      "OR EXISTS(SELECT 1 FROM dbo.attachments"+Seek("IX_s1_attachments_owner","contract_id")+" WHERE contract_id IN (SELECT id FROM @docs)) " +
                      "OR EXISTS(SELECT 1 FROM dbo.contracts"+Seek("IX_s1_subject_base","base_contract_id")+" WHERE base_contract_id IN (SELECT id FROM @docs) AND id NOT IN (SELECT id FROM @docs)) " +
                      "OR EXISTS(SELECT 1 FROM dbo.contracts"+Seek("IX_s1_subject_stage","stage_of")+" WHERE stage_of IN (SELECT id FROM @docs)) " +
                      "OR EXISTS(SELECT 1 FROM dbo.acts"+Seek("IX_s1_subject_acts","contract_id")+" WHERE contract_id IN (SELECT id FROM @docs)) " :
                      withMain?"OR EXISTS(SELECT 1 FROM dbo.attachments"+Seek("IX_s1_attachments_owner","contract_id")+" WHERE contract_id=@main) ":"")}}THEN 1 ELSE 0 END
            FROM dbo.agreements a{{Seek("IX_s1_subject_agreement_owner","object_id")}}
            WHERE a.object_id=@object {{(withMain?"AND EXISTS(SELECT 1 FROM dbo.objects o WHERE o.id=@object AND o.archived=0 " +
                "AND DATALENGTH(CONVERT(nvarchar(max),o.name))=DATALENGTH(@objectName) AND CONVERT(varbinary(max),CONVERT(nvarchar(max),o.name))=CONVERT(varbinary(max),@objectName)) ":"")}}ORDER BY a.id;
            """;
    }

    internal static Created VerifyCreated(SqlConnection conn,SqlTransaction tx,long objectId,long id,
        SqlServerAgreements.Values v,bool requireEmptyObject=false,long? linkedMain=null,IReadOnlyList<long>? documents=null)
    {
        bool batch = documents is { Count: > 1 };
        using var proof=new SqlCommand(CreatedProofSql(requireEmptyObject,linkedMain.HasValue,tx.IsolationLevel!=IsolationLevel.Snapshot,batch),conn,tx);
        if (batch)
        {
            if (linkedMain != documents![0]) throw new DBConcurrencyException("Не совпало основание пакета Excel.");
            proof.Parameters.Add("@members",SqlDbType.Xml).Value = string.Concat(documents.Select(documentId =>
                FormattableString.Invariant($"<d id='{documentId}'/>")));
        }
        if(linkedMain is long main)
        {
            proof.Parameters.Add("@main",SqlDbType.BigInt).Value=main;
            proof.Parameters.Add("@objectName",SqlDbType.NVarChar,255).Value=v.Print.ObjectName;
        }
        proof.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
        using var row=proof.ExecuteReader();
        if(id<=0 || !row.Read() || SqlInteger.ReadInt64(row,0)!=id || SqlInteger.ReadInt64(row,1)!=objectId ||
            SqlFlag.Read(row,2) || row.GetInt32(22)!=0)
            throw new DBConcurrencyException("Созданный юридический договор не подтверждён.");
        var actual=ReadNativeValues(row,3);
        if(row.Read() || !actual.SequenceEqual(NativeValues(v)))
            throw new DBConcurrencyException("Записанные реквизиты или состав юридических договоров изменились.");
        return new(id,objectId,SqlActSignatureCommand.Digest(actual.Select(x=>x.Value).ToArray()));
    }

    internal static IReadOnlyList<SqlWriteValue> ReadNativeValues(System.Data.Common.DbDataReader row,int start) =>
        Enumerable.Range(start,19).Select(i=>SqlWriteValue.From(row.IsDBNull(i)?null:row.GetValue(i))).ToArray();

    internal static IReadOnlyList<SqlWriteValue> NativeValues(SqlServerAgreements.Values v)
    {
        var p=v.Print;
        object?[] values=[v.Number,SqlServerAgreements.Date(v.Date),v.CompanyId,v.Subject,
            SqlServerAgreements.Date(p.WorksStart),SqlServerAgreements.Date(v.WorksEnd),
            v.CustomerAddress,v.ContractorFull,v.ContractorPosition,v.ContractorName,p.CustomerFull,
            p.CustomerOrganization,p.CustomerPosition,p.CustomerName,p.SecondRole,p.SecondOrganization,
            p.SecondPosition,p.SecondName,p.WorkTitle];
        return values.Select(SqlWriteValue.From).ToArray();
    }
}
