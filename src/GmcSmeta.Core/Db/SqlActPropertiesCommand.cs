using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Properties dialog: exact native header and DS fields, no financial
/// writes. A number/date/period or group change is a legal report operation;
/// ordinary DS text changes only fence the selected act.</summary>
internal sealed class SqlActPropertiesCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_act_properties";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal sealed record AdjustedEvidence(int LineCount,string Lines,string ProtectedHeader,
        long? TagId,SqlActAdjustmentCommand.ContractBudget Budget,long Smr,long Transport,long Pnr,
        [property:System.Text.Json.Serialization.JsonIgnore]string? OrdinaryTaggedPeers=null);
    internal sealed record Native(SqlActChargeOriginal.Scope Identity,long ActId,string DsNo,string DsDate,string DsExtra,
        AdjustedEvidence? Adjusted=null);
    internal sealed record Original(Native Native,SqlServerKsContractScope.Scope Scope,string ScopeDigest);
    private readonly Original original;
    private readonly SqlServerActs.ActDraftEdit edit;
    private readonly bool structural;
    internal bool IsStructural=>structural;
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
        if(structural && h.DocumentKind=="dop" && n.Adjusted?.OrdinaryTaggedPeers is not null)
            throw new SqlWriteDependencyException("Изменения номера, дат и группы КС-2 допсоглашения требуют отдельного точного подтверждения КС-3.");
        var changes=Fields(n,edit);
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
        if(n.Adjusted?.OrdinaryTaggedPeers is { } peers)
            deps.Add(new(new(SqlWriteEntity.Act,n.ActId,"ordinary_tagged_properties_peers"),SqlWriteValue.From(peers)));
        if(structural)
            deps.Add(new(new(SqlWriteEntity.Agreement,h.AgreementId,"ks3_properties_snapshot"),
                SqlWriteValue.From(original.ScopeDigest)));
        Intent=new(operation,session,FixtureKind,changes,deps,protocolEpoch:h.Epoch);
        var requests=SqlActChargeCommand.SharedScopeRequests(h,n.ActId)
            .Append(new(new(SqlWriteEntity.Act,n.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive));
        if(n.Adjusted is not null)
        {
            requests=requests.Append(new(new(SqlWriteEntity.Object,h.ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
            if(n.Adjusted.TagId is long tagId && h.SpecialForm is null)
                requests=requests.Append(new(new(SqlWriteEntity.Tag,tagId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
        }
        if(!structural && n.Adjusted?.OrdinaryTaggedPeers is not null)
            requests=requests.Append(new(new(SqlWriteEntity.Agreement,h.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive));
        if(structural)
            requests=requests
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
        CancellationToken token=default,SqlServerActs.ActInfo? displayedAct=null,string displayedForm="")
    {
        if(displayedAct is not null && (displayedAct.Id!=act || displayedAct.ContractId!=contract || displayedAct.Signed))
            throw new SqlWriteDependencyException("Изменился исходный акт для реквизитов.");
        var adjusted=displayedAct is not null && (displayedAct.ManualTotalCents>=0 || displayedAct.GrossAdjustmentCents!=0);
        var tagged=!adjusted && displayedAct is not null && displayedForm.Length!=0;
        var result=ReadNativeCore(conn,tx,contract,act,token,false,out _,adjusted,displayedAct?.GrossAdjustmentCents??0,tagged);
        if(tagged && result.Identity.Form!=displayedForm)
            throw new SqlWriteDependencyException("Изменилась форма отображённого КС-2.");
        if((adjusted || tagged) && (result.Adjusted!.LineCount!=displayedAct!.Lines ||
            result.Identity.ManualTotalCents!=displayedAct.ManualTotalCents))
            throw new SqlWriteDependencyException("Изменились строки или ручной итог отображённого КС-2.");
        return result;
    }

    private static Native ReadNativeCore(SqlConnection conn,SqlTransaction tx,long contract,long act,
        CancellationToken token,bool captureAmounts,out SqlActChargeOriginal header,bool adjusted=false,long gross=0,bool ordinaryTagged=false)
    {
        header=SqlActChargeOriginal.ReadGroup(conn,tx,contract,act,[SqlActChargeField.Pnr],token,
            requireUnstaged:true,captureUnselected:captureAmounts || adjusted || ordinaryTagged,allowSpecialForms:adjusted || ordinaryTagged,
            captureNativeLineCount:adjusted || ordinaryTagged,expectedGrossAdjustmentCents:gross,allowAdjustedSpecialForms:adjusted).Single();
        AdjustedEvidence? evidence=null;
        if(adjusted || ordinaryTagged)
        {
            if((adjusted && gross==0 && header.Identity.ManualTotalCents<0) || header.NativeLineCount is not int count)
                throw new SqlWriteDependencyException("Нет точной корректировки итоговой суммы КС-2.");
            long Bits(SqlWriteValue value)=>value.Value is double amount && double.IsFinite(amount) && amount is >=0 and <=1e12
                ? BitConverter.DoubleToInt64Bits(amount)
                : throw new SqlWriteDependencyException("Нет точных финансовых реквизитов КС-2.");
            var fields=SqlActChargeOriginal.UnselectedFields([SqlActChargeField.Pnr]);
            var protectedHeader=SqlActAdjustmentCommand.ReadProtectedHeader(conn,tx,header.Identity,act,
                out var tag,out var budget,token,propertiesEdit:true);
            evidence=new(count,SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,count,token),
                protectedHeader,tag,budget,Bits(header.UnselectedAmounts[Array.IndexOf(fields,SqlActChargeField.Smr)]),
                Bits(header.UnselectedAmounts[Array.IndexOf(fields,SqlActChargeField.Transport)]),Bits(header.Value),
                ordinaryTagged?ReadOrdinaryTaggedPeers(conn,tx,header,token):null);
        }
        else if(header.Identity.ManualTotalCents>=0)
            throw new SqlWriteDependencyException("Для ручного итога КС-2 требуется точный исходный снимок.");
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

    private static string ReadOrdinaryTaggedPeers(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal header,CancellationToken token)
    {
        var h=header.Identity;
        var act=header.ActId;
        if(h.SpecialForm is null || h.ManualTotalCents!=-1 || h.GrossAdjustmentCents!=0)
            throw new SqlWriteDependencyException("Нет точной формы обычного КС-2.");
        var legal=SqlServerKsContractScope.Read(conn,h.ContractId,32,token,tx,requireOverview:true);
        if(legal.LegalAgreementId!=h.AgreementId || legal.SelectedDocumentId!=h.ContractId ||
            !MatchesOrdinaryTaggedDocuments(legal.Documents,h.ObjectId,h.ContractId,h.DocumentKind,h.BaseContractId,h.Form) ||
            !legal.Acts.Any(a=>a.Id==act && a.ContractId==h.ContractId))
            throw new SqlWriteDependencyException("Изменился состав договора для реквизитов КС-2.");
        var peers=legal.Acts.Where(a=>a.Id!=act).ToArray();
        var rows=peers.Sum(a=>(long)a.Lines);
        if(peers.Length>128 || rows>4096L || peers.Any(a=>a.Lines<0 || !(a.ContractId==h.ContractId || a.ContractId==h.BaseContractId)))
            throw new SqlWriteDependencyException("Состав соседних КС-2 превышает допустимый объём.");
        // The rounded overview cannot detect native money/line drift (including
        // changes made by a journal trigger). Reuse the exact peer witness.
        if(h.DocumentKind=="dop")
        {
            if(legal.Storage is null)
                throw new SqlWriteDependencyException("Нет исходных данных КС-3 допсоглашения.");
            // Peer-only excludes the selected act's mutable DS text; its own
            // rows and financial header are independently witnessed above.
            var graph=SqlActChargeCommand.ReadLinkedInitialNativeGraph(conn,tx,header,token,peerOnly:true);
            return SqlActSignatureCommand.Digest(new { graph, legal.Documents, legal.Storage });
        }
        return SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,
            (int)rows,token,agreementId:h.AgreementId,expectedPeerActs:peers.Length);
    }

    internal static bool MatchesOrdinaryTaggedDocuments(IReadOnlyList<SqlServerKsContractScope.Document> documents,
        long objectId,long contractId,string kind,long? baseId,string form)
    {
        if(form.Length==0 || documents.Any(d=>d.ObjectId!=objectId) ||
            documents.Count(d=>d.Id==contractId && d.Kind==kind && d.BaseContractId==baseId && d.Form==form)!=1)
            return false;
        return kind switch
        {
            "main" => baseId is null && documents.Count==1,
            "dop" => baseId is long parent && parent!=contractId && documents.Count==2 &&
                documents.Any(d=>d.Id==parent && d.Kind=="main" && d.BaseContractId is null && d.Form.Length==0),
            _ => false
        };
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
                displayedNative?.Adjusted is { OrdinaryTaggedPeers:null },displayedNative?.Identity.GrossAdjustmentCents??0,
                displayedNative?.Adjusted?.OrdinaryTaggedPeers is not null);
            var legal=SqlServerKsContractScope.Read(conn,contract,32,ct,tx,requireOverview:true);
            if(legal.LegalAgreementId!=native.Identity.AgreementId || legal.Storage is null ||
                !legal.Acts.Any(a=>a.Id==act && a.ContractId==contract))
                throw new SqlWriteDependencyException("Принадлежность КС-2 изменилась.");
            return new Original(native,legal,Digest(legal));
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
        var current=ReadNativeCore(conn,tx,h.ContractId,n.ActId,default,true,out var beforeCharges,n.Adjusted is { OrdinaryTaggedPeers:null },h.GrossAdjustmentCents,
            n.Adjusted?.OrdinaryTaggedPeers is not null);
        if(current!=n || !current.Identity.SameNative(h)) throw new SqlWriteDependencyException("Реквизиты КС-2 изменились.");
        SqlServerKsContractScope.Scope? legal=null;
        SqlServerKsExplicitGroups.DraftTransferPlan? groupPlan=null;
        if(structural)
        {
            legal=SqlServerKsContractScope.Read(conn,h.ContractId,32,transaction:tx,requireOverview:true);
            if(Digest(legal)!=original.ScopeDigest || !SqlServerKsContractScope.MatchesGroupWrite(original.Scope,legal))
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
        var actualEdit=edit with { Smr=before.Smr,Transport=before.Transport,Pnr=before.Pnr,SmrBySystem=before.SmrBySystem };
        if(!SqlServerActs.ApplyDraftFields(conn,tx,n.ActId,h.ContractId,actualEdit,propertiesOnly:true))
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
        var readback=ReadNativeCore(conn,tx,h.ContractId,n.ActId,default,true,out var afterCharges,n.Adjusted is { OrdinaryTaggedPeers:null },h.GrossAdjustmentCents,
            n.Adjusted?.OrdinaryTaggedPeers is not null);
        if(readback.Adjusted!=n.Adjusted || !afterCharges.Value.Equals(beforeCharges.Value) ||
            !afterCharges.UnselectedAmounts.SequenceEqual(beforeCharges.UnselectedAmounts))
            throw new SqlWriteDependencyException("Изменились точные финансовые суммы при сохранении реквизитов КС-2.");
        var after=SqlServerActs.ReadDetails(conn,n.ActId,transaction:tx,rehearsalSchema:32);
        if(after!= (before with { Number=edit.Number,Date=edit.Date,PeriodFrom=edit.PeriodFrom,PeriodTo=edit.PeriodTo,
            DsNo=edit.DsNo,DsDate=edit.DsDate,DsExtra=edit.DsExtra }))
            throw new InvalidDataException("Свойства или финансовые поля не совпали с подтверждённой операцией.");
        var expectedIdentity=h with { ActNumber=edit.Number,Date=edit.Date,From=edit.PeriodFrom,To=edit.PeriodTo };
        if(groupPlan is not null)
            expectedIdentity=expectedIdentity with { ExplicitGroup=readback.Identity.ExplicitGroup,
                GroupFingerprint=readback.Identity.GroupFingerprint };
        if(readback.DsNo!=edit.DsNo || readback.DsDate!=edit.DsDate || readback.DsExtra!=edit.DsExtra ||
            !readback.Identity.SameNative(expectedIdentity))
            throw new InvalidDataException("Точные реквизиты КС-2 не подтверждены.");
        if(legal is not null)
        {
            var legalAfter=SqlServerKsContractScope.Read(conn,h.ContractId,32,transaction:tx,requireOverview:true);
            KsExplicitGroups.RequireSignedHistoryUnchanged(legal,legalAfter);
            // Only the edited native header may change. Group overlays and
            // stored-order ranks are projections of the separately checked ledger.
            static SqlServerActs.ActInfo NativeAct(SqlServerActs.ActInfo a)=>a with {
                ExplicitKs3Group=null,ExplicitKs3Date=null,Ks3OrderGroup=null,Ks3OrderIndex=null };
            var expectedStorage=groupPlan is null ? legal.Storage : legal.Storage! with { Ledger=proposedLedger };
            if(legalAfter.LegalAgreementId!=h.AgreementId ||
                !legalAfter.Documents.SequenceEqual(legal.Documents) ||
                !legalAfter.Acts.Where(a=>a.Id!=n.ActId).Select(NativeAct).OrderBy(a=>a.Id).SequenceEqual(
                    legal.Acts.Where(a=>a.Id!=n.ActId).Select(NativeAct).OrderBy(a=>a.Id)) ||
                legalAfter.Storage!=expectedStorage ||
                groupPlan is not null && !legalAfter.Acts.Any(a=>a.Id==n.ActId && a.ContractId==h.ContractId &&
                    KsWorkspaceProjection.GroupKey(a)==edit.GroupTransfer!.To))
                throw new SqlWriteDependencyException("Изменился юридический состав КС-3 после записи реквизитов.");
        }
        return receipt;
    }
}
