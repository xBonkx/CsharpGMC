using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Physical deletion of an unused directory entry only. The previous native
// master and both inbound owner ranges are checked in the same transaction.
// Legacy delete has no Undo; a terminal receipt certifies actual absence.
internal sealed class SqlCompanyDeleteCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_company_delete";
    internal SqlCompanyContactCommand.Basis Original { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal SqlCompanyDeleteCommand(SqlCompanyContactCommand.Basis basis,Guid operation,Guid session)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(basis.Nonce) ||
            basis.Cursor.IsPartial || basis.Item.Id<=0 || basis.Item.OwnerDigest.Length!=64)
            throw new SqlWriteDependencyException("Требуется исходная организация.");
        Original=basis;
        // Exact full native row: shared owner digest covers every other
        // physical field, including original VAT and logo; contacts independent
        // for contact edits, but both must match before irreversible deletion.
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            foreach(var value in new[]{basis.Item.OwnerDigest,basis.Item.Phone,basis.Item.Email})
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
        });
        Intent=new(operation,session,Kind,[new(new(SqlWriteEntity.Company,basis.Item.Id,"company_delete"),
            SqlWriteValue.From(digest),SqlWriteValue.From(null))],protocolEpoch:basis.Cursor.ProtocolEpoch);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Требуется исходная команда удаления.");
    }
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)=>ReviewedShape(conn,tx,false);
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx,bool contactShapeProven)=>
        (contactShapeProven||SqlCompanyContactCommand.ReviewedShape(conn,tx)) &&
        SqlCompanyReferenceRanges.Indexed(SqlCompanyReferenceRanges.ReadProof(conn,tx,requireIndexes:true));
    internal static bool EnsureRequiredRanges(SqlConnection conn,SqlTransaction tx,bool contactShapeProven=false)=>
        (contactShapeProven||SqlCompanyContactCommand.ReviewedShape(conn,tx)) &&
        SqlCompanyReferenceRanges.Ensure(conn,tx,requireIndexes:true);

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // Same physical company identity as contact editing, exclusive only
        // for deletion. Other companies and independent document edits are not locked.
        return new([new(new(SqlWriteEntity.Company,Original.Item.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)]);
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(!SqlCompanyContactCommand.ReviewedShape(conn,tx))
            throw new SqlWriteDependencyException("Не подтверждена структура организации.");
    }
    internal void RequireCurrent(SqlCompanyContactCommand.NativeRow? current)
    {
        if(current!=Original.Item)
            throw new SqlWriteDependencyException("Организация изменилась. Удаление отменено.");
    }
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Удаление требует подтверждения журнала.");
    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var references=SqlCompanyReferenceRanges.ReadProof(conn,tx,requireIndexes:true);
        if(!SqlCompanyReferenceRanges.Indexed(references))
            throw new SqlWriteDependencyException("Не подтверждены адресные связи организаций.");
        RequireCurrent(SqlCompanyContactCommand.ReadNativeLocked(conn,tx,Original.Item.Id));
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        // Reuse the legacy DELETE, exact OUTPUT and final SQL check. The
        // common indexed proof is used before DML, after DML, and after journal.
        SqlServerWorkspaceReferenceWrites.ApplyCompanyDelete(conn,tx,Original.Item.Id,()=>
        {
            SqlServerWorkspaceReferenceWrites.RecordCompanyDeletion(conn,tx,Original.Item.Id,Original.Item.Name);
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        },references);
        return receipt;
    }
}
