using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal enum SqlActChargeField { Pnr, Transport, Smr }

/// <summary>Direct KS-2 charge original for an ordinary legal main or explicitly
/// linked annex. Quantity and full-rest callers additionally exclude staged
/// documents. Exact draft act, including validated saved KS-3 membership;
/// ordinary discount and allocation fields are exact dependencies.</summary>
internal sealed class SqlActChargeOriginal
{
    internal sealed record Scope(Guid Epoch,long ObjectId,long ContractId,long AgreementId,string AgreementVersion,
        string DocumentNumber,string Form,string ActNumber,DateTime Date,DateTime From,DateTime To,string SmrMode,
        string DocumentKind,long? BaseContractId,string AnnexNumber,string? BaseNumber,bool Signed,
        string? ExplicitGroup=null,string? GroupFingerprint=null,
        double ContractDiscount=0d,double Discount=0d,bool DiscountOverride=false,
        long ManualTotalCents=-1,string SectionJson="",bool SmrBySystem=false,FormEvidence? SpecialForm=null)
    {
        // The existing SQL header predicate proves this operand. Keep the
        // old serialized header shape for other adapters; charge/quantity
        // intents explicitly bind the newly admitted nonzero operand.
        [System.Text.Json.Serialization.JsonIgnore]
        internal long GrossAdjustmentCents { get; init; }
        [System.Text.Json.Serialization.JsonIgnore]
        internal string? LinkedInitialNet { get; init; }
        // Record equality alone considers +0 and -0 equal. Match the exact
        // native scalar contract used for expectations and receipts.
        internal bool SameNative(Scope other) => this==other &&
            BitConverter.DoubleToInt64Bits(ContractDiscount)==BitConverter.DoubleToInt64Bits(other.ContractDiscount) &&
            BitConverter.DoubleToInt64Bits(Discount)==BitConverter.DoubleToInt64Bits(other.Discount);
    }
    // Direct charges can use an existing exact tag without widening the
    // eligibility of quantity, adjustment, signature or lifecycle writers.
    internal sealed record FormEvidence(long Id,string Key,string Rules,long VatRateBits,bool RowsExact);

    internal static FormEvidence RequireSpecialForm(string form,long id,string key,string rules,double vatRate,bool rowsExact)
    {
        if(id<=0 || string.IsNullOrWhiteSpace(form) || form.Length>32 || form.Trim()!=form ||
            !string.Equals(form,key,StringComparison.Ordinal) || rules.Length>SqlWriteBinaryCodec.MaxTextLength ||
            !double.IsFinite(vatRate) || vatRate<0d || vatRate>100d)
            throw new SqlWriteDependencyException("Нет точных правил особой формы КС.");
        if(rules.Length!=0)
            try
            {
                // The editor enumerates enabled rules, while financial reports use
                // last-property lookup. Reject ambiguous duplicate keys before
                // granting a scoped write; keep exact original JSON evidence.
                using var json=System.Text.Json.JsonDocument.Parse(rules,
                    new System.Text.Json.JsonDocumentOptions { AllowDuplicateProperties=false });
                if(json.RootElement.ValueKind!=System.Text.Json.JsonValueKind.Object)
                    throw new SqlWriteDependencyException("Некорректные правила особой формы КС.");
            }
            catch(System.Text.Json.JsonException)
            { throw new SqlWriteDependencyException("Некорректные правила особой формы КС."); }
        return new(id,key,rules,BitConverter.DoubleToInt64Bits(vatRate),rowsExact);
    }

    internal Scope Identity { get; }
    internal long ActId { get; }
    internal SqlActChargeField Field { get; }
    internal SqlWriteValue Value { get; }
    // Direct charge, extra/signature and reviewed ordinary quantity paths
    // opt in; full graphs separately prove fixed native extra membership.
    internal bool AllowExtras { get; }
    internal IReadOnlyList<SqlWriteValue> UnselectedAmounts { get; }
    // Transaction-local witness count, never a displayed CAS or Undo dependency.
    internal int? NativeLineCount { get; }
    internal static readonly IReadOnlyList<string> RequisiteColumns=Array.AsReadOnly(new[] { "ds_no","ds_date","ds_extra" });
    internal byte[]?[]? NativeRequisites { get; private set; }

