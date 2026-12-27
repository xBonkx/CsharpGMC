using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Properties dialog: exact native header and DS fields, no financial
/// writes. A number/date/period or group change is a legal report operation;
/// ordinary DS text retains independent charge values; native collateral is
/// protected within its legal agreement during this transaction.</summary>
internal sealed class SqlActPropertiesCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_act_properties";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal sealed record AdjustedEvidence(int LineCount,string Lines,string ProtectedHeader,
        long? TagId,SqlActAdjustmentCommand.ContractBudget Budget,long Smr,long Transport,long Pnr);
    internal sealed record Native(SqlActChargeOriginal.Scope Identity,long ActId,string DsNo,string DsDate,string DsExtra,
        AdjustedEvidence? Adjusted=null);
    internal sealed record Original(Native Native,SqlServerKsContractScope.Scope Scope,string ScopeDigest)
    {
        internal SqlActChargeCommand.LinkedInitialNativeGraph? LegalNativeGraph { get; init; }
        internal string? SelectedLines { get; init; }
    }
    private readonly Original original;
    private readonly SqlServerActs.ActDraftEdit edit;
    private readonly bool structural;
    internal bool IsStructural=>structural;
    private readonly bool independentDsText;
    private readonly string? proposedLedger;
    private readonly SqlWriteScopePlan scope;

    private SqlActPropertiesCommand(string nonce,Original original,SqlServerActs.ActDraftEdit edit,
        Guid operation,Guid session)
    {
        FixtureNonce=nonce; this.original=original; this.edit=edit;
        var n=original.Native;
        var h=n.Identity;
        structural=edit.Number!=h.ActNumber || edit.Date!=h.Date || edit.PeriodFrom!=h.From ||
            edit.PeriodTo!=h.To || edit.GroupTransfer is not null;
        var changes=Fields(n,edit);
        independentDsText=!structural && n.Adjusted is null && edit.DsDate==n.DsDate &&
            (edit.DsNo!=n.DsNo || edit.DsExtra!=n.DsExtra) && IndependentDsTextScope(original.Scope,h,n.ActId);
        if(edit.GroupTransfer is not null)
        {
            proposedLedger=JsonSerializer.Serialize(original.Scope.ExplicitGroups.PlanDraftTransfer(original.Scope,n.ActId,edit));
            changes.Add(new(new(SqlWriteEntity.Agreement,h.AgreementId,"ks3_explicit"),
                SqlWriteValue.From(original.Scope.Storage!.Ledger),SqlWriteValue.From(proposedLedger)));
        }
        // Native scalar evidence remains exact, including unchanged fields.
        // No financial amount is submitted as a change by this dialog.
        var deps=new List<SqlWriteExpectation>
        {
            new(new(SqlWriteEntity.Act,n.ActId,"properties_identity"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(h)))
        };
        if(n.Adjusted is { } adjusted)
            deps.Add(new(new(SqlWriteEntity.Act,n.ActId,"adjusted_properties_snapshot"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(new { Adjusted=adjusted,h.GrossAdjustmentCents }))));
        if(structural)
        {
            deps.Add(new(new(SqlWriteEntity.Agreement,h.AgreementId,"ks3_properties_snapshot"),SqlWriteValue.From(original.ScopeDigest)));
            deps.Add(new(new(SqlWriteEntity.Agreement,h.AgreementId,"ks3_properties_native_peers"),
                SqlWriteValue.From(original.LegalNativeGraph is null ? null :
                    SqlActSignatureCommand.Digest(new { original.LegalNativeGraph,original.SelectedLines }))));
        }
        Intent=new(operation,session,FixtureKind,changes,deps,protocolEpoch:h.Epoch);
        var requests=SqlActChargeCommand.SharedScopeRequests(h,n.ActId)
            .Append(new(new(SqlWriteEntity.Object,h.ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared))
            .Append(new(new(SqlWriteEntity.Act,n.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive));
        if(n.Adjusted is not null)
        {
            if(n.Adjusted.TagId is long tagId && h.SpecialForm is null)
                requests=requests.Append(new(new(SqlWriteEntity.Tag,tagId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
        }
        // A literal DS description on one ordinary draft does not alter
        // membership, dates, links or any financial graph. Keep the existing
        // shared legal/lifecycle fences and the exclusive target act state;
        // only actual text fields need their own exclusive addresses.
        if(independentDsText)
            requests=requests.Concat(changes.Where(c=>!c.Expected.Equals(c.Desired))
                .Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive)));
        else requests=requests
                .Append(new(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive))
                .Concat(original.Scope.Documents.Select(d=>new SqlWriteScopeRequest(
                    new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)));
        scope=new(requests);
    }

    private static List<SqlWriteChange> Fields(Native n,SqlServerActs.ActDraftEdit edit)
    {
        var h=n.Identity;
        SqlWriteChange Change(string field,object before,object after)=>
            new(new(SqlWriteEntity.Act,n.ActId,field),SqlWriteValue.From(before),SqlWriteValue.From(after));
        return [Change("number",h.ActNumber,edit.Number),Change("date",h.Date,edit.Date),
            Change("period_from",h.From,edit.PeriodFrom),Change("period_to",h.To,edit.PeriodTo),
            Change("ds_no",n.DsNo,edit.DsNo),Change("ds_date",n.DsDate,edit.DsDate),
            Change("ds_extra",n.DsExtra,edit.DsExtra)];
    }

    internal static Native ReadNative(SqlConnection conn,SqlTransaction tx,long contract,long act,
        CancellationToken token=default,SqlServerActs.ActInfo? displayedAct=null,string displayedForm="",
        SqlActSignatureCommand.Original? freshLines=null,SqlKsReadModel? readModel=null)
    {
        if(displayedAct is not null && (displayedAct.Id!=act || displayedAct.ContractId!=contract || displayedAct.Signed))
            throw new SqlWriteDependencyException("Изменился исходный акт для реквизитов.");
        var adjusted=displayedAct is not null && (displayedAct.ManualTotalCents>=0 || displayedAct.GrossAdjustmentCents!=0);
        var tagged=!adjusted && displayedAct is not null && displayedForm.Length!=0;
        if(freshLines is not null) SqlFeedSnapshot.RequireSnapshot(conn,tx);
        var result=ReadNativeCore(conn,tx,contract,act,token,false,out _,adjusted || tagged,displayedAct?.GrossAdjustmentCents??0,freshLines,readModel);
        if(tagged && result.Identity.Form!=displayedForm)
            throw new SqlWriteDependencyException("Изменилась форма отображённого КС-2.");
        if((adjusted || tagged) && displayedAct is not null && (result.Adjusted!.LineCount!=displayedAct.Lines ||
            result.Identity.ManualTotalCents!=displayedAct.ManualTotalCents))
            throw new SqlWriteDependencyException("Изменились строки или ручной итог отображённого КС-2.");
        return result;
    }

    private static Native ReadNativeCore(SqlConnection conn,SqlTransaction tx,long contract,long act,
        CancellationToken token,bool captureAmounts,out SqlActChargeOriginal header,bool protectOriginal=false,long gross=0,
        SqlActSignatureCommand.Original? freshLines=null,SqlKsReadModel? readModel=null)
    {
        header=SqlActChargeOriginal.ReadGroup(conn,tx,contract,act,[SqlActChargeField.Pnr],token,
            requireUnstaged:false,captureUnselected:true,allowSpecialForms:true,allowExtras:true,
            captureNativeLineCount:captureAmounts || protectOriginal,expectedGrossAdjustmentCents:gross,allowAdjustedSpecialForms:true,
            allowSpecialFinancialCharges:true,readModel:readModel).Single();
        AdjustedEvidence? evidence=null;
        if(captureAmounts || protectOriginal)
        {
            if(header.NativeLineCount is not int count)
                throw new SqlWriteDependencyException("Нет точной корректировки итоговой суммы КС-2.");
            long Bits(SqlWriteValue value)=>value.Value is double amount && double.IsFinite(amount) && amount is >=0 and <=1e12
                ? BitConverter.DoubleToInt64Bits(amount)
                : throw new SqlWriteDependencyException("Нет точных финансовых реквизитов КС-2.");
            var fields=SqlActChargeOriginal.UnselectedFields([SqlActChargeField.Pnr]);
            var protectedHeader=SqlActAdjustmentCommand.ReadProtectedHeader(conn,tx,header.Identity,act,
                out var tag,out var budget,token,propertiesEdit:true);
            evidence=new(count,SqlActLifecycleCommand.PublishedNativeLines(header.Identity,act,count,freshLines) ??
                SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,count,token),protectedHeader,tag,budget,Bits(header.UnselectedAmounts[Array.IndexOf(fields,SqlActChargeField.Smr)]),
                Bits(header.UnselectedAmounts[Array.IndexOf(fields,SqlActChargeField.Transport)]),Bits(header.Value));
        }
        using var cmd=new SqlCommand("SELECT ds_no,ds_date,ds_extra FROM dbo.acts WHERE id=@act AND contract_id=@cid AND signed=0",conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contract;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read() || Enumerable.Range(0,3).Any(reader.IsDBNull))
            throw new SqlWriteDependencyException("Нет точных исходных реквизитов КС-2.");
        var result=new Native(header.Identity,act,reader.GetString(0),reader.GetString(1),reader.GetString(2),evidence);
        if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначные реквизиты КС-2.");
        return result;
    }

    private static string Digest(SqlServerKsContractScope.Scope scope)=>SqlActSignatureCommand.Digest(new {
        scope.SelectedDocumentId,scope.LegalAgreementId,scope.AgreementNumber,scope.Documents,scope.Acts,
        scope.Storage,scope.Opening,scope.InitialCosts,Optional=scope.OptionalDeductionsActIds.OrderBy(x=>x) });

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contract,long act,
        SqlWriteFeedCursor? displayed=null,CancellationToken token=default,Native? displayedNative=null)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            var native=ReadNativeCore(conn,tx,contract,act,ct,false,out _,
                displayedNative?.Adjusted is not null,displayedNative?.Identity.GrossAdjustmentCents??0);
            var legal=SqlServerKsContractScope.Read(conn,contract,32,ct,tx,requireOverview:true);
            if(legal.LegalAgreementId!=native.Identity.AgreementId || legal.Storage is null ||
                !legal.Acts.Any(a=>a.Id==act && a.ContractId==contract))
                throw new SqlWriteDependencyException("Принадлежность КС-2 изменилась.");
            return new Original(native,legal,Digest(legal)) {
                LegalNativeGraph=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,legal,act,ct),
                SelectedLines=native.Adjusted?.Lines ?? SqlActLifecycleCommand.ReadNativeDeletionLines(
                    conn,tx,act,legal.Acts.Single(a=>a.Id==act).Lines,ct) };
        },token);

    internal static SqlActPropertiesCommand CreateOwnedSchema32(string nonce,Original original,
        SqlServerActs.ActDraftEdit edit,Guid operation,Guid session)
    {
        if(!Guid.TryParseExact(nonce,"N",out _) || original.Native.Identity.Signed)
            throw new ArgumentException("Exact owned draft properties required.");
        edit=SqlServerActs.NormalizeDraft(edit);
        // SQL date has no timezone/DateTime.Kind. The journal's typed
        // scalar must match the exact SQL representation, not local Kind.
        edit=edit with { Date=DateTime.SpecifyKind(edit.Date,DateTimeKind.Unspecified),
            PeriodFrom=DateTime.SpecifyKind(edit.PeriodFrom,DateTimeKind.Unspecified),
            PeriodTo=DateTime.SpecifyKind(edit.PeriodTo,DateTimeKind.Unspecified) };
        if(edit.Number.Length>32 || edit.DsNo is null || edit.DsNo.Length>32 ||
            edit.DsDate is null || edit.DsDate.Length>16 || edit.DsExtra is null)
            throw new ArgumentException("Недопустимая длина реквизитов КС-2.");
        var h=original.Native.Identity;
        // Match the existing properties dialog: keep the saved KS-3 date
        // and group when the underlying act date changes.
        if(edit.GroupTransfer is null && h.ExplicitGroup is { } group && edit.Date!=h.Date)
            edit=edit with { GroupTransfer=new(group,group,false) };
        if(edit.GroupTransfer is null && h.ExplicitGroup is null &&
            original.Scope.ExplicitGroups.Reserves(KsWorkspaceProjection.GroupKey(edit.Number)))
            throw new InvalidOperationException("Номер занят сохранённой КС-3.");
        return new(nonce,original,edit,operation,session);
    }

    // The publication Snapshot already captured the native properties and
    // independent charge owner (ReadEditable proves the financial keys absent).
    // Ordinary properties (including number/date/period) without a stored
    // group transfer keep the terminal writer's existing legal proof; only
    // the redundant field observation below uses these fresh originals.
    // Missing/changed scope is not a mismatch of our field: use fallback.
    internal bool? MatchPlainPropertiesReadback(long contractId,long actId,SqlWriteReceipt receipt,
        Native? fresh,IReadOnlyCollection<SqlActChargeOriginal>? freshCharges)
    {
        var before=original.Native;
        var h=before.Identity;
        var expected=ExpectedIdentity(h);
        if(edit.GroupTransfer is not null || before.Adjusted is not null ||
            structural && (original.LegalNativeGraph is null || original.SelectedLines is null) ||
            h is not {Signed:false,Form:"",DocumentKind:"main",BaseContractId:null,SpecialForm:null,
                ExplicitGroup:null,GroupFingerprint:null,LinkedInitialNet:null,GrossAdjustmentCents:0,
                ManualTotalCents:-1,SmrBySystem:false,SectionJson:""} ||
            before.ActId!=actId || h.ContractId!=contractId || !PlainLegalScope(original.Scope,h,actId) ||
            fresh is not {Adjusted:null} || fresh.ActId!=actId || !fresh.Identity.SameNative(expected) ||
            freshCharges?.FirstOrDefault(c=>c.Field==SqlActChargeField.Pnr) is not
                {FullRestOnly:false,SpecialFinancialCharge:false,DisplayedOpeningGraph:null,
                    ExtraFinancialStorageDigest:null,OrdinaryInitialSignedPeer:null} owner ||
            owner.ActId!=actId || !owner.Identity.SameNative(expected) ||
            receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
            receipt.RequestFingerprint!=Intent.RequestFingerprint || receipt.Changes.Count!=Intent.Changes.Count)
            return null;

        // The same Fields mapper defines the seven native targets for edit,
        // own inverse and this observation: don't create a second DS mapping.
        var observed=Fields(fresh,edit);
        if(observed.Count!=receipt.Changes.Count) return null;
        var matches=true;
        foreach(var field in observed)
        {
            var index=SqlWriteReceipt.FindTarget(Intent,field.Target);
            if(index<0) return null;
            var written=receipt.Changes[index];
            if(written.Target!=field.Target || !written.Before.Equals(Intent.Changes[index].Expected) ||
                !written.After.Equals(Intent.Changes[index].Desired)) return null;
            matches&=written.After.Equals(field.Expected);
        }
        return matches;
    }

    // Linked/adjusted/grouped properties use the same seven native fields
    // and saved ledger as the writer. Compare the already-read legal graph,
    // selected lines and signed history before skipping the duplicate SQL.
    internal bool? MatchLinkedPropertiesReadback(long contract,long act,SqlWriteReceipt receipt,
        Native fresh,SqlActSignatureCommand.Original? authority)
    {
        var before=original.Native; var h=before.Identity;
        if(before.ActId!=act || h.ContractId!=contract || fresh.ActId!=act ||
            authority is not {SignatureLegalScope:{Storage:not null} current,LegalNativeGraph:not null,NativeLinesDigest:not null} ||
            original.Scope.Storage is null || original.LegalNativeGraph is null || original.SelectedLines is null ||
            authority.Header.ActId!=act || authority.Header.Identity.Epoch!=h.Epoch ||
            !authority.Header.Identity.SameNative(fresh.Identity) || current.SelectedDocumentId!=contract ||
            current.LegalAgreementId!=h.AgreementId || receipt.OperationId!=Intent.OperationId ||
            receipt.ClientSessionId!=Intent.ClientSessionId || receipt.RequestFingerprint!=Intent.RequestFingerprint ||
            receipt.Changes.Count!=Intent.Changes.Count) return null;
        var expected=ExpectedIdentity(h);
        if(edit.GroupTransfer is not null)
        {
            var group=current.ExplicitGroups.Groups.SingleOrDefault(g=>g.Members.Any(m=>m.ActId==act));
            expected=expected with {ExplicitGroup=group?.Number,GroupFingerprint=group is null ? null : SqlActSignatureCommand.Digest(group)};
        }
        // A nonstructural DS edit intentionally doesn't own an earlier
        // amount or peer version. In that case use old SQL if any collateral
        // differs rather than calling a legitimate independent edit a conflict.
        if(!fresh.Identity.SameNative(expected) ||
            before.Adjusted!=fresh.Adjusted || authority.NativeLinesDigest!=original.SelectedLines ||
            (authority.LegalNativeGraph with {SelectedHeader=null})!=original.LegalNativeGraph ||
            !MatchesLinkedPropertiesScope(original.Scope,current) || !MatchesSelectedPropertiesProjection(original.Scope,current))
            return structural ? false : null;

        var observed=Fields(fresh,edit);
        if(edit.GroupTransfer is not null)
            observed.Add(new(new(SqlWriteEntity.Agreement,h.AgreementId,"ks3_explicit"),
                SqlWriteValue.From(current.Storage.Ledger),SqlWriteValue.From(proposedLedger)));
        if(observed.Count!=receipt.Changes.Count) return null;
        var correct=true;
        foreach(var field in observed)
        {
            var index=SqlWriteReceipt.FindTarget(Intent,field.Target);
            if(index<0) return null;
            correct&=receipt.Changes[index].After.Equals(field.Expected);
        }
        return correct;
    }

    private static SqlServerActs.ActInfo NativeAct(SqlServerActs.ActInfo a)=>a with {
        ExplicitKs3Group=null,ExplicitKs3Date=null,Ks3OrderGroup=null,Ks3OrderIndex=null };

    private bool MatchesLinkedPropertiesScope(SqlServerKsContractScope.Scope before,SqlServerKsContractScope.Scope after)
    {
        if(before.Storage is null || after.Storage is null) return false;
        // Exact same signed-history policy as the transaction. It sums the
        // existing captured act amounts; it does not recalculate signed rows.
        try { KsExplicitGroups.RequireSignedHistoryUnchanged(before,after); }
        catch(InvalidOperationException) { return false; }
        var act=original.Native.ActId;
        var expectedStorage=edit.GroupTransfer is null ? before.Storage : before.Storage with {Ledger=proposedLedger};
        return after.LegalAgreementId==original.Native.Identity.AgreementId &&
            after.Documents.SequenceEqual(before.Documents) &&
            after.Storage==expectedStorage &&
            after.Acts.Where(a=>a.Id!=act).Select(NativeAct).OrderBy(a=>a.Id).SequenceEqual(
                before.Acts.Where(a=>a.Id!=act).Select(NativeAct).OrderBy(a=>a.Id)) &&
            (edit.GroupTransfer is null || after.Acts.Any(a=>a.Id==act && a.ContractId==original.Native.Identity.ContractId &&
                KsWorkspaceProjection.GroupKey(a)==edit.GroupTransfer.To));
    }

    private bool MatchesSelectedPropertiesProjection(SqlServerKsContractScope.Scope before,SqlServerKsContractScope.Scope after)
    {
        var act=original.Native.ActId;
        var selected=before.Acts.SingleOrDefault(a=>a.Id==act);
        var actual=after.Acts.SingleOrDefault(a=>a.Id==act);
        return after.AgreementNumber==before.AgreementNumber &&
            after.OptionalDeductionsActIds.SetEquals(before.OptionalDeductionsActIds) &&
            after.Opening==before.Opening && after.InitialCosts==before.InitialCosts &&
            selected is not null && actual is not null && NativeAct(actual)==NativeAct(selected with {
                Number=edit.Number,Date=edit.Date,PeriodFrom=edit.PeriodFrom,PeriodTo=edit.PeriodTo});
    }

    private SqlActChargeOriginal.Scope ExpectedIdentity(SqlActChargeOriginal.Scope h) =>
        h with {ActNumber=edit.Number,Date=edit.Date,From=edit.PeriodFrom,To=edit.PeriodTo};

    private static bool PlainLegalScope(SqlServerKsContractScope.Scope scope,SqlActChargeOriginal.Scope h,long actId) =>
        scope.SelectedDocumentId==h.ContractId && scope.LegalAgreementId==h.AgreementId &&
        scope.Documents is [var doc] && doc.Id==h.ContractId && doc.ObjectId==h.ObjectId &&
        doc.Kind=="main" && doc.BaseContractId is null && doc.Number==h.DocumentNumber && doc.Form==h.Form &&
        scope is {Opening:null,InitialCosts:null,OptionalDeductionsActIds.Count:0,
            Storage:{Initial:null,Opening:null,OptionalDeductions:null,Order:null,
                Ledger:null or "{\"Version\":1,\"Groups\":[]}"}} &&
        scope.ExplicitGroups is {Version:1,Groups.Length:0} &&
        scope.Acts.Where(a=>a.Id==actId).Take(2).ToArray() is [var act] &&
        act.ContractId==h.ContractId && !act.Signed && act.Number==h.ActNumber &&
        act.Date==h.Date && act.PeriodFrom==h.From && act.PeriodTo==h.To;

    // Narrow only the ordinary draft with no persisted legal financial graph.
    // The existing Snapshot has already proved complete legal ownership,
    // including the exact main/annex association for a linked document.
    private static bool IndependentDsTextScope(SqlServerKsContractScope.Scope scope,SqlActChargeOriginal.Scope h,long actId) =>
        h is {Signed:false,Form:"",SpecialForm:null,ExplicitGroup:null,GroupFingerprint:null,LinkedInitialNet:null,
            GrossAdjustmentCents:0,ManualTotalCents:-1,SmrBySystem:false,SectionJson:"",DiscountOverride:false} &&
        h.DocumentKind is ("main" or "dop") && scope.SelectedDocumentId==h.ContractId && scope.LegalAgreementId==h.AgreementId &&
        scope.Documents.All(d=>d.ObjectId==h.ObjectId && d.Form.Length==0) &&
        scope.Documents.Where(d=>d.Kind=="main").Take(2).ToArray() is [var main] &&
        main.Id==(h.BaseContractId??h.ContractId) && main.BaseContractId is null && main.Number==(h.BaseNumber??h.DocumentNumber) &&
        scope.Documents.Where(d=>d.Id==h.ContractId).Take(2).ToArray() is [var doc] &&
        doc.Kind==h.DocumentKind && doc.Number==h.DocumentNumber && doc.BaseContractId==h.BaseContractId &&
        scope is {Opening:null,InitialCosts:null,OptionalDeductionsActIds.Count:0,
            Storage:{Initial:null,Opening:null,OptionalDeductions:null,Order:null,Ledger:null},
            ExplicitGroups:{Version:1,Groups.Length:0}} &&
        scope.Acts.Where(a=>a.Id==actId).Take(2).ToArray() is [var act] && act.ContractId==h.ContractId &&
        !act.Signed && act.Number==h.ActNumber && act.Date==h.Date && act.PeriodFrom==h.From && act.PeriodTo==h.To;

    internal SqlActPropertiesCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        if(structural) throw new InvalidOperationException("Изменения состава и дат КС подтверждаются отдельно.");
        var inverse=SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind);
        var n=original.Native;
        var advanced=original with { Native=n with { DsNo=edit.DsNo,DsDate=edit.DsDate,DsExtra=edit.DsExtra } };
        var reverse=new SqlActPropertiesCommand(FixtureNonce,advanced,
            edit with { DsNo=n.DsNo,DsDate=n.DsDate,DsExtra=n.DsExtra },operation,owner);
        if(reverse.Intent.RequestFingerprint!=inverse.RequestFingerprint)
            throw new InvalidOperationException("Точная отмена реквизитов не подтверждена.");
        return reverse;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact properties intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,record:false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,record:true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool record)
    {
        RequireIntent(intent);
        var n=original.Native;
        var h=n.Identity;
        var current=ReadNativeCore(conn,tx,h.ContractId,n.ActId,default,true,out var beforeCharges,n.Adjusted is not null,h.GrossAdjustmentCents);
        if((n.Adjusted is null ? current with { Adjusted=null } : current)!=n || !current.Identity.SameNative(h)) throw new SqlWriteDependencyException("Реквизиты КС-2 изменились.");
        var nativePeers=independentDsText ? null : SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,original.Scope,n.ActId);
        var beforeStorage=structural ? null : SqlActChargeOriginal.ReadChargeFinancialStorage(conn,tx,current.Identity,default);
        if(independentDsText && beforeStorage is not null)
            throw new SqlWriteDependencyException("Появились связанные финансовые реквизиты КС-3. Обновите акт.");
        SqlServerKsContractScope.Scope? legal=null;
        SqlServerKsExplicitGroups.DraftTransferPlan? groupPlan=null;
        if(structural)
        {
            legal=SqlServerKsContractScope.Read(conn,h.ContractId,32,transaction:tx,requireOverview:true);
            if(Digest(legal)!=original.ScopeDigest || nativePeers!=original.LegalNativeGraph ||
                current.Adjusted?.Lines!=original.SelectedLines ||
                !SqlServerKsContractScope.MatchesGroupWrite(original.Scope,legal))
                throw new SqlWriteDependencyException("Состав или суммы КС-3 изменились.");
            if(edit.GroupTransfer is not null)
            {
                groupPlan=SqlServerKsExplicitGroups.PrepareDraftTransfer(conn,tx,h.ContractId,n.ActId,edit,32,legal);
                if(JsonSerializer.Serialize(groupPlan.Proposed)!=proposedLedger)
                    throw new SqlWriteDependencyException("План переноса КС-2 изменился.");
            }
        }
        // Read current amounts for audit only, not for writing. A concurrent
        // completed charge change is preserved when only DS text is edited.
        var before=SqlServerActs.ReadDetails(conn,n.ActId,transaction:tx,rehearsalSchema:32);
        if(independentDsText && (before.Signed || before.ContractLocked || before.ContractId!=h.ContractId))
            throw new SqlWriteDependencyException("Изменился исходный акт для реквизитов ДС.");
        var actualEdit=edit with { Smr=before.Smr,Transport=before.Transport,Pnr=before.Pnr,SmrBySystem=before.SmrBySystem };
        var textChanges=independentDsText ? intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)).ToArray() : null;
        if(!SqlServerActs.ApplyDraftFields(conn,tx,n.ActId,h.ContractId,actualEdit,propertiesOnly:true,dsTextChanges:textChanges))
            throw new SqlWriteDependencyException("Сохранение реквизитов не подтверждено.");
        if(groupPlan is not null)
            SqlServerKsExplicitGroups.PersistDraftTransfer(conn,tx,h.ContractId,n.ActId,edit.GroupTransfer!,groupPlan,32);
        SqlServerActs.LogDraftEdit(conn,tx,n.ActId,h.ContractId,actualEdit);
        // Keep the existing readback count. The predicted receipt stays
        // provisional in this transaction until native state matches it after
        // both business audit and journal triggers have run.
        var receipt=new SqlWriteReceipt(intent,
            intent.Changes.Select(ch=>new SqlWriteAppliedChange(ch.Target,ch.Expected,ch.Desired)));
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        var readback=ReadNativeCore(conn,tx,h.ContractId,n.ActId,default,true,out var afterCharges,n.Adjusted is not null,h.GrossAdjustmentCents);
        if(readback.Adjusted!=current.Adjusted || !afterCharges.Value.Equals(beforeCharges.Value) ||
            !afterCharges.UnselectedAmounts.SequenceEqual(beforeCharges.UnselectedAmounts))
            throw new SqlWriteDependencyException("Изменились точные финансовые суммы при сохранении реквизитов КС-2.");
        if(!structural && beforeStorage!=SqlActChargeOriginal.ReadChargeFinancialStorage(conn,tx,readback.Identity,default) ||
            !independentDsText && nativePeers!=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,original.Scope,n.ActId))
            throw new SqlWriteDependencyException("Реквизиты изменили точных владельцев или соседние строки КС.");
        var after=SqlServerActs.ReadDetails(conn,n.ActId,transaction:tx,rehearsalSchema:32);
        if(after!= (before with { Number=edit.Number,Date=edit.Date,PeriodFrom=edit.PeriodFrom,PeriodTo=edit.PeriodTo,
            DsNo=edit.DsNo,DsDate=edit.DsDate,DsExtra=edit.DsExtra }))
            throw new InvalidDataException("Свойства или финансовые поля не совпали с подтверждённой операцией.");
        var expectedIdentity=ExpectedIdentity(h);
        if(groupPlan is not null)
            expectedIdentity=expectedIdentity with { ExplicitGroup=readback.Identity.ExplicitGroup,
                GroupFingerprint=readback.Identity.GroupFingerprint };
        if(readback.DsNo!=edit.DsNo || readback.DsDate!=edit.DsDate || readback.DsExtra!=edit.DsExtra ||
            !readback.Identity.SameNative(expectedIdentity))
            throw new InvalidDataException("Точные реквизиты КС-2 не подтверждены.");
        if(legal is not null)
        {
            var legalAfter=SqlServerKsContractScope.Read(conn,h.ContractId,32,transaction:tx,requireOverview:true);
            if(!MatchesLinkedPropertiesScope(legal,legalAfter))
                throw new SqlWriteDependencyException("Изменился юридический состав КС-3 после записи реквизитов.");
        }
        return receipt;
    }
}
