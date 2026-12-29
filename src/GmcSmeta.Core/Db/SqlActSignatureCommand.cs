using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Explicit lifecycle change for an ordinary legal act. Confirm the
/// complete displayed signing projection under the document/act fences, then
/// reuse the ordinary signature DML and audit. No global revision, commit or
/// automatic cell inverse; reopening requires fresh explicit confirmation.</summary>
internal sealed class SqlActSignatureCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_act_signature";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal sealed record Original(SqlActChargeOriginal Header,string Digest,string AuditText,int LineCount,
        SqlServerKsContractScope.Scope? LegalScope=null,bool HasExtras=false,string? DeletionLinesDigest=null,
        string? NativeLinesDigest=null,string? ReviewedContentDigest=null,long GrossAdjustmentCents=0,
        SqlServerKsContractScope.Scope? SignatureLegalScope=null)
    {
        internal SqlActChargeCommand.LinkedInitialNativeGraph? LegalNativeGraph { get; init; }
        internal bool RequiresEditableSpecialDraft =>
            GrossAdjustmentCents!=0 && Header.Identity.SpecialForm is not null;
    }
    internal long ReceiptGrossAdjustmentCents => original.GrossAdjustmentCents;
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;
    private readonly bool desired;
    private static SqlWriteTarget Target(long actId)=>new(SqlWriteEntity.Act,actId,"signed");

    private SqlActSignatureCommand(string nonce,Original original,Guid operation,Guid session,bool desired)
    {
        FixtureNonce=nonce; this.original=original; this.desired=desired;
        var h=original.Header;
        var settings=h.SignatureFinancialSettings ??
            throw new ArgumentException("Exact reviewed signature financial settings required.",nameof(original));
        var changes=new List<SqlWriteChange>
        {
            new(Target(h.ActId),SqlWriteValue.From(h.Identity.Signed),SqlWriteValue.From(desired))
        };
        var rate=ResultRate(h.Identity,desired);
        if(!SqlWriteValue.From(rate).Equals(SqlWriteValue.From(h.Identity.Discount)))
            changes.Add(new(new(SqlWriteEntity.Act,h.ActId,"discount_percent"),
                SqlWriteValue.From(h.Identity.Discount),SqlWriteValue.From(rate)));
        Intent=new(operation,session,FixtureKind,changes,
            h.Dependencies().Append(new(SqlActChargeCommand.Target(h),h.Value))
                .Concat(SqlActChargeOriginal.UnselectedFields([h.Field]).Select((field,index)=>
                    new SqlWriteExpectation(new(SqlWriteEntity.Act,h.ActId,SqlActChargeOriginal.Column(field)),
                        h.UnselectedAmounts[index])))
                .Append(new(new(SqlWriteEntity.Act,h.ActId,"signature_snapshot"),
                    SqlWriteValue.From(original.SignatureLegalScope is { } legal
                        ? Digest(new { original.Digest,settings.VatRateBits,settings.RowsExact,Legal=LegalDigest(legal),
                            h.ExtraFinancialStorageDigest })
                        : Digest(new { original.Digest,settings.VatRateBits,settings.RowsExact }))))
                .Append(new(new(SqlWriteEntity.Act,h.ActId,"signature_native_lines"),
                    SqlWriteValue.From(original.NativeLinesDigest)))
                .Append(new(new(SqlWriteEntity.Act,h.ActId,"signature_reviewed_content"),
                    SqlWriteValue.From(original.ReviewedContentDigest)))
                .Append(new(new(SqlWriteEntity.Act,h.ActId,"signature_native_peers"),
                    SqlWriteValue.From(original.LegalNativeGraph is null ? null : Digest(original.LegalNativeGraph)))),protocolEpoch:h.Identity.Epoch);
        // Signature reads the entire displayed act and its current audit
        // dependencies. Other document edits keep the usual shared fences.
        var shared=SqlActChargeCommand.SharedScopeRequests(h);
        // Draft discount policy also depends on the native object name.
        if(original.RequiresEditableSpecialDraft)
            shared=shared.Append(new(new(SqlWriteEntity.Object,h.Identity.ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
        if(original.SignatureLegalScope is { } legalScope)
        {
            // The same legal fences as the KS-3 group writer: no companion
            // write or new annex can alter reviewed totals during signing.
            shared=shared
                .Append(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive))
                .Concat(legalScope.Documents.Select(d=>new SqlWriteScopeRequest(
                    new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)));
        }
        scope=new(shared
            .Append(new(new(SqlWriteEntity.Contract,h.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
            .Append(new(new(SqlWriteEntity.Act,h.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
            .Concat(Intent.Expectations.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Concat(Intent.Changes.Select(change=>SqlPlainPositionRead.FieldScope(change.Target,SqlWriteLockMode.Exclusive))));
    }

    private static double ResultRate(SqlActChargeOriginal.Scope identity,bool signed)=>
        DiscountPolicy.InheritsContractRate(signed,identity.DiscountOverride,identity.ManualTotalCents)
            ? identity.ContractDiscount : identity.Discount;

    internal static Original FromProjection(SqlConnection conn,SqlTransaction tx,long contractId,long actId,
        SqlServerActs.ActInfo act,SqlServerActs.ActDetails details,SqlServerActs.ActSheetData sheet,
        CancellationToken token=default,bool includeAudit=true,bool captureDeletion=true,
        bool captureSignatureLinkedFinancial=false,bool forDeletion=false,SqlKsReadModel? readModel=null)
    {
        if(act.Id!=actId || details.Id!=actId || act.ContractId!=contractId || details.ContractId!=contractId ||
            act.Signed!=details.Signed || details.ContractLocked)
            throw new SqlWriteDependencyException("Exact displayed signature target required.");
        var lines=sheet.Positions.Where(p=>p.LineId is not null).ToArray();
        if(lines.Length!=act.Lines || lines.Select(p=>p.LineId).Distinct().Count()!=lines.Length)
            throw new SqlWriteDependencyException("Отображён не весь состав строк КС-2.");
        var hasExtras=lines.Any(p=>p.OutOfKp);
        if(captureSignatureLinkedFinancial && captureDeletion)
            throw new ArgumentException("Linked signature evidence cannot admit deletion.");
        var header=ReadHeader(conn,tx,contractId,actId,act.Signed,hasExtras,act.GrossAdjustmentCents,token,
            captureSignatureLinkedFinancial,readModel);
        if(header.Identity.ActNumber!=act.Number || header.Identity.Date!=act.Date ||
            header.Identity.Form!=sheet.Form)
            throw new SqlWriteDependencyException("Signature projection identity changed.");
        token.ThrowIfCancellationRequested();
        var digest=ProjectionDigest(act,details,sheet);
        var audit=includeAudit ? KsPreSignAudit.Check(sheet.Positions).Format() : "";
        token.ThrowIfCancellationRequested();
        // Group deletion needs the exact financial overview; ordinary signing
        // and cell writes do not acquire a second financial dependency.
        var legal=!captureSignatureLinkedFinancial && includeAudit && !act.Signed && header.Identity.ExplicitGroup is not null
            ? SqlServerKsContractScope.Read(conn,contractId,32,token,tx,requireOverview:true,readModel:readModel) : null;
        SqlServerKsContractScope.Scope? signatureLegal=null;
        if(captureSignatureLinkedFinancial)
        {
            signatureLegal=ReadLinkedSignatureLegal(conn,tx,header,token,readModel);
            var linkedAct=signatureLegal.Acts.Single(a=>a.Id==actId);
            if((linkedAct with { SourceName="",ExplicitKs3Group=null,ExplicitKs3Date=null,
                Ks3OrderGroup=null,Ks3OrderIndex=null })!=act)
                throw new SqlWriteDependencyException("Просмотренные суммы КС-2 не совпадают со связанным составом КС-3.");
        }
        var original=new Original(header,digest,audit,act.Lines,legal,hasExtras,
            ReviewedContentDigest:ReviewedContentDigest(details,sheet),GrossAdjustmentCents:act.GrossAdjustmentCents,
            SignatureLegalScope:signatureLegal)
        {
            LegalNativeGraph=signatureLegal is null ? null : SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,signatureLegal,actId,token,signature:true)
        };
        if(!forDeletion && original.RequiresEditableSpecialDraft && (!details.SupportsAdjustment ||
            header.Identity.SpecialForm!.Key=="dns"))
            throw new SqlWriteDependencyException("Нет допустимой корректировки черновика особой формы КС-2.");
        if(!includeAudit) return original;
        // The display rounds quantities; bind the exact persisted rows to the same
        // Snapshot as the pre-sign audit (including already signed acts).
        // If deletion evidence is requested here, reuse its native witness.
        if(captureDeletion && !act.Signed && act.GrossAdjustmentCents==0)
        {
            var captured=SqlActLifecycleCommand.CaptureDeletionEvidence(conn,tx,original,token);
            return captured with { NativeLinesDigest=captured.DeletionLinesDigest };
        }
        return original with { NativeLinesDigest=SqlActLifecycleCommand.ReadNativeDeletionLines(
            conn,tx,actId,act.Lines,token) };
    }

    // The existing group reader returns all native charges in one SELECT,
    // including NULL and derived amounts that must not change on signing.
    private static SqlActChargeOriginal ReadHeader(SqlConnection conn,SqlTransaction tx,long contractId,
        long actId,bool signed,bool hasExtras,long grossAdjustmentCents,CancellationToken token=default,
        bool captureSignatureLinkedFinancial=false,SqlKsReadModel? readModel=null)=>
        SqlActChargeOriginal.ReadGroup(conn,tx,contractId,actId,[SqlActChargeField.Pnr],token,
            requireUnstaged:false,expectedSigned:signed,allowExtras:hasExtras,captureUnselected:true,
            allowSpecialForms:true,expectedGrossAdjustmentCents:grossAdjustmentCents,allowAdjustedSpecialForms:true,
            captureSignatureFinancialSettings:true,captureSignatureLinkedFinancial:captureSignatureLinkedFinancial,readModel:readModel).Single();

    // Explicit membership affects the legal report even when there are no
    // opening/deduction keys. The strict header proves the selected membership,
    // but not the reviewed peer amounts after a signature/journal trigger.
    internal static bool NeedsLinkedSignatureGraph(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal.Scope header,CancellationToken token=default) =>
        (header.Form.Length==0 && header.ExplicitGroup is not null) ||
        HasHistoricalSignatureOpening(conn,tx,header,token);

    internal static bool HasHistoricalSignatureOpening(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal.Scope header,CancellationToken token=default)
    {
        // Legacy opening keys use .NET Trim. The shared SQL 2012 predicate
        // strips only spaces; verify the missing key only for that edge.
        var number=header.BaseNumber??header.DocumentNumber;
        var trimmed=number.Trim();
        if(trimmed==number.Trim(' ')) return false;
        using var command=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN EXISTS (SELECT 1 FROM dbo.meta WHERE [key]=@key) THEN 1 ELSE 0 END);
            """,conn,tx);
        command.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=SqlServerKsContractScope.OpeningKey(header.ObjectId,trimmed);
        return SqlReadCancellation.Scalar(command,token) is true;
    }

    private static SqlServerKsContractScope.Scope ReadLinkedSignatureLegal(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal header,CancellationToken token=default,SqlKsReadModel? readModel=null)
    {
        // A completed three-key read can be empty (null digest). Only a missing
        // snapshot means we have no evidence about the linked financial keys.
        if(header.ExtraFinancialStorageValues is null)
            throw new SqlWriteDependencyException("Нет точных связанных финансовых данных КС-3.");
        var scope=SqlServerKsContractScope.Read(conn,header.Identity.ContractId,32,token,tx,requireOverview:true,readModel:readModel);
        if(scope.LegalAgreementId!=header.Identity.AgreementId || scope.Storage is null ||
            scope.AgreementNumber!=(header.Identity.BaseNumber??header.Identity.DocumentNumber).Trim() ||
            scope.Acts.Count(a=>a.Id==header.ActId && a.ContractId==header.Identity.ContractId)!=1)
            throw new SqlWriteDependencyException("Принадлежность КС-2 к составу КС-3 изменилась.");
        return scope;
    }

    private static string LegalDigest(SqlServerKsContractScope.Scope scope)=>Digest(new {
        scope.SelectedDocumentId,scope.LegalAgreementId,scope.AgreementNumber,scope.Documents,scope.Acts,
        scope.Storage,scope.Opening,scope.InitialCosts,scope.ExplicitGroups,
        Optional=scope.OptionalDeductionsActIds.OrderBy(x=>x) });

    internal static SqlServerKsContractScope.Scope ProjectLinkedSignature(SqlServerKsContractScope.Scope before,
        long actId,bool signed,decimal discount)
    {
        // ActList provides the authoritative legacy material/charge values
        // already rounded with the active rules. Derive only the one changed
        // payable using the very same function as ActsOfDocuments.
        var selected=before.Acts.Single(a=>a.Id==actId);
        var amounts=KsFinancialPolicy.Calculate(selected.Materials,selected.Smr,selected.Transport,selected.Pnr,
            selected.VatRate,selected.VatOnTop,selected.GrossAdjustmentCents,discount,selected.ManualTotalCents);
        return before with { Acts=before.Acts.Select(a=>a.Id!=actId ? a :
            a with { Signed=signed,DiscountPercent=discount,Total=amounts.Gross,Vat=amounts.Vat,Ks3Net=amounts.Ks3Net }).ToArray() };
    }

    private static bool MatchesLinkedSignatureAfter(SqlServerKsContractScope.Scope before,
        SqlActChargeOriginal beforeHeader,SqlActChargeOriginal after,
        SqlServerKsContractScope.Scope current,bool signed,double rate)
    {
        if(before.Storage is null || current.Storage is null ||
            after.ExtraFinancialStorageDigest!=beforeHeader.ExtraFinancialStorageDigest) return false;
        // Only project the intentional change to the selected act. The other
        // signed historical ActInfo values are retained exactly, not recalculated.
        var discount=decimal.Parse(rate.ToString("R",CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture);
        var expected=ProjectLinkedSignature(before,beforeHeader.ActId,signed,discount);
        return SqlServerKsContractScope.MatchesGroupWrite(expected,current);
    }

    private static void RequireLinkedSignatureAfter(SqlConnection conn,SqlTransaction tx,
        SqlServerKsContractScope.Scope before,SqlActChargeOriginal beforeHeader,SqlActChargeOriginal after,
        bool signed,double rate)
    {
        if(!MatchesLinkedSignatureAfter(before,beforeHeader,after,ReadLinkedSignatureLegal(conn,tx,after),signed,rate))
            throw new InvalidDataException("После подписи изменился связанный финансовый состав КС-3.");
    }

    // The publication Snapshot already contains the same native line,
    // reviewed content, VAT/rounding and legal graph as terminal signing.
    // A changed signed peer must not be hidden by an equal local flag.
    // No fresh graph means the existing SQL observation is still required.
    internal bool? MatchLinkedSignatureReadback(long contract,long act,SqlWriteScopePlan plan,
        SqlWriteReceipt receipt,Original? fresh)
    {
        var h=original.Header; var identity=h.Identity;
        if(original.SignatureLegalScope is not {Storage:not null} before || original.LegalNativeGraph is null ||
            fresh is not {SignatureLegalScope:{Storage:not null} current,LegalNativeGraph:not null} ||
            original.NativeLinesDigest is null || original.ReviewedContentDigest is null ||
            fresh.NativeLinesDigest is null || fresh.ReviewedContentDigest is null ||
            h.ActId!=act || identity.ContractId!=contract || fresh.Header.ActId!=act ||
            fresh.Header.Identity.Epoch!=identity.Epoch || fresh.Header.Identity.ContractId!=contract ||
            fresh.Header.Identity.AgreementId!=identity.AgreementId || fresh.Header.Identity.ObjectId!=identity.ObjectId ||
            before.SelectedDocumentId!=contract || current.SelectedDocumentId!=contract ||
            before.LegalAgreementId!=identity.AgreementId || current.LegalAgreementId!=identity.AgreementId ||
            receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
            receipt.RequestFingerprint!=Intent.RequestFingerprint || receipt.Changes.Count!=Intent.Changes.Count ||
            !plan.TryGetMode(new(SqlWriteEntity.Object,identity.ObjectId,SqlWriteScopeRole.State),out _) ||
            !plan.TryGetMode(new(SqlWriteEntity.Agreement,identity.AgreementId,SqlWriteScopeRole.Aggregate),out var aggregate) ||
            aggregate!=SqlWriteLockMode.Exclusive ||
            !plan.TryGetMode(new(SqlWriteEntity.Agreement,identity.AgreementId,SqlWriteScopeRole.Membership),out var membership) ||
            membership!=SqlWriteLockMode.Exclusive ||
            !plan.TryGetMode(new(SqlWriteEntity.Act,act,SqlWriteScopeRole.State),out var actMode) ||
            actMode!=SqlWriteLockMode.Exclusive ||
            before.Documents.Any(d=>!plan.TryGetMode(new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.State),out var mode) ||
                mode!=SqlWriteLockMode.Exclusive)) return null;
        var rate=ResultRate(identity,desired);
        var expected=identity with {Signed=desired,Discount=rate};
        var after=fresh.Header;
        return after.Identity.SameNative(expected) && after.Value.Equals(h.Value) &&
            after.UnselectedAmounts.SequenceEqual(h.UnselectedAmounts) &&
            after.SignatureFinancialSettings==h.SignatureFinancialSettings &&
            fresh.NativeLinesDigest==original.NativeLinesDigest && fresh.ReviewedContentDigest==original.ReviewedContentDigest &&
            fresh.HasExtras==original.HasExtras && fresh.LineCount==original.LineCount &&
            fresh.GrossAdjustmentCents==original.GrossAdjustmentCents &&
            fresh.LegalNativeGraph==original.LegalNativeGraph &&
            MatchesLinkedSignatureAfter(before,h,after,current,desired,rate);
    }

    internal static string ProjectionDigest(SqlServerActs.ActInfo act,SqlServerActs.ActDetails details,
        SqlServerActs.ActSheetData sheet)
    {
        // Streaming hash of the same stable ordered rows, headers and totals
        // already loaded by the UI. No duplicate retained sheet or huge JSON
        // string in the journal. Reference maps derive from these same rows.
        return Digest(new { Act=act,Details=details,sheet.Systems,sheet.Positions,sheet.NumManual,sheet.Form });
    }

    // The signature and inherited discount are the only intended changes.
    // Native rates are checked separately by the shared exact header proof.
    // Preserve the reviewed sheet and remaining displayed details after audit.
    internal static string ReviewedContentDigest(SqlServerActs.ActDetails details,SqlServerActs.ActSheetData sheet) =>
        Digest(new { Details=details with { Signed=false,DiscountPercent=0m },
            sheet.Systems,sheet.Positions,sheet.NumManual,sheet.Form });

    internal static string Digest<T>(T value) => SqlWriteFingerprint.ComputeJsonEvidence(value);

    internal static Original Read(SqlConnection conn,SqlTransaction tx,long contractId,long actId,
        CancellationToken token=default,bool includeAudit=true,bool captureDeletion=true,
        bool captureSignatureLinkedFinancial=false,bool forDeletion=false)
    {
        var details=SqlServerActs.ReadDetails(conn,actId,token,tx,32);
        var (act,sheet)=SqlServerActs.ReadReviewSheet(conn,tx,contractId,actId,token,
            "Act no longer belongs to the reviewed document.");
        return FromProjection(conn,tx,contractId,actId,act,details,sheet,token,includeAudit,captureDeletion,
            captureSignatureLinkedFinancial,forDeletion);
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,long actId,
        CancellationToken token=default)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var reviewed=Read(conn,tx,contractId,actId,ct,captureDeletion:false,captureSignatureLinkedFinancial:true);
            return reviewed.Header.Identity.Signed ? reviewed : SqlActLifecycleCommand.CaptureDeletionEvidence(conn,tx,reviewed,ct);
        },token);

    internal static SqlActSignatureCommand CreateOwnedSchema32(string nonce,Original original,Guid operation,
        Guid session,bool desired)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || original.Header.Identity.Signed==desired ||
            string.IsNullOrEmpty(original.NativeLinesDigest) || string.IsNullOrEmpty(original.ReviewedContentDigest))
            throw new ArgumentException("Exact owned signature transition required.");
        return new(nonce,original,operation,session,desired);
    }

    // The ordinary header reader does not return these two native settings.
    // Read just the selected row on either side of the rare signature DML;
    // normal editor loads and refreshes do not pay for this proof.
    private static (long? VatRateBits,bool? RowsExact) ReadNativeFinancialSettings(
        SqlConnection conn,SqlTransaction tx,long contractId,long actId)
    {
        using var command=new SqlCommand("""
            SELECT c.vat_rate,a.rows_exact
            FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
            WHERE a.id=@act AND c.id=@contract;
            """,conn,tx);
        command.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        command.Parameters.Add("@contract",SqlDbType.BigInt).Value=contractId;
        using var reader=command.ExecuteReader();
        return DecodeNativeFinancialSettings(reader);
    }

    internal static (long? VatRateBits,bool? RowsExact) DecodeNativeFinancialSettings(DbDataReader reader)
    {
        if(reader.FieldCount!=2 || !reader.Read())
            throw new InvalidDataException("Missing native signature financial settings.");
        var result=ReadNativeFinancialSettingsValues(reader,0);
        if(reader.Read() || reader.NextResult())
            throw new InvalidDataException("Ambiguous native signature financial settings.");
        return result;
    }

    internal static (long? VatRateBits,bool? RowsExact) ReadNativeFinancialSettingsValues(DbDataReader reader,int vat)
    {
        var rows=vat+1;
        if(rows>=reader.FieldCount || reader.GetName(vat)!="vat_rate" || reader.GetName(rows)!="rows_exact" ||
            reader.GetFieldType(vat)!=typeof(double) || reader.GetFieldType(rows)!=typeof(bool))
            throw new InvalidDataException("Missing native signature financial settings.");
        return (reader.IsDBNull(vat)?null:BitConverter.DoubleToInt64Bits(reader.GetDouble(vat)),
            reader.IsDBNull(rows)?null:reader.GetBoolean(rows));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact signature intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        ApplyCore(conn,tx,intent,record:false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        ApplyCore(conn,tx,intent,record:true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool record)
    {
        RequireIntent(intent);
        var h=original.Header;
        var linked=original.SignatureLegalScope;
        var current=Read(conn,tx,h.Identity.ContractId,h.ActId,includeAudit:false,captureDeletion:linked is null,
            captureSignatureLinkedFinancial:linked is not null);
        if(!current.Header.Identity.SameNative(h.Identity) || !current.Header.Value.Equals(h.Value) ||
            !current.Header.UnselectedAmounts.SequenceEqual(h.UnselectedAmounts) ||
            current.Digest!=original.Digest || current.ReviewedContentDigest!=original.ReviewedContentDigest ||
            current.HasExtras!=original.HasExtras || current.GrossAdjustmentCents!=original.GrossAdjustmentCents ||
            original.NativeLinesDigest!=SqlActLifecycleCommand.ReadNativeDeletionLines(
                conn,tx,h.ActId,original.LineCount))
            throw new SqlWriteDependencyException("КС-2 изменилась после проверки. Обновите акт и подтвердите подпись заново.");
        if(linked is null && NeedsLinkedSignatureGraph(conn,tx,h.Identity))
            throw new SqlWriteDependencyException("Перед подписью нужен проверенный связанный состав КС-3.");
        if(linked is not null && (current.SignatureLegalScope is not { } currentLegal ||
            h.ExtraFinancialStorageDigest!=current.Header.ExtraFinancialStorageDigest ||
            original.LegalNativeGraph!=current.LegalNativeGraph ||
            !SqlServerKsContractScope.MatchesGroupWrite(linked,currentLegal)))
            throw new SqlWriteDependencyException("Связанные суммы КС-3 изменились после просмотра акта.");
        if(original.RequiresEditableSpecialDraft)
        {
            // Both transitions need an admitted editor; a newly signed act
            // must also have a legal path back to an editable draft.
            using var admission=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN EXISTS(
                    SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1
                ) THEN 1 ELSE 0 END);
                """,conn,tx);
            admission.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlActAdjustmentCommand.FixtureKind;
            if(admission.ExecuteScalar() is not true)
                throw new SqlWriteDependencyException("Корректировка черновика особой формы КС-2 не допущена.");
            if(desired)
                RequireEditableDraft(SqlActAdjustmentCommand.Read(conn,tx,h.Identity.ContractId,h.ActId),h.Identity);
        }
        var financialSettings=ReadNativeFinancialSettings(conn,tx,h.Identity.ContractId,h.ActId);
        if(h.SignatureFinancialSettings is not { } reviewedSettings || financialSettings!=reviewedSettings)
            throw new SqlWriteDependencyException("Изменились НДС или округление КС-2. Обновите акт и подтвердите подпись заново.");
        if(SqlServerActs.ApplySignature(conn,tx,h.ActId,h.Identity.ContractId,h.Identity.ActNumber,
            h.Identity.Signed,desired,schema31:true,verifyNativeAudit:true) is { } error)
            throw new SqlWriteDependencyException(error);
        // Reopening an inherited-rate act deliberately refreshes its
        // discount. Signed history and explicit/manual rates stay immutable.
        var expected=h.Identity with { Signed=desired,Discount=ResultRate(h.Identity,desired) };
        var signedTarget=Target(h.ActId);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(change=>change.Target==signedTarget
            ? new SqlWriteAppliedChange(change.Target,SqlWriteValue.From(current.Header.Identity.Signed),
                SqlWriteValue.From(expected.Signed))
            : new SqlWriteAppliedChange(change.Target,SqlWriteValue.From(current.Header.Identity.Discount),
                SqlWriteValue.From(expected.Discount))));
        // This payload is provisional until the exact native postcondition
        // below succeeds after all journal INSERT trigger effects. Executor
        // rollback discards both the signature and the journal on failure.
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        var after=ReadHeader(conn,tx,h.Identity.ContractId,h.ActId,desired,original.HasExtras,original.GrossAdjustmentCents,
            captureSignatureLinkedFinancial:linked is not null);
        if(!after.Identity.SameNative(expected) ||
            !after.Value.Equals(h.Value) || !after.UnselectedAmounts.SequenceEqual(h.UnselectedAmounts) ||
            original.NativeLinesDigest!=SqlActLifecycleCommand.ReadNativeDeletionLines(
                conn,tx,h.ActId,original.LineCount))
            throw new InvalidDataException("Signature changed an unjournaled dependency.");
        // Native lines alone cannot detect an audit-trigger change to a reviewed
        // estimate row, system, issued quantity or act requisites. Reuse the
        // ordinary readers under the same transaction, after recording the journal.
        var afterDetails=SqlServerActs.ReadDetails(conn,h.ActId,transaction:tx,rehearsalSchema:32);
        var afterSheet=SqlServerActs.ActSheet(conn,h.ActId,h.Identity.ContractId,
            snapshotForm:after.Identity.Form,transaction:tx);
        if(ReviewedContentDigest(afterDetails,afterSheet)!=original.ReviewedContentDigest)
            throw new InvalidDataException("Signature changed reviewed content outside the intended fields.");
        if(ReadNativeFinancialSettings(conn,tx,h.Identity.ContractId,h.ActId)!=financialSettings)
            throw new InvalidDataException("Signature changed the native VAT rate or act rounding.");
        if(linked is not null)
        {
            RequireLinkedSignatureAfter(conn,tx,linked,h,after,desired,expected.Discount);
            if(original.LegalNativeGraph!=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,linked,h.ActId,signature:true))
                throw new SqlWriteDependencyException("Подпись изменила точных владельцев или соседние строки КС.");
        }
        else if(HasHistoricalSignatureOpening(conn,tx,h.Identity))
            throw new InvalidDataException("После подписи появился начальный остаток КС-3.");
        if(!desired && original.RequiresEditableSpecialDraft)
        {
            // Prove the reopened act can enter the existing adjustment path
            // under this transaction. Failure must roll back signature and audit.
            var draftInfo=SqlServerActs.ActsOfVersion(conn,h.Identity.ContractId,tx,32)
                .SingleOrDefault(a=>a.Id==h.ActId)
                ?? throw new SqlWriteDependencyException("Не найден черновик особой формы КС-2.");
            var draft=SqlActAdjustmentCommand.FromProjection(conn,tx,h.Identity.ContractId,h.ActId,
                draftInfo,afterDetails,afterSheet);
            RequireEditableDraft(draft,after.Identity);
        }
        return receipt;
    }

    private void RequireEditableDraft(SqlActAdjustmentCommand.Original draft,SqlActChargeOriginal.Scope expected)
    {
        if(!draft.Identity.SameNative(expected) || draft.GrossAdjustmentCents!=original.GrossAdjustmentCents ||
            draft.NativeLinesDigest!=original.NativeLinesDigest)
            throw new SqlWriteDependencyException("Изменились исходные данные для корректировки черновика КС-2.");
    }
}