    internal static byte[]? ReadRequisite(SqlDataReader reader,int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<byte[]>(ordinal);

    internal static bool SameRequisites(byte[]?[] expected,byte[]?[]? actual) =>
        actual is not null && expected.Length==actual.Length &&
        expected.Zip(actual).All(pair=>pair.First is null ? pair.Second is null :
            pair.Second is not null && pair.First.AsSpan().SequenceEqual(pair.Second));
    // Only signing binds these already selected native values to its reviewed snapshot.
    internal (long? VatRateBits,bool? RowsExact)? SignatureFinancialSettings { get; }
    // Like the DS witness, this describes only collateral storage. Do not
    // bind another editor's KS-3 correction into the extra's CAS or Undo.
    internal string? ExtraFinancialStorageDigest { get; private set; }
    internal IReadOnlyDictionary<string,string?>? ExtraFinancialStorageValues { get; private set; }
    // These grouped originals belong only to the outer quantity transaction.
    internal bool FullRestOnly { get; private set; }
    internal string? OrdinaryInitialSignedPeer { get; private set; }
    internal SqlActChargeCommand.LinkedInitialNativeGraph? DisplayedOpeningGraph { get; private set; }
    // Historical name: the same reporting witness also covers an ordinary
    // legal form carrying KS-3 opening/initial/deduction metadata.
    internal bool SpecialFinancialCharge { get; private set; }
    // False SpecialFinancialCharge also describes a reader that did not check
    // storage. Only the complete editable Snapshot can prove the keys absent.
    internal bool ChargeFinancialStorageAbsent { get; private set; }
    // A group captured by the legacy exact group reader keeps its existing
    // write admission. This optional witness masks all selected mutable
    // charges and is used only for the later publication receipt.
    internal SqlActChargeCommand.LinkedInitialNativeGraph? ReviewedChargeReadbackGraph { get; private set; }

    internal SqlActChargeOriginal WithOrdinaryInitialSignedPeer(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(Identity.LinkedInitialNet is null || Identity.Signed || AllowExtras)
            throw new SqlWriteDependencyException("Нет исходных реквизитов обычной КС-2 для подписанного соседа.");
        OrdinaryInitialSignedPeer=SqlActLifecycleCommand.ReadOrdinaryInitialSignedPeer(
            conn,tx,Identity.ContractId,Identity.AgreementId,token,baseId:Identity.BaseContractId);
        return this;
    }

    private static readonly SqlActChargeField[] ChargeFields = Enum.GetValues<SqlActChargeField>();

    private SqlActChargeOriginal(Scope identity,long actId,SqlActChargeField field,SqlWriteValue value,
        bool allowExtras,IReadOnlyList<SqlWriteValue> unselectedAmounts,int? nativeLineCount=null,
        (long? VatRateBits,bool? RowsExact)? signatureFinancialSettings=null)
    {
        Identity=identity; ActId=actId; Field=field; Value=value; AllowExtras=allowExtras;
        UnselectedAmounts=unselectedAmounts; NativeLineCount=nativeLineCount;
        SignatureFinancialSettings=signatureFinancialSettings;
    }

    internal static string Column(SqlActChargeField field)=>SqlServerActs.ChargeColumn(field.ToString());

    internal static SqlActChargeField[] UnselectedFields(IEnumerable<SqlActChargeField> selection) =>
        ChargeFields.Except(selection).ToArray();

    // Contract calculation mode is not act allocation mode. The ordinary
    // draft stores manual SMR in sum/percent/systems; only pos recalculates
    // the act's stored SMR from its rows. Manual allocations use their
    // dedicated atomic writer; quantities and PNR remain editable.
    internal static bool SupportsMode(SqlActChargeField field,string mode,bool manualSections=false) =>
        ActCommandPolicy.CanEditCharge(field.ToString(),mode,manualSections) &&
        (field!=SqlActChargeField.Smr || mode is "sum" or "percent" or "systems");

    internal static SqlWriteValue Prepare(decimal amount)
    {
        if(!ActCommandPolicy.ValidCharges(null,0m,amount))
            throw new ArgumentOutOfRangeException(nameof(amount),"Недопустимая сумма КС.");
        return SqlWriteValue.From((double)amount);
    }

    internal static Task<SqlActChargeOriginal> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,
        long actId,SqlActChargeField field,CancellationToken token=default)
    {
        _=Column(field);
        if(contractId<=0 || actId<=0) throw new ArgumentOutOfRangeException(nameof(actId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>WithCapturedChargeReadback(conn,tx,
                [Read(conn,tx,contractId,actId,field,ct,allowExtras:true,allowSpecialForms:true)],ct).Single(),token);
    }

    internal static Task<SqlActChargeOriginal[]> CaptureGroupOwnedSchema32Async(string cs,string nonce,long contractId,
        long actId,IEnumerable<SqlActChargeField> fields,CancellationToken token=default)
    {
        var selection=RequireFields(fields);
        if(contractId<=0 || actId<=0) throw new ArgumentOutOfRangeException(nameof(actId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>ReadGroup(conn,tx,contractId,actId,selection,ct,allowExtras:true,allowSpecialForms:true),token);
    }

    private static SqlActChargeOriginal[] WithCapturedChargeReadback(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal[] rows,CancellationToken token)
    {
        var before=rows[0];
        if(rows.Length==1 && before.Identity.SpecialForm is null) return rows;
        // The direct editor already performs this check in ReadEditable.
        // Old exact group capture needs the same evidence, without turning
        // a readback-only proof into the SpecialFinancialCharge write route.
        try
        {
            var storage=ReadChargeFinancialStorage(conn,tx,before.Identity,token);
            var graph=storage is null ? null : SqlActChargeCommand.ReadCapturedChargeReadbackGraph(conn,tx,before,storage,token);
            foreach(var row in rows)
            {
                row.ChargeFinancialStorageAbsent=storage is null;
                row.ReviewedChargeReadbackGraph=graph;
            }
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or ArgumentException or InvalidDataException)
        { /* preserve the old capture and SQL receipt fallback */ }
        return rows;
    }

    private static SqlActChargeField[] RequireFields(IEnumerable<SqlActChargeField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var selection=fields.Take(4).ToArray();
        if(selection.Length is <1 or >3 || selection.Distinct().Count()!=selection.Length ||
            selection.Any(field=>!Enum.IsDefined(field)))
            throw new ArgumentException("Exact bounded act charge selection required.",nameof(fields));
        return selection;
    }

    // Common legal-document admission for charge, quantity and lifecycle
    // commands. Creation also works before the first act exists.
    internal const string DocumentJoins = """
            JOIN dbo.objects o ON o.id=c.object_id
            JOIN dbo.agreements g ON g.id=c.agreement_id AND g.object_id=c.object_id
            LEFT JOIN dbo.contracts b ON b.id=c.base_contract_id
            CROSS JOIN dbo.gmc_write_protocol pm
        """;
    // Common legal ownership; changing a contract article does not change
    // the act's form, initial KS-3 costs or deduction settings. The charge
    // writer retains its narrower business eligibility below.
    internal static readonly string DocumentOwnerEligibility = BuildDocumentOwnerEligibility(allowBlankMain:false);
    internal static readonly string KsDocumentOwnerEligibility = BuildDocumentOwnerEligibility(allowBlankMain:true);

    private static string BuildDocumentOwnerEligibility(bool allowBlankMain)
    {
        // Historical KS groups explicitly permit an empty native MAIN number.
        // Never substitute the new legal-card number: the opening key and
        // previous signed report semantics use the original number verbatim.
        const string blankMain="(c.kind COLLATE Latin1_General_100_BIN2=N'main' AND DATALENGTH(c.kind)=DATALENGTH(N'main') AND DATALENGTH(c.number)=0)";
        var selectedNumber=allowBlankMain ? "(DATALENGTH(c.number)>0 OR "+blankMain+")" : "DATALENGTH(c.number)>0";
        // A numbered supplement uses the historical number of its explicit parent.
        const string blankBase="(c.kind COLLATE Latin1_General_100_BIN2=N'dop' AND DATALENGTH(c.kind)=DATALENGTH(N'dop') AND b.kind COLLATE Latin1_General_100_BIN2=N'main' AND DATALENGTH(b.kind)=DATALENGTH(N'main') AND DATALENGTH(b.number)=0)";
        var baseNumber=allowBlankMain ? "(DATALENGTH(b.number)>0 OR "+blankBase+")" : "DATALENGTH(b.number)>0";
        var siblingNumber=allowBlankMain
            ? "((DATALENGTH(COALESCE(b.number,c.number))>0 AND DATALENGTH(d.number)>0) OR (DATALENGTH(COALESCE(b.number,c.number))=0 AND DATALENGTH(d.number)=0))"
            : "DATALENGTH(d.number)>0";
        return $"""
         AND pm.id=1 AND pm.protocol_version=2 AND o.archived=0 AND g.archived=0
              AND {selectedNumber} AND c.form IS NOT NULL
              AND c.discount_percent BETWEEN 0 AND 100
              AND (c.company_id=g.company_id OR (c.company_id IS NULL AND g.company_id IS NULL))
              AND c.stage_of IS NULL AND c.stage_rest=0
              -- The ordinary legal MAIN may carry its application number (nvarchar(200)).
              -- Its exact value is already captured in Scope/Dependencies; emptiness is not ownership.
              AND ((c.kind=N'main' AND c.base_contract_id IS NULL AND DATALENGTH(c.annex_number) BETWEEN 0 AND 400)
                OR (c.kind=N'dop' AND b.kind=N'main' AND b.object_id=c.object_id
                    AND b.agreement_id=g.id AND b.base_contract_id IS NULL AND b.stage_of IS NULL
                    AND b.stage_rest=0 AND {baseNumber} AND DATALENGTH(b.annex_number) BETWEEN 0 AND 400
                    AND (b.company_id=g.company_id OR (b.company_id IS NULL AND g.company_id IS NULL))
                    AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                        WHERE ml.document_id=b.id AND ml.agreement_id<>g.id)))
              -- Several numbered MAIN applications of one legal contract are valid.
              -- Their historical KS number must remain the same; never infer a
              -- missing base or admit a malformed sibling as an ordinary owner.
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.agreement_id=g.id
                  AND d.kind=N'main' AND d.id<>COALESCE(b.id,c.id)
                  AND NOT EXISTS(SELECT 1 WHERE d.kind COLLATE Latin1_General_100_BIN2=N'main'
                      AND DATALENGTH(d.kind)=DATALENGTH(N'main') AND d.object_id=c.object_id
                      AND d.base_contract_id IS NULL AND d.stage_of IS NULL AND d.stage_rest=0
                      AND d.form IS NOT NULL AND DATALENGTH(d.annex_number) BETWEEN 0 AND 400
                      AND {siblingNumber}
                      AND DATALENGTH(LTRIM(RTRIM(d.number)))=DATALENGTH(LTRIM(RTRIM(COALESCE(b.number,c.number))))
                      AND LTRIM(RTRIM(d.number)) COLLATE Latin1_General_100_BIN2=
                          LTRIM(RTRIM(COALESCE(b.number,c.number))) COLLATE Latin1_General_100_BIN2
                      AND (d.company_id=g.company_id OR (d.company_id IS NULL AND g.company_id IS NULL))
                      AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                          WHERE ml.document_id=d.id AND ml.agreement_id<>g.id)
                      AND NOT EXISTS(SELECT 1 FROM dbo.meta m
                          WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),d.id))))
              AND (@unstaged=0 OR NOT EXISTS(SELECT 1 FROM dbo.contracts d
                  WHERE d.stage_of=c.id OR d.stage_of=b.id))
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                  WHERE ml.document_id=c.id AND ml.agreement_id<>c.agreement_id)
              AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key] IN
                 (N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id),
                  N'gmc_kp_archived:'+CONVERT(nvarchar(32),b.id)))
        """;
    }

    // SQL string equality pads trailing spaces; only native empty form is
    // admitted here, never a whitespace-only or otherwise unsupported tag.
    // Non-KS article/contract-discount callers retain their old narrow gate.
    internal static readonly string DocumentEligibility = DocumentOwnerEligibility + " AND DATALENGTH(c.form)=0 " +
        FinancialMetadataEligibility;
    private static readonly string KsDocumentEligibility = KsDocumentOwnerEligibility + " AND DATALENGTH(c.form)=0 " +
        FinancialMetadataEligibility;
    internal static readonly string DirectChargeEligibility = KsDocumentOwnerEligibility +
        " AND (DATALENGTH(c.form)=0 OR ft.id IS NOT NULL) " + FinancialMetadataEligibility;

    // The usual legal-ID SQL gate is necessary, but an empty historical
    // grouping key might also select another agreement on the same object.
    // Reuse the existing number-based overview and its complete ownership
    // proof, within the caller's Snapshot/locked transaction. No new grouping.
    internal static SqlServerKsContractScope.Scope ReadBlankMainLegalScope(SqlConnection conn,SqlTransaction tx,
        long contract,long agreement,CancellationToken token,SqlKsReadModel? readModel=null)
    {
        try
        {
            var legal=SqlServerKsContractScope.Read(conn,contract,32,token,tx,
                requireOverview:true,membershipOnly:true,readModel:readModel);
            RequireBlankMainLegalOwner(legal,contract,agreement);
            return legal;
        }
        catch(Exception ex) when(ex is InvalidOperationException or System.IO.InvalidDataException or
            System.Text.Json.JsonException or FormatException or ArgumentException)
        {
            throw new SqlWriteDependencyException("Не подтверждён полный юридический состав КС с пустым исходным номером.");
        }
    }

    internal static void RequireBlankMainLegalOwner(SqlServerKsContractScope.Scope legal,long contract,long agreement)
    {
        if(agreement>0 && legal.SelectedDocumentId==contract && legal.LegalAgreementId==agreement &&
            legal.AgreementNumber.Length==0 && legal.Documents.Where(d=>d.Id==contract).Take(2).ToArray() is [var selected])
        {
            if(selected is {Kind:"main",Number.Length:0,BaseContractId:null}) return;
            if(selected is {Kind:"dop",Number.Length:>0,BaseContractId:long parent} && parent>0 &&
                legal.Documents.Where(d=>d.Id==parent).Take(2).ToArray() is
                    [{Kind:"main",Number.Length:0,BaseContractId:null} main] && main.ObjectId==selected.ObjectId) return;
        }
        throw new SqlWriteDependencyException("Изменился исходный владелец КС с пустым номером.");
    }

    private const string FinancialMetadataEligibility = """
              AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key] IN
                 (N'ks3_initial_net:v1:'+CONVERT(nvarchar(32),g.id),
                  N'ks3_optional_deductions:v1:'+CONVERT(nvarchar(32),g.id),
                  N'ks3_opening:'+CONVERT(nvarchar(32),c.object_id)+N':'+LTRIM(RTRIM(COALESCE(b.number,c.number)))))
        """;

    // Separate admission used only by the ordinary initial-cost lifecycle.
    // The exact marker set is subsequently checked using native names/values.
    internal const int MaxNativePeerActs=128, MaxNativeActLines=4096;
    internal static readonly string OrdinaryInitialSignedActCountSql = $$"""
        (SELECT COUNT(*) FROM (SELECT TOP ({{MaxNativePeerActs+1}}) history.id
            FROM dbo.acts history WHERE history.contract_id=c.id AND history.signed=1) bounded_acts)
        """;
    private static readonly string OrdinaryInitialSignedBoundedLinesSql = $$"""
        SELECT TOP ({{MaxNativeActLines+1}}) l.position_id
        FROM dbo.act_lines l JOIN dbo.acts history ON history.id=l.act_id
        WHERE history.contract_id=c.id AND history.signed=1
        """;
    internal static readonly string OrdinaryInitialSignedLineCountSql =
        $"(SELECT COUNT(*) FROM ({OrdinaryInitialSignedBoundedLinesSql}) bounded_lines)";
    internal static readonly string OrdinaryInitialSignedPeerEligibility = $$"""
        AND {{OrdinaryInitialSignedActCountSql}}<={{MaxNativePeerActs}}
        AND {{OrdinaryInitialSignedLineCountSql}}<={{MaxNativeActLines}}
        AND NOT EXISTS(SELECT 1 FROM dbo.acts history
            WHERE history.contract_id=c.id AND history.signed=1 AND c.smr_mode<>N'sum')
        AND NOT EXISTS(SELECT 1 FROM ({{OrdinaryInitialSignedBoundedLinesSql}}) l
            LEFT JOIN dbo.positions p ON p.id=l.position_id LEFT JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id IS NULL OR sy.contract_id<>c.id
                OR p.parent_id IS NOT NULL OR p.stage_src IS NOT NULL OR p.out_of_kp IS NULL OR p.out_of_kp<>0)
        """;
    internal static readonly string OrdinaryInitialOnlyOwner = """
        AND c.kind=N'main' AND DATALENGTH(c.form)=0 AND c.smr_mode=N'sum'
        AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.agreement_id=g.id
            AND d.kind IN (N'main',N'dop') AND d.id<>c.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.acts peer WHERE peer.contract_id=c.id
            AND (peer.signed IS NULL OR peer.gross_adjustment_cents<>0))
        """ + OrdinaryInitialSignedPeerEligibility;
    // Existing legal ownership proves the selected annex and linked MAIN.
    // Narrow this opt-in to their exact two-document, ordinary initial-only graph.
    private static readonly string OrdinaryInitialLinkedBoundedLines = $$"""
        SELECT TOP ({{MaxNativeActLines+1}}) l.position_id,peer.contract_id,DATALENGTH(l.qty_formula) formula_bytes
        FROM dbo.act_lines l JOIN dbo.acts peer ON peer.id=l.act_id
        WHERE peer.contract_id IN(c.id,b.id)
        """;
    internal static readonly string OrdinaryInitialLinkedActCount = $$"""
        (SELECT COUNT(*) FROM (SELECT TOP ({{MaxNativePeerActs+1}}) a.id FROM dbo.acts a
            WHERE a.contract_id IN(c.id,b.id)) bounded_acts)
        """;
    internal static readonly string OrdinaryInitialLinkedOwner = $$"""
        AND c.kind COLLATE Latin1_General_100_BIN2=N'dop' AND DATALENGTH(c.kind)=DATALENGTH(N'dop')
        AND b.kind COLLATE Latin1_General_100_BIN2=N'main' AND DATALENGTH(b.kind)=DATALENGTH(N'main')
        AND DATALENGTH(c.form)=0 AND DATALENGTH(b.form)=0
        AND c.smr_mode COLLATE Latin1_General_100_BIN2=N'sum' AND DATALENGTH(c.smr_mode)=DATALENGTH(N'sum')
        AND b.smr_mode COLLATE Latin1_General_100_BIN2=N'sum' AND DATALENGTH(b.smr_mode)=DATALENGTH(N'sum')
        AND DATALENGTH(b.number)<=@maxTextBytes AND DATALENGTH(c.number)<=@maxTextBytes
        AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)<=@maxTextBytes)
        AND (c.ks_site_part IS NULL OR DATALENGTH(c.ks_site_part)<=@maxTextBytes)
        AND (b.ks_site_part IS NULL OR DATALENGTH(b.ks_site_part)<=@maxTextBytes)
        AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.agreement_id=g.id
            AND d.kind IN (N'main',N'dop') AND d.id NOT IN(c.id,b.id))
        AND NOT EXISTS(SELECT 1 FROM dbo.acts peer WHERE peer.contract_id IN(c.id,b.id)
            AND (peer.signed IS NULL OR peer.gross_adjustment_cents<>0 OR DATALENGTH(peer.note)>@maxTextBytes
                OR DATALENGTH(peer.number)>@maxTextBytes OR DATALENGTH(peer.ds_no)>@maxTextBytes
                OR DATALENGTH(peer.ds_date)>@maxTextBytes OR DATALENGTH(peer.ds_extra)>@maxTextBytes
                OR DATALENGTH(peer.section_amounts_json)>@maxTextBytes))
        AND {{OrdinaryInitialLinkedActCount}}<={{MaxNativePeerActs}}
        AND (SELECT COUNT(*) FROM ({{OrdinaryInitialLinkedBoundedLines}}) bounded_lines)<={{MaxNativeActLines}}
        AND NOT EXISTS(SELECT 1 FROM ({{OrdinaryInitialLinkedBoundedLines}}) l
            LEFT JOIN dbo.positions p ON p.id=l.position_id LEFT JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE (sy.contract_id IS NULL OR sy.contract_id<>l.contract_id OR l.formula_bytes>@maxTextBytes
                OR p.parent_id IS NOT NULL OR p.stage_src IS NOT NULL OR p.out_of_kp IS NULL OR p.out_of_kp<>0))
        """;
    internal static readonly string OrdinaryInitialWorkflowOwner =
        " AND ((1=1 "+OrdinaryInitialOnlyOwner+") OR (1=1 "+OrdinaryInitialLinkedOwner+")) ";
    internal const string OrdinaryInitialValue = """
        initial_net.[value] IS NOT NULL AND DATALENGTH(initial_net.[value]) BETWEEN 2 AND @maxTextBytes
        """;

    // Restricted to ordinary PNR or reviewed manual SMR in a special annex.
    // The shared quantity, lifecycle and mixed-metadata paths do not opt in.
    internal const string LinkedInitialNetJoin = """
        OUTER APPLY (SELECT m.[key],m.[value] FROM dbo.meta m
                     WHERE m.[key]=N'ks3_initial_net:v1:'+CONVERT(nvarchar(32),g.id)) initial_net
        """;
    private const string LinkedInitialNetEligibility = """
        AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key] IN
            (N'ks3_optional_deductions:v1:'+CONVERT(nvarchar(32),g.id),
             N'ks3_opening:'+CONVERT(nvarchar(32),c.object_id)+N':'+LTRIM(RTRIM(COALESCE(b.number,c.number)))))
        AND (initial_net.[key] IS NULL OR (
            (c.kind=N'dop' AND DATALENGTH(c.form)=0 OR
             c.kind=N'dop' AND @openingSpecialSmr=1 AND DATALENGTH(c.form)>0 AND DATALENGTH(b.form)=0
                AND c.smr_mode=N'sum' AND a.smr_by_system=0
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts stage WHERE stage.stage_of IN (c.id,b.id)))
            AND DATALENGTH(a.section_amounts_json)=0
            AND a.manual_total_cents=-1 AND a.discount_override=0
            AND initial_net.[value] IS NOT NULL AND DATALENGTH(initial_net.[value])<=@maxTextBytes
            AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key] IN
                (N'ks3_explicit:v1:'+CONVERT(nvarchar(32),g.id),
                 N'ks3_act_order:v1:'+CONVERT(nvarchar(32),g.id)))
            AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.agreement_id=g.id
                AND d.kind IN (N'main',N'dop') AND d.id NOT IN(c.id,b.id))
            AND NOT EXISTS(SELECT 1 FROM dbo.acts protected_act
                WHERE protected_act.contract_id IN(c.id,b.id)
                AND (protected_act.signed IS NULL OR protected_act.signed<>0))
        ))
        """;

    internal static SqlActChargeOriginal Read(SqlConnection conn,SqlTransaction tx,long contractId,long actId,
        SqlActChargeField field,CancellationToken token=default,bool requireUnstaged=false,bool expectedSigned=false,
        bool allowExtras=false,bool allowSpecialForms=false,SqlKsReadModel? readModel=null) =>
        ReadGroup(conn,tx,contractId,actId,[field],token,requireUnstaged,expectedSigned,allowExtras:allowExtras,
            allowSpecialForms:allowSpecialForms,readModel:readModel).Single();

    // These are independent editor capabilities, not a grouped write.
    // Keep an eligible scalar available when a different native amount
    // cannot be edited or reversed; all header/legal checks still apply.
    internal static SqlActChargeOriginal[] ReadEditable(SqlConnection conn,SqlTransaction tx,long contractId,
        long actId,IEnumerable<SqlActChargeField> fields,CancellationToken token=default,long expectedGrossAdjustmentCents=0,
        SqlActSignatureCommand.Original? freshLines=null,SqlKsReadModel? readModel=null) =>
        ReadGroupCore(conn,tx,contractId,actId,fields,token,requireUnstaged:expectedGrossAdjustmentCents!=0,expectedSigned:false,
            currentInTransaction:null,allowExtras:true,captureUnselected:false,independentEditors:true,allowSpecialForms:true,
            expectedGrossAdjustmentCents:expectedGrossAdjustmentCents,allowAdjustedSpecialForms:expectedGrossAdjustmentCents!=0,
            allowLinkedInitialNet:expectedGrossAdjustmentCents==0,allowSpecialFinancialCharges:true,freshLines:freshLines,readModel:readModel);

    internal static SqlActChargeOriginal[] ReadGroup(SqlConnection conn,SqlTransaction tx,long contractId,long actId,
        IEnumerable<SqlActChargeField> fields,CancellationToken token=default,bool requireUnstaged=false,bool expectedSigned=false,
        SqlActChargeOriginal? currentInTransaction=null,bool allowExtras=false,bool captureUnselected=false,
        bool allowSpecialForms=false,bool captureNativeLineCount=false,long expectedGrossAdjustmentCents=0,
        bool allowAdjustedSpecialForms=false,bool allowLinkedInitialNet=false,bool allowExtraFinancialMetadata=false,
        SqlActQuantityCommand.Original? fullRestGraph=null,bool captureSignatureFinancialSettings=false,
        bool captureSignatureLinkedFinancial=false,bool captureNativeRequisites=false,
        bool allowOrdinaryInitialOnly=false,bool allowSpecialFinancialCharges=false,SqlKsReadModel? readModel=null) =>
        ReadGroupCore(conn,tx,contractId,actId,fields,token,requireUnstaged,expectedSigned,currentInTransaction,
            allowExtras,captureUnselected,independentEditors:false,allowSpecialForms:allowSpecialForms,
            captureNativeLineCount:captureNativeLineCount,expectedGrossAdjustmentCents:expectedGrossAdjustmentCents,
            allowAdjustedSpecialForms:allowAdjustedSpecialForms,allowLinkedInitialNet:allowLinkedInitialNet,
            allowExtraFinancialMetadata:allowExtraFinancialMetadata,fullRestGraph:fullRestGraph,
            captureSignatureFinancialSettings:captureSignatureFinancialSettings,
            captureSignatureLinkedFinancial:captureSignatureLinkedFinancial,captureNativeRequisites:captureNativeRequisites,
            allowOrdinaryInitialOnly:allowOrdinaryInitialOnly,allowSpecialFinancialCharges:allowSpecialFinancialCharges,readModel:readModel);

    private static SqlActChargeOriginal[] ReadGroupCore(SqlConnection conn,SqlTransaction tx,long contractId,
        long actId,IEnumerable<SqlActChargeField> fields,CancellationToken token,bool requireUnstaged,
        bool expectedSigned,SqlActChargeOriginal? currentInTransaction,bool allowExtras,bool captureUnselected,
        bool independentEditors,bool allowSpecialForms,bool captureNativeLineCount=false,long expectedGrossAdjustmentCents=0,
        bool allowAdjustedSpecialForms=false,bool allowLinkedInitialNet=false,bool allowExtraFinancialMetadata=false,
        SqlActQuantityCommand.Original? fullRestGraph=null,bool captureSignatureFinancialSettings=false,
        bool captureSignatureLinkedFinancial=false,bool captureNativeRequisites=false,bool allowOrdinaryInitialOnly=false,
        bool allowSpecialFinancialCharges=false,SqlActSignatureCommand.Original? freshLines=null,SqlKsReadModel? readModel=null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        if(actId<=0) throw new ArgumentOutOfRangeException(nameof(actId));
        var selection=RequireFields(fields);
        if(allowOrdinaryInitialOnly && (!requireUnstaged || expectedSigned || allowExtras || allowSpecialForms ||
            expectedGrossAdjustmentCents!=0 || allowLinkedInitialNet || allowExtraFinancialMetadata ||
            captureSignatureLinkedFinancial || independentEditors || selection.Length!=1 || selection[0]!=SqlActChargeField.Pnr))
            throw new ArgumentException("Exact ordinary initial-only header required.");
        if(captureSignatureFinancialSettings && !allowSpecialForms)
            throw new ArgumentException("Signature financial settings require the native form projection.");
        if(captureSignatureLinkedFinancial && (!captureSignatureFinancialSettings ||
            !captureUnselected || independentEditors || allowLinkedInitialNet || allowExtraFinancialMetadata ||
            fullRestGraph is not null || selection.Length!=1 || selection[0]!=SqlActChargeField.Pnr))
            throw new ArgumentException("Exact linked signature header required.");
        if(fullRestGraph is not null)
        {
            var h=fullRestGraph.Header;
            if(!fullRestGraph.FullFormulaScope || !fullRestGraph.AllowExtraFinancialMetadata ||
                h.Identity.SectionJson.Length!=0 || requireUnstaged==fullRestGraph.AllowChildStage ||
                h.ActId!=actId || h.Identity.ContractId!=contractId ||
                !selection.Order().SequenceEqual(SqlActQuantityCommand.FullRestFields(fullRestGraph)))
                throw new SqlWriteDependencyException("Exact full-rest metadata graph required.");
            allowExtraFinancialMetadata=true;
        }
        if(allowExtraFinancialMetadata && (!allowExtras || !allowSpecialForms || allowLinkedInitialNet ||
            expectedSigned || independentEditors || fullRestGraph is null &&
                (selection.Length!=1 || selection[0]!=SqlActChargeField.Pnr)))
            throw new ArgumentException("Exact extra metadata header required.");
        var openingSpecialSmr=allowSpecialForms && selection.Contains(SqlActChargeField.Smr);
        var linkedInitialNet=allowLinkedInitialNet && expectedGrossAdjustmentCents==0 &&
            (selection.Contains(SqlActChargeField.Pnr) || openingSpecialSmr) && (independentEditors || selection.Length==1);
        // Witness unchanged native amounts in the same row read, without
        // applying field edit eligibility to unselected/derived charges.
        var unselected=captureUnselected ? UnselectedFields(selection) : [];
        var extraProjection=string.Concat(unselected.Select(field=>",a.["+Column(field)+"]"));
        // SQL key equality can pad or fold case. Match the native ordinal
        // form used by TagRules/KsFinancialPolicy, and require a unique row.
        var formJoin=allowSpecialForms ? """
            LEFT JOIN dbo.tags ft ON DATALENGTH(c.form)>0 AND ft.[key]=c.form
              AND DATALENGTH(ft.[key])=DATALENGTH(c.form)
              AND ft.[key] COLLATE Latin1_General_100_BIN2=c.form COLLATE Latin1_General_100_BIN2
            """ : "";
        // Keep the tag row even when its native rules exceed the budget;
        // NULL evidence is rejected below, not filtered into a valid duplicate.
        var formProjection=allowSpecialForms?
            ",ft.id,ft.[key],CASE WHEN DATALENGTH(ft.rules)<=@maxTextBytes THEN ft.rules END,c.vat_rate,a.rows_exact":"";
        // Only a direct special-form write requests this count, in its existing
        // transaction header read. Do not count lines on every editor load.
        if(captureNativeLineCount)
            formProjection+=", (SELECT COUNT_BIG(*) FROM dbo.act_lines l WHERE l.act_id=a.id)";
        // Existing-extra writers and their reviewed full-rest constituent
        // may read through KS-3 markers, which are not inputs to this DML.
        var eligibility=allowOrdinaryInitialOnly
            ? KsDocumentOwnerEligibility + OrdinaryInitialWorkflowOwner + " AND " + OrdinaryInitialValue +
                " AND DATALENGTH(a.section_amounts_json)=0 AND a.manual_total_cents=-1" +
                " AND a.discount_override=0 AND a.smr_by_system=0 AND a.rows_exact=0"
            : allowExtraFinancialMetadata || captureSignatureLinkedFinancial
            ? KsDocumentOwnerEligibility + " AND (DATALENGTH(c.form)=0 OR ft.id IS NOT NULL) "
            : linkedInitialNet
            ? KsDocumentOwnerEligibility + (allowSpecialForms ? " AND (DATALENGTH(c.form)=0 OR ft.id IS NOT NULL) " :
                " AND DATALENGTH(c.form)=0 ") + LinkedInitialNetEligibility
            : allowSpecialForms ? DirectChargeEligibility : KsDocumentEligibility;
        if(allowSpecialFinancialCharges)
        {
            if(!allowSpecialForms || !allowExtras || fullRestGraph is not null || expectedSigned)
                throw new ArgumentException("Exact direct financial charge header required.");
            // These markers affect reporting, not the selected native charge
            // assignment. Their exact graph is bound separately below.
            eligibility=KsDocumentOwnerEligibility+" AND (DATALENGTH(c.form)=0 OR ft.id IS NOT NULL) ";
        }
        if(linkedInitialNet || allowOrdinaryInitialOnly)
            formProjection+=",CASE WHEN DATALENGTH(initial_net.[value])<=@maxTextBytes THEN initial_net.[value] END";
        if(captureNativeRequisites)
            formProjection+=string.Concat(RequisiteColumns.Select(column=>$",CONVERT(varbinary(max),a.{column}) AS {column}_native"));
        using var cmd=new SqlCommand($"""
            SELECT pm.epoch,c.object_id,c.agreement_id,{SqlSectionOrderOriginal.AgreementVersionHexSql},
                   c.number,c.form,a.number,a.[date],a.period_from,a.period_to,
            """ + " ISNULL(c.smr_mode,N''),c.kind,c.base_contract_id,c.annex_number,b.number," +
            string.Join(",",selection.Select(field=>"a.["+Column(field)+"]")) + ", " + """
            (SELECT m.[value] FROM dbo.meta m WHERE m.[key]=N'ks3_explicit:v1:'+CONVERT(nvarchar(32),c.agreement_id)),
            c.discount_percent,a.discount_percent,a.discount_override,a.manual_total_cents,a.section_amounts_json,a.smr_by_system
            """ + extraProjection + formProjection + " " + """
            FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
            """ + " " + DocumentJoins + " " + formJoin + " " +
            (linkedInitialNet || allowOrdinaryInitialOnly ? LinkedInitialNetJoin : "") + " " + """
            WHERE a.id=@act AND c.id=@cid
              AND a.signed=@signed
            """ + " " + eligibility + " " + """
              AND a.[date] IS NOT NULL AND a.period_from IS NOT NULL AND a.period_to IS NOT NULL
              AND a.period_from<=a.period_to AND a.period_to<=a.[date] AND DATALENGTH(a.number)>0
              AND a.gross_adjustment_cents=@grossAdjustment
              AND (@grossAdjustment=0 OR DATALENGTH(c.form)=0 OR @adjustedSpecialForm=1)
              AND a.discount_percent BETWEEN 0 AND 100
              AND a.manual_total_cents BETWEEN -1 AND 100000000000000
              AND a.discount_override IS NOT NULL AND a.section_amounts_json IS NOT NULL
              AND DATALENGTH(a.section_amounts_json)<=@maxTextBytes
              AND a.smr_by_system IS NOT NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id
                  WHERE al.act_id=a.id AND ((@extras=0 AND p.out_of_kp<>0) OR p.stage_src IS NOT NULL))
              AND NOT (
            """ + SqlServerActs.InvalidActLinesPredicate + ") AND (" +
            SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ");",conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@unstaged",SqlDbType.Bit).Value=requireUnstaged;
        cmd.Parameters.Add("@signed",SqlDbType.Bit).Value=expectedSigned;
        cmd.Parameters.Add("@extras",SqlDbType.Bit).Value=allowExtras;
        cmd.Parameters.Add("@grossAdjustment",SqlDbType.BigInt).Value=expectedGrossAdjustmentCents;
        // Form/gross eligibility and child-stage eligibility are independent.
        // Each writer still opts into adjusted special forms explicitly.
        if(linkedInitialNet) cmd.Parameters.Add("@openingSpecialSmr",SqlDbType.Bit).Value=openingSpecialSmr;
        cmd.Parameters.Add("@adjustedSpecialForm",SqlDbType.Bit).Value=
            allowAdjustedSpecialForms && allowSpecialForms;
        cmd.Parameters.Add("@maxTextBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength * sizeof(char);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        var result=new SqlActChargeOriginal[selection.Length];
        var resultCount=0;
        string? ledger;
        using(var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token))
        {
            if(!reader.Read())
                throw new SqlWriteDependencyException("Act or legal scope is outside the narrow direct charge candidate.");
            var scope=new Scope(reader.GetGuid(0),SqlInteger.ReadInt64(reader,1),contractId,
                SqlInteger.ReadInt64(reader,2),reader.GetString(3),reader.GetString(4),reader.GetString(5),reader.GetString(6),
                reader.GetDateTime(7),reader.GetDateTime(8),reader.GetDateTime(9),reader.GetString(10),
                reader.GetString(11),reader.IsDBNull(12)?null:SqlInteger.ReadInt64(reader,12),reader.GetString(13),
                reader.IsDBNull(14)?null:reader.GetString(14),expectedSigned);
            var financial=16+selection.Length;
            scope=scope with { ContractDiscount=reader.GetDouble(financial),Discount=reader.GetDouble(financial+1),
                DiscountOverride=reader.GetBoolean(financial+2),ManualTotalCents=SqlInteger.ReadInt64(reader,financial+3),
                SectionJson=reader.GetString(financial+4),SmrBySystem=reader.GetBoolean(financial+5),
                GrossAdjustmentCents=expectedGrossAdjustmentCents };
            if(allowSpecialForms && scope.Form.Length!=0)
            {
                var tag=financial+6+unselected.Length;
                if(reader.IsDBNull(tag) || reader.IsDBNull(tag+1) || reader.IsDBNull(tag+2) ||
                    reader.IsDBNull(tag+3) || reader.IsDBNull(tag+4))
                    throw new SqlWriteDependencyException("Нет точного исходного тега и финансовых правил КС.");
                scope=scope with { SpecialForm=RequireSpecialForm(scope.Form,SqlInteger.ReadInt64(reader,tag),
                    reader.GetString(tag+1),reader.GetString(tag+2),reader.GetDouble(tag+3),reader.GetBoolean(tag+4)) };
            }
            (long? VatRateBits,bool? RowsExact)? signatureFinancialSettings=captureSignatureFinancialSettings
                ? SqlActSignatureCommand.ReadNativeFinancialSettingsValues(reader,financial+6+unselected.Length+3) : null;
            var initialOrdinal=financial+6+unselected.Length+(allowSpecialForms?5:0)+(captureNativeLineCount?1:0);
            if((linkedInitialNet || allowOrdinaryInitialOnly) && !reader.IsDBNull(initialOrdinal) &&
                !allowSpecialFinancialCharges)
                scope=scope with { LinkedInitialNet=RequireLinkedInitialNet(reader.GetString(initialOrdinal)) };
            if(independentEditors && expectedGrossAdjustmentCents!=0 && scope.SpecialForm is null)
                throw new SqlWriteDependencyException("Нет проверенной особой формы корректировки КС.");
            var nativeLineCount=captureNativeLineCount?
                (int?)SqlInteger.ReadInt32(reader,financial+6+unselected.Length+(allowSpecialForms?5:0)):null;
            if(!double.IsFinite(scope.ContractDiscount) || !double.IsFinite(scope.Discount) ||
                scope.SectionJson.Length>SqlWriteBinaryCodec.MaxTextLength)
                throw new SqlWriteDependencyException("Некорректные финансовые реквизиты КС-2.");
            if(scope.SectionJson.Length>0 && currentInTransaction is null)
                try { _=KsActAllocation.ReadManual(scope.SectionJson); }
                catch(Exception ex) when(ex is FormatException or System.Text.Json.JsonException or InvalidOperationException or OverflowException)
                { throw new SqlWriteDependencyException("Некорректная разбивка КС-2."); }
            var unselectedAmounts=new SqlWriteValue[unselected.Length];
            for(var i=0;i<unselected.Length;i++)
            {
                var column=financial+6+i;
                unselectedAmounts[i]=SqlWriteValue.From(reader.IsDBNull(column) ? null : reader.GetDouble(column));
            }
            var nativeRequisites=captureNativeRequisites
                ? RequisiteColumns.Select(column=>ReadRequisite(reader,reader.GetOrdinal(column+"_native"))).ToArray() : null;
            for(var i=0;i<selection.Length;i++)
            {
                if(scope.LinkedInitialNet is not null && (scope.SpecialForm is null ?
                    selection[i]!=SqlActChargeField.Pnr : !SupportsLinkedOpeningSpecialSmr(scope,selection[i]))) continue;
                var amount=reader.IsDBNull(15+i)? double.NaN : reader.GetDouble(15+i);
                if(!SupportsMode(selection[i],scope.SmrMode,scope.SectionJson.Length>0) ||
                    !double.IsFinite(amount) || amount<0 || amount>1_000_000_000_000d)
                {
                    if(independentEditors) continue;
                    throw new SqlWriteDependencyException("Exact reversible native charge unavailable.");
                }
                result[resultCount++]=new(scope,actId,selection[i],SqlWriteValue.From(amount),allowExtras,unselectedAmounts,nativeLineCount,signatureFinancialSettings)
                    { NativeRequisites=nativeRequisites,SpecialFinancialCharge=allowSpecialFinancialCharges };
            }
            ledger=reader.IsDBNull(15+selection.Length)?null:reader.GetString(15+selection.Length);
            if(reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Ambiguous act charge original.");
        }
        if(resultCount==0)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }
        var blankOwner=(result[0].Identity.BaseNumber ?? result[0].Identity.DocumentNumber).Length==0
            ? ReadBlankMainLegalScope(conn,tx,contractId,result[0].Identity.AgreementId,token,readModel) : null;
        if(allowOrdinaryInitialOnly)
        {
            var h=result[0].Identity;
            RequireOrdinaryInitialStorage(conn,tx,h.AgreementId,h.ObjectId,h.BaseNumber??h.DocumentNumber,
                h.LinkedInitialNet,token);
        }
        // Check the existing legal membership projection without rereading
        // all financial lines. Only the edited act's explicit group is a
        // dependency: unrelated group changes and peer charge values are not.
        if(ledger is not null && ledger!="{\"Version\":1,\"Groups\":[]}")
        {
            KsExplicitGroups groups;
            try
            {
                if(currentInTransaction is null)
                {
                    var legal=blankOwner ?? SqlServerKsContractScope.Read(conn,contractId,32,token,tx,
                        requireOverview:true,membershipOnly:true,readModel:readModel);
                    if(legal.LegalAgreementId!=result[0].Identity.AgreementId || legal.Storage?.Ledger!=ledger ||
                        !legal.Acts.Any(a=>a.Id==actId && a.ContractId==contractId))
                        throw new SqlWriteDependencyException("Принадлежность КС-2 изменилась.");
                    groups=legal.ExplicitGroups;
                }
                else
                {
                    // Only the quantity adapter's already validated current
                    // header in this transaction may use this post-DML path.
                    if(tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
                        currentInTransaction.ActId!=actId || currentInTransaction.Identity.ContractId!=contractId)
                        throw new SqlWriteDependencyException("Нет текущего подтверждённого состава КС-3.");
                    groups=SqlServerKsExplicitGroups.ParseLedger(ledger);
                }
            }
            catch(InvalidOperationException ex) { throw new SqlWriteDependencyException(ex.Message); }
            catch(System.Text.Json.JsonException) { throw new SqlWriteDependencyException("Повреждён состав КС-3."); }
            var group=groups.Groups.SingleOrDefault(g=>g.Members.Any(m=>m.ActId==actId));
            if(group is not null)
            {
                var identity=result[0].Identity with { ExplicitGroup=group.Number,
                    GroupFingerprint=SqlActSignatureCommand.Digest(group) };
                for(var i=0;i<resultCount;i++)
                    result[i]=new(identity,actId,result[i].Field,result[i].Value,allowExtras,result[i].UnselectedAmounts,
                        result[i].NativeLineCount,result[i].SignatureFinancialSettings)
                        { NativeRequisites=result[i].NativeRequisites,SpecialFinancialCharge=result[i].SpecialFinancialCharge };
            }
        }
        if(currentInTransaction is not null && !result[0].Identity.SameNative(currentInTransaction.Identity))
            throw new SqlWriteDependencyException("Состав КС-3 изменился во время записи.");
        if(fullRestGraph is not null)
        {
            if(!result[0].Identity.SameNative(fullRestGraph.Header.Identity))
                throw new SqlWriteDependencyException("Full-rest charge header changed.");
            // The outer graph captures the same three native keys before and
            // after its journal. Do not duplicate those reads per constituent.
            for(var i=0;i<resultCount;i++) result[i].FullRestOnly=true;
        }
        else if(captureSignatureLinkedFinancial)
        {
            var h=result[0].Identity;
            var values=ReadFinancialStorage(conn,tx,h.AgreementId,h.ObjectId,(h.BaseNumber??h.DocumentNumber).Trim(),
                token,false,includeGroups:false);
            result[0].ExtraFinancialStorageValues=values;
            result[0].ExtraFinancialStorageDigest=ExtraFinancialStorageFingerprint(values);
        }
        else if(allowExtraFinancialMetadata)
            result[0].ExtraFinancialStorageDigest=ReadExtraFinancialStorage(conn,tx,result[0].Identity,token);
        // A plain special-form charge still saves independently of other
        // fields. Only saved legal financial operands require the peer graph.
        var financialStorage=independentEditors && result[0].SpecialFinancialCharge
            ? ReadChargeFinancialStorage(conn,tx,result[0].Identity,token) : null;
        if(independentEditors && result[0].SpecialFinancialCharge && financialStorage is null)
            foreach(var row in result.Take(resultCount))
            {
                row.SpecialFinancialCharge=false;
                row.ChargeFinancialStorageAbsent=true;
            }
        // Capture visible dependency evidence in the editor's existing Snapshot,
        // never on an independent connection just before enqueueing.
        if(independentEditors && (result[0].SpecialFinancialCharge || result[0].Identity.LinkedInitialNet is not null &&
            SupportsLinkedOpeningSpecialSmr(result[0].Identity,result[0].Field)))
            try
            {
                // The selected native field has its own CAS. A peer graph
                // must not bind independent charge fields on this same act.
                var graph=SqlActChargeCommand.ReadLinkedInitialNativeGraph(conn,tx,result[0],token,
                    capturedFinancialStorage:financialStorage,freshLines:freshLines);
                foreach(var row in result.Take(resultCount)) row.DisplayedOpeningGraph=graph;
            }
            catch(ArgumentException)
            {
                // Oversized native text or total evidence disables this edit,
                // not the rest of the otherwise usable editor Snapshot.
                throw new SqlWriteDependencyException("Исходные суммы и строки связанных КС превышают лимит проверки.");
            }
        token.ThrowIfCancellationRequested();
        var rows=resultCount==result.Length? result : result[..resultCount];
        return !independentEditors && rows.Length>1 && allowSpecialForms && allowExtras &&
            !expectedSigned && fullRestGraph is null && !allowExtraFinancialMetadata &&
            tx.IsolationLevel==IsolationLevel.Snapshot
            ? WithCapturedChargeReadback(conn,tx,rows,token) : rows;
    }

    internal static void RequireOrdinaryInitialStorage(SqlConnection conn,SqlTransaction tx,long agreementId,
        long objectId,string agreementNumber,string? raw,CancellationToken token=default,bool holdLock=false)
    {
        if(raw is null) throw new SqlWriteDependencyException("Нет начальной стоимости КС-3.");
        var actual=ReadFinancialStorage(conn,tx,agreementId,objectId,agreementNumber.Trim(),
            token,holdLock,includeGroups:true);
        if(!MatchesOrdinaryInitialStorage(agreementId,raw,actual))
            throw new SqlWriteDependencyException("Изменился исходный состав начальной стоимости КС-3.");
    }

    internal static bool MatchesOrdinaryInitialStorage(long agreementId,string raw,
        IReadOnlyDictionary<string,string?> actual) =>
        actual.Count==1 && actual.Any(marker =>
            string.Equals(marker.Key,SqlServerKsInitialCosts.Key(agreementId),StringComparison.Ordinal) &&
            string.Equals(raw,marker.Value,StringComparison.Ordinal));

    // Same exact persisted keys as the KS-3 report, including .NET Trim
    // of the legal number (SQL Server 2012 LTRIM/RTRIM trims only spaces).
    // Only the extra editor opts in; one bounded three-key read, no KS tree.
    internal static string? ReadExtraFinancialStorage(SqlConnection conn,SqlTransaction tx,Scope s,
        CancellationToken token,bool holdLock=false) =>
        ExtraFinancialStorageFingerprint(ReadFinancialStorage(conn,tx,s.AgreementId,s.ObjectId,
            (s.BaseNumber??s.DocumentNumber).Trim(),token,holdLock,includeGroups:false));

    internal static string? ReadChargeFinancialStorage(SqlConnection conn,SqlTransaction tx,Scope s,CancellationToken token) =>
        ExtraFinancialStorageFingerprint(ReadFinancialStorage(conn,tx,s.AgreementId,s.ObjectId,
            (s.BaseNumber??s.DocumentNumber).Trim(),token,tx.IsolationLevel!=IsolationLevel.Snapshot,includeGroups:true));

    // Quantity/allocation writers already prove their own changed header and
    // lines. Reuse the legal native witness only for their untouched peers.
    internal static SqlActChargeCommand.LinkedInitialNativeGraph ReadFinancialPeers(SqlConnection conn,SqlTransaction tx,
        Scope scope,long act,CancellationToken token=default,string? capturedFinancialStorage=null) =>
        SqlActChargeCommand.ReadLinkedInitialNativeGraph(conn,tx,
            new(scope,act,SqlActChargeField.Pnr,SqlWriteValue.From(0d),true,[])
                { SpecialFinancialCharge=true },token,peerOnly:true,capturedFinancialStorage:capturedFinancialStorage);

    internal static IReadOnlyDictionary<string,string?> ReadFinancialStorage(SqlConnection conn,SqlTransaction tx,
        long agreementId,long objectId,string agreementNumber,CancellationToken token,bool holdLock,bool includeGroups)
    {
        // The narrow lifecycle also fences absent keys: a concurrent
        // opening, deduction or group would invalidate ordinary admission.
        var table=holdLock ? "dbo.meta WITH (HOLDLOCK)" : "dbo.meta";
        var groups=includeGroups ? ",@ledger,@order" : "";
        var projection=includeGroups
            ? "CASE WHEN DATALENGTH([key])<=1024 THEN CONVERT(varbinary(max),[key]) END," +
                "CASE WHEN DATALENGTH([value])<=@maxBytes THEN CONVERT(varbinary(max),[value]) END,DATALENGTH([value])"
            : "[key],CASE WHEN DATALENGTH([value])<=@maxBytes THEN [value] END,DATALENGTH([value])";
        using var cmd=new SqlCommand($"""
            SELECT {projection}
            FROM {table} WHERE [key] IN (@initial,@deductions,@opening{groups});
            """,conn,tx);
        var maxBytes=SqlWriteBinaryCodec.MaxTextLength*sizeof(char);
        cmd.Parameters.Add("@maxBytes",SqlDbType.Int).Value=maxBytes;
        void Add(string parameter,string key)=>cmd.Parameters.Add(parameter,SqlDbType.NVarChar,512).Value=key;
        Add("@initial",SqlServerKsInitialCosts.Key(agreementId));
        Add("@deductions",SqlServerKsExplicitGroups.OptionalDeductionsKey(agreementId));
        Add("@opening",SqlServerKsContractScope.OpeningKey(objectId,agreementNumber));
        if(includeGroups)
        {
            Add("@ledger",SqlServerKsExplicitGroups.Key(agreementId));
            Add("@order",SqlServerKsExplicitGroups.OrderKey(agreementId));
        }
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var values=includeGroups
            ? ReadOrdinaryInitialNativeValues(reader,token,maxBytes)
            : SqlServerKsContractScope.ReadStorageValues(reader,token,maxBytes);
        if(values.Count>(includeGroups ? 5 : 3) || reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначные финансовые данные КС-3.");
        return values;
    }

    internal static Dictionary<string,string?> ReadOrdinaryInitialNativeValues(
        System.Data.Common.DbDataReader reader,CancellationToken token,int maxValueBytes)
    {
        var values=new Dictionary<string,string?>(StringComparer.Ordinal);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            long? size=reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader,2);
            if(values.Count==5 || reader.IsDBNull(0) ||
                size is long length && (length<0 || length>maxValueBytes || reader.IsDBNull(1)) ||
                size is null && !reader.IsDBNull(1))
                throw new SqlWriteDependencyException("Недоступны точные байты финансовых данных КС-3.");
            var key=DecodeOrdinaryInitialText(reader.GetFieldValue<byte[]>(0),1024);
            var value=size is long bytes
                ? DecodeOrdinaryInitialText(reader.GetFieldValue<byte[]>(1),maxValueBytes,bytes)
                : null;
            if(!values.TryAdd(key,value))
                throw new SqlWriteDependencyException("Неоднозначная запись данных КС-3.");
        }
        return values;
    }

    private static readonly System.Text.UnicodeEncoding StrictUtf16=new(false,false,true);

    private static string DecodeOrdinaryInitialText(byte[] bytes,int limit,long? expectedLength=null)
    {
        if(bytes.Length>limit || (bytes.Length & 1)!=0 || expectedLength is long length && bytes.Length!=length)
            throw new SqlWriteDependencyException("Не совпадает размер исходных данных КС-3.");
        try { return StrictUtf16.GetString(bytes); }
        catch(System.Text.DecoderFallbackException)
        { throw new SqlWriteDependencyException("Некорректный UTF-16 в исходных данных КС-3."); }
    }

    internal static string? ExtraFinancialStorageFingerprint(IReadOnlyDictionary<string,string?> values) =>
        values.Count==0 ? null : SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(values.Count);
            foreach(var pair in values.OrderBy(x=>x.Key,StringComparer.Ordinal))
            {
                SqlWriteBinaryCodec.Text(writer,pair.Key);
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(pair.Value));
            }
        });

    internal static bool SupportsLinkedOpeningSpecialSmr(Scope scope,SqlActChargeField field) =>
        scope.SpecialForm is { } form && field==SqlActChargeField.Smr && scope.SmrMode=="sum" &&
        !scope.SmrBySystem && KsFinancialPolicy.HasRule(form.Rules,"vat_top");

    internal static string RequireLinkedInitialNet(string value)
    {
        if(value.Length>SqlWriteBinaryCodec.MaxTextLength)
            throw new SqlWriteDependencyException("Начальная стоимость КС-3 превышает допустимый размер.");
        try { _=SqlServerKsInitialCosts.Parse(value); }
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        { throw new SqlWriteDependencyException("Некорректная исходная начальная стоимость КС-3."); }
        return value;
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies(bool bindGrossAdjustment=false)
    {
        var s=Identity;
        // Zero remains the implicit, exact SQL predicate of existing intents.
        if(bindGrossAdjustment && s.GrossAdjustmentCents!=0)
            yield return new(new(SqlWriteEntity.Act,ActId,"gross_adjustment_cents"),SqlWriteValue.From(s.GrossAdjustmentCents));
        yield return new(new(SqlWriteEntity.Object,s.ObjectId,"archived"),SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Agreement,s.AgreementId,"object_id"),SqlWriteValue.From(s.ObjectId));
        yield return new(new(SqlWriteEntity.Agreement,s.AgreementId,"archived"),SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Agreement,s.AgreementId,"row_version"),SqlWriteValue.From(s.AgreementVersion));
        if(s.LinkedInitialNet is { } initial)
            yield return new(new(SqlWriteEntity.Agreement,s.AgreementId,"ks3_initial_net"),SqlWriteValue.From(initial));

        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"agreement_id"),SqlWriteValue.From(s.AgreementId));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"object_id"),SqlWriteValue.From(s.ObjectId));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"kind"),SqlWriteValue.From(s.DocumentKind));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"base_contract_id"),SqlWriteValue.From(s.BaseContractId));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"annex_number"),SqlWriteValue.From(s.AnnexNumber));
        if(s.BaseContractId is long baseId)
        {
            yield return new(new(SqlWriteEntity.Contract,baseId,"object_id"),SqlWriteValue.From(s.ObjectId));
            yield return new(new(SqlWriteEntity.Contract,baseId,"agreement_id"),SqlWriteValue.From(s.AgreementId));
            yield return new(new(SqlWriteEntity.Contract,baseId,"kind"),SqlWriteValue.From("main"));
            yield return new(new(SqlWriteEntity.Contract,baseId,"number"),SqlWriteValue.From(s.BaseNumber));
        }
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"form"),SqlWriteValue.From(s.Form));
        if(s.SpecialForm is { } form)
        {
            yield return new(new(SqlWriteEntity.Tag,form.Id,"key"),SqlWriteValue.From(form.Key));
            yield return new(new(SqlWriteEntity.Tag,form.Id,"rules"),SqlWriteValue.From(form.Rules));
            yield return new(new(SqlWriteEntity.Contract,s.ContractId,"vat_rate"),
                SqlWriteValue.From(BitConverter.Int64BitsToDouble(form.VatRateBits)));
            yield return new(new(SqlWriteEntity.Act,ActId,"rows_exact"),SqlWriteValue.From(form.RowsExact));
        }
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"number"),SqlWriteValue.From(s.DocumentNumber));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"smr_mode"),SqlWriteValue.From(s.SmrMode));
        yield return new(new(SqlWriteEntity.Act,ActId,"contract_id"),SqlWriteValue.From(s.ContractId));
        yield return new(new(SqlWriteEntity.Act,ActId,"signed"),SqlWriteValue.From(s.Signed));
        yield return new(new(SqlWriteEntity.Act,ActId,"ks3_group"),SqlWriteValue.From(s.GroupFingerprint));
        yield return new(new(SqlWriteEntity.Act,ActId,"number"),SqlWriteValue.From(s.ActNumber));
        yield return new(new(SqlWriteEntity.Act,ActId,"date"),SqlWriteValue.From(s.Date));
        yield return new(new(SqlWriteEntity.Act,ActId,"period_from"),SqlWriteValue.From(s.From));
        yield return new(new(SqlWriteEntity.Act,ActId,"period_to"),SqlWriteValue.From(s.To));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"discount_percent"),SqlWriteValue.From(s.ContractDiscount));
        yield return new(new(SqlWriteEntity.Act,ActId,"discount_percent"),SqlWriteValue.From(s.Discount));
        yield return new(new(SqlWriteEntity.Act,ActId,"manual_total_cents"),SqlWriteValue.From(s.ManualTotalCents));
        yield return new(new(SqlWriteEntity.Act,ActId,"discount_override"),SqlWriteValue.From(s.DiscountOverride));
        yield return new(new(SqlWriteEntity.Act,ActId,"section_amounts_json"),SqlWriteValue.From(s.SectionJson));
        yield return new(new(SqlWriteEntity.Act,ActId,"smr_by_system"),SqlWriteValue.From(s.SmrBySystem));
    }

    // The active graph excludes this one mutable field. The inverse retains
    // that exact dependency and cannot overwrite a changed linked graph.
    internal SqlActChargeOriginal Advance(SqlWriteValue value)=>new(Identity,ActId,Field,value,AllowExtras,UnselectedAmounts)
        { FullRestOnly=FullRestOnly,DisplayedOpeningGraph=DisplayedOpeningGraph,SpecialFinancialCharge=SpecialFinancialCharge,
            ChargeFinancialStorageAbsent=ChargeFinancialStorageAbsent,ReviewedChargeReadbackGraph=ReviewedChargeReadbackGraph };
}

