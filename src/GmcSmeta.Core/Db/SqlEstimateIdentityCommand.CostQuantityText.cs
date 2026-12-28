using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // One ordinary root, one logical native formula key. Procurement-backed
    // and linked writers keep their own distinct guards.
    internal static bool IsPlainTextNumberField(string? field) => field is "qty" or "price" or "purchase_price" or "work_price";
    private static bool PlainTextNumberOwner(SqlEstimateIdentityOriginal source) => source.EstimateCells &&
        source.Owner is {Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,AgreementId:null,BaseContractId:null,StageOf:null,AnnexNumber:""};

    private static bool PlainNumberIdentity(SqlEstimateIdentityOriginal source,SqlScopedNumericCell basis,SqlEstimateIdentityOriginal.Row row)
    {
        var owner=source.Owner;
        return PlainTextNumberOwner(source) && IsPlainTextNumberField(SqlPositionNumericPolicy.Column(basis.Field)) &&
            basis.Identity is {Schema32Fixture:true,ComponentNumeric:false,ParentId:null,StageSourceId:null} native &&
            native.ContractId==owner.ContractId && native.ObjectId==owner.ObjectId && native.ProtocolEpoch==owner.ProtocolEpoch &&
            native.PositionId==row.Id && !source.HasChildren(row.Id) && row is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} &&
            row.System==native.SystemId && row.Name.Equals(native.Name) && row.Unit.Equals(native.Unit) && row.Catalog.Equals(native.CatalogId) &&
            (basis.Field!=SqlPositionNumericField.Quantity || row.Quantity.Equals(basis.Value)) &&
            SupportsCostTabRootText(source,row.Id,"name") && native.Form.MatchesNative(owner.Form);
    }

    private static bool PlainTextNumberBasis(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand prepared,SqlScopedNumericCell basis,
        SqlEstimateIdentityOriginal.Row? terminal=null,bool allowProtectedFormula=false,Func<string,IDisposable?>? phase=null)
    {
        var row=terminal??source.Rows.GetValueOrDefault(basis.PositionId);
        if(row is null || !PlainNumberIdentity(source,basis,row) || prepared.Adapter is not SqlPurchasePriceKeyCommand q || !(allowProtectedFormula?q.IsOrdinaryProtectedNumber:q.IsOrdinaryInputLiteral) ||
            !ReferenceEquals(prepared.Intent,q.Intent) || prepared.FixtureNonce!=source.Nonce || q.FixtureNonce!=source.Nonce ||
            prepared.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch || q.PositionIds.SingleOrDefault()!=basis.PositionId || basis.Field!=q.Field ||
            prepared.Intent.Changes is not [var formula,var value])return false;
        var column=SqlPositionNumericPolicy.Column(q.Field);
        try
        {
            if(formula.Target!=Target(row.Id,"formula_"+column) || !formula.Expected.Equals(basis.FormulaEvidence) ||
                !allowProtectedFormula && formula.Desired.Value is not null)return false;
            // Patch parses the exact native map, verifies the expected logical
            // key (including missing vs JSON null), then checks the desired key.
            // A second Read of the same original is redundant, even on a no-op.
            using(phase?.Invoke("independent_root_formula_patch"))
                _=SqlFormulaKeyEvidence.Patch(row.Formulas,column,formula.Expected,formula.Desired);
            return value.Target==Target(row.Id,column) && value.Expected.Equals(basis.Value) && value.Desired.Value is (null or double) &&
                (!value.Expected.Equals(value.Desired) || !formula.Expected.Equals(formula.Desired)) &&
                (q.Field!=SqlPositionNumericField.Quantity || value.Desired.Value is double) &&
                (value.Desired.Value is not double v || double.IsFinite(v)) &&
                basis.Identity.PositionDependencies(true).All(e=>prepared.Intent.Expectations.Contains(e) ||
                    prepared.Intent.Changes.Any(c=>c.Target==e.Target && c.Expected.Equals(e.Expected)));
        }
        catch(Exception ex) when(ex is System.IO.InvalidDataException or InvalidOperationException or System.Text.Json.JsonException){return false;}
    }

    internal static bool IsConfirmedPlainRootNumber(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand earlier,
        SqlWriteExecutionResult? result,SqlScopedNumericCell basis,Guid session,bool allowProtectedFormula=false) =>
        ConfirmedPlainNumberRow(source,earlier,result,basis,session,allowProtectedFormula) is not null;

    private static SqlEstimateIdentityOriginal.Row? ConfirmedPlainNumberRow(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand earlier,
        SqlWriteExecutionResult? result,SqlScopedNumericCell basis,Guid session,bool allowProtectedFormula)
    {
        if(!PlainTextNumberBasis(source,earlier,basis,allowProtectedFormula:allowProtectedFormula) ||
            !SqlWriteReceipt.IsConfirmed(session,earlier.Intent,result) || earlier.Adapter is not SqlPurchasePriceKeyCommand q)return null;
        try
        {
            var advanced=q.AdvanceOwnedLogical(session,result!);
            if(!SqlPlainPositionRead.SameIdentity(advanced.Identity,basis.Identity))return null;
            var row=source.Rows[basis.PositionId];
            var map=SqlFormulaKeyEvidence.Patch(row.Formulas,SqlPositionNumericPolicy.Column(basis.Field),basis.FormulaEvidence,advanced.FormulaEvidence);
            return row with {Quantity=basis.Field==SqlPositionNumericField.Quantity?advanced.Value:row.Quantity,Formulas=map};
        }
        catch(Exception ex) when(ex is System.IO.InvalidDataException or InvalidOperationException or System.Text.Json.JsonException){return null;}
    }

    // Construct the same text writer against the confirmed formula postimage.
    // Keep the published owner object and catalog unchanged: only this prepared
    // command gets the detached row with its one advanced logical key.
    internal static SqlEstimateIdentityCommand CreateAfterConfirmedNumber(SqlEstimateIdentityOriginal source,long id,string field,
        string input,Guid operation,Guid session,bool costTab,SqlWritePreparedCommand earlier,
        SqlWriteExecutionResult? confirmed,SqlScopedNumericCell basis)
    {
        if(id!=basis.PositionId || !SupportsCostTabRootText(source,id,field) || source.HasChildren(id) ||
            ConfirmedPlainNumberRow(source,earlier,confirmed,basis,session,true) is not {} row || earlier.Intent.OperationId==operation)
            throw new SqlWriteDependencyException("Не подтверждена исходная формула строки.");
        var text=CreateCore(source,field,[id],input,operation,session,null,costTab,confirmedRoot:row);
        if(!text.IsPlainMixedText(source))throw new SqlWriteDependencyException("Изменился вид или исходный состав строки.");
        return text;
    }

    internal static bool CanFollowConfirmedIndependentNumbers(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand first,
        SqlWriteExecutionResult? result,SqlScopedNumericCell prior,SqlWritePreparedCommand next,SqlScopedNumericCell target) =>
        IndependentRootInput.Capture(source,first,prior.PositionId,prior) is {} head &&
        IndependentRootInput.Capture(source,next,target.PositionId,target) is {} tail &&
        head.Confirmed(result,next.Intent.ClientSessionId) && head.CanPrecede(tail);

    private bool IsPlainMixedText(SqlEstimateIdentityOriginal source) => selected is [var id] &&
        MatchesOrdinaryTextQueueOriginal(source,id,field) && !IsCostTabKindChange &&
        !Intent.Changes[0].Expected.Equals(Intent.Changes[0].Desired) &&
        EstimateStatistics.IsWorkName(before[id].Name.Value as string??"")==EstimateStatistics.IsWorkName(after[id].Name.Value as string??"");

    // The existing one-root identity writer owns the catalog assignment.
    // Company financial series uses the same native text+raw map route, only
    // for a material root that keeps its kind and derived area unchanged.
    internal bool MatchesCompanyFinancialRootText(SqlEstimateIdentityOriginal source,long id,string inputField,SqlEstimateIdentityOriginal.Row? confirmedBefore=null) =>
        source.Owner.CompanyId is >0 && IsCostTabRootText && MatchesOrdinaryTextQueueOriginal(source,id,inputField) &&
        IsPlainMixedText(source) && before[id]==(confirmedBefore??source.Rows[id]) &&
        !EstimateStatistics.IsWorkName(before[id].Name.Value as string??"") && before[id].Manual.Value is null &&
        Area.AutoArea(before[id].Name.Value as string,before[id].Unit.Value as string).Value==
            Area.AutoArea(after[id].Name.Value as string,after[id].Unit.Value as string).Value;

    internal SqlEstimateIdentityOriginal.Row? CompanyFinancialRootTextAfter(SqlEstimateIdentityOriginal source,SqlWriteReceipt own,Guid session,SqlEstimateIdentityOriginal.Row? confirmedBefore=null)
    {
        if(selected is not [var id] || !MatchesCompanyFinancialRootText(source,id,field,confirmedBefore) || session==Guid.Empty ||
            own.ClientSessionId!=session || Intent.ClientSessionId!=session || own.OperationId!=Intent.OperationId ||
            own.RequestFingerprint!=Intent.RequestFingerprint || own.GeneratedIdentity is not {} payload ||
            own.Changes is not [var delta] || delta.Target!=Intent.Changes[0].Target ||
            !delta.Before.Equals(Intent.Changes[0].Expected) || !delta.After.Equals(Intent.Changes[0].Desired))return null;
        try
        {
            var catalog=DecodeProof(payload,new(Intent));
            return catalog.Count==1 && catalog.TryGetValue(id,out var change) && before[id].Catalog.MatchesNative(change.Before)?
                after[id] with {Catalog=SqlWriteValue.From(change.After)}:null;
        }
        catch(System.IO.InvalidDataException){return null;}
    }

    // A real ordinary KP or Summary Same-group gesture, not a set of synthetic scalar
    // commands. The native source contains the complete cohort (including
    // unchanged spellings). Keep new/unbound merge, reclassification and area
    // changes on the authoritative full recovery route.
    internal IReadOnlyList<long>? CompanyFinancialGroupLabelIds(SqlEstimateIdentityOriginal source)
    {
        if(previous is not null || !ReferenceEquals(original,source) || source.Owner.CompanyId is not >0 ||
            !(IsOrdinaryEstimateGroupText || IsOrdinarySummaryGroupText) ||
            selected.Length>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers || Intent.Changes.Count!=selected.Length ||
            !Intent.Changes.Any(c=>!c.Expected.Equals(c.Desired)))return null;
        // KP and Summary have deliberately different Same keys. Reuse each
        // complete native selector, not a catalog key or a visible subset.
        var members=IsSummaryGroupText?source.SummaryGroup(summaryGroupKey!.Value):source.Group(groupKey!);
        if(!members.SequenceEqual(selected))return null;
        SqlEstimateIdentityOriginal.Row? target=null;
        foreach(var id in selected)
        {
            if(!source.Rows.TryGetValue(id,out var row) || row!=before[id] || source.HasChildren(id) ||
                row is not {Outside:false,Manual.Value:null} || SqlEstimateIdentityOriginal.Summary(row) ||
                IsSummaryGroupText && !OrdinarySummaryGroupMetadata(row.Extra.Value as string) ||
                EstimateStatistics.IsWorkName(row.Name.Value as string??""))return null;
            var next=after[id];
            if(EstimateStatistics.IsWorkName(next.Name.Value as string??"") ||
                Area.AutoArea(row.Name.Value as string,row.Unit.Value as string).Value!=
                Area.AutoArea(next.Name.Value as string,next.Unit.Value as string).Value ||
                next!=(field=="name"?row with {Name=next.Name}:row with {Unit=next.Unit}))return null;
            if(target is not null && (IsSummaryGroupText
                ?MaterialsMerge.IdentityKey(target.Name.Value as string,target.Unit.Value as string)!=MaterialsMerge.IdentityKey(next.Name.Value as string,next.Unit.Value as string)
                :EstimateGroups.Key(target.Name.Value as string,target.Unit.Value as string)!=EstimateGroups.Key(next.Name.Value as string,next.Unit.Value as string)))return null;
            target??=next;
        }
        if(target is null)return null;
        var targetMembers=IsSummaryGroupText
            ?source.SummaryGroup(MaterialsMerge.IdentityKey(target.Name.Value as string,target.Unit.Value as string))
            :source.Group(EstimateGroups.Key(target.Name.Value as string,target.Unit.Value as string));
        return targetMembers.All(selectedIds.Contains)?Array.AsReadOnly(selected):null;
    }

    internal IReadOnlyList<SqlEstimateIdentityOriginal.Row>? CompanyFinancialGroupLabelsAfter(SqlEstimateIdentityOriginal source,
        SqlWriteReceipt own,Guid session)
    {
        if(CompanyFinancialGroupLabelIds(source) is null || session==Guid.Empty || own.ClientSessionId!=session ||
            Intent.ClientSessionId!=session || own.OperationId!=Intent.OperationId || own.RequestFingerprint!=Intent.RequestFingerprint ||
            own.GeneratedIdentity is not {} payload || own.Changes.Count!=Intent.Changes.Count)return null;
        try
        {
            var catalogs=DecodeProof(payload,new(Intent));
            var rows=new List<SqlEstimateIdentityOriginal.Row>(selected.Length);
            for(int i=0;i<Intent.Changes.Count;i++)
            {
                var wanted=Intent.Changes[i];var delta=own.Changes[i];var id=wanted.Target.Id;
                if(wanted.Target!=Target(id,field) || !selectedIds.Contains(id) || delta.Target!=wanted.Target ||
                    !delta.Before.Equals(wanted.Expected) || !delta.After.Equals(wanted.Desired) ||
                    !catalogs.TryGetValue(id,out var catalog) || !before[id].Catalog.MatchesNative(catalog.Before) ||
                    (delta.Before.Equals(delta.After)?catalog.Before!=catalog.After:
                        string.IsNullOrWhiteSpace(after[id].Name.Value as string)!=(catalog.After is null)))return null;
                rows.Add(after[id] with {Catalog=SqlWriteValue.From(catalog.After)});
            }
            return rows.Count==selected.Length && rows.Select(r=>r.Id).ToHashSet().SetEquals(selected)?rows:null;
        }
        catch(System.IO.InvalidDataException){return null;}
    }

    internal bool MatchesCompanyFinancialGroupLabelReceipt(SqlWriteReceipt own,Guid session) =>
        CompanyFinancialGroupLabelsAfter(original,own,session) is not null;

    // Same persisted generated-slot reader as forward/Undo. The caller also
    // proves the current native range and unchanged financial operands for
    // every selected member in this Snapshot before retaining the graph.
    internal IReadOnlySet<Guid> VerifyCompanyFinancialGroupLabelReceipt(Microsoft.Data.SqlClient.SqlConnection conn,
        Microsoft.Data.SqlClient.SqlTransaction tx,SqlEstimateIdentityOriginal observed,SqlWriteReceipt own,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(observed.Owner!=original.Owner || observed.Nonce!=original.Nonce || !observed.EstimateCells ||
            CompanyFinancialGroupLabelsAfter(original,own,own.ClientSessionId) is not {} rows ||
            rows.Any(row=>observed.HasChildren(row.Id) || !observed.Rows.TryGetValue(row.Id,out var native) || native!=row))return new HashSet<Guid>();
        var payload=SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),ProofBytes,token);
        return payload is not null && payload.AsSpan().SequenceEqual(own.GeneratedIdentity)?new HashSet<Guid>{Intent.OperationId}:new HashSet<Guid>();
    }

    // Both singleton and exact group text are projected by the same native
    // row reducer. The group never receives a standalone scalar permission.
    internal IReadOnlyList<SqlEstimateIdentityOriginal.Row>? CompanyFinancialLabelsAfter(SqlEstimateIdentityOriginal source,
        SqlWriteReceipt own,Guid session) => CompanyFinancialRootTextAfter(source,own,session) is {} row
            ?[row]:CompanyFinancialGroupLabelsAfter(source,own,session);

    internal static SqlEstimateIdentityCommand CreateAfterConfirmedCompanyNumber(SqlEstimateIdentityOriginal source,
        SqlFinancialGraphOriginal basis,SqlFinancialGraphCommand.FinancialRootSeries series,long id,string field,string input,
        Guid operation,Guid session,SqlWritePreparedCommand first,SqlWriteExecutionResult result)
    {
        if(!SqlWriteReceipt.IsConfirmed(session,first.Intent,result) ||
            first.Adapter is not SqlFinancialGraphCommand numeric || first.Intent.OperationId==operation ||
            series.ConfirmedIdentityAfterNumber(basis,source,id,numeric,result.Receipt!,session) is not {} detached)
            throw new SqlWriteDependencyException("Exact confirmed financial root required.");
        var text=CreateCore(source,field,[id],input,operation,session,null,costTabRootText:true,confirmedRoot:detached,
            companyAbsentProcurement:series.Operands[id].ProcurementId is null);
        if(text.Intent.Changes.Any(c=>!c.Expected.Equals(c.Desired)) && !text.MatchesCompanyFinancialRootText(source,id,field,detached))
            throw new SqlWriteDependencyException("Exact unchanged kind/area required.");
        return text;
    }

    // Only the already confirmed same-root typed pair may use this narrow
    // serialized collision exception, shared with ordinary root editing.
    internal static bool SameRootFinancialIdentityScopes(SqlEstimateIdentityOriginal source,
        SqlWritePreparedCommand first,SqlWritePreparedCommand next,long id,string labelField,bool labelFirst,bool number=true) =>
        labelFirst?AllowsConfirmedTextBeforeRoot(first,next,source,id,Target(id,labelField),same:true,number:number):
            AllowsConfirmedRootBeforeText(first,next,source,id,labelField,same:true,number:number);

    internal static bool IsConfirmedPlainRootText(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand prepared,
        SqlWriteExecutionResult? result,Guid session) => ConfirmedPlainTextRow(source,prepared,result,session) is not null;

    private static SqlEstimateIdentityOriginal.Row? ConfirmedPlainTextRow(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand prepared,
        SqlWriteExecutionResult? result,Guid session)
    {
        if(!PlainTextNumberOwner(source) || prepared.Adapter is not SqlEstimateIdentityCommand t || !t.IsPlainMixedText(source) ||
            !ReferenceEquals(t.Intent,prepared.Intent) || !SqlWriteReceipt.IsConfirmed(session,prepared.Intent,result) ||
            result!.Receipt!.GeneratedIdentity is not {} payload)return null;
        try
        {
            var catalog=t.DecodeProof(payload,new(t.Intent));var id=t.selected[0];
            if(catalog.Count!=1 || !catalog.TryGetValue(id,out var change) || !t.before[id].Catalog.MatchesNative(change.Before))return null;
            return t.after[id] with {Catalog=SqlWriteValue.From(change.After)};
        }
        catch(System.IO.InvalidDataException){return null;}
    }

    // Before the next real editor is opened (and again before preparing its
    // intent), derive precisely this root's current identity from the durable
    // prior receipt. A different root keeps its unchanged original.
    internal static SqlScopedNumericCell? RebaseConfirmedTextNumber(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand earlier,
        SqlWriteExecutionResult? confirmed,SqlScopedNumericCell basis,Guid session)
    {
        if(ConfirmedPlainTextRow(source,earlier,confirmed,session) is not {} terminal ||
            !source.Rows.TryGetValue(basis.PositionId,out var row) || !PlainNumberIdentity(source,basis,row))return null;
        try
        {
            if(!SqlFormulaKeyEvidence.Read(row.Formulas,SqlPositionNumericPolicy.Column(basis.Field)).Equals(basis.FormulaEvidence))return null;
        }
        catch(System.IO.InvalidDataException){return null;}
        if(terminal.Id!=row.Id)return basis;
        // Area-derived identities and reclassification are not ordinary scalar
        // display projections. The latter was already ruled out by IsPlainMixedText.
        if(Area.AutoArea(row.Name.Value as string,row.Unit.Value as string).Value!=Area.AutoArea(terminal.Name.Value as string,terminal.Unit.Value as string).Value)return null;
        try { return new(basis.Identity.WithConfirmedRootIdentity(row,terminal),basis.Field,basis.Value,basis.FormulaEvidence); }
        catch(SqlWriteDependencyException){return null;}
    }

    // Only the already acknowledged prefix can release its local read lease.
    // The executing commands still acquire every original scope and CAS witness.
    internal static bool CanFollowConfirmedNumberWithText(SqlWritePreparedCommand earlier,SqlWritePreparedCommand next,
        SqlEstimateIdentityOriginal source,SqlWriteExecutionResult? confirmed,SqlScopedNumericCell basis)
    {
        if(next.Adapter is not SqlEstimateIdentityCommand t || !t.IsPlainMixedText(source) || !ReferenceEquals(t.Intent,next.Intent) ||
            earlier.Intent.OperationId==next.Intent.OperationId)return false;
        var id=t.selected[0];bool same=basis.PositionId==id;
        if(ConfirmedPlainNumberRow(source,earlier,confirmed,basis,next.Intent.ClientSessionId,true) is not {} number)return false;
        if(same && !number.Formulas.Equals(source.Rows[id].Formulas))
        {
            // Old, unrebased text intents must not follow a changed raw map.
            if(t.before[id]!=number)return false;
        }
        return AllowsConfirmedRootBeforeText(earlier,next,source,id,t.field,same,number:true);
    }

    private static bool AllowsConfirmedRootBeforeText(SqlWritePreparedCommand earlier,SqlWritePreparedCommand next,
        SqlEstimateIdentityOriginal source,long id,string field,bool same,bool number) =>
        RootBeforeTextScopes(earlier.DomainScope,next.DomainScope,source,id,field,same,number);

    // Pure reservation-footprint comparison only. A sealed Work+label
    // slot may use it for admission; no SQL command or ACK is implied.
    internal static bool PendingWorkBeforeTextScopes(SqlWriteScopePlan work,SqlWriteScopePlan text,
        SqlEstimateIdentityOriginal source,long id,string field) =>
        RootBeforeTextScopes(work,text,source,id,field,same:true,number:true);

    private static bool RootBeforeTextScopes(SqlWriteScopePlan earlier,SqlWriteScopePlan next,
        SqlEstimateIdentityOriginal source,long id,string field,bool same,bool number)
    {
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,source.Owner.ContractId,SqlWriteScopeRole.Membership);
        bool Allowed(SqlWriteScopeRequest r,SqlWriteLockMode m)=>
            r.Key==membership && r.Mode==SqlWriteLockMode.Shared && m==SqlWriteLockMode.Exclusive ||
            same && (r.Mode==SqlWriteLockMode.Shared && m==SqlWriteLockMode.Exclusive &&
                (r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Identity) ||
                 r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Membership) ||
                 r.Key==SqlPlainPositionRead.FieldScope(Target(id,field),m).Key ||
                 r.Key==SqlPlainPositionRead.FieldScope(Target(id,"catalog_item_id"),m).Key) ||
                number && r.Mode==SqlWriteLockMode.Exclusive && m==SqlWriteLockMode.Shared &&
                r.Key==SqlPlainPositionRead.FieldScope(Target(id,"formulas"),m).Key);
        return !earlier.Requests.Any(r=>next.TryGetMode(r.Key,out var m) &&
            (r.Mode==SqlWriteLockMode.Exclusive || m==SqlWriteLockMode.Exclusive) && !Allowed(r,m));
    }

    internal static bool CanFollowConfirmedTextWithNumber(SqlWritePreparedCommand earlier,SqlWritePreparedCommand next,
        SqlEstimateIdentityOriginal source,SqlWriteExecutionResult? confirmed,SqlScopedNumericCell basis)
    {
        if(RebaseConfirmedTextNumber(source,earlier,confirmed,basis,next.Intent.ClientSessionId) is not {} rebased ||
            earlier.Intent.OperationId==next.Intent.OperationId)return false;
        var same=earlier.Intent.Changes[0].Target.Id==basis.PositionId;
        var row=same?ConfirmedPlainTextRow(source,earlier,confirmed,next.Intent.ClientSessionId):null;
        if(!PlainTextNumberBasis(source,next,rebased,row,allowProtectedFormula:true))return false;
        var id=basis.PositionId;var field=earlier.Intent.Changes[0].Target;
        return AllowsConfirmedTextBeforeRoot(earlier,next,source,id,field,same,number:true);
    }

    private static bool AllowsConfirmedTextBeforeRoot(SqlWritePreparedCommand earlier,SqlWritePreparedCommand next,
        SqlEstimateIdentityOriginal source,long id,SqlWriteTarget field,bool same,bool number) =>
        TextBeforeRootScopes(earlier.DomainScope,next.DomainScope,source,id,field,same,number);

    // Prediction of lock footprint alone, never a native label receipt.
    internal static bool PendingLabelBeforeWorkScopes(SqlWriteScopePlan text,SqlWriteScopePlan work,
        SqlEstimateIdentityOriginal source,long id,string field) =>
        TextBeforeRootScopes(text,work,source,id,Target(id,field),same:true,number:true);

    private static bool TextBeforeRootScopes(SqlWriteScopePlan earlier,SqlWriteScopePlan next,
        SqlEstimateIdentityOriginal source,long id,SqlWriteTarget field,bool same,bool number)
    {
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,source.Owner.ContractId,SqlWriteScopeRole.Membership);
        bool Allowed(SqlWriteScopeRequest r,SqlWriteLockMode m)=>
            r.Key==membership && r.Mode==SqlWriteLockMode.Exclusive && m==SqlWriteLockMode.Shared ||
            same && (r.Mode==SqlWriteLockMode.Exclusive && m==SqlWriteLockMode.Shared &&
                (r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Identity) ||
                 r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Membership) ||
                 r.Key==SqlPlainPositionRead.FieldScope(field,m).Key ||
                 r.Key==SqlPlainPositionRead.FieldScope(Target(id,"catalog_item_id"),m).Key) ||
                number && r.Mode==SqlWriteLockMode.Shared && m==SqlWriteLockMode.Exclusive &&
                r.Key==SqlPlainPositionRead.FieldScope(Target(id,"formulas"),m).Key);
        return !earlier.Requests.Any(r=>next.TryGetMode(r.Key,out var m) &&
            (r.Mode==SqlWriteLockMode.Exclusive || m==SqlWriteLockMode.Exclusive) && !Allowed(r,m));
    }

    // Display-only detached owner. Captured solely from the actual confirmed
    // same-root text and the prepared numeric command. The old native row is
    // still the display source; its label must match before the new owner can
    // participate in the common formula/contract calculation.
    internal sealed class ConfirmedTextNumberProjection
    {
        private readonly SqlEstimateIdentityOriginal.Row before,after;
        private readonly SqlSectionIdentity owner;
        private readonly int rowCount;
        private readonly SqlWriteChange text;
        internal SqlWritePreparedCommand Writer {get;}
        internal long Position=>before.Id;
        private ConfirmedTextNumberProjection(SqlSectionIdentity owner,int rowCount,SqlEstimateIdentityOriginal.Row before,
            SqlEstimateIdentityOriginal.Row after,SqlWriteChange text,SqlWritePreparedCommand writer)
            =>(this.owner,this.rowCount,this.before,this.after,this.text,Writer)=(owner,rowCount,before,after,text,writer);

        internal static ConfirmedTextNumberProjection? Capture(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand earlier,
            SqlWriteExecutionResult? result,SqlScopedNumericCell basis,SqlWritePreparedCommand next,Guid session)
        {
            if(ConfirmedPlainTextRow(source,earlier,result,session) is not {} row || row.Id!=basis.PositionId ||
                !CanFollowConfirmedTextWithNumber(earlier,next,source,result,basis) ||
                !next.Intent.Changes.Any(c=>c.Target.Field.StartsWith("formula_",StringComparison.Ordinal) && !c.Expected.Equals(c.Desired)))return null;
            return new(source.Owner,source.Rows.Count,source.Rows[basis.PositionId],row,earlier.Intent.Changes[0],next);
        }

        internal EstimateRow? Rebase(EstimateDocument document,EstimateRow row)
        {
            if(document.ContractId!=owner.ContractId || document.Form!=owner.Form || document.Locked || document.MoneyFromStages ||
                document.Positions!=rowCount || document.PositionsInOrder.Count!=rowCount ||
                row.Id!=before.Id || row.SystemId!=before.System || row.IsSystem || row.IsSub || row.ParentPositionId is not null ||
                row.OutOfKp || row.IsAreaSummary || row.Name!=(before.Name.Value as string??"") || row.Unit!=(before.Unit.Value as string??"") ||
                row.Formulas!=(before.Formulas.Value as string??"") || !before.Manual.MatchesNative(row.AreaManual) ||
                row.Qty!=(before.Quantity.Value is double qty?GmcSmeta.Core.Money.FromDouble(qty):0m))return null;
            return row with {Name=after.Name.Value as string??"",Unit=after.Unit.Value as string??""};
        }

        internal EstimateEditPreview.Edit TextEdit => new((int)Position,text.Target.Field,text.Desired.Value as string??"");
    }

    // The reverse direction's terminal number now has the text receipt's
    // native identity. Confirm the whole current physical row as well, never
    // just the coincidentally equal numeric value and the text label.
    internal static bool MatchesTextThenNumber(SqlWritePreparedCommand text,SqlWriteExecutionResult textResult,
        SqlScopedNumericCell basis,SqlWritePreparedCommand number,SqlWriteExecutionResult numberResult,
        SqlEstimateIdentityOriginal source,SqlEstimateIdentityOriginal observed,SqlScopedNumericCell current,Guid session)
    {
        if(ConfirmedPlainTextRow(source,text,textResult,session) is not {} row || row.Id!=basis.PositionId ||
            !CanFollowConfirmedTextWithNumber(text,number,source,textResult,basis) ||
            !SqlWriteReceipt.IsConfirmed(session,number.Intent,numberResult) || number.Adapter is not SqlPurchasePriceKeyCommand q ||
            !q.MatchesOwnedReadback(numberResult.Receipt!,new Dictionary<(long,string),SqlScopedNumericCell>{{(current.PositionId,SqlPositionNumericPolicy.Column(current.Field)),current}}) ||
            current.PositionId!=row.Id || current.Field!=basis.Field || observed.Owner!=source.Owner || observed.Nonce!=source.Nonce ||
            !observed.EstimateCells || observed.HasChildren(row.Id) || !observed.Rows.TryGetValue(row.Id,out var native))return false;
        try
        {
            var map=SqlFormulaKeyEvidence.Patch(row.Formulas,SqlPositionNumericPolicy.Column(basis.Field),basis.FormulaEvidence,current.FormulaEvidence);
            return native==(row with {Quantity=basis.Field==SqlPositionNumericField.Quantity?current.Value:row.Quantity,Formulas=map});
        }
        catch(Exception ex) when(ex is System.IO.InvalidDataException or InvalidOperationException or System.Text.Json.JsonException){return false;}
    }

    // The full native reader still verifies the actual persisted catalog
    // artifact; just this later own number may advance its raw-map witness.
    internal sealed record MixedTextNumberReadback(SqlWritePreparedCommand Text,SqlWriteExecutionResult TextResult,
        SqlScopedNumericCell Prior,SqlWritePreparedCommand Number,SqlWriteExecutionResult NumberResult,
        SqlEstimateIdentityOriginal Source,SqlScopedNumericCell Current,Guid Session)
    {
        internal SqlWriteValue? TerminalMap(SqlEstimateIdentityOriginal observed) =>
            MatchesTextThenNumber(Text,TextResult,Prior,Number,NumberResult,Source,observed,Current,Session)?observed.Rows[Prior.PositionId].Formulas:null;
    }

    // Only after VerifyRootTextBatch matched the persisted catalog and references
    // in the same Snapshot. Check every native row field plus the numeric receipt.
    internal bool MatchesNumberThenText(SqlWritePreparedCommand number,SqlWriteExecutionResult numberResult,
        SqlScopedNumericCell prior,SqlWritePreparedCommand text,SqlWriteExecutionResult textResult,
        SqlEstimateIdentityOriginal observed,SqlScopedNumericCell current,Guid session)
    {
        if(!ReferenceEquals(this,text.Adapter) || current.Field!=prior.Field ||
            selected is not [var id] || current.PositionId!=id || prior.PositionId!=id ||
            !SqlWriteReceipt.IsConfirmed(session,Intent,textResult) || textResult.Receipt!.GeneratedIdentity is not {} payload ||
            !CanFollowConfirmedNumberWithText(number,text,original,numberResult,prior) ||
            observed.Owner!=original.Owner || observed.Nonce!=original.Nonce || !observed.EstimateCells ||
            !observed.Rows.TryGetValue(id,out var native) || observed.HasChildren(id) ||
            !SqlPlainPositionRead.SameIdentityOwner(prior.Identity,current.Identity) ||
            !current.Value.Equals(numberResult.Receipt!.Changes[1].After) || !current.FormulaEvidence.Equals(numberResult.Receipt.Changes[0].After) ||
            !current.Identity.Name.Equals(native.Name) || !current.Identity.Unit.Equals(native.Unit) ||
            !current.Identity.CatalogId.Equals(native.Catalog))return false;
        try
        {
            var catalog=DecodeProof(payload,new(Intent))[id];
            return original.Rows[id].Catalog.MatchesNative(catalog.Before) && native.Catalog.MatchesNative(catalog.After) &&
                native==(after[id] with {Quantity=prior.Field==SqlPositionNumericField.Quantity?current.Value:after[id].Quantity,Catalog=native.Catalog});
        }
        catch(System.IO.InvalidDataException){return false;}
    }
}
