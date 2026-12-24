using System.Data;
using System.Security.Cryptography;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// New directory row only. Existing legal documents and their owners are never
// edited by creation; SQL allocates the real physical Company ID.
internal sealed class SqlCompanyCreateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_company_create";
    internal string FixtureNonce { get; }
    internal SqlWriteFeedCursor Cursor { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly SqlServerWorkspaceNavigation.CompanyEntry desired;

    internal SqlCompanyCreateCommand(string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.CompanyEntry input,Guid operation,Guid session)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial || input.Id!=0)
            throw new SqlWriteDependencyException("Требуется исходная форма новой организации.");
        WorkspaceReferencePolicy.ValidateCompany(input);
        // Keep the original editor normalization and detached logo bytes.
        desired=input with { Name=input.Name.Trim(),Logo=input.Logo?.ToArray(),Order=0,Uses=0,AgreementUses=0 };
        FixtureNonce=nonce;
        Cursor=cursor;
        var target=new SqlWriteTarget(SqlWriteEntity.Company,1,"company_creation");
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            foreach(var value in new[]{desired.Name,desired.Address,desired.InnKpp,desired.Phone,desired.Email,
                desired.LegalFull,desired.SignerPost,desired.SignerName})
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From((double)desired.VatRate));
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(desired.Logo is null?null:
                Convert.ToHexString(SHA256.HashData(desired.Logo))));
        });
        Intent=new(operation,session,Kind,[new(target,SqlWriteValue.From(null),SqlWriteValue.From(digest))],
            protocolEpoch:cursor.ProtocolEpoch);
    }

    // Existing trusted FKs guarantee there are no dangling document owners
    // that could silently attach to a newly allocated ID. No scans or locks of
    // existing contracts/agreements are needed. Both are part of schema32.
    internal const string NativeCreationShapeSql="""
        SELECT CASE WHEN EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.companies',N'U')
              AND name=N'id' AND is_identity=1)
            AND NOT EXISTS(SELECT 1 FROM (VALUES
                (N'name',N'nvarchar',510),(N'address',N'nvarchar',0),(N'inn_kpp',N'nvarchar',510),
                (N'legal_full',N'nvarchar',0),(N'signer_post',N'nvarchar',256),(N'signer_name',N'nvarchar',256),
                (N'logo',N'varbinary',-1)
            ) wanted(col,typ,len) WHERE NOT EXISTS(SELECT 1 FROM sys.columns c
                WHERE c.object_id=OBJECT_ID(N'dbo.companies',N'U') AND c.name=wanted.col
                  AND c.system_type_id=TYPE_ID(wanted.typ) AND c.user_type_id=c.system_type_id AND c.is_computed=0
                  AND (c.max_length=-1 OR wanted.len<>-1 AND c.max_length>=wanted.len)))
            AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.companies',N'U')
                AND name=N'order' AND system_type_id IN(TYPE_ID(N'int'),TYPE_ID(N'bigint'))
                AND user_type_id=system_type_id AND is_computed=0)
            AND NOT EXISTS(SELECT 1 FROM (VALUES(OBJECT_ID(N'dbo.contracts',N'U')),(OBJECT_ID(N'dbo.agreements',N'U'))) wanted(id)
                WHERE NOT EXISTS(SELECT 1 FROM sys.foreign_keys f
                    JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
                    JOIN sys.columns p ON p.object_id=k.parent_object_id AND p.column_id=k.parent_column_id
                    JOIN sys.columns c ON c.object_id=k.referenced_object_id AND c.column_id=k.referenced_column_id
                    WHERE f.parent_object_id=wanted.id AND f.referenced_object_id=OBJECT_ID(N'dbo.companies',N'U')
                    AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0 AND p.name=N'company_id' AND c.name=N'id'
                    AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns other WHERE other.constraint_object_id=f.object_id
                        AND other.constraint_column_id<>k.constraint_column_id)))
        THEN 1 ELSE 0 END;
        """;
    internal static bool ReviewedNativeShape(SqlConnection conn,SqlTransaction tx,bool contactShapeProven=false)
    {
        if(!contactShapeProven && !SqlCompanyContactCommand.ReviewedShape(conn,tx)) return false;
        using var cmd=new SqlCommand(NativeCreationShapeSql,conn,tx);
        return Equals(cmd.ExecuteScalar(),1);
    }
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)=>ReviewedShape(conn,tx,false);
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx,bool contactShapeProven)
    {
        if(!ReviewedNativeShape(conn,tx,contactShapeProven)) return false;
        using var slot=new SqlCommand("SELECT CASE WHEN "+SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate+
            " THEN 1 ELSE 0 END;",conn,tx);
        return Equals(slot.ExecuteScalar(),1);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Требуется исходная команда создания.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // Serialize only creation/order allocation, not contact edits or
        // existing contracts. The identity itself belongs to SQL.
        return new([new(new(SqlWriteEntity.Company,1,SqlWriteScopeRole.Structure,"company_creation"),SqlWriteLockMode.Exclusive)]);
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(!ReviewedShape(conn,tx)) throw new SqlWriteDependencyException("Не подтверждена структура создания организации.");
    }
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Создание требует подтверждения журнала.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // Legacy appends at current list.Count, with ID as tie-breaker.
        // Creation scope serializes this read with other creates; use current
        // committed count rather than stale displayed order.
        using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.companies WITH(READCOMMITTEDLOCK);",conn,tx);
        var insert=desired with { Order=checked((int)SqlInteger.RequireInt64(count.ExecuteScalar())) };
        SqlWriteReceipt? receipt=null;
        var id=SqlServerWorkspaceReferenceWrites.ApplyCompanySave(conn,tx,insert,created=>
        {
            SqlServerWorkspaceReferenceWrites.RecordCompanyCreation(conn,tx,created,insert.Name);
            var change=intent.Changes.Single();
            receipt=new(intent,[new(change.Target,change.Expected,change.Desired)])
                { GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[created]) };
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        });
        // The reused writer checks every inserted field after the callback,
        // i.e. after audit and journal. Verify exact generated ID as well.
        if(receipt?.GeneratedIdentity is not { } generated ||
            SqlWriteGeneratedIds.Read(conn,tx,intent,1,default) is not { } stored ||
            !stored.AsSpan().SequenceEqual(generated) || DecodeConfirmedId(stored,generated)!=id)
            throw new DBConcurrencyException("Не подтверждён ID созданной организации.");
        return receipt;
    }
    internal long DecodeConfirmedId(byte[]? stored,byte[]? acknowledged)
    {
        if(stored is null || acknowledged is not null && !stored.AsSpan().SequenceEqual(acknowledged))
            throw new InvalidDataException("Не подтверждён ID новой организации.");
        return SqlWriteGeneratedIds.Decode(stored,Intent,FixtureNonce,1).Single();
    }
    internal long ReadConfirmedId(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt,CancellationToken token)=>
        DecodeConfirmedId(SqlWriteGeneratedIds.Read(conn,tx,Intent,1,token),receipt.GeneratedIdentity);
}