internal sealed class SqlActChargeCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_act_charge";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly SqlActChargeOriginal[] originals;
    private readonly SqlWriteScopePlan scope;
    internal long ReceiptGrossAdjustmentCents=>originals[0].Identity.GrossAdjustmentCents;
    internal string? ReceiptLinkedInitialNet=>originals[0].Identity.LinkedInitialNet;

    private SqlActChargeCommand(string nonce,SqlActChargeOriginal[] originals,SqlWriteIntent intent)
    {
        FixtureNonce=nonce; this.originals=originals; Intent=intent;
        scope=new(SharedScopeRequests(originals[0])
            // A special form's historical financial lines must remain intact
            // during the write. Use the existing act quantity-graph fence,
            // not a document-wide/global lock or per-line lock list.
            .Concat(originals[0].Identity.LinkedInitialNet is not null || originals[0].SpecialFinancialCharge ? new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.Agreement,originals[0].Identity.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract,originals[0].Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract,originals[0].Identity.BaseContractId??originals[0].Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)
            } : Array.Empty<SqlWriteScopeRequest>())
            .Concat(originals[0].Identity.SpecialForm is null ? Array.Empty<SqlWriteScopeRequest>() : new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.Act,originals[0].ActId,SqlWriteScopeRole.Aggregate,"quantity_graph"),SqlWriteLockMode.Exclusive)
            })
            .Concat(intent.Expectations.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
    }

    // Shared legal/lifecycle fence for quantities and direct charges.
    internal static IEnumerable<SqlWriteScopeRequest> SharedScopeRequests(SqlActChargeOriginal original)=>
        SharedScopeRequests(original.Identity,original.ActId);

    internal static IEnumerable<SqlWriteScopeRequest> SharedScopeRequests(SqlActChargeOriginal.Scope s,long actId)
    {
        IEnumerable<SqlWriteScopeRequest> requests=new SqlWriteScopeRequest[]
        {
            new(new(SqlWriteEntity.Object,s.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object,s.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,s.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,s.ContractId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,s.ContractId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Act,actId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Act,actId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Act,actId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Act,actId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)
        };
        if(s.SpecialForm is { } form)
            requests=requests.Append(new(new(SqlWriteEntity.Tag,form.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
        return s.BaseContractId is long baseId ? requests.Concat(new SqlWriteScopeRequest[]
        {
            new(new(SqlWriteEntity.Contract,baseId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,baseId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,baseId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,baseId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)
        }) : requests;
    }

    internal static SqlActChargeCommand CreateOwnedSchema32(string nonce,SqlActChargeOriginal original,
        Guid operation,Guid session,decimal amount)
    {
        ArgumentNullException.ThrowIfNull(original);
        return CreateCore(nonce,[(original,amount)],operation,session,null);
    }

    internal static SqlActChargeCommand CreateGroupOwnedSchema32(string nonce,
        IEnumerable<(SqlActChargeOriginal Original,decimal Amount)> edits,Guid operation,Guid session,Guid group)
    {
        if(group==Guid.Empty) throw new ArgumentException("Exact atomic group identity required.",nameof(group));
        ArgumentNullException.ThrowIfNull(edits);
        var selected=edits.Take(4).ToArray();
        if(selected.Length is <2 or >3) throw new ArgumentException("Two or three exact charges required.",nameof(edits));
        return CreateCore(nonce,selected,operation,session,group);
    }

    private static SqlActChargeCommand CreateCore(string nonce,(SqlActChargeOriginal Original,decimal Amount)[] edits,
        Guid operation,Guid session,Guid? group)
    {
        if(!Guid.TryParseExact(nonce,"N",out _)) throw new InvalidOperationException("Exact owned fixture nonce required.");
        if(edits.Any(e=>e.Original is null || e.Original.FullRestOnly || e.Original.Identity.Signed ||
                e.Original.Identity.GrossAdjustmentCents!=0 && e.Original.Identity.SpecialForm is null) ||
            edits.Any(e=>e.Original.ActId!=edits[0].Original.ActId ||
                !e.Original.Identity.SameNative(edits[0].Original.Identity)) ||
            edits.Select(e=>e.Original.Field).Distinct().Count()!=edits.Length)
            throw new ArgumentException("Charges must belong to one exact act and legal scope.",nameof(edits));
        var originals=edits.Select(e=>e.Original).ToArray();
        var first=originals[0];
        var dependencies=first.Dependencies(bindGrossAdjustment:true);
        if(first.SpecialFinancialCharge || first.Identity.LinkedInitialNet is not null &&
            SqlActChargeOriginal.SupportsLinkedOpeningSpecialSmr(first.Identity,first.Field))
        {
            if(originals.Length!=1 || first.DisplayedOpeningGraph is not { } graph)
                throw new SqlWriteDependencyException("Нет проверенного снимка сумм и строк связанных КС.");
            dependencies=dependencies.Append(OpeningGraphExpectation(first,graph));
        }
        return new(nonce,originals,new(operation,session,FixtureKind,
            edits.Select(e=>new SqlWriteChange(Target(e.Original),e.Original.Value,SqlActChargeOriginal.Prepare(e.Amount))),
            dependencies,group,first.Identity.Epoch));
    }

    private static SqlWriteExpectation OpeningGraphExpectation(SqlActChargeOriginal original,LinkedInitialNativeGraph graph)=>
        new(new(SqlWriteEntity.Act,original.ActId,"charge_opening_graph"),
            SqlWriteValue.From(SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                SqlWriteBinaryCodec.Text(writer,"linked-opening-special-smr-graph-v1");
                SqlWriteBinaryCodec.Text(writer,graph.LocalFinancialHeaders);
                SqlWriteBinaryCodec.Text(writer,graph.OwnLines);
                SqlWriteBinaryCodec.Text(writer,graph.PeerLinesAndHeaders);
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(graph.FinancialStorage));
            })));

    internal static SqlWriteTarget Target(SqlActChargeOriginal original) =>
        new(SqlWriteEntity.Act,original.ActId,SqlActChargeOriginal.Column(original.Field));

    // ReadEditable already captured each eligible charge in the publication Snapshot.
    // The quantity graph's single PNR header remains a fallback when that editor is absent.
    // null requires the existing SQL proof; false is a proved mismatch for this exact field.
    internal bool? MatchPlainChargeReadback(long contractId,long actId,SqlWriteReceipt receipt,
        IReadOnlyCollection<SqlActChargeOriginal>? freshCharges,SqlActChargeOriginal? quantityHeader=null)
    {
        if(originals is not [var before] || before.SpecialFinancialCharge || before.ReviewedChargeReadbackGraph is not null || RequiresTerminalGraph ||
            before.Identity is not {Signed:false,Form:"",DocumentKind:"main",LinkedInitialNet:null,
                GrossAdjustmentCents:0,ExplicitGroup:null,GroupFingerprint:null} ||
            before.ActId!=actId || before.Identity.ContractId!=contractId) return null;
        // Non-PNR reuse is restricted to ordinary independent editor fields, never a section allocation.
        if(before.Field!=SqlActChargeField.Pnr && (before.Identity is not
            {SmrBySystem:false,SectionJson:"",ManualTotalCents:-1} ||
            !SqlActChargeOriginal.SupportsMode(before.Field,before.Identity.SmrMode))) return null;
        var observed=freshCharges?.FirstOrDefault(x=>x.Field==before.Field) ??
            (before.Field==SqlActChargeField.Pnr ? quantityHeader : null);
        return observed is { FullRestOnly:false,SpecialFinancialCharge:false,DisplayedOpeningGraph:null,
                ExtraFinancialStorageDigest:null,OrdinaryInitialSignedPeer:null}
            ? MatchNativeChargeReadback(before,observed,receipt) : null;
    }

    // Independent linked/financial charges share the native dependency graph:
    // @financial=1 masks all three local charge columns. ReadEditable captured
    // that graph (or proved its keys absent) in this Snapshot. Keep the
    // selected charge, exact owner, special tag and own receipt separate.
    internal bool? MatchLinkedChargeReadback(long contractId,long actId,SqlWriteScopePlan domainScope,
        SqlWriteReceipt receipt,IReadOnlyCollection<SqlActChargeOriginal>? freshCharges)
    {
        if(originals.Length is <1 or >3 || originals.Length>1 && Intent.AtomicGroupId is null ||
            originals[0].Identity is not {Signed:false} h ||
            originals[0].ActId!=actId || h.ContractId!=contractId || freshCharges is null ||
            !domainScope.TryGetMode(new(SqlWriteEntity.Object,h.ObjectId,SqlWriteScopeRole.State),out _) ||
            !domainScope.TryGetMode(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.State),out _) ||
            !domainScope.TryGetMode(new(SqlWriteEntity.Contract,contractId,SqlWriteScopeRole.State),out _) ||
            (h.BaseContractId is long parent && !domainScope.TryGetMode(new(SqlWriteEntity.Contract,parent,SqlWriteScopeRole.State),out _)) ||
            !domainScope.TryGetMode(new(SqlWriteEntity.Act,actId,SqlWriteScopeRole.State),out _)) return null;

        var ordinaryLinked=h is {Form:"",SpecialForm:null,DocumentKind:"dop",BaseContractId:>0,GrossAdjustmentCents:0};
        var ordinaryGroup=originals.Length>1 && h is {Form:"",SpecialForm:null,DocumentKind:"main",BaseContractId:null,
            GrossAdjustmentCents:0,LinkedInitialNet:null};
        var specialForm=h.SpecialForm is {Id:>0} form && h.Form.Length>0 && h.Form==form.Key &&
            h is ({DocumentKind:"main",BaseContractId:null} or {DocumentKind:"dop",BaseContractId:>0});
        if(!ordinaryLinked && !ordinaryGroup && !specialForm) return null;
        // Same legal/tag/quantity fence owned by the actual writer. A
        // readback-only graph on an admitted grouped command does not make
        // its shared legal fence a new financial transaction capability.
        if(specialForm && (!domainScope.TryGetMode(new(SqlWriteEntity.Tag,h.SpecialForm!.Id,SqlWriteScopeRole.Identity),out _) ||
            !domainScope.TryGetMode(new(SqlWriteEntity.Act,actId,SqlWriteScopeRole.Aggregate,"quantity_graph"),out var quantity) ||
            quantity!=SqlWriteLockMode.Exclusive ||
            !domainScope.TryGetMode(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.Aggregate),out _))) return null;

        var correct=true;
        foreach(var before in originals)
        {
            if(before is not {AllowExtras:true,FullRestOnly:false, ExtraFinancialStorageDigest:null,OrdinaryInitialSignedPeer:null} ||
                before.ActId!=actId || !before.Identity.SameNative(h) ||
                !SqlActChargeOriginal.SupportsMode(before.Field,h.SmrMode,h.SectionJson.Length>0) ||
                (before.SpecialFinancialCharge || h.LinkedInitialNet is not null) &&
                    (!domainScope.TryGetMode(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.Aggregate),out var agreement) ||
                     agreement!=SqlWriteLockMode.Exclusive) ||
                freshCharges.Where(c=>c.Field==before.Field).Take(2).ToArray() is not [var observed] ||
                observed is not {AllowExtras:true,FullRestOnly:false,ExtraFinancialStorageDigest:null,OrdinaryInitialSignedPeer:null} ||
                !SameLinkedChargeGraph(before,observed,requireReviewedAbsence:specialForm || ordinaryGroup)) return null;
            if(MatchNativeChargeReadback(before,observed,receipt) is not bool match) return null;
            correct&=match;
        }
        return correct;
    }

    private static bool SameLinkedChargeGraph(SqlActChargeOriginal before,SqlActChargeOriginal observed,bool requireReviewedAbsence)
    {
        if(before.Identity.LinkedInitialNet is { } initial)
        {
            if(before.Identity is not {DocumentKind:"dop",BaseContractId:>0,GrossAdjustmentCents:0,
                ExplicitGroup:null,GroupFingerprint:null,SmrBySystem:false,SectionJson:"",ManualTotalCents:-1,DiscountOverride:false})
                return false;
            // Older opening-specific originals name the actual marker and
            // mask one field. Never equate that graph to the newer all-charge
            // financial graph just because the visible amount is equal.
            if(before.Identity.SpecialForm is null)
                return before.Field==SqlActChargeField.Pnr && before.DisplayedOpeningGraph is null &&
                    !before.SpecialFinancialCharge && !observed.SpecialFinancialCharge &&
                    observed.DisplayedOpeningGraph is null && observed.Identity.LinkedInitialNet==initial;
            return SqlActChargeOriginal.SupportsLinkedOpeningSpecialSmr(before.Identity,before.Field) &&
                before.DisplayedOpeningGraph is not null && !before.SpecialFinancialCharge &&
                !observed.SpecialFinancialCharge && before.DisplayedOpeningGraph==observed.DisplayedOpeningGraph &&
                observed.Identity.LinkedInitialNet==initial;
        }
        var graph=before.SpecialFinancialCharge ? before.DisplayedOpeningGraph : before.ReviewedChargeReadbackGraph;
        if(graph is not null)
            return graph.FinancialStorage is {Length:>0} &&
                observed.SpecialFinancialCharge && observed.DisplayedOpeningGraph==graph;
        return !before.SpecialFinancialCharge && !observed.SpecialFinancialCharge &&
            before is {DisplayedOpeningGraph:null,Identity:{ExplicitGroup:null,GroupFingerprint:null}} &&
            observed.DisplayedOpeningGraph is null &&
            (!requireReviewedAbsence || before.ChargeFinancialStorageAbsent && observed.ChargeFinancialStorageAbsent);
    }

    private bool? MatchNativeChargeReadback(SqlActChargeOriginal before,SqlActChargeOriginal observed,SqlWriteReceipt receipt)
    {
        if(observed.Field!=before.Field || observed.ActId!=before.ActId || !observed.Identity.SameNative(before.Identity) ||
            receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
            receipt.RequestFingerprint!=Intent.RequestFingerprint || receipt.Changes.Count!=originals.Length)
            return null;
        var index=SqlWriteReceipt.FindTarget(Intent,Target(before));
        if(index<0) return null;
        var change=receipt.Changes[index];
        return change.Target==Target(before) && change.Before.Equals(before.Value) ? change.After.Equals(observed.Value) : null;
    }

    internal SqlActChargeCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,originals.Select(original=>original.Advance(
                receipt.Changes.Single(change=>change.Target==Target(original)).After)).ToArray(),
            SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact act charge intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(intent,ApplySelected(conn,tx,originals,intent));
    }

    internal bool RequiresTerminalGraph => originals[0].Identity.SpecialForm is not null ||
        originals[0].Identity.BaseContractId.HasValue;

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(!RequiresTerminalGraph)
            throw new InvalidOperationException("The terminal graph is only for special-form or linked charges.");
        SqlWriteReceipt? receipt=null;
        ApplySelectedCore(conn,tx,originals,intent,actual=>
        {
            receipt=new(intent,actual);
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        });
        return receipt??throw new InvalidDataException("Missing terminal act charge receipt.");
    }

    // Shared CAS/audit implementation. An outer quantity/charge operation
    // supplies its own immutable exact intent and caller-owned transaction.
    internal static IReadOnlyList<SqlWriteAppliedChange> ApplySelected(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal[] originals,SqlWriteIntent intent,SqlActQuantityCommand.Original? fullRestGraph=null) =>
        ApplySelectedCore(conn,tx,originals,intent,null,fullRestGraph);

    private static IReadOnlyList<SqlWriteAppliedChange> ApplySelectedCore(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal[] originals,SqlWriteIntent intent,Action<IReadOnlyList<SqlWriteAppliedChange>>? record,
        SqlActQuantityCommand.Original? fullRestGraph=null)
    {
        var original=originals[0];
        if(original.SpecialFinancialCharge)
        {
            if(originals.Length!=1 || record is null || original.DisplayedOpeningGraph is null)
                throw new SqlWriteDependencyException("Связанное начисление требует собственного точного журнала.");
        }
        var linked=original.Identity.BaseContractId.HasValue;
        var allowSpecialForms=original.Identity.SpecialForm is not null || original.SpecialFinancialCharge;
        var grossAdjustment=original.Identity.GrossAdjustmentCents;
        var linkedInitialNet=original.Identity.LinkedInitialNet is not null;
        var proveManualRequisites=allowSpecialForms && record is not null &&
            originals.Any(row=>row.Field==SqlActChargeField.Smr);
        if(originals.Any(o=>o.FullRestOnly!=(fullRestGraph is not null)) || fullRestGraph is not null && record is not null)
            throw new SqlWriteDependencyException("Full-rest charges require their outer quantity transaction.");
        var openingSpecialSmr=linkedInitialNet &&
            SqlActChargeOriginal.SupportsLinkedOpeningSpecialSmr(original.Identity,original.Field);
        if(linkedInitialNet && (record is null || originals.Length!=1 ||
            (original.Identity.SpecialForm is null ? original.Field!=SqlActChargeField.Pnr : !openingSpecialSmr)))
            throw new SqlWriteDependencyException("Начальная стоимость требует точного собственного журнала начисления.");

        var current=SqlActChargeOriginal.ReadGroup(conn,tx,original.Identity.ContractId,original.ActId,
            originals.Select(o=>o.Field),allowExtras:originals.All(o=>o.AllowExtras),allowSpecialForms:allowSpecialForms || fullRestGraph is not null,
            captureNativeLineCount:allowSpecialForms && fullRestGraph is null && !openingSpecialSmr && !original.SpecialFinancialCharge,
            captureUnselected:linkedInitialNet || original.SpecialFinancialCharge,requireUnstaged:fullRestGraph is null ? grossAdjustment!=0 : !fullRestGraph.AllowChildStage,
            expectedGrossAdjustmentCents:grossAdjustment,allowAdjustedSpecialForms:grossAdjustment!=0,allowLinkedInitialNet:linkedInitialNet,
            fullRestGraph:fullRestGraph,allowSpecialFinancialCharges:original.SpecialFinancialCharge,captureNativeRequisites:proveManualRequisites &&
                intent.Changes.All(change=>change.Expected.Equals(change.Desired)));
        if(current.Any(o=>!o.Identity.SameNative(original.Identity)))
            throw new SqlWriteDependencyException("Act or legal identity changed.");
        var actual=new List<SqlWriteAppliedChange>(originals.Length);
        var changed=new List<SqlWriteChange>(originals.Length);
        foreach(var row in current)
        {
            var change=intent.Changes.Single(c=>c.Target==Target(row));
            if(!change.Expected.Equals(row.Value))
                throw new SqlWriteConflictException(new(change.Target,change.Expected,row.Value,change.Desired,Isolated:false));
            if(change.Expected.Equals(change.Desired)) actual.Add(new(change.Target,row.Value,row.Value));
            else changed.Add(change);
        }
        var initialGraph=linkedInitialNet || original.SpecialFinancialCharge ? ReadLinkedInitialNativeGraph(conn,tx,original) : null;
        if((openingSpecialSmr || original.SpecialFinancialCharge) && (original.DisplayedOpeningGraph is not { } displayed ||
            !intent.Expectations.Contains(OpeningGraphExpectation(original,displayed)) || displayed!=initialGraph))
            throw new SqlWriteDependencyException("Изменились исходные суммы или строки связанных КС. Обновите КС перед правкой.");
        // A linked special-form SMR no-op can still fire journal triggers.
        // Reuse the native line witness under the already held quantity-graph fence.
        var lineCount=current[0].NativeLineCount;
        // The outer full-rest graph already proves these same historical
        // lines after its own journal; do not read them twice here.
        var nativeLines=allowSpecialForms && fullRestGraph is null && !openingSpecialSmr && !original.SpecialFinancialCharge && (changed.Count!=0 || linked && proveManualRequisites)
            ? SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,original.ActId,
                lineCount??throw new InvalidDataException("Missing native act line count."))
            : null;
        if(changed.Count==0)
        {
            record?.Invoke(actual);
            // A linked no-op still writes a journal receipt. Verify the selected
            // amounts and legal owner after that DML, without acquiring a write
            // lock on unrelated charge fields.
            if((linked || allowSpecialForms) && record is not null)
            {
                var verified=SqlActChargeOriginal.ReadGroup(conn,tx,original.Identity.ContractId,original.ActId,
                    originals.Select(o=>o.Field),allowExtras:originals.All(o=>o.AllowExtras),
                    allowSpecialForms:allowSpecialForms,requireUnstaged:grossAdjustment!=0,captureUnselected:linkedInitialNet || original.SpecialFinancialCharge,
                    expectedGrossAdjustmentCents:grossAdjustment,allowAdjustedSpecialForms:grossAdjustment!=0,allowLinkedInitialNet:linkedInitialNet,
                    captureNativeRequisites:proveManualRequisites,allowSpecialFinancialCharges:original.SpecialFinancialCharge);
                if(proveManualRequisites && !SqlActChargeOriginal.SameRequisites(current[0].NativeRequisites!,verified[0].NativeRequisites))
                    throw new SqlWriteDependencyException("Реквизиты ДС особой формы изменились при записи журнала.");
                if(verified.Any(row=>!row.Identity.SameNative(original.Identity) ||
                    !row.Value.Equals(actual.Single(change=>change.Target==Target(row)).After)) ||
                    (linkedInitialNet || original.SpecialFinancialCharge) && !verified[0].UnselectedAmounts.SequenceEqual(current[0].UnselectedAmounts))
                    throw new InvalidDataException("Изменились привязка или фактические суммы КС приложения.");
            }
            if(nativeLines is not null && nativeLines!=SqlActLifecycleCommand.ReadNativeDeletionLines(
                conn,tx,original.ActId,lineCount!.Value))
                throw new SqlWriteDependencyException("При записи журнала начисления изменились исторические строки КС.");
            if(initialGraph is not null && initialGraph!=ReadLinkedInitialNativeGraph(conn,tx,original))
                throw new SqlWriteDependencyException("Изменились исторические строки КС приложения или соседние акты.");
            return actual;
        }

        // Only changed whitelisted columns are assigned; unchanged selected
        // fields remain exact original guards. One SQL row/OUTPUT, one audit
        // entry per changed field, one outer transactional receipt.
        var columns=changed.Select(c=>"["+c.Target.Field+"]").ToArray();
        var indexes=Enumerable.Range(0,columns.Length).ToArray();
        var untouchedFields=SqlActChargeOriginal.UnselectedFields(originals.Select(o=>o.Field));
        var untouchedIndexes=Enumerable.Range(0,untouchedFields.Length).ToArray();
        // Direct charges do not own the saved DS requisites used by special
        // forms. Capture the real predecessor in OUTPUT, not from stale UI.
        var requisites=allowSpecialForms ? SqlActChargeOriginal.RequisiteColumns : Array.Empty<string>();
        IEnumerable<string> NativeRequisites(string alias) =>
            requisites.Select(field=>$"CONVERT(varbinary(max),{alias}.{field}),DATALENGTH({alias}.{field})");
        var declarations=string.Join(",",indexes.Select(i=>$"b{i} float,a{i} float")
            .Concat(untouchedIndexes.Select(i=>$"u{i} float NULL"))
            .Concat(requisites.Select(field=>$"{field} varbinary(max) NULL,{field}_bytes bigint NULL")));
        var assignments=string.Join(",",indexes.Select(i=>$"{columns[i]}=@next{i}"));
        var output=string.Join(",",columns.Select(column=>$"deleted.{column},inserted.{column}")
            .Concat(untouchedFields.Select(field=>$"deleted.[{SqlActChargeOriginal.Column(field)}]"))
            .Concat(NativeRequisites("deleted")));
        // EXCEPT treats two NULLs as equal; bytes plus length also distinguish
        // empty text, spaces and differences masked by the database collation.
        var verifyRequisites=requisites.Count==0 ? "" :
            "IF NOT EXISTS (SELECT 1 FROM dbo.acts a CROSS JOIN @actual orig "+
            "WHERE a.id=@act AND a.contract_id=@contract AND NOT EXISTS (SELECT "+
            string.Join(",",NativeRequisites("a"))+" EXCEPT SELECT "+
            string.Join(",",requisites.Select(field=>$"orig.{field},orig.{field}_bytes"))+
            ")) THROW 51007,'Special act DS requisites changed',1; ";
        var guards=string.Join(" AND ",indexes.Select(i=>$"CONVERT(binary(8),{columns[i]})=CONVERT(binary(8),@old{i})"));
        var auditValues=string.Join(",",indexes.Select(i=>$"(@time,@user,N'act',@act,N'edit',@details{i},@contract,@object)"));
        using var cmd=new SqlCommand("SET NOCOUNT ON; DECLARE @actual TABLE("+declarations+"); "+
            "UPDATE dbo.acts SET "+assignments+" OUTPUT "+output+" INTO @actual "+
            "WHERE id=@act AND contract_id=@contract AND signed=0 AND "+guards+"; "+
            "IF @@ROWCOUNT<>1 THROW 51007,'Act charge CAS incomplete',1; "+
            "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) VALUES "+auditValues+"; "+
            "IF @@ROWCOUNT<>"+changed.Count+" THROW 51007,'Act charge audit incomplete',1; "+
            verifyRequisites+
            "SELECT "+string.Join(",",indexes.Select(i=>$"b{i},a{i}").Concat(untouchedIndexes.Select(i=>$"u{i}"))
                .Concat(proveManualRequisites?requisites:Array.Empty<string>()))+" FROM @actual;",conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=original.ActId;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@time",SqlDbType.DateTime2).Value=DateTime.Now;
        cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        foreach(var i in indexes)
        {
            var change=changed[i];
            cmd.Parameters.Add("@old"+i,SqlDbType.Float).Value=change.Expected.Value!;
            cmd.Parameters.Add("@next"+i,SqlDbType.Float).Value=change.Desired.Value!;
            cmd.Parameters.Add("@details"+i,SqlDbType.NVarChar,-1).Value=
                $"{change.Target.Field}: {change.Expected.Value} → {change.Desired.Value}; op={intent.OperationId:N}";
        }
        using var reader=cmd.ExecuteReader();
        if(!reader.Read()) throw new InvalidDataException("Missing act charge receipt.");
        foreach(var i in indexes)
            actual.Add(new(changed[i].Target,SqlWriteValue.From(reader.GetDouble(i*2)),SqlWriteValue.From(reader.GetDouble(i*2+1))));
        var untouched=untouchedIndexes.Select(i=>
        {
            var ordinal=indexes.Length*2+i;
            return SqlWriteValue.From(reader.IsDBNull(ordinal)?null:reader.GetDouble(ordinal));
        }).ToArray();
        // Preserve the actual UPDATE predecessor, not the editor's old DS
        // text. Undo may run after an independent requisites edit.
        var priorRequisites=proveManualRequisites ? Enumerable.Range(0,requisites.Count)
            .Select(i=>SqlActChargeOriginal.ReadRequisite(reader,indexes.Length*2+untouchedIndexes.Length+i)).ToArray() : null;
        if(reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous act charge receipt.");

        // OUTPUT precedes AFTER triggers. Confirm both selected values and
        // untouched native amounts for main and annex, after SQL and audit DML.
        // DELETED above pins the real predecessor under the physical UPDATE,
        // not an earlier read that can race an independent charge write.
        reader.Close();
        // Special-form and linked acknowledgement is provisional until the exact existing
        // readback passes after all journal DML, inside the same transaction.
        record?.Invoke(actual);
        var persisted=SqlActChargeOriginal.ReadGroup(conn,tx,original.Identity.ContractId,original.ActId,
            originals.Select(o=>o.Field),allowExtras:originals.All(o=>o.AllowExtras),captureUnselected:true,
            allowSpecialForms:allowSpecialForms || fullRestGraph is not null,requireUnstaged:fullRestGraph is null ? grossAdjustment!=0 : !fullRestGraph.AllowChildStage,
            expectedGrossAdjustmentCents:grossAdjustment,allowAdjustedSpecialForms:grossAdjustment!=0,allowLinkedInitialNet:linkedInitialNet,
            fullRestGraph:fullRestGraph,captureNativeRequisites:proveManualRequisites,allowSpecialFinancialCharges:original.SpecialFinancialCharge);
        if(priorRequisites is not null && !SqlActChargeOriginal.SameRequisites(priorRequisites,persisted[0].NativeRequisites))
            throw new SqlWriteDependencyException("Реквизиты ДС особой формы изменились при записи журнала.");
        foreach(var row in persisted)
        {
            var receipt=actual.Single(change=>change.Target==Target(row));
            var requested=intent.Changes.Single(change=>change.Target==receipt.Target);
            if(!row.Identity.SameNative(original.Identity) || !row.Value.Equals(receipt.After) ||
                !row.Value.Equals(requested.Desired))
                throw new InvalidDataException(linked ? "Изменились привязка или фактические суммы КС приложения." :
                    "Изменились привязка или фактические суммы КС основного договора.");
        }
        if(!persisted[0].UnselectedAmounts.SequenceEqual(untouched))
            throw new InvalidDataException(linked ? "При сохранении КС приложения изменилась соседняя сумма." :
                "При сохранении КС основного договора изменилась соседняя сумма.");
        if(nativeLines is not null && nativeLines!=SqlActLifecycleCommand.ReadNativeDeletionLines(
            conn,tx,original.ActId,lineCount!.Value))
            throw new SqlWriteDependencyException("При начислении особой формы изменились исторические строки КС.");
        if(initialGraph is not null && initialGraph!=ReadLinkedInitialNativeGraph(conn,tx,original))
            throw new SqlWriteDependencyException("Изменились исторические строки КС приложения или соседние акты.");
        return actual;
    }

    internal sealed record LinkedInitialNativeGraph(string LocalFinancialHeaders,string OwnLines,string PeerLinesAndHeaders,
        string? FinancialStorage=null,string? SelectedHeader=null)
    {
        // Same native documents/tag suffix as ReadFinancialPeers. This is
        // publication-only evidence, not a new serialized journal operand.
        [System.Text.Json.Serialization.JsonIgnore]
        internal string? PeerOnlyLocalHeaders {get;init;}

        internal LinkedInitialNativeGraph? ForFinancialPeerReadback() =>
            PeerOnlyLocalHeaders is { } headers && FinancialStorage is {Length:>0}
                ? new(headers,"",PeerLinesAndHeaders,FinancialStorage) : null;
    }

    internal bool MatchesFinancialReadback(SqlConnection conn,SqlTransaction tx,CancellationToken token) =>
        !originals[0].SpecialFinancialCharge || originals[0].DisplayedOpeningGraph==ReadLinkedInitialNativeGraph(conn,tx,originals[0],token);

    private const string LinkedInitialOwnerProjectionSql = """
            SELECT id,object_id,agreement_id,kind,base_contract_id,stage_of,stage_rest,company_id,
                number,annex_number,ks_site_part,form,vat_rate,smr_mode,smr_percent,smr_amount,
                transport_amount,pnr_amount,discount_percent
            """ + "\n";
    internal const string LinkedInitialOwnerOperandsSql = LinkedInitialOwnerProjectionSql + """
            FROM dbo.contracts WHERE id IN (@main,@annex) ORDER BY id;
            """;

    internal static LinkedInitialNativeGraph ReadLinkedInitialNativeGraph(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal original,CancellationToken token=default,bool peerOnly=false,string? capturedFinancialStorage=null,
        SqlActSignatureCommand.Original? freshLines=null)
        => ReadLinkedInitialNativeGraph(conn,tx,original.Identity.ContractId,original.Identity.AgreementId,
            original.Identity.BaseContractId,original.ActId,original.Field,original.SpecialFinancialCharge,
            token,peerOnly,capturedFinancialStorage,original.Identity,freshLines:freshLines);

    // Use the identical all-charge-masked native graph as ReadEditable
    // for a separately admitted group; don't set SpecialFinancialCharge.
    internal static LinkedInitialNativeGraph ReadCapturedChargeReadbackGraph(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal original,string storage,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        return ReadLinkedInitialNativeGraph(conn,tx,original.Identity.ContractId,original.Identity.AgreementId,
            original.Identity.BaseContractId,original.ActId,original.Field,true,token,false,storage,original.Identity);
    }

    // Lifecycle/group commands preserve all native owners and peer rows. Reuse
    // the charge graph without reading mutable metadata twice or inventing a
    // charge target for creation. The caller proves its intended metadata.
    internal static LinkedInitialNativeGraph ReadLegalNativeGraph(SqlConnection conn,SqlTransaction tx,
        SqlServerKsContractScope.Scope scope,long excludedAct=0,CancellationToken token=default,bool signature=false)
    {
        var doc=scope.Documents.Single(d=>d.Id==scope.SelectedDocumentId);
        return ReadLinkedInitialNativeGraph(conn,tx,doc.Id,
            scope.LegalAgreementId??throw new SqlWriteDependencyException("Нет владельца КС."),
            doc.BaseContractId,excludedAct,SqlActChargeField.Pnr,true,token,true,"",completeLifecycle:true,preserveSelectedHeader:signature);
    }

    // Decide from the admitted owner, never the freshly observed peer count:
    // drift after the journal must not switch this route to unbounded reads.
    internal static bool BoundsOrdinaryLinkedPnrRead(SqlActChargeOriginal.Scope? identity,SqlActChargeField field,
        bool financial,bool peerOnly,bool completeLifecycle) =>
        !completeLifecycle && financial && !peerOnly && field==SqlActChargeField.Pnr &&
        identity is {DocumentKind:"dop",BaseContractId:>0,Form:"",SpecialForm:null};

    private static LinkedInitialNativeGraph ReadLinkedInitialNativeGraph(SqlConnection conn,SqlTransaction tx,
        long contract,long agreement,long? main,long act,SqlActChargeField field,bool financial,
        CancellationToken token,bool peerOnly,string? capturedFinancialStorage,SqlActChargeOriginal.Scope? identity=null,
        bool completeLifecycle=false,bool preserveSelectedHeader=false,SqlActSignatureCommand.Original? freshLines=null)
    {
        if(freshLines is not null) SqlFeedSnapshot.RequireSnapshot(conn,tx);
        var maxLines=completeLifecycle ? int.MaxValue-1 : SqlActChargeOriginal.MaxNativeActLines;
        var maxPeerActs=completeLifecycle ? int.MaxValue-1 : SqlActChargeOriginal.MaxNativePeerActs;
        using var count=new SqlCommand("""
            SELECT (SELECT COUNT(*) FROM (SELECT TOP (@lineLimit+1) id FROM dbo.act_lines WHERE act_id=@act) own_lines),
                (SELECT COUNT(*) FROM (SELECT TOP (@lineLimit+1) l.id FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id
                    JOIN dbo.contracts c ON c.id=a.contract_id WHERE c.agreement_id=@agreement
                    AND c.kind IN (N'main',N'dop') AND a.id<>@act) peer_lines),
                (SELECT COUNT(*) FROM (SELECT TOP (@actLimit+1) a.id FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                    WHERE c.agreement_id=@agreement AND c.kind IN (N'main',N'dop') AND a.id<>@act) peer_acts),
                (SELECT COUNT(*) FROM (SELECT TOP (@actLimit+1) id FROM dbo.contracts
                    WHERE agreement_id=@agreement AND kind IN (N'main',N'dop')) documents);
            -- Mask only this command's mutable charge; retain all other
            -- physical act operands and both documents' native report inputs.
            SELECT id,contract_id,number,[date],period_from,period_to,signed,ds_no,ds_date,ds_extra,
                CASE WHEN @financial=0 AND @field<>N'smr_amount' THEN smr_amount END,
                CASE WHEN @financial=0 AND @field<>N'transport_amount' THEN transport_amount END,
                CASE WHEN @financial=0 AND @field<>N'pnr_amount' THEN pnr_amount END,rows_exact,gross_adjustment_cents,note,smr_by_system,
                discount_percent,discount_override,manual_total_cents,section_amounts_json
            FROM dbo.acts WHERE id=@act AND contract_id=@annex AND @selectedHeader=1;
            """+(financial ? LinkedInitialOwnerProjectionSql + """
            FROM dbo.contracts WHERE agreement_id=@agreement AND kind IN (N'main',N'dop') ORDER BY id;
            SELECT ft.id,ft.[key],ft.rules FROM dbo.tags ft
            WHERE EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.agreement_id=@agreement
                AND c.kind IN (N'main',N'dop') AND DATALENGTH(c.form)>0 AND c.form=ft.[key]) ORDER BY ft.id;
            """ : LinkedInitialOwnerOperandsSql),conn,tx);
        if(financial && tx.IsolationLevel==IsolationLevel.ReadCommitted)
            count.CommandText=count.CommandText.Replace("FROM dbo.tags ft", "FROM dbo.tags ft WITH (HOLDLOCK)",StringComparison.Ordinal);
        count.Parameters.Add("@selectedHeader",SqlDbType.Bit).Value=!peerOnly || preserveSelectedHeader;
        count.Parameters.Add("@field",SqlDbType.NVarChar,32).Value=SqlActChargeOriginal.Column(field);
        count.Parameters.Add("@financial",SqlDbType.Bit).Value=financial;
        count.Parameters.Add("@lineLimit",SqlDbType.Int).Value=maxLines;
        count.Parameters.Add("@actLimit",SqlDbType.Int).Value=maxPeerActs;
        count.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
        count.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreement;
        count.Parameters.Add("@annex",SqlDbType.BigInt).Value=contract;
        count.Parameters.Add("@main",SqlDbType.BigInt).Value=main??contract;
        int own,peer,acts,documents;
        string localHeaders;
        string? selectedHeader=null,peerOnlyLocalHeaders=null;
        using var cancellation=SqlReadCancellation.Register(count,token);
        using(var reader=SqlReadCancellation.ExecuteReader(count,token,CommandBehavior.SequentialAccess))
        {
            if(!reader.Read()) throw new SqlWriteDependencyException("Нет полного исходного состава КС.");
            own=reader.GetInt32(0); peer=reader.GetInt32(1); acts=reader.GetInt32(2); documents=reader.GetInt32(3);
            if((long)own+peer>maxLines || acts>maxPeerActs || documents>maxPeerActs || reader.Read())
                throw new SqlWriteDependencyException("Состав КС приложения превышает допустимый объём.");
            const string evidenceDomain="linked-initial-net-local-headers-v2";
            if(financial && !peerOnly)
                (localHeaders,peerOnlyLocalHeaders)=SqlWriteFingerprint.ComputeEvidenceWithSharedTail(evidenceDomain,
                    writer=>ReadHeaders(writer,21,act==0 ? 0 : 1),ReadSharedHeaders);
            else
                localHeaders=SqlWriteFingerprint.ComputeEvidence(writer=>
                {
                    SqlWriteBinaryCodec.Text(writer,evidenceDomain);
                    ReadHeaders(writer,21,act==0 ? 0 : 1);
                    ReadSharedHeaders(writer);
                });

            void ReadSharedHeaders(BinaryWriter writer)
            {
                ReadHeaders(writer,19,financial ? documents : main.HasValue?2:1);
                if(!financial) return;
                if(!reader.NextResult() || reader.FieldCount!=3)
                    throw new SqlWriteDependencyException("Нет точных правил связанных форм КС.");
                var tags=0;
                while(reader.Read())
                {
                    if(++tags>maxPeerActs) throw new SqlWriteDependencyException("Слишком много правил связанных форм КС.");
                    for(var field=0;field<3;field++)
                        SqlNativeValueWitness.WriteEvidence(writer,reader,field,token);
                }
                writer.Write(tags);
            }

            void ReadHeaders(BinaryWriter writer,int fields,int rows)
            {
                if(!reader.NextResult() || reader.FieldCount!=fields)
                    throw new SqlWriteDependencyException("Нет точных финансовых реквизитов КС приложения.");
                // The excluded target may just have been created/deleted.
                // Its own writer proves it; only its untouched peers enter
                // this witness. Keep at most one matching native target.
                if(peerOnly && fields==21)
                {
                    if(preserveSelectedHeader)
                    {
                        if(!reader.Read()) throw new SqlWriteDependencyException("Нет целевой КС.");
                        selectedHeader=SqlWriteFingerprint.ComputeEvidence(target=>
                        {
                            for(var column=0;column<fields;column++)
                            {
                                // Signature changes only signed and inherited rate.
                                if(column is 6 or 17) continue;
                                SqlNativeValueWitness.WriteEvidence(target,reader,column,token);
                            }
                        });
                        if(reader.Read()) throw new SqlWriteDependencyException("Неоднозначная целевая КС.");
                    }
                    else if(reader.Read() && reader.Read())
                        throw new SqlWriteDependencyException("Неоднозначная целевая КС.");
                    return;
                }
                for(var row=0;row<rows;row++)
                {
                    if(!reader.Read()) throw new SqlWriteDependencyException("Неполный состав КС приложения.");
                    for(var field=0;field<fields;field++)
                    {
                        SqlNativeValueWitness.WriteEvidence(writer,reader,field,token);
                    }
                }
                if(reader.Read()) throw new SqlWriteDependencyException("Неоднозначный состав КС приложения.");
            }
            if(reader.NextResult()) throw new SqlWriteDependencyException("Лишний ответ для финансовых реквизитов КС.");
        }
        // A bounded ordinary PNR graph already has exact counts. Also bound
        // their row transport so drift cannot turn a rejected witness into
        // an unbounded reader drain. Lifecycle and special-form reads retain their scope.
        var boundOrdinaryLinkedPnr=main.HasValue &&
            BoundsOrdinaryLinkedPnrRead(identity,field,financial,peerOnly,completeLifecycle);
        // The current graph count is authoritative even when reusing the
        // earlier exact selected-line witness from this same Snapshot. Peer
        // lines, local headers and financial keys still get their own proofs.
        var publishedOwnLines=!peerOnly && identity is not null && freshLines is not null
            ? SqlActLifecycleCommand.PublishedNativeLines(identity,act,own,freshLines) : null;
        return new(localHeaders,peerOnly ? "" : publishedOwnLines ?? SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,own,token,
                boundByCapturedCount:boundOrdinaryLinkedPnr),
            SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,peer,token,
                agreementId:agreement,expectedPeerActs:acts,boundByCapturedCount:boundOrdinaryLinkedPnr),
            financial ? capturedFinancialStorage??SqlActChargeOriginal.ReadChargeFinancialStorage(conn,tx,identity!,token) : null,selectedHeader)
            {PeerOnlyLocalHeaders=peerOnlyLocalHeaders};
    }
}
