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
    private readonly SqlServerAgreementFiles.ScopedOriginal original;
    private readonly SqlServerAgreementFiles.PublishedPdf pdf;
    internal SqlServerAgreementFiles.PublishedPdf Published => pdf;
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
        this.original=original;
        this.pdf=pdf with { Hash=Convert.ToHexString(hash) };
        var target=new SqlWriteTarget(SqlWriteEntity.Agreement,agreementId,"signed_pdf_register");
        Intent=new(operation,session,Kind,[new(target,SqlWriteValue.From(null),Proof(this.pdf))],
            [new(new(SqlWriteEntity.Agreement,agreementId,"pdf_owner"),SqlWriteValue.From(objectId)),
             new(new(SqlWriteEntity.Agreement,agreementId,"pdf_folder"),SqlWriteValue.From(folder))],
            protocolEpoch:original.Cursor.ProtocolEpoch);
        scope=new([
            new(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            // The published file path is bound to the exact current object folder.
            new(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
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

    internal enum PdfReadback { Exact, DifferentHistory, CurrentListDiffers }

    internal PdfReadback AssessConfirmedReadback(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        return AssessReadback(original, snapshot.ScopedPdfHistory?.Original, pdf,
            snapshot.SignedLegalFiles, out _);
    }

    // Only an authoritative same-owner snapshot can retire a journal-confirmed
    // pending file. A history rewind or a later peer change is different from
    // a failed read: show the current list, preserve the file and do not replay.
    internal static PdfReadback AssessReadback(SqlServerAgreementFiles.ScopedOriginal original,
        SqlServerAgreementFiles.ScopedOriginal? current, SqlServerAgreementFiles.PublishedPdf pdf,
        IReadOnlyList<SqlServerAgreementFiles.SignedFile> files,
        out SqlServerAgreementFiles.SignedFile? exact)
    {
        exact = null;
        if(current is null || current.AgreementId != original.AgreementId ||
            current.ObjectId != original.ObjectId || current.Cursor.IsPartial)
            throw new SqlWriteDependencyException("Не подтверждён исходный договор PDF.");
        if(!current.Cursor.IsCompletedContinuationOf(original.Cursor))
            return PdfReadback.DifferentHistory;
        var matches = files.Where(file => file.Id > 0 &&
            file.Name == pdf.Name && file.Path == pdf.Path && file.Hash == pdf.Hash).Take(2).ToArray();
        if (matches.Length != 1) return PdfReadback.CurrentListDiffers;
        exact = matches[0];
        return PdfReadback.Exact;
    }

    internal SqlServerAgreementFiles.SignedFile RequireReadback(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
        if (AssessReadback(original, snapshot.ScopedPdfHistory?.Original, pdf,
                snapshot.SignedLegalFiles, out var exact) != PdfReadback.Exact)
            throw new SqlWriteDependencyException("Подтверждённая регистрация PDF не видна в карточке.");
        return exact!;
    }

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

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,out _);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        var receipt=ApplyCore(conn,tx,intent,out var inserted);
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        // The provisional journal insert can run triggers. Verify the exact
        // physical row (not a by-hash substitute) and its active legal owner
        // after that insert, while the caller can still roll everything back.
        SqlServerAgreementFiles.CheckOwner(conn,tx,agreementId,objectId,folder);
        SqlServerAgreementFiles.RequireRegisteredPdf(conn,tx,agreementId,inserted);
        return receipt;
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,
        out SqlServerAgreementFiles.SignedFile inserted)
    {
        RequireIntent(intent);
        inserted=SqlServerAgreementFiles.ApplyRegistration(conn,tx,agreementId,pdf);
        var actual=new SqlServerAgreementFiles.PublishedPdf(inserted.Name,inserted.Path,inserted.Hash!);
        return new(intent,[new(intent.Changes.Single().Target,SqlWriteValue.From(null),Proof(actual))]);
    }
}
