using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Owned schema32 append-only signed legal PDF registration.
/// The existing publication worker copies and hashes before the queue executes.
/// No file I/O, global revision or fallback inside this adapter.</summary>
internal sealed class SqlAgreementPdfRegisterCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_agreement_pdf_register";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly long agreementId,objectId;
    private readonly string folder;
    private readonly SqlServerAgreementFiles.PublishedPdf pdf;
    private readonly SqlWriteScopePlan scope;

    private SqlAgreementPdfRegisterCommand(string connection,string nonce,SqlServerAgreementFiles.ScopedOriginal original,
        SqlServerAgreementFiles.PublishedPdf pdf,Guid operation,Guid session)
    {
        var archive=SqlServerAgreementFiles.OwnedSignedFolder(connection,nonce,original);
        var hash=SqlServerAgreementFiles.ValidatePublishedPdf(pdf);
        if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(pdf.Path)),archive,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("PDF находится вне папки тестового договора.");
        FixtureNonce=nonce;
        agreementId=original.AgreementId;
        objectId=original.ObjectId;
        folder=original.Folder;
        this.pdf=pdf with { Hash=Convert.ToHexString(hash) };
        var target=new SqlWriteTarget(SqlWriteEntity.Agreement,agreementId,"signed_pdf_register");
        Intent=new(operation,session,Kind,[new(target,SqlWriteValue.From(null),Proof(this.pdf))],
            [new(new(SqlWriteEntity.Agreement,agreementId,"pdf_owner"),SqlWriteValue.From(objectId)),
             new(new(SqlWriteEntity.Agreement,agreementId,"pdf_folder"),SqlWriteValue.From(folder))],
            protocolEpoch:original.Cursor.ProtocolEpoch);
        scope=new([
            new(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,agreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,agreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,agreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,agreementId,SqlWriteScopeRole.Membership,"signed_pdf"),SqlWriteLockMode.Exclusive),
            SqlPlainPositionRead.FieldScope(target,SqlWriteLockMode.Exclusive)
        ]);
    }

    internal static SqlAgreementPdfRegisterCommand Create(string connection,string nonce,
        SqlServerAgreementFiles.ScopedOriginal original,SqlServerAgreementFiles.PublishedPdf pdf,Guid operation,Guid session) =>
        new(connection,nonce,original,pdf,operation,session);

    private static SqlWriteValue Proof(SqlServerAgreementFiles.PublishedPdf pdf)=>
        SqlWriteValue.From(SqlActSignatureCommand.Digest(pdf));

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint)
            throw new ArgumentException("Exact signed PDF registration intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return scope;
    }

    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        SqlServerAgreementFiles.CheckOwner(conn,tx,agreementId,objectId,folder);
    }

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var actual=SqlServerAgreementFiles.ApplyRegistration(conn,tx,agreementId,pdf);
        return new(intent,[new(intent.Changes.Single().Target,SqlWriteValue.From(null),Proof(actual))]);
    }
}
