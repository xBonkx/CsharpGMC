using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Financial adjustments use the existing discount and allocation
/// policies and DML. All originals are SQL-native; the preview and limits
/// are rechecked under the same scoped transaction before any update.</summary>
internal sealed class SqlActAdjustmentCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_act_adjustment";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    internal sealed record Native(bool Override,long Cents,double Percent,double ContractRate,
        double Smr,double Transport,bool BySystem,string Json,double Pnr);
    internal sealed record Original(SqlActChargeOriginal.Scope Identity,long ActId,Native Values,string Projection,
        int LineCount,string NativeLinesDigest,string ProtectedHeaderDigest,long? ProtectedTagId,
        [property:System.Text.Json.Serialization.JsonIgnore] long GrossAdjustmentCents=0,bool BySystemOnly=false);
    // The existing projection and protected-header digests both bind this scalar.
    internal long ReceiptGrossAdjustmentCents => original.GrossAdjustmentCents;
    internal sealed record SectionOriginal(Original Basis,SqlServerActs.Schema31Sections Sections,string Digest);
    internal readonly record struct ContractBudget(long? SmrBits,long? TransportBits,long? SmrPercentBits);
    private readonly Original original;
    private readonly Native desired;
    private readonly SectionOriginal? sections;
    private readonly DiscountPolicy.ActDiscount? discount;
    private readonly KsSectionEditPolicy.Validated? allocation;
    private readonly bool? bySystem;
    private readonly SqlWriteScopePlan scope;
    private readonly ContractBudget? inverseBudget;
    private (Original Basis,ContractBudget Budget)? discountPostimage;
    // This is the transaction's prior-and-terminal checked peer witness,
    // not the optimistic editor snapshot or evidence of COMMIT on its own.
    private sealed record FinancialPostimage(string? Storage,SqlActChargeCommand.LinkedInitialNativeGraph? Peers);
    private FinancialPostimage? financialPostimage;
    internal bool IsDiscount => discount is not null || IsDiscountInverse;
    internal bool IsDiscountInverse => inverseBudget.HasValue;

    private SqlActAdjustmentCommand(string nonce,Original original,DiscountPolicy.ActDiscount? discount,
        SectionOriginal? sections,KsSectionEditPolicy.Validated? allocation,bool? bySystem,Guid operation,Guid session,ContractBudget? inverseBudget=null,Native? restoreDiscount=null)
    {
        var modes=(discount is null?0:1)+(allocation is null?0:1)+(bySystem is null?0:1)+(restoreDiscount is null?0:1);
        if(!Guid.TryParseExact(nonce,"N",out _) || original.Identity.Signed || modes!=1 ||
            original.BySystemOnly && bySystem is null || inverseBudget.HasValue!=(restoreDiscount is not null))
            throw new ArgumentException("Exact adjustment required.");
        FixtureNonce=nonce; this.original=original; this.discount=discount; this.sections=sections; this.allocation=allocation;
        this.bySystem=bySystem; this.inverseBudget=inverseBudget;
        if(original.LineCount<0 || string.IsNullOrEmpty(original.NativeLinesDigest) ||
            string.IsNullOrEmpty(original.ProtectedHeaderDigest))
            throw new ArgumentException("Exact adjustment line witness required.");
        var h=original.Identity; var n=original.Values;
        desired=restoreDiscount is not null ? n with { Override=restoreDiscount.Override,Cents=restoreDiscount.Cents,Percent=restoreDiscount.Percent } :
            discount is not null ? n with { Override=discount.Override,Cents=discount.ManualTotalCents,Percent=(double)discount.Percent } :
            allocation is not null ? n with { Smr=h.SmrMode=="pos"?n.Smr:(double)allocation.Smr,
                Transport=(double)allocation.Transport,BySystem=h.SmrMode=="pos"?n.BySystem:true,Json=allocation.Json } :
            n with { BySystem=bySystem!.Value };
        Intent=new(operation,session,FixtureKind,Changes(original.ActId,n,desired,IsDiscount,bySystem is not null),
            new SqlWriteExpectation[]
            {
                new(new(SqlWriteEntity.Act,original.ActId,"adjustment_snapshot"),SqlWriteValue.From(
                    inverseBudget.HasValue ? SqlActSignatureCommand.Digest(new { Original=original,Budget=inverseBudget.Value }) :
                        SqlActSignatureCommand.Digest(original))),
                new(new(SqlWriteEntity.Contract,h.ContractId,"discount_percent"),SqlWriteValue.From(n.ContractRate))
            }.Concat(sections is null?Array.Empty<SqlWriteExpectation>():new[]{new SqlWriteExpectation(
                new(SqlWriteEntity.Act,original.ActId,"section_limits"),SqlWriteValue.From(sections.Digest))}),
            protocolEpoch:h.Epoch);
        var requests=SqlActChargeCommand.SharedScopeRequests(h,original.ActId)
            // Object rename can change the existing R4/Dneprovsky discount policy.
            .Append(new(new(SqlWriteEntity.Object,h.ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared))
            .Append(new(new(SqlWriteEntity.Contract,h.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
            .Append(new(new(SqlWriteEntity.Act,original.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive));
        if(h.SpecialForm is not null)
            requests=requests.Append(new(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive));
        // Even a historical empty-key tag used by the legacy projection
        // is an exact dependency, not an unlocked financial setting.
        if(original.ProtectedTagId is long tagId && h.SpecialForm is null)
            requests=requests.Append(new(new(SqlWriteEntity.Tag,tagId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
        scope=new(requests);
    }

    private static SqlWriteChange[] Changes(long act,Native before,Native after,bool rate,bool flagOnly=false)
    {
        SqlWriteChange C(string field,object a,object b)=>new(new(SqlWriteEntity.Act,act,field),SqlWriteValue.From(a),SqlWriteValue.From(b));
        return rate?[C("discount_override",before.Override,after.Override),C("manual_total_cents",before.Cents,after.Cents),
            C("discount_percent",before.Percent,after.Percent)]:
            flagOnly?[C("smr_by_system",before.BySystem,after.BySystem)]:
            [C("smr_amount",before.Smr,after.Smr),C("transport_amount",before.Transport,after.Transport),
             C("smr_by_system",before.BySystem,after.BySystem),C("section_amounts_json",before.Json,after.Json)];
    }

    // The existing charge projection carries exact legal identity and all
    // three native amounts in one row. Do not separately read the same act
    // or omit the unchanged PNR when adjusting discounts or allocations.
    private static (SqlActChargeOriginal.Scope Identity,Native Values) ReadBasis(
        SqlConnection conn,SqlTransaction tx,long contract,long act,long grossAdjustmentCents,CancellationToken token=default,SqlKsReadModel? readModel=null)
    {
        var header=SqlActChargeOriginal.ReadGroup(conn,tx,contract,act,[SqlActChargeField.Pnr],token,
            requireUnstaged:false,captureUnselected:true,allowSpecialForms:true,allowExtras:true,
            expectedGrossAdjustmentCents:grossAdjustmentCents,allowAdjustedSpecialForms:true,allowSpecialFinancialCharges:true,readModel:readModel).Single();
        var fields=SqlActChargeOriginal.UnselectedFields([SqlActChargeField.Pnr]);
        return NativeBasis(header.Identity,field=>field==SqlActChargeField.Pnr
            ? header.Value : header.UnselectedAmounts[Array.IndexOf(fields,field)]);
    }

    private static bool ValidAmount(SqlWriteValue value) =>
        value.Value is double amount && double.IsFinite(amount) && amount is >=0 and <=1e12;

    private static (SqlActChargeOriginal.Scope Identity,Native Values) NativeBasis(SqlActChargeOriginal.Scope h,
        Func<SqlActChargeField,SqlWriteValue> read)
    {
        double Amount(SqlActChargeField field)
        {
            var value=read(field);
            if(!ValidAmount(value)) throw new SqlWriteDependencyException("Некорректные финансовые реквизиты КС.");
            return (double)value.Value!;
        }
        return (h,new(h.DiscountOverride,h.ManualTotalCents,h.Discount,h.ContractDiscount,
            Amount(SqlActChargeField.Smr),Amount(SqlActChargeField.Transport),h.SmrBySystem,h.SectionJson,
            Amount(SqlActChargeField.Pnr)));
    }

    private static bool PlainIdentity(SqlActChargeOriginal.Scope h)=>h is
        {Signed:false,Form:"",SpecialForm:null,ExplicitGroup:null,GroupFingerprint:null,LinkedInitialNet:null,
         GrossAdjustmentCents:0,SmrMode:"sum" or "percent" or "systems" or "pos"} &&
        h is {DocumentKind:"main",BaseContractId:null} or {DocumentKind:"dop",BaseContractId:>0};

    // Only fresh ReadEditable and complete quantity graph originals from
    // the same publication Snapshot. Positional SMR is not an editable
    // charge: ReadRows already captured the native a.smr_amount and proved
    // it against the complete line calculation. Never derive it from a view.
    internal static (SqlActChargeOriginal.Scope Identity,Native Values)? PlainEditableBasis(long contract,long act,
        IReadOnlyCollection<SqlActChargeOriginal>? freshCharges,SqlActQuantityCommand.Original? freshGraph=null)
    {
        if(freshCharges is not {Count:2 or 3}) return null;
        var h=freshCharges.First().Identity;
        var positional=h.SmrMode=="pos";
        if(h.ContractId!=contract || !PlainIdentity(h) || h.SectionJson.Length!=0 ||
            freshCharges.Count!=(positional?2:3) || freshCharges.Any(c=>
            c is not {AllowExtras:true,FullRestOnly:false,SpecialFinancialCharge:false,DisplayedOpeningGraph:null,
                ExtraFinancialStorageDigest:null,OrdinaryInitialSignedPeer:null} || c.ActId!=act ||
            !c.Identity.SameNative(h) || !ValidAmount(c.Value) || !SqlActChargeOriginal.SupportsMode(c.Field,h.SmrMode)) ||
            freshCharges.Select(c=>c.Field).Distinct().Count()!=freshCharges.Count) return null;
        if(positional)
        {
            if(freshGraph is not {FullFormulaScope:true,AllowExtraFinancialMetadata:false,AllowChildStage:false,
                LinkedExtraEvidence:null,PositionalSmr:{ } smr,Header:{Field:SqlActChargeField.Pnr,AllowExtras:true,
                    FullRestOnly:false,SpecialFinancialCharge:false,DisplayedOpeningGraph:null,
                    ExtraFinancialStorageDigest:null,OrdinaryInitialSignedPeer:null}} ||
                freshGraph.Header.ActId!=act || !freshGraph.Header.Identity.SameNative(h) || !ValidAmount(smr) ||
                !freshGraph.Header.Value.Equals(freshCharges.Single(c=>c.Field==SqlActChargeField.Pnr).Value)) return null;
            return NativeBasis(h,field=>field==SqlActChargeField.Smr ? smr : freshCharges.Single(c=>c.Field==field).Value);
        }
        return NativeBasis(h,field=>freshCharges.Single(c=>c.Field==field).Value);
    }

    // The form-specific charge reader binds the exact nonempty tag. Reuse
    // the existing business policy, but never treat a missing tag or DNS
    // (whose financial projection always uses VAT on top) as an ordinary form.
    internal static bool SupportsForm(SqlActChargeOriginal.Scope identity,string objectName)
    {
        if(identity.Form.Length==0)
            return identity.SpecialForm is null &&
                DiscountPolicy.SupportsDiscount(false,false,identity.Form,objectName);
        if(identity.SpecialForm is not { } form || form.Key!=identity.Form || identity.Form=="dns")
            return false;
        return DiscountPolicy.SupportsDiscount(KsFinancialPolicy.HasRule(form.Rules,"vat_top"),
            KsFinancialPolicy.HasRule(form.Rules,"ks_dns"),identity.Form,objectName);
    }

    // The existing checkbox does not change discounts. DNS/VAT-top policy
    // must not suppress a supported flag-only edit or admit a discount.
    internal static bool SupportsBySystemForm(SqlActChargeOriginal.Scope identity) =>
        identity.Form.Length==0 ? identity.SpecialForm is null : identity.SpecialForm is { } form && form.Key==identity.Form;

    // Only the protected header fields not already covered by ReadBasis.
    // The native witness distinguishes NULL, exact FLOAT and untrimmed text,
    // including the object name used by the existing discount policy.
    internal static string ReadProtectedHeader(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal.Scope identity,long act,out long? tagId,out ContractBudget budget,
        CancellationToken token=default,bool propertiesEdit=false,bool bySystemOnly=false)
    {
        using var cmd=new SqlCommand("""
            SELECT o.name,c.vat_rate,a.rows_exact,a.ds_no,a.ds_date,a.ds_extra,
                a.note,a.created_at,a.gross_adjustment_cents,t.id,t.[key],t.rules,c.form,
                c.smr_amount,c.transport_amount,c.smr_percent
            FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
            JOIN dbo.objects o ON o.id=c.object_id
            LEFT JOIN dbo.tags t ON t.[key]=c.form
            WHERE a.id=@act AND c.id=@cid AND o.id=@object
            """,conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=identity.ObjectId;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        const int headerColumns=13;
        if(!reader.Read() || reader.FieldCount!=headerColumns+3 || reader.IsDBNull(12) || reader.GetString(12)!=identity.Form || reader.IsDBNull(0) ||
            reader.IsDBNull(1) || reader.IsDBNull(2) ||
            !(bySystemOnly || propertiesEdit ? SupportsBySystemForm(identity) : SupportsForm(identity,reader.GetString(0))))
            throw new SqlWriteDependencyException("Нет точных допустимых реквизитов формы КС.");
        // Legacy ReadDetails/ReadSchema31Sections use the database collation.
        // Fail closed on a padded or case-folded tag rather than disagreeing
        // with that projection's rules.
        if(!reader.IsDBNull(9) && (reader.IsDBNull(10) || reader.GetString(10)!=identity.Form))
            throw new SqlWriteDependencyException("Неоднозначный тег формы КС.");
        tagId=reader.IsDBNull(9)?null:SqlInteger.ReadInt64(reader,9);
        var vat=reader.GetDouble(1);
        var rowsExact=reader.GetBoolean(2);
        if(!double.IsFinite(vat) || vat<0d || vat>100d ||
            identity.SpecialForm is { } form &&
                (form.VatRateBits!=BitConverter.DoubleToInt64Bits(vat) || form.RowsExact!=rowsExact ||
                 reader.IsDBNull(9) || reader.IsDBNull(10) || reader.IsDBNull(11) ||
                 form.Id!=SqlInteger.ReadInt64(reader,9) || form.Key!=reader.GetString(10) ||
                 form.Rules!=reader.GetString(11)) ||
            !bySystemOnly && !propertiesEdit && identity.Form.Length==0 && !reader.IsDBNull(9) &&
                !DiscountPolicy.SupportsDiscount(
                    KsFinancialPolicy.HasRule(reader.IsDBNull(11)?null:reader.GetString(11),"vat_top"),
                    KsFinancialPolicy.HasRule(reader.IsDBNull(11)?null:reader.GetString(11),"ks_dns"),
                    identity.Form,reader.GetString(0)))
            throw new SqlWriteDependencyException("Финансовые правила формы КС изменились.");
        // These contract inputs are not written by an act adjustment.
        // Compare from immediately before DML, not the earlier UI snapshot.
        long? NativeBits(int column)=>reader.IsDBNull(column)?null:BitConverter.DoubleToInt64Bits(reader.GetDouble(column));
        budget=new(NativeBits(headerColumns),NativeBits(headerColumns+1),NativeBits(headerColumns+2));
        string digest;
        try
        {
            digest=SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                SqlWriteBinaryCodec.Text(writer,"act-adjustment-protected-header-v2");
                for(var column=0;column<headerColumns;column++)
                {
                    // The properties writer proves these three fields separately
                    // against its exact expected and desired native requisites.
                    if(propertiesEdit && column is >=3 and <=5) continue;
                    SqlNativeValueWitness.WriteEvidence(writer,reader,column,token);
                }
            });
        }
        catch(ArgumentException)
        { throw new SqlWriteDependencyException("Реквизиты КС превышают допустимый формат операции."); }
        if(reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначные реквизиты формы КС.");
        token.ThrowIfCancellationRequested();
        return digest;
    }

    internal static Original FromProjection(SqlConnection conn,SqlTransaction tx,long contract,long act,
        SqlServerActs.ActInfo info,SqlServerActs.ActDetails details,SqlServerActs.ActSheetData sheet,CancellationToken token=default,
        IReadOnlyCollection<SqlActChargeOriginal>? freshCharges=null,SqlActQuantityCommand.Original? freshGraph=null,
        SqlActSignatureCommand.Original? freshLines=null,SqlActPropertiesCommand.Native? freshProperties=null,SqlKsReadModel? readModel=null)=>
        FromProjection(conn,tx,contract,act,info,details,sheet,out _,token,freshCharges,freshGraph,freshLines,freshProperties,readModel);

    private static Original FromProjection(SqlConnection conn,SqlTransaction tx,long contract,long act,
        SqlServerActs.ActInfo info,SqlServerActs.ActDetails details,SqlServerActs.ActSheetData sheet,
        out ContractBudget budget,CancellationToken token,IReadOnlyCollection<SqlActChargeOriginal>? freshCharges=null,
        SqlActQuantityCommand.Original? freshGraph=null,SqlActSignatureCommand.Original? freshLines=null,
        SqlActPropertiesCommand.Native? freshProperties=null,SqlKsReadModel? readModel=null)
    {
        if(info.Id!=act || info.ContractId!=contract || details.Id!=act || details.ContractId!=contract ||
            details.Signed || details.ContractLocked)
            throw new SqlWriteDependencyException("Корректировка КС недоступна.");
        var lines=sheet.Positions.Where(p=>p.LineId is not null).ToArray();
        if(lines.Length!=info.Lines || lines.Select(p=>p.LineId).Distinct().Count()!=lines.Length)
            throw new SqlWriteDependencyException("Отображён не весь состав строк КС-2.");
        if(freshCharges is not null || freshLines is not null || freshProperties is not null)
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
        var basis=(info.GrossAdjustmentCents==0 && freshCharges is not null
            ? PlainEditableBasis(contract,act,freshCharges,freshGraph) : null) ??
            ReadBasis(conn,tx,contract,act,info.GrossAdjustmentCents,token,readModel);
        if(basis.Identity.Form!=sheet.Form)
            throw new SqlWriteDependencyException("Форма отображённого акта изменилась.");
        var protectedHeader=ReadProtectedHeader(conn,tx,basis.Identity,act,out var tagId,out budget,token,
            bySystemOnly:!details.SupportsAdjustment);
        return new(basis.Identity,act,basis.Values,
            SqlActSignatureCommand.ProjectionDigest(info,details,sheet),info.Lines,
            SqlActLifecycleCommand.PublishedNativeLines(basis.Identity,act,info.Lines,freshLines,freshProperties) ??
                SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,info.Lines,token),
            protectedHeader,tagId,info.GrossAdjustmentCents,BySystemOnly:!details.SupportsAdjustment);
    }

    internal static Original Read(SqlConnection conn,SqlTransaction tx,long contract,long act,CancellationToken token=default)=>
        Read(conn,tx,contract,act,out _,token);

    private static Original Read(SqlConnection conn,SqlTransaction tx,long contract,long act,
        out ContractBudget budget,CancellationToken token=default)
    {
        var details=SqlServerActs.ReadDetails(conn,act,token,tx,32);
        var (info,sheet)=SqlServerActs.ReadReviewSheet(conn,tx,contract,act,token,"Акт не найден.");
        return FromProjection(conn,tx,contract,act,info,details,sheet,out budget,token);
    }

    private Original ReadDiscountInverseBasis(SqlConnection conn,SqlTransaction tx,out ContractBudget budget)
    {
        // Unlike a new edit this is not approving a displayed calculation.
        // Its CAS is against the prior command's exact native postimage:
        // same legal identity, rates, amounts, historical lines and form.
        var act=original.ActId;
        var current=ReadBasis(conn,tx,original.Identity.ContractId,act,original.GrossAdjustmentCents);
        var header=ReadProtectedHeader(conn,tx,current.Identity,act,out var tagId,out budget);
        var lines=SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,original.LineCount);
        return new(current.Identity,act,current.Values,"",original.LineCount,lines,header,tagId,original.GrossAdjustmentCents);
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contract,long act)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>Read(conn,tx,contract,act,ct),default);

    internal static Task<SectionOriginal> CaptureSectionsAsync(string cs,string nonce,long contract,long act,
        SqlWriteFeedCursor? displayed=null)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            var basis=Read(conn,tx,contract,act,ct);
            var snapshot=SqlServerActs.ReadSchema31Sections(conn,tx,act,"",scoped:true);
            if(snapshot.ContractId!=contract || snapshot.Signed || snapshot.Locked || !snapshot.Supported)
                throw new SqlWriteDependencyException("Разбивка КС недоступна.");
            return new SectionOriginal(basis,snapshot,SqlActSignatureCommand.Digest(snapshot));
        },default);

    internal static SqlActAdjustmentCommand Discount(string nonce,Original original,string mode,decimal? value,Guid operation,Guid session)=>
        new(nonce,original,DiscountPolicy.Normalize(mode,value,Rate(original.Values.ContractRate)),null,null,null,operation,session);
    internal static SqlActAdjustmentCommand Sections(string nonce,SectionOriginal original,KsActAllocation.SectionAmounts amounts,
        Guid operation,Guid session)=>
        new(nonce,original.Basis,null,original,SqlServerActs.ValidateSections(original.Sections,amounts),null,operation,session);
    // Only the existing draft flag is admitted here. Manual section allocation
    // owns the flag (ApplySections forces it on). A nonempty form requires the
    // exact native tag/rules evidence already bound by ReadBasis/SupportsForm.
    // A legal owner may have a child stage; physical stage KP remains excluded.
    internal static SqlActAdjustmentCommand BySystem(string nonce,Original original,bool value,Guid operation,Guid session)
    {
        var h=original.Identity;
        if(h.Form.Length!=0 && h.SpecialForm is null)
            throw new SqlWriteDependencyException("Нет точных правил особой формы КС для признака СМР по системам.");
        if(h.SectionJson.Length!=0)
            throw new SqlWriteDependencyException("Ручная разбивка КС уже определяет распределение СМР по системам.");
        if(h.SmrBySystem==value)
            throw new SqlWriteDependencyException("Признак СМР по системам уже имеет это значение.");
        return new(nonce,original,null,null,null,value,operation,session);
    }

    internal SqlActAdjustmentCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        if(!IsDiscount || discountPostimage is not { } postimage ||
            !receipt.Changes.Any(change=>!change.Before.Equals(change.After)) || operation==Intent.OperationId)
            throw new InvalidOperationException("Нет точного подтверждённого результата своей корректировки КС.");
        var prior=original.Values;
        // Do not normalize the historical mode through the current contract
        // rate. Restore the exact three values actually replaced by this edit.
        return new(FixtureNonce,postimage.Basis,null,null,null,null,operation,owner,postimage.Budget,prior);
    }

    private static decimal Rate(double value)=>decimal.Parse(value.ToString("R",System.Globalization.CultureInfo.InvariantCulture),
        System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture);
    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact adjustment intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){RequireIntent(intent);return scope;}
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        ApplyCore(conn,tx,intent,record:false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        ApplyCore(conn,tx,intent,record:true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool record)
    {
        RequireIntent(intent);
        financialPostimage=null;
        var h=original.Identity; var act=original.ActId;
        var current=IsDiscountInverse ? ReadDiscountInverseBasis(conn,tx,out var initialBudget) :
            Read(conn,tx,h.ContractId,act,out initialBudget);
        if(current!=original || !current.Identity.SameNative(h) || !MatchesNative(original.Values,current.Values) ||
            inverseBudget is { } reviewedBudget && initialBudget!=reviewedBudget)
            throw new SqlWriteDependencyException("Суммы или реквизиты КС изменились после проверки.");
        var n=current.Values;
        var financialStorage=SqlActChargeOriginal.ReadChargeFinancialStorage(conn,tx,h,default);
        var financialPeers=financialStorage is not null
            ? SqlActChargeOriginal.ReadFinancialPeers(conn,tx,h,act,capturedFinancialStorage:financialStorage) : null;
        if(IsDiscountInverse)
        {
            if(!SqlServerActs.RestoreNativeDiscount(conn,tx,act,h.ContractId,n,desired))
                throw new SqlWriteDependencyException("Отмена корректировки не подтверждена.");
        }
        else if(discount is not null)
        {
            if(!SqlServerActs.ApplyDiscount(conn,tx,act,h.ContractId,new(n.Override,n.Cents,Rate(n.Percent)),discount))
                throw new SqlWriteDependencyException("Корректировка не подтверждена.");
        }
        else if(allocation is not null)
        {
            var snapshot=SqlServerActs.ReadSchema31Sections(conn,tx,act,"",scoped:true);
            if(snapshot.ContractId!=h.ContractId || !snapshot.Supported || snapshot.Locked || snapshot.Signed ||
                SqlActSignatureCommand.Digest(snapshot)!=sections!.Digest)
                throw new SqlWriteDependencyException("Остатки или разбивка КС изменились.");
            var validated=SqlServerActs.ValidateSections(snapshot,allocation.Amounts);
            if(validated.Json!=allocation.Json || !SqlServerActs.ApplySections(conn,tx,snapshot,validated))
                throw new SqlWriteDependencyException("Разбивка не подтверждена.");
        }
        else
        {
            if(!SqlServerActs.ApplySmrBySystem(conn,tx,act,h.ContractId,desired.BySystem))
                throw new SqlWriteDependencyException("Признак СМР по системам не подтверждён.");
        }
        // The journal payload is provisional until the exact native proof
        // succeeds after DML, business audit and journal INSERT triggers.
        // A failure rolls back both the adjustment and its journal record.
        var receipt=new SqlWriteReceipt(intent,Changes(act,n,desired,IsDiscount,bySystem is not null)
            .Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        var persisted=ReadBasis(conn,tx,h.ContractId,act,original.GrossAdjustmentCents);
        var afterStorage=SqlActChargeOriginal.ReadChargeFinancialStorage(conn,tx,persisted.Identity,default);
        if(financialStorage!=afterStorage || financialPeers is not null &&
            financialPeers!=SqlActChargeOriginal.ReadFinancialPeers(conn,tx,persisted.Identity,act,capturedFinancialStorage:afterStorage))
            throw new SqlWriteDependencyException("При корректировке изменились связанные КС или финансовые реквизиты договора.");
        var actual=persisted.Values;
        RequirePersistedAdjustment(desired,actual);
        RequirePersistedIdentity(h,desired,persisted.Identity);
        RequirePersistedLines(original.NativeLinesDigest,
            SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,original.LineCount));
        RequirePersistedHeader(original.ProtectedHeaderDigest,
            ReadProtectedHeader(conn,tx,persisted.Identity,act,out _,out var persistedBudget,bySystemOnly:original.BySystemOnly));
        RequirePersistedBudget(initialBudget,persistedBudget);
        if(record) financialPostimage=new(financialStorage,financialPeers);
        if(record && IsDiscount && receipt.Changes.Any(change=>!change.Before.Equals(change.After)))
        {
            // Terminal proofs above already validated these immutable
            // witnesses. Reuse them without loading any contract list or
            // displayed sheet under the write lock.
            discountPostimage=(original with
            { Identity=persisted.Identity, Values=actual, Projection="" },persistedBudget);
        }
        return receipt;
    }

    // Current adjustment originals already contain these receipt fields.
    // Reuse the terminal writer's native postimage and full owner proof; any
    // difference, including a peer edit, uses the existing targeted SQL.
    internal bool ProvesPlainAdjustmentReadback(long contract,long act,SqlWriteReceipt receipt,
        Original fresh,IReadOnlyCollection<SqlActChargeOriginal>? freshCharges,SqlActQuantityCommand.Original? freshGraph=null)
    {
        var h=original.Identity;
        // A stored peer witness cannot disappear into the plain scalar route.
        return financialPostimage is not {Storage:not null} &&
            PlainIdentity(h) && PlainIdentity(ExpectedIdentity(h,desired)) &&
            MatchesCurrentAdjustment(contract,act,receipt,fresh) &&
            MatchesPublishedBasis(contract,act,fresh,freshCharges,freshGraph);
    }

    private bool MatchesCurrentAdjustment(long contract,long act,SqlWriteReceipt receipt,Original fresh)
    {
        var h=original.Identity;
        return original.ActId==act && h.ContractId==contract && fresh.ActId==act &&
            fresh.Identity.SameNative(ExpectedIdentity(h,desired)) && MatchesNative(desired,fresh.Values) &&
            fresh.GrossAdjustmentCents==original.GrossAdjustmentCents && fresh.LineCount==original.LineCount &&
            fresh.NativeLinesDigest==original.NativeLinesDigest && fresh.ProtectedHeaderDigest==original.ProtectedHeaderDigest &&
            fresh.ProtectedTagId==original.ProtectedTagId &&
            receipt.OperationId==Intent.OperationId && receipt.ClientSessionId==Intent.ClientSessionId &&
            receipt.RequestFingerprint==Intent.RequestFingerprint && receipt.Changes.Count==Intent.Changes.Count;
    }

    // Exact linked/special adjustment readback reuses the already observed
    // all-charge Snapshot. The prior graph was fenced before DML and proved
    // after the journal by this same adapter. A recovered receipt without
    // that retained witness still uses the established SQL fallback.
    internal bool? MatchLinkedAdjustmentReadback(long contract,long act,SqlWriteScopePlan plan,SqlWriteReceipt receipt,
        Original fresh,IReadOnlyCollection<SqlActChargeOriginal>? freshCharges)
    {
        var h=original.Identity;
        if(financialPostimage is not { } prior || original.ActId!=act || h.ContractId!=contract ||
            fresh.ActId!=act || fresh.Identity.ContractId!=contract || fresh.Identity.Epoch!=h.Epoch ||
            fresh.Identity.ObjectId!=h.ObjectId || fresh.Identity.AgreementId!=h.AgreementId ||
            receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
            receipt.RequestFingerprint!=Intent.RequestFingerprint || receipt.Changes.Count!=Intent.Changes.Count ||
            freshCharges?.Where(c=>c.Field==SqlActChargeField.Pnr).Take(2).ToArray() is not [var owner] ||
            owner is not {AllowExtras:true,FullRestOnly:false,ExtraFinancialStorageDigest:null,OrdinaryInitialSignedPeer:null} ||
            owner.ActId!=act || !owner.Identity.SameNative(fresh.Identity) || !owner.Value.MatchesNative(fresh.Values.Pnr) ||
            !plan.TryGetMode(new(SqlWriteEntity.Object,h.ObjectId,SqlWriteScopeRole.State),out _) ||
            !plan.TryGetMode(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.State),out _) ||
            !plan.TryGetMode(new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.State),out var contractMode) ||
            contractMode!=SqlWriteLockMode.Exclusive ||
            !plan.TryGetMode(new(SqlWriteEntity.Act,act,SqlWriteScopeRole.State),out var actMode) ||
            actMode!=SqlWriteLockMode.Exclusive ||
            h.BaseContractId is long parent && !plan.TryGetMode(new(SqlWriteEntity.Contract,parent,SqlWriteScopeRole.State),out _) ||
            h.SpecialForm is { } tag && (!plan.TryGetMode(new(SqlWriteEntity.Tag,tag.Id,SqlWriteScopeRole.Identity),out _) ||
                !plan.TryGetMode(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.Aggregate),out var aggregate) ||
                aggregate!=SqlWriteLockMode.Exclusive)) return null;

        var absent=owner is {ChargeFinancialStorageAbsent:true,SpecialFinancialCharge:false,DisplayedOpeningGraph:null};
        var peers=owner.SpecialFinancialCharge ? owner.DisplayedOpeningGraph?.ForFinancialPeerReadback() : null;
        if(!absent && peers is null) return null;
        // Exact current storage/peer mismatch is not missing evidence and
        // must not be hidden by repeating only the mutable local fields.
        if(prior.Storage!=peers?.FinancialStorage || prior.Peers!=peers) return false;
        return MatchesCurrentAdjustment(contract,act,receipt,fresh);
    }

    private static bool MatchesPublishedBasis(long contract,long act,Original fresh,
        IReadOnlyCollection<SqlActChargeOriginal>? freshCharges,SqlActQuantityCommand.Original? freshGraph)
    {
        if(PlainEditableBasis(contract,act,freshCharges,freshGraph) is { } native)
            return native.Identity.SameNative(fresh.Identity) && MatchesNative(native.Values,fresh.Values);
        // With a manual allocation the only independent editor is PNR.
        // FromProjection still read all three raw charges via ReadBasis;
        // PNR proves the fresh exact owner and absence of the financial keys,
        // not an old legal permission or a projection of the allocated money.
        if(fresh.Identity.SectionJson.Length==0 || freshCharges is not {Count:1}) return false;
        return freshCharges.Single() is {Field:SqlActChargeField.Pnr,AllowExtras:true,FullRestOnly:false,
            SpecialFinancialCharge:false,DisplayedOpeningGraph:null,ExtraFinancialStorageDigest:null,
            OrdinaryInitialSignedPeer:null} pnr && pnr.ActId==act && pnr.Identity.SameNative(fresh.Identity) &&
            pnr.Value.MatchesNative(fresh.Values.Pnr);
    }

    private static SqlActChargeOriginal.Scope ExpectedIdentity(SqlActChargeOriginal.Scope original,Native desired)=>
        original with { DiscountOverride=desired.Override,ManualTotalCents=desired.Cents,
            Discount=desired.Percent,SmrBySystem=desired.BySystem,SectionJson=desired.Json };

    internal static void RequirePersistedIdentity(SqlActChargeOriginal.Scope original,Native desired,
        SqlActChargeOriginal.Scope actual)
    {
        if(!actual.SameNative(ExpectedIdentity(original,desired)))
            throw new InvalidDataException("При сохранении корректировки изменилась юридическая принадлежность или реквизиты КС.");
    }

    internal static void RequirePersistedBudget(ContractBudget expected,ContractBudget actual)
    {
        if(expected!=actual)
            throw new InvalidDataException("При корректировке КС изменились исходные суммы или процент СМР договора.");
    }

    internal static void RequirePersistedHeader(string expected,string actual)
    {
        if(!string.Equals(expected,actual,StringComparison.Ordinal))
            throw new InvalidDataException("При сохранении корректировки изменились защищённые реквизиты КС-2.");
    }

    internal static void RequirePersistedLines(string expected,string actual)
    {
        if(!string.Equals(expected,actual,StringComparison.Ordinal))
            throw new InvalidDataException("При сохранении корректировки изменились строки или исторические цены КС-2.");
    }

    private static bool MatchesNative(Native expected,Native actual) =>
        expected==actual &&
        SqlWriteValue.From(expected.Percent).Equals(SqlWriteValue.From(actual.Percent)) &&
        SqlWriteValue.From(expected.ContractRate).Equals(SqlWriteValue.From(actual.ContractRate)) &&
        SqlWriteValue.From(expected.Smr).Equals(SqlWriteValue.From(actual.Smr)) &&
        SqlWriteValue.From(expected.Transport).Equals(SqlWriteValue.From(actual.Transport)) &&
        SqlWriteValue.From(expected.Pnr).Equals(SqlWriteValue.From(actual.Pnr));

    internal static void RequirePersistedAdjustment(Native desired,Native actual)
    {
        if(!MatchesNative(desired,actual))
            throw new InvalidDataException("Сохранённые суммы или разбивка КС не совпали с подтверждённым расчётом.");
    }
}
