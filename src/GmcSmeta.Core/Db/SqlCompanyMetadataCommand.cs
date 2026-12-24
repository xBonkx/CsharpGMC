using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Full native editor only for an unused organization. Referenced company
// master records remain contact-only: legal snapshot/export semantics differ.
internal sealed class SqlCompanyMetadataCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_company_metadata";
    internal SqlCompanyContactCommand.Basis Original { get; }
    internal SqlCompanyContactCommand.NativeRow Desired { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly SqlServerWorkspaceNavigation.CompanyEntry input;

    // Overlay the editor on its exact native source, not a second projection.
    // Unchanged display blanks preserve SQL NULL; VAT and order preserve width
    // and bits; logo stays the existing original bytes unless actually edited.
    internal static SqlCompanyContactCommand.NativeRow EditorImage(SqlCompanyContactCommand.Basis basis,
        SqlServerWorkspaceNavigation.CompanyEntry editor)
    {
        var old=basis.Item;
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(basis.Nonce) ||
            basis.Cursor.IsPartial || old.Id<=0 || editor.Id!=old.Id ||
            old.Form is not { } form || form.Vat.Value is not (null or double) ||
            form.Order.Value is not (null or int or long))
            throw new SqlWriteDependencyException("Недоступны точные исходные реквизиты организации.");
        var name=editor.Name==old.Name?old.Name:editor.Name.Trim();
        WorkspaceReferencePolicy.ValidateCompany(editor with { Name=name });
        static string? Text(string? original,string value)=>value==(original??"")?original:value;
        var displayedVat=form.Vat.Value is double raw?Convert.ToDecimal(raw):0m;
        var after=form with {
            Address=Text(form.Address,editor.Address),InnKpp=Text(form.InnKpp,editor.InnKpp),
            Vat=editor.VatRate==displayedVat?form.Vat:SqlWriteValue.From((double)editor.VatRate),
            LegalFull=Text(form.LegalFull,editor.LegalFull),SignerPost=Text(form.SignerPost,editor.SignerPost),
            SignerName=Text(form.SignerName,editor.SignerName),LogoDigest=SqlCompanyContactCommand.LogoDigest(editor.Logo)
        };
        return SqlCompanyContactCommand.WithForm(old.Id,name,Text(old.Phone,editor.Phone),Text(old.Email,editor.Email),after);
    }

    private SqlCompanyMetadataCommand(SqlCompanyContactCommand.Basis basis,SqlCompanyContactCommand.NativeRow desired,
        SqlServerWorkspaceNavigation.CompanyEntry editor,Guid operation,Guid session)
    {
        Original=basis;
        Desired=desired;
        input=editor with { Name=desired.Name,Logo=editor.Logo?.ToArray() };
        Intent=new(operation,session,Kind,[new(new(SqlWriteEntity.Company,basis.Item.Id,"company_metadata"),
            SqlWriteValue.From(SqlCompanyContactCommand.FullDigest(basis.Item)),
            SqlWriteValue.From(SqlCompanyContactCommand.FullDigest(desired)))],protocolEpoch:basis.Cursor.ProtocolEpoch);
    }
    internal static SqlCompanyMetadataCommand? FromEditor(SqlCompanyContactCommand.Basis basis,
        SqlServerWorkspaceNavigation.CompanyEntry editor,Guid operation,Guid session)
    {
        var desired=EditorImage(basis,editor);
        return desired==basis.Item?null:new(basis,desired,editor,operation,session);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Требуется исходная команда реквизитов.");
    }
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)=>ReviewedShape(conn,tx,false);
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx,bool contactShapeProven,bool inboundIndexesProven=false)=>
        SqlCompanyCreateCommand.ReviewedColumns(conn,tx,contactShapeProven) &&
        (inboundIndexesProven || SqlCompanyReferenceRanges.Indexed(SqlCompanyReferenceRanges.ReadProof(conn,tx,requireIndexes:true)));
    internal static bool EnsureRequiredRanges(SqlConnection conn,SqlTransaction tx,bool contactShapeProven=false)=>
        SqlCompanyCreateCommand.ReviewedColumns(conn,tx,contactShapeProven) &&
        SqlCompanyReferenceRanges.Ensure(conn,tx,requireIndexes:true);
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new([new(new(SqlWriteEntity.Company,Original.Item.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)]);
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(!SqlCompanyCreateCommand.ReviewedColumns(conn,tx))
            throw new SqlWriteDependencyException("Не подтверждена структура реквизитов организации.");
    }
    internal void RequireCurrent(SqlCompanyContactCommand.NativeRow? current)
    {
        if(current!=Original.Item)
            throw new SqlWriteDependencyException("Реквизиты организации изменились. Сохранение отменено.");
    }
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Реквизиты требуют подтверждения журнала.");
    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var references=SqlCompanyReferenceRanges.ReadProof(conn,tx,requireIndexes:true);
        if(!SqlCompanyReferenceRanges.Indexed(references))
            throw new SqlWriteDependencyException("Не подтверждены адресные связи организаций.");
        RequireCurrent(SqlCompanyContactCommand.ReadNativeLocked(conn,tx,Original.Item.Id));
        SqlCompanyReferenceRanges.RequireUnused(conn,tx,references,Original.Item.Id,"Организация уже используется документами. Реквизиты не изменены.");
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        // The reused SQL writer compares every exact native bound field before
        // and after the callback (audit+journal); no second full logo read.
        SqlServerWorkspaceReferenceWrites.ApplyCompanySave(conn,tx,input,saved=>
        {
            SqlServerWorkspaceReferenceWrites.RecordCompanyMetadata(conn,tx,saved,input.Name);
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            SqlCompanyReferenceRanges.RequireUnused(conn,tx,references,saved,"Организация уже используется документами. Реквизиты не изменены.");
        },nativeForm:Desired);
        return receipt;
    }
    internal bool Matches(SqlCompanyContactCommand.Basis current)=>
        current.Nonce==FixtureNonce && current.Cursor.IsCompletedContinuationOf(Original.Cursor) &&
        current.Item==Desired;
}
