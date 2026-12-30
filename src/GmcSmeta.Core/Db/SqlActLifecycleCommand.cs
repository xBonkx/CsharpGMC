using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Ordinary legal act membership changes, using the existing creation
/// and deletion DML inside one admitted transaction. No global revision, new
/// sequence, retry, or general structural undo.</summary>
internal sealed class SqlActLifecycleCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_act_lifecycle";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    internal bool IsCreation=>creation is not null;
    internal long ReceiptContractId=>creation?.ContractId ?? deletion!.Header.Identity.ContractId;
    internal IEnumerable<(long PositionId,long SystemId)> ReceiptPositionOwners =>
        extraCascade?.Positions.Select(p=>(p.Id,p.SystemId)) ?? Enumerable.Empty<(long,long)>();
    private readonly CreationOriginal? creation;
    private readonly SqlActSignatureCommand.Original? deletion;
    private readonly SqlActExtraCommand.DeletionCascade? extraCascade;
    private readonly KsCreationPeriod? period;
    private readonly SqlServerKsExplicitGroups.DraftDeletionPlan? groupedDeletion;
    private readonly SqlWriteScopePlan scope;

    internal sealed record CreationForm(long ContractId,SqlActChargeOriginal.FormEvidence Evidence);

    internal sealed record CreationOriginal(Guid Epoch,long AgreementId,string AgreementVersion,
        SqlServerKsContractScope.Scope Scope,DateTime? ContractStart,string Digest,double ContractDiscount=0d,
        long? ContractVatRateBits=null)
    {
        internal long ContractId=>Scope.SelectedDocumentId;
        internal bool RequiresProtectedIdentity { get; init; }
        internal bool MarksOptionalDeductions { get; init; }
        internal IReadOnlyDictionary<string,string?> NativeStorage { get; init; } = new Dictionary<string,string?>();
        internal SqlActChargeCommand.LinkedInitialNativeGraph? LegalNativeGraph { get; init; }
        internal IReadOnlyList<CreationForm> Forms { get; init; } = Array.Empty<CreationForm>();
        internal SqlActChargeOriginal.FormEvidence? SelectedForm =>
            Forms.SingleOrDefault(form=>form.ContractId==ContractId)?.Evidence;
    }

    private SqlActLifecycleCommand(string nonce,CreationOriginal? create,
        SqlActSignatureCommand.Original? delete,KsCreationPeriod? period,Guid operation,Guid session,
        SqlActExtraCommand.DeletionCascade? extraCascade=null)
    {
        if(!Guid.TryParseExact(nonce,"N",out _) || (create is null)==(delete is null))
            throw new ArgumentException("Exact owned lifecycle original required.");
        FixtureNonce=nonce; creation=create; deletion=delete; this.period=period; this.extraCascade=extraCascade;
        if(create is not null)
        {
            var doc=create.Scope.Documents.Single(d=>d.Id==create.ContractId);
            var target=new SqlWriteTarget(SqlWriteEntity.Contract,doc.Id,"act_creation");
            Intent=new(operation,session,FixtureKind,
                [new(target,SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")))],
                new SqlWriteExpectation[] {new(new(SqlWriteEntity.Contract,doc.Id,"ks_creation_snapshot"),SqlWriteValue.From(create.Digest)),
                 new(new(SqlWriteEntity.Contract,doc.Id,"discount_percent"),SqlWriteValue.From(create.ContractDiscount)),
                 new(new(SqlWriteEntity.Contract,doc.Id,"ks_creation_period"),SqlWriteValue.From(
                    SqlActSignatureCommand.Digest(period)))}
                    .Concat(create.RequiresProtectedIdentity
                        ? [new(new(SqlWriteEntity.Contract,doc.Id,"ks_creation_protected_identity"),SqlWriteValue.From(true))]
                        : Array.Empty<SqlWriteExpectation>()),protocolEpoch:create.Epoch);
            scope=new(new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.Object,doc.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,doc.ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,doc.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract,doc.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract,doc.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
            }.Concat(create.Scope.Documents.Select(d=>new SqlWriteScopeRequest(
                new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared)))
                .Concat(create.Scope.Documents.Select(d=>new SqlWriteScopeRequest(
                    new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)))
                .Concat(create.Forms.Select(form=>new SqlWriteScopeRequest(
                    new(SqlWriteEntity.Tag,form.Evidence.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)))
                .Concat(create.Forms.Select(form=>new SqlWriteScopeRequest(
                    new(SqlWriteEntity.Contract,form.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared))));
        }
        else
        {
            var h=delete!.Header;
            var changes=new List<SqlWriteChange>
            {
                new(new(SqlWriteEntity.Act,h.ActId,"exists"),SqlWriteValue.From(true),SqlWriteValue.From(false))
            };
            var reviewDigest=delete.SignatureLegalScope is { } initialScope
                ? SqlActSignatureCommand.Digest(new {
                    delete.Digest,h.ExtraFinancialStorageDigest,
                    VatRateBits=h.SignatureFinancialSettings?.VatRateBits,
                    RowsExact=h.SignatureFinancialSettings?.RowsExact,initialScope.Documents,initialScope.Acts,delete.LegalNativeGraph })
                : delete.Digest;
            var dependencies=h.Dependencies(bindGrossAdjustment:true).Append(new(SqlActChargeCommand.Target(h),h.Value))
                .Concat(SqlActChargeOriginal.UnselectedFields([h.Field]).Select((field,index)=>
                    new SqlWriteExpectation(new(SqlWriteEntity.Act,h.ActId,SqlActChargeOriginal.Column(field)),
                        h.UnselectedAmounts[index])))
                .Append(new(new(SqlWriteEntity.Act,h.ActId,"deletion_snapshot"),SqlWriteValue.From(reviewDigest)))
                .Append(new(new(SqlWriteEntity.Act,h.ActId,"deletion_native_lines"),SqlWriteValue.From(delete.DeletionLinesDigest)));
            if(extraCascade is not null)
            {
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Act,h.ActId,"extra_deletion_snapshot"),
                    SqlWriteValue.From(extraCascade.Digest)));
                changes.AddRange(extraCascade.Positions.Select(p=>p.Shared || p.RetainOnDelete
                    ? new SqlWriteChange(new(SqlWriteEntity.Position,p.Id,"qty"),SqlWriteValue.From(p.Qty),SqlWriteValue.From(p.RemainingQty))
                    : new SqlWriteChange(new(SqlWriteEntity.Position,p.Id,"extra_exists"),SqlWriteValue.From(true),SqlWriteValue.From(false))));
            }
            if(h.Identity.ExplicitGroup is not null || delete.LegalScope is not null)
            {
                groupedDeletion=SqlServerKsExplicitGroups.PlanDraftDeletion(delete.LegalScope ??
                    throw new SqlWriteDependencyException("Нет проверенного состава удаляемой КС-3."),h.Identity.ContractId,h.ActId);
                var storage=groupedDeletion.Before.Storage!;
                if(groupedDeletion.RemoveMembership)
                    changes.Add(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,"ks3_explicit"),
                        SqlWriteValue.From(storage.Ledger),SqlWriteValue.From(groupedDeletion.LedgerJson)));
                if(groupedDeletion.Before.OptionalDeductionsActIds.Contains(h.ActId))
                    changes.Add(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,"ks3_optional_deductions"),
                        SqlWriteValue.From(storage.OptionalDeductions),SqlWriteValue.From(OptionalAfterDeletion(groupedDeletion.Before,h.ActId))));
                var order=groupedDeletion.OrderAfter(h.ActId);
                if(order.Changed)
                    changes.Add(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,"ks3_act_order"),
                        SqlWriteValue.From(storage.Order),SqlWriteValue.From(order.Json)));
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,"ks3_deletion_snapshot"),
                    SqlWriteValue.From(SqlActSignatureCommand.Digest(new {
                        groupedDeletion.Before.Documents,groupedDeletion.Before.Acts,storage }))));
            }
            Intent=new(operation,session,FixtureKind,changes,dependencies,protocolEpoch:h.Identity.Epoch);
            scope=new(SqlActChargeCommand.SharedScopeRequests(h)
                .Append(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Contract,h.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Act,h.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
                .Concat(delete!.SignatureLegalScope is null ? [] : delete.SignatureLegalScope.Documents.Select(d=>
                    new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)))
                .Concat(groupedDeletion is null ? Array.Empty<SqlWriteScopeRequest>() :
                    groupedDeletion.Before.Documents.Select(d=>new SqlWriteScopeRequest(
                        new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)))
                .Concat(changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position)
                    .Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
        }
    }

    private const string CreationFormJoin = """
        LEFT JOIN dbo.tags ft ON DATALENGTH(c.form)>0 AND ft.[key]=c.form
          AND DATALENGTH(ft.[key])=DATALENGTH(c.form)
          AND ft.[key] COLLATE Latin1_General_100_BIN2=c.form COLLATE Latin1_General_100_BIN2
        """;

    // Capture the exact tag evidence even on the first-act capability path.
    // The creation DML initializes rows_exact=0; unlike an existing act,
    // the original therefore has no row-rounding bit to read from SQL.
    private static (Guid Epoch,long Agreement,string Version,double Discount,long? VatRateBits,
        SqlActChargeOriginal.FormEvidence? Form,long ObjectId,
        bool MarksOptionalDeductions,string Number) ReadIdentity(
        SqlConnection conn,SqlTransaction tx,
        long contractId,CancellationToken token,bool requireEnabled=false,SqlKsReadModel? readModel=null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        var eligibility=SqlActChargeOriginal.KsDocumentOwnerEligibility+
            " AND (DATALENGTH(c.form)=0 OR ft.id IS NOT NULL) ";
        using var cmd=new SqlCommand($"""
            SELECT pm.epoch,g.id,{SqlSectionOrderOriginal.AgreementVersionHexSql},c.discount_percent,
                c.vat_rate,c.form,o.name,ft.id,ft.[key],
                CASE WHEN DATALENGTH(ft.rules)<=@maxTextBytes THEN ft.rules END,c.object_id,COALESCE(b.number,c.number)
            """+" "+"""
            FROM dbo.contracts c
            """+" "+SqlActChargeOriginal.DocumentJoins+" "+CreationFormJoin+" "+
            " WHERE c.id=@cid "+eligibility+
            " AND ("+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+")"+
            (requireEnabled ? " AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1)" : ""),conn,tx);
        if(requireEnabled) cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=FixtureKind;
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@unstaged",SqlDbType.Bit).Value=false;
        cmd.Parameters.Add("@maxTextBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength * sizeof(char);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read()) throw new SqlWriteDependencyException("Документ вне проверенного состава КС.");
        var form=reader.GetString(5);
        var marksOptionalDeductions=form.Trim().Equals("r4",StringComparison.OrdinalIgnoreCase) &&
            (reader.IsDBNull(6)?"":reader.GetString(6)).Trim().ToLowerInvariant() is ("р4" or "p4" or "r4");
        SqlActChargeOriginal.FormEvidence? evidence=null;
        if(form.Length!=0)
        {
            if(reader.IsDBNull(4) || Enumerable.Range(7,3).Any(reader.IsDBNull))
                throw new SqlWriteDependencyException("Нет точных финансовых правил новой КС.");
            evidence=SqlActChargeOriginal.RequireSpecialForm(form,SqlInteger.ReadInt64(reader,7),
                reader.GetString(8),reader.GetString(9),reader.GetDouble(4),rowsExact:false);
        }
        var result=(reader.GetGuid(0),Agreement:SqlInteger.ReadInt64(reader,1),reader.GetString(2),reader.GetDouble(3),
            NativeVatRateBits(reader,4),evidence,SqlInteger.ReadInt64(reader,10),marksOptionalDeductions,Number:reader.GetString(11));
        if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначная принадлежность КС.");
        reader.Close(); // separate membership read, never MARS or mutable legacy revision
        if(requireEnabled && result.Number.Length==0)
            _=SqlActChargeOriginal.ReadBlankMainLegalScope(conn,tx,contractId,result.Agreement,token,readModel);
        return result;
    }

    private static IReadOnlyList<CreationForm> ReadCreationForms(SqlConnection conn,SqlTransaction tx,
        long agreementId,SqlServerKsContractScope.Scope scope,CancellationToken token=default)
    {
        var documents=scope.Documents.Where(d=>d.Form.Length!=0).OrderBy(d=>d.Id).ToArray();
        if(documents.Length==0) return Array.Empty<CreationForm>();
        // One bounded, ordered read only on special-form creation; the legal
        // overview alone rounds VAT and omits the native tag rules.
        using var cmd=new SqlCommand("""
            SELECT c.id,c.form,ft.id,ft.[key],
                CASE WHEN DATALENGTH(ft.rules)<=@maxTextBytes THEN ft.rules END,c.vat_rate
            FROM dbo.contracts c
            """+" "+CreationFormJoin+" "+"""
            WHERE c.agreement_id=@agreement AND c.kind IN (N'main',N'dop') AND DATALENGTH(c.form)>0
            ORDER BY c.id
            """,conn,tx);
        cmd.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreementId;
        cmd.Parameters.Add("@maxTextBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength * sizeof(char);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var forms=new List<CreationForm>(documents.Length);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(forms.Count==documents.Length || Enumerable.Range(0,6).Any(reader.IsDBNull))
                throw new SqlWriteDependencyException("Не подтверждён состав особых форм договора.");
            var document=documents[forms.Count];
            if(SqlInteger.ReadInt64(reader,0)!=document.Id || reader.GetString(1)!=document.Form)
                throw new SqlWriteDependencyException("Изменился состав особых форм договора.");
            forms.Add(new(document.Id,SqlActChargeOriginal.RequireSpecialForm(document.Form,
                SqlInteger.ReadInt64(reader,2),reader.GetString(3),reader.GetString(4),reader.GetDouble(5),rowsExact:false)));
        }
        if(forms.Count!=documents.Length || reader.NextResult())
            throw new SqlWriteDependencyException("Не подтверждён состав особых форм договора.");
        return forms.AsReadOnly();
    }

    private static long? NativeVatRateBits(System.Data.Common.DbDataReader reader,int ordinal)=>
        reader.IsDBNull(ordinal)?null:BitConverter.DoubleToInt64Bits(reader.GetDouble(ordinal));

    internal static bool IsCreationAdmitted(SqlConnection conn,SqlTransaction tx,long contractId,CancellationToken token,
        SqlKsReadModel? readModel=null)
    {
        try
        {
            _=ReadIdentity(conn,tx,contractId,token,requireEnabled:true,readModel:readModel);
            return true;
        }
        catch(SqlWriteDependencyException) { return false; }
    }

    internal static CreationOriginal ReadCreation(SqlConnection conn,SqlTransaction tx,long contractId,
        CancellationToken token=default)
    {
        var identity=ReadIdentity(conn,tx,contractId,token);
        var scope=SqlServerKsContractScope.Read(conn,contractId,32,token,tx,requireOverview:true);
        if(identity.Number.Length==0) SqlActChargeOriginal.RequireBlankMainLegalOwner(scope,contractId,identity.Agreement);
        var protectedIdentity=SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token);
        if(scope.LegalAgreementId!=identity.Agreement || scope.Storage is null || !protectedIdentity)
            throw new SqlWriteDependencyException("Нет точного исходного состава и защищённого ID новой КС.");
        var nativeStorage=SqlActChargeOriginal.ReadFinancialStorage(conn,tx,identity.Agreement,identity.ObjectId,
            scope.AgreementNumber,token,tx.IsolationLevel==IsolationLevel.ReadCommitted,includeGroups:true);
        var nativeGraph=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,scope,token:token);
        var forms=ReadCreationForms(conn,tx,identity.Agreement,scope,token);
        if(forms.SingleOrDefault(form=>form.ContractId==contractId)?.Evidence!=identity.Form)
            throw new SqlWriteDependencyException("Изменились точные правила новой КС.");
        var start=SqlServerKsRequisites.ReadCreationStart(conn,contractId,token,tx);
        // Hash once on the read worker; the UI submits the bounded digest,
        // not another serialization of the entire agreement on confirmation.
        var digest=SqlActSignatureCommand.Digest(new {
            identity.Agreement,identity.Version,identity.Discount,identity.VatRateBits,scope.SelectedDocumentId,scope.AgreementNumber,
            scope.Documents,scope.Acts,scope.Storage,Start=start,nativeStorage,nativeGraph,identity.MarksOptionalDeductions });
        // Do not change the ordinary creation fingerprint. New special
        // receipts bind the exact native evidence in addition to the old digest.
        if(forms.Count!=0) digest=SqlActSignatureCommand.Digest(new { Ordinary=digest,Forms=forms });
        return new(identity.Epoch,identity.Agreement,identity.Version,scope,start,digest,identity.Discount,identity.VatRateBits)
        {
            RequiresProtectedIdentity=protectedIdentity,
            MarksOptionalDeductions=identity.MarksOptionalDeductions,
            NativeStorage=nativeStorage,LegalNativeGraph=nativeGraph,
            Forms=forms
        };
    }

    // Metadata keys (including absence) are the same report inputs already read
    // by charge/quantity writers. Hold just these five keys through creation.
    private static void RequireCreationMetadata(SqlConnection conn,SqlTransaction tx,CreationOriginal original)
    {
        var doc=original.Scope.Documents.Single(d=>d.Id==original.ContractId);
        var actual=SqlActChargeOriginal.ReadFinancialStorage(conn,tx,original.AgreementId,doc.ObjectId,
            original.Scope.AgreementNumber,default,true,includeGroups:true);
        if(SqlActChargeOriginal.ExtraFinancialStorageFingerprint(actual)!=
            SqlActChargeOriginal.ExtraFinancialStorageFingerprint(original.NativeStorage))
            throw new SqlWriteDependencyException("Изменились исходные финансовые данные КС-3.");
    }

    internal static SqlServerKsContractScope.GroupStorage ProjectCreationStorage(
        SqlServerKsContractScope.GroupStorage before,IReadOnlySet<long> optional,long id,bool mark) =>
        mark ? before with { OptionalDeductions=JsonSerializer.Serialize(optional.Append(id).Distinct().OrderBy(x=>x).ToArray()) } : before;

    private static bool MatchesDeletionOverview(SqlServerKsContractScope.Scope before,SqlServerKsContractScope.Scope after,
        SqlServerKsExplicitGroups.DraftDeletionPlan? plan,long actId,long agreement)
    {
        if(before.Storage is null || after.Storage is null) return false;
        var expectedStorage=plan is null ? before.Storage : before.Storage with {
            Ledger=plan.LedgerJson,Order=plan.OrderAfter(actId).Json,
            OptionalDeductions=before.OptionalDeductionsActIds.Contains(actId)
                ? OptionalAfterDeletion(before,actId) : before.Storage.OptionalDeductions };
        static SqlServerActs.ActInfo NativeAct(SqlServerActs.ActInfo a)=>a with {
            ExplicitKs3Group=null,ExplicitKs3Date=null,PreviewKs3Group=null,Ks3OrderGroup=null,Ks3OrderIndex=null };
        return after.LegalAgreementId==agreement && after.AgreementNumber==before.AgreementNumber &&
            after.Storage==expectedStorage && after.Documents.SequenceEqual(before.Documents) &&
            after.Acts.Select(NativeAct).OrderBy(a=>a.Id).SequenceEqual(
                before.Acts.Where(a=>a.Id!=actId).Select(NativeAct).OrderBy(a=>a.Id)) &&
            after.OptionalDeductionsActIds.SetEquals(before.OptionalDeductionsActIds.Where(id=>id!=actId)) &&
            after.Opening==before.Opening && after.InitialCosts==before.InitialCosts;
    }

    // Only the exact saved KS-3 keys can be reused here. A missing act in
    // this legal scope doesn't prove global physical absence, and a created
    // act ID still needs its own journal marker. Leave those SQL checks intact.
    internal bool ProvesLinkedStorageReadback(long contract,long act,long createdActId,SqlWriteReceipt receipt,
        SqlActSignatureCommand.Original? authority,IReadOnlyCollection<SqlWriteAppliedChange> changes)
    {
        if(changes.Count==0 || creation is not null || createdActId!=0 || contract!=ReceiptContractId ||
            deletion!.Header.ActId!=act || deletion.SignatureLegalScope is not { } before ||
            authority is not {SignatureLegalScope:{Storage:not null} current} ||
            current.SelectedDocumentId!=contract || receipt.OperationId!=Intent.OperationId ||
            receipt.ClientSessionId!=Intent.ClientSessionId || receipt.RequestFingerprint!=Intent.RequestFingerprint ||
            receipt.Changes.Count!=Intent.Changes.Count) return false;
        var agreement=deletion.Header.Identity.AgreementId;
        if(current.LegalAgreementId!=agreement || authority.Header.Identity.AgreementId!=agreement ||
            authority.Header.Identity.ContractId!=contract || authority.Header.Identity.Epoch!=Intent.ProtocolEpoch ||
            !MatchesDeletionOverview(before,current,groupedDeletion,act,agreement)) return false;
        if(groupedDeletion is { } plan)
            try { SqlServerKsExplicitGroups.VerifyDraftDeletion(plan,act,current); }
            catch(Exception ex) when(ex is InvalidOperationException or InvalidDataException) { return false; }
        foreach(var change in changes)
        {
            if(change.Target.Entity!=SqlWriteEntity.Agreement || change.Target.Id!=agreement) return false;
            var raw=change.Target.Field switch {
                "ks3_explicit"=>current.Storage.Ledger,
                "ks3_optional_deductions"=>current.Storage.OptionalDeductions,
                "ks3_act_order"=>current.Storage.Order,
                _=>null };
            if(change.Target.Field is not ("ks3_explicit" or "ks3_optional_deductions" or "ks3_act_order") ||
                !change.After.MatchesNative(raw)) return false;
        }
        return true;
    }

    // Keep physical NULL/absence and original key spelling. Reconstructing the
    // other markers from parsed GroupStorage would silently drop a NULL row.
    internal static IReadOnlyDictionary<string,string?> ProjectOptionalStorage(
        IReadOnlyDictionary<string,string?> before,long agreement,string value)
    {
        var canonical=SqlServerKsExplicitGroups.OptionalDeductionsKey(agreement);
        var key=before.Keys.SingleOrDefault(k=>k.TrimEnd(' ').Equals(canonical,StringComparison.OrdinalIgnoreCase))??canonical;
        var after=new Dictionary<string,string?>(before,StringComparer.Ordinal) { [key]=value };
        return after;
    }

    internal static Task<CreationOriginal> CaptureCreationAsync(string cs,string nonce,long contractId,
        SqlWriteFeedCursor? displayed=null,CancellationToken token=default)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            return ReadCreation(conn,tx,contractId,ct);
        },token);

    internal static SqlActLifecycleCommand CreateOwnedSchema32(string nonce,CreationOriginal original,
        KsCreationPeriod period,Guid operation,Guid session)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(period);
        period.Validate();
        return new(nonce,original,null,period with { Date=period.Date.Date,From=period.From.Date,To=period.To.Date },operation,session);
    }

    // Keep an exact native witness in the displayed deletion snapshot. The
    // normal sheet rounds doubles to six decimals and is not sufficient for
    // an irreversible removal. Stream through the shared bounded codec.
    // A native whole-act line witness is identical for deletion, signing,
    // adjusted properties and adjustment. Only publication callers pass
    // these freshly read originals from the same owned Snapshot. Never
    // substitute their permission, report data or rounded display rows.
    internal static string? PublishedNativeLines(SqlActChargeOriginal.Scope owner,long act,int count,
        SqlActSignatureCommand.Original? reviewed,SqlActPropertiesCommand.Native? properties=null)
    {
        string? lifecycle=null,adjusted=null;
        if(reviewed is not null && reviewed.Header.ActId==act && reviewed.Header.Identity.SameNative(owner) &&
            reviewed.LineCount==count && reviewed.GrossAdjustmentCents==owner.GrossAdjustmentCents)
        {
            if(reviewed.NativeLinesDigest is not null && reviewed.DeletionLinesDigest is not null &&
                reviewed.NativeLinesDigest!=reviewed.DeletionLinesDigest) return null;
            lifecycle=reviewed.NativeLinesDigest??reviewed.DeletionLinesDigest;
        }
        if(properties is {Adjusted:{ } witness} && properties.ActId==act && properties.Identity.SameNative(owner) &&
            witness.LineCount==count) adjusted=witness.Lines;
        if(!string.IsNullOrEmpty(lifecycle) && !string.IsNullOrEmpty(adjusted) && lifecycle!=adjusted) return null;
        return !string.IsNullOrEmpty(lifecycle) ? lifecycle : !string.IsNullOrEmpty(adjusted) ? adjusted : null;
    }

    internal static string ReadNativeDeletionLines(SqlConnection conn,SqlTransaction tx,long actId,int expectedCount,
        CancellationToken token=default,long? agreementId=null,int? expectedPeerActs=null,
        bool signedPeersOnly=false,bool boundByCapturedCount=false,long? stageFullId=null)
    {
        var peerScope=agreementId.HasValue || stageFullId.HasValue;
        using var cmd=BuildNativeDeletionRead(conn,tx,actId,expectedCount,agreementId,expectedPeerActs,
            signedPeersOnly,boundByCapturedCount,stageFullId);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token,CommandBehavior.SequentialAccess);
        var count=0;
        try
        {
            var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                SqlWriteBinaryCodec.Text(writer,stageFullId.HasValue ? "stage-copy-native-act-lines-v1" : "act-deletion-native-lines-v2");
                // Agreement witnesses describe the remaining native rows, not
                // the excluded act. Creation compares before ID allocation to after it.
                writer.Write(peerScope?0L:actId);
                writer.Write(peerScope);
                if(peerScope) writer.Write((agreementId??stageFullId)!.Value);
                writer.Write(expectedCount);
                while(reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if(++count>expectedCount)
                        throw new SqlWriteDependencyException("Изменился исходный состав строк удаляемой КС-2.");
                    writer.Write(SqlInteger.ReadInt64(reader,0));
                    writer.Write(SqlInteger.ReadInt64(reader,1));
                    for(var column=2;column<6;column++)
                        SqlNativeValueWitness.WriteEvidence(writer,reader,column,token);
                    if(peerScope) writer.Write(SqlInteger.ReadInt64(reader,6));
                }
                if(expectedPeerActs is int expectedHeaders)
                {
                    if(count!=expectedCount || !reader.NextResult() || reader.FieldCount!=22)
                        throw new SqlWriteDependencyException("Изменился исходный состав соседних КС-2.");
                    SqlWriteBinaryCodec.Text(writer,stageFullId.HasValue ? "stage-copy-native-act-headers-v1" : "act-creation-peer-headers-v2");
                    writer.Write(expectedHeaders);
                    var headers=0;
                    while(reader.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if(++headers>expectedHeaders)
                            throw new SqlWriteDependencyException("Изменился исходный состав соседних КС-2.");
                        for(var column=0;column<reader.FieldCount;column++)
                            SqlNativeValueWitness.WriteEvidence(writer,reader,column,token);
                    }
                    if(headers!=expectedHeaders)
                        throw new SqlWriteDependencyException("Изменился исходный состав соседних КС-2.");
                }
            });
            if(count!=expectedCount || reader.NextResult())
                throw new SqlWriteDependencyException("Изменился исходный состав строк удаляемой КС-2.");
            token.ThrowIfCancellationRequested();
            return digest;
        }
        catch(ArgumentException)
        {
            throw new SqlWriteDependencyException("Точный исходный состав строк КС-2 превышает допустимый формат операции.");
        }
    }

    internal static SqlCommand BuildNativeDeletionRead(SqlConnection conn,SqlTransaction? tx,long actId,int expectedCount,
        long? agreementId=null,int? expectedPeerActs=null,bool signedPeersOnly=false,bool boundByCapturedCount=false,long? stageFullId=null)
    {
        var peerScope=agreementId.HasValue || stageFullId.HasValue;
        if(stageFullId.HasValue && (stageFullId<=0 || agreementId.HasValue || signedPeersOnly ||
            !boundByCapturedCount || !expectedPeerActs.HasValue || actId!=0))
            throw new ArgumentException("One complete bounded native stage-copy cohort required.");
        if((expectedPeerActs.HasValue || signedPeersOnly) && !peerScope)
            throw new ArgumentException("Native peer headers require an agreement or stage-copy scope.");
        if(boundByCapturedCount && (expectedCount is <0 or >SqlActChargeOriginal.MaxNativeActLines ||
            expectedPeerActs is <0 or >SqlActChargeOriginal.MaxNativePeerActs))
            throw new SqlWriteDependencyException("Состав КС приложения превышает допустимый объём.");
        var peerOwner=stageFullId.HasValue ?
            "WHERE (c.id=@stageFull OR c.stage_of=@stageFull) AND c.kind=N'kp' AND a.id<>@act" :
            "WHERE c.agreement_id=@agreement AND c.kind IN (N'main',N'dop') AND a.id<>@act";
        var lines=peerScope ? """
            SELECT l.id,l.position_id,l.qty,l.qty_formula,l.price,l.work_price,l.act_id
            FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id
            JOIN dbo.contracts c ON c.id=a.contract_id
            """+"\n"+peerOwner+(signedPeersOnly ? " AND a.signed=1" : "")+" ORDER BY l.id" : """
            SELECT id,position_id,qty,qty_formula,price,work_price
            FROM dbo.act_lines WHERE act_id=@act ORDER BY id
            """;
        var cmd=new SqlCommand(BoundSelect(lines,"@nativeLineLimit"),conn,tx);
        if(boundByCapturedCount)
            cmd.Parameters.Add("@nativeLineLimit",SqlDbType.Int).Value=expectedCount+1;
        // Membership writes must also preserve native peer headers: rounded overview
        // money and normalized strings cannot prove their exact persistence.
        // Add a result set to the existing structural read, not another round trip.
        if(expectedPeerActs is int headers)
        {
            var peers="""
                SELECT a.id,a.contract_id,a.number,a.[date],a.period_from,a.period_to,a.signed,
                    a.ds_no,a.ds_date,a.ds_extra,a.smr_amount,a.transport_amount,a.pnr_amount,
                    a.rows_exact,a.gross_adjustment_cents,a.note,a.smr_by_system,a.created_at,
                    a.discount_percent,a.discount_override,a.manual_total_cents,a.section_amounts_json
                FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                """+"\n"+peerOwner+(signedPeersOnly ? " AND a.signed=1" : "")+" ORDER BY a.id";
            cmd.CommandText+=";\n"+BoundSelect(peers,"@nativeHeaderLimit");
            if(boundByCapturedCount)
                cmd.Parameters.Add("@nativeHeaderLimit",SqlDbType.Int).Value=headers+1;
        }
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        if(agreementId.HasValue) cmd.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreementId.Value;
        if(stageFullId.HasValue) cmd.Parameters.Add("@stageFull",SqlDbType.BigInt).Value=stageFullId.Value;
        return cmd;

        // Both existing statement literals start with SELECT. Keep the same
        // projection and ORDER BY, and retain one sentinel even for count zero.
        string BoundSelect(string sql,string limit) => boundByCapturedCount
            ? "SELECT TOP ("+limit+")"+sql["SELECT".Length..] : sql;
    }

    // Read-only native act witness for a physical KP stage copy. All local
    // signed/draft acts of the parent/cohort are preserved, not re-calculated
    // or copied. Foreign or orphan line ownership remains closed.
    internal static string ReadNativeStageCopyActs(SqlConnection conn,SqlTransaction tx,long full,CancellationToken token)
    {
        if(full<=0 || !ReferenceEquals(conn,tx.Connection) || tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.Serializable))
            throw new SqlWriteDependencyException("Не подтверждён состав КС исходного этапа.");
        using var cmd=new SqlCommand($"""
            SELECT (SELECT COUNT(*) FROM (SELECT TOP({SqlActChargeOriginal.MaxNativePeerActs+1}) a.id
                  FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                  WHERE c.id=@full OR c.stage_of=@full) a0),
                (SELECT COUNT(*) FROM (SELECT TOP({SqlActChargeOriginal.MaxNativeActLines+1}) l.id
                  FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id JOIN dbo.contracts c ON c.id=a.contract_id
                  WHERE c.id=@full OR c.stage_of=@full) l0),
                CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                    WHERE (c.id=@full OR c.stage_of=@full) AND (a.signed IS NULL OR c.kind<>N'kp'))
                AND NOT EXISTS(SELECT 1 FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id
                    JOIN dbo.contracts c ON c.id=a.contract_id LEFT JOIN dbo.positions p ON p.id=l.position_id
                    LEFT JOIN dbo.systems sy ON sy.id=p.system_id WHERE (c.id=@full OR c.stage_of=@full)
                    AND (sy.contract_id IS NULL OR sy.contract_id<>a.contract_id)) THEN 1 ELSE 0 END);
            """,conn,tx);
        cmd.Parameters.Add("@full",SqlDbType.BigInt).Value=full;
        int acts,lines;
        using(var cancel=SqlReadCancellation.Register(cmd,token))
        using(var reader=SqlReadCancellation.ExecuteReader(cmd,token))
        {
            if(!reader.Read()) throw new SqlWriteDependencyException("Не подтверждён состав КС исходного этапа.");
            acts=reader.GetInt32(0); lines=reader.GetInt32(1);
            if(!SqlFlag.Read(reader,2) || acts>SqlActChargeOriginal.MaxNativePeerActs ||
                lines>SqlActChargeOriginal.MaxNativeActLines || reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Не подтверждён полный местный состав КС исходного этапа.");
        }
        // Even a zero count has an exact sentinel read in the common witness.
        return ReadNativeDeletionLines(conn,tx,0,lines,token,expectedPeerActs:acts,
            boundByCapturedCount:true,stageFullId:full);
    }

    internal static string? ReadOrdinaryInitialSignedPeer(SqlConnection conn,SqlTransaction tx,
        long contractId,long agreementId,CancellationToken token,long? baseId=null,long excludeAct=0)
    {
        if(baseId is long main)
            return ReadLinkedOrdinaryInitialSignedPeer(conn,tx,contractId,main,agreementId,excludeAct,token);
        using var count=new SqlCommand($"""
            SELECT {SqlActChargeOriginal.OrdinaryInitialSignedActCountSql},
                {SqlActChargeOriginal.OrdinaryInitialSignedLineCountSql},
                c.vat_rate FROM dbo.contracts c WHERE c.id=@cid AND c.agreement_id=@agreement
            """,conn,tx);
        count.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        count.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreementId;
        int acts,lines;
        long? vatRateBits;
        using var cancellation=SqlReadCancellation.Register(count,token);
        using(var reader=SqlReadCancellation.ExecuteReader(count,token))
        {
            if(!reader.Read()) throw new SqlWriteDependencyException("Нет точного состава подписанной КС-2.");
            acts=reader.GetInt32(0);
            lines=reader.GetInt32(1);
            vatRateBits=NativeVatRateBits(reader,2);
            if(acts>SqlActChargeOriginal.MaxNativePeerActs || lines>SqlActChargeOriginal.MaxNativeActLines ||
                acts==0 && lines!=0 || reader.Read())
                throw new SqlWriteDependencyException("Состав подписанных КС-2 превышает допустимый объём.");
            if(acts==0) return null;
        }
        var native=ReadNativeDeletionLines(conn,tx,0,lines,token,agreementId,acts,signedPeersOnly:true);
        return SqlActSignatureCommand.Digest(new { VatRateBits=vatRateBits,Native=native });
    }

    private static string ReadLinkedOrdinaryInitialSignedPeer(SqlConnection conn,SqlTransaction tx,
        long dop,long main,long agreement,long excludeAct,CancellationToken token)
    {
        using var cmd=new SqlCommand($"""
            SELECT (SELECT COUNT(*) FROM (SELECT TOP ({SqlActChargeOriginal.MaxNativePeerActs+1}) a.id
                    FROM dbo.acts a WHERE a.contract_id IN (@main,@annex) AND a.signed=1 AND a.id<>@act) bounded_acts),
                (SELECT COUNT(*) FROM (SELECT TOP ({SqlActChargeOriginal.MaxNativeActLines+1}) l.id
                    FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id
                    WHERE a.contract_id IN (@main,@annex) AND a.signed=1 AND a.id<>@act) bounded_lines);
            """+SqlActChargeCommand.LinkedInitialOwnerOperandsSql,conn,tx);
        cmd.Parameters.Add("@main",SqlDbType.BigInt).Value=main;
        cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=dop;
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=excludeAct;
        int acts,lines;
        string owners;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using(var reader=SqlReadCancellation.ExecuteReader(cmd,token))
        {
            if(!reader.Read()) throw new SqlWriteDependencyException("Нет состава подписанных КС приложения.");
            acts=reader.GetInt32(0);
            lines=reader.GetInt32(1);
            if(acts>SqlActChargeOriginal.MaxNativePeerActs || lines>SqlActChargeOriginal.MaxNativeActLines ||
                reader.Read() || !reader.NextResult() || reader.FieldCount!=19)
                throw new SqlWriteDependencyException("Нет ограниченного состава подписанных КС приложения.");
            owners=SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                for(var row=0;row<2;row++)
                {
                    var expectedId=row==0?Math.Min(main,dop):Math.Max(main,dop);
                    if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=expectedId ||
                        SqlInteger.ReadInt64(reader,2)!=agreement || reader.IsDBNull(3) ||
                        reader.GetString(3)!=(expectedId==main?"main":"dop") ||
                        (expectedId==main ? !reader.IsDBNull(4) : reader.IsDBNull(4) || SqlInteger.ReadInt64(reader,4)!=main) ||
                        reader.IsDBNull(11) || reader.GetString(11).Length!=0 ||
                        reader.IsDBNull(13) || reader.GetString(13)!="sum")
                        throw new SqlWriteDependencyException("Изменились оба владельца КС приложения.");
                    for(var field=0;field<reader.FieldCount;field++)
                        SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(reader.IsDBNull(field)?null:reader.GetValue(field)));
                }
            });
            if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначные владельцы КС приложения.");
        }
        var peers=ReadNativeDeletionLines(conn,tx,excludeAct,lines,token,agreement,acts,signedPeersOnly:true);
        return SqlActSignatureCommand.Digest(new { owners,peers });
    }

    internal static SqlActSignatureCommand.Original CaptureDeletionEvidence(SqlConnection conn,SqlTransaction tx,
        SqlActSignatureCommand.Original original,CancellationToken token=default)
    {
        if(original.SignatureLegalScope is null)
        {
            var h0=original.Header;
            var full=SqlActSignatureCommand.Read(conn,tx,h0.Identity.ContractId,h0.ActId,token,
                includeAudit:false,captureDeletion:false,captureSignatureLinkedFinancial:true,forDeletion:true);
            if(full.Digest!=original.Digest || full.ReviewedContentDigest!=original.ReviewedContentDigest)
                throw new SqlWriteDependencyException("Изменился исходный снимок удаляемой КС.");
            original=full with { AuditText=original.AuditText,NativeLinesDigest=original.NativeLinesDigest };
        }
        RequireDeletionEligibility(original);
        var h=original.Header;
        var legal=original.LegalScope;
        var reviewed=original.SignatureLegalScope!;
        if(legal is null && (reviewed.ExplicitGroups.Contains(h.ActId) ||
            reviewed.OptionalDeductionsActIds.Contains(h.ActId) ||
            SqlServerKsExplicitGroups.ParseOrder(reviewed.Storage?.Order).Values.Any(ids=>ids.Contains(h.ActId))))
            legal=reviewed;
        return original with { LegalScope=legal,DeletionLinesDigest=original.NativeLinesDigest ?? ReadNativeDeletionLines(
            conn,tx,h.ActId,original.LineCount,token) };
    }

    // Reuse the displayed sheet; deletion still validates the unsigned target,
    // exact legal peers and the existing saved-group cascade plan.
    internal static SqlActSignatureCommand.Original CaptureLinkedDeletionEvidence(
        SqlConnection conn,SqlTransaction tx,long contractId,long actId,SqlServerActs.ActInfo act,
        SqlServerActs.ActDetails details,SqlServerActs.ActSheetData sheet,CancellationToken token,SqlKsReadModel? readModel=null)=>
        CaptureDeletionEvidence(conn,tx,SqlActSignatureCommand.FromProjection(conn,tx,contractId,actId,
            act,details,sheet,token,includeAudit:false,captureDeletion:false,captureSignatureLinkedFinancial:true,forDeletion:true,readModel:readModel),token);

    private static void RequireDeletionStorage(SqlConnection conn,SqlTransaction tx,
        SqlActSignatureCommand.Original original,bool holdLock)
    {
        if(original.SignatureLegalScope is not { } legal) return;
        var h=original.Header;
        var expectedStorage=h.ExtraFinancialStorageDigest;
        if(!holdLock && legal.OptionalDeductionsActIds.Contains(h.ActId))
        {
            var values=ProjectOptionalStorage(h.ExtraFinancialStorageValues??
                throw new SqlWriteDependencyException("Нет точных исходных ключей КС-3."),
                h.Identity.AgreementId,OptionalAfterDeletion(legal,h.ActId));
            expectedStorage=SqlActChargeOriginal.ExtraFinancialStorageFingerprint(values);
        }
        if(expectedStorage!=SqlActChargeOriginal.ReadExtraFinancialStorage(conn,tx,h.Identity,default,holdLock))
            throw new SqlWriteDependencyException("Изменились точные исходные стоимости КС-3.");
        if(holdLock) return; // The following full current read proves native owners/peers before DML.
        var owner=ReadIdentity(conn,tx,h.Identity.ContractId,default);
        if(owner.Epoch!=h.Identity.Epoch || owner.Agreement!=h.Identity.AgreementId ||
            owner.Version!=h.Identity.AgreementVersion ||
            owner.Form!=(h.Identity.SpecialForm is { } form ? form with { RowsExact=false } : null) ||
            BitConverter.DoubleToInt64Bits(owner.Discount)!=BitConverter.DoubleToInt64Bits(h.Identity.ContractDiscount) ||
            owner.VatRateBits!=h.SignatureFinancialSettings?.VatRateBits ||
            (original.LegalNativeGraph! with { SelectedHeader=null })!=
                SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,legal,h.ActId))
            throw new SqlWriteDependencyException("Удаление изменило точных владельцев или соседние КС.");
    }

    internal static string OptionalAfterDeletion(SqlServerKsContractScope.Scope scope,long act) =>
        JsonSerializer.Serialize(scope.OptionalDeductionsActIds.Where(id=>id!=act).OrderBy(id=>id).ToArray());

    private static void RequireDeletionEligibility(SqlActSignatureCommand.Original original)
    {
        var identity=original.Header.Identity;
        if(identity.Signed) throw new SqlWriteDependencyException("Подписанный акт удалить нельзя.");
        if(original.GrossAdjustmentCents!=identity.GrossAdjustmentCents)
            throw new SqlWriteDependencyException("Нет точной корректировки удаляемого акта.");
        if(original.SignatureLegalScope is not { } legal ||
            legal.LegalAgreementId!=identity.AgreementId || legal.SelectedDocumentId!=identity.ContractId ||
            original.Header.SignatureFinancialSettings is null || original.LegalNativeGraph is null)
            throw new SqlWriteDependencyException("Нет точного исходного состава удаляемой КС.");
        if(identity.SpecialForm is { } form)
        {
            // Use the same exact tag/financial evidence already admitted by the
            // signature reader. Do not infer eligibility from a form caption.
            if(SqlActChargeOriginal.RequireSpecialForm(identity.Form,form.Id,form.Key,form.Rules,
                BitConverter.Int64BitsToDouble(form.VatRateBits),form.RowsExact)!=form)
                throw new SqlWriteDependencyException("Нет точных правил удаляемой особой формы КС.");
        }
        else if(identity.Form.Length!=0)
            throw new SqlWriteDependencyException("Удаление акта вне проверенного финансового состава не подключено.");
    }

    private static void RequireDeletionOriginal(SqlActSignatureCommand.Original displayed,SqlActSignatureCommand.Original current)
    {
        RequireDeletionEligibility(current);
        var h=displayed.Header;
        if(!current.Header.Identity.SameNative(h.Identity) || current.Header.ActId!=h.ActId ||
            current.GrossAdjustmentCents!=displayed.GrossAdjustmentCents ||
            current.LineCount!=displayed.LineCount ||
            !current.Header.Value.Equals(h.Value) ||
            !current.Header.UnselectedAmounts.SequenceEqual(h.UnselectedAmounts) ||
            current.Digest!=displayed.Digest || current.HasExtras!=displayed.HasExtras ||
            displayed.SignatureLegalScope is { } reviewed &&
            (current.SignatureLegalScope is not { } native ||
                !SqlServerKsContractScope.MatchesGroupWrite(reviewed,native) ||
                h.ExtraFinancialStorageDigest!=current.Header.ExtraFinancialStorageDigest ||
                h.SignatureFinancialSettings!=current.Header.SignatureFinancialSettings ||
                displayed.LegalNativeGraph!=current.LegalNativeGraph))
            throw new SqlWriteDependencyException("КС изменилась после подтверждения удаления.");
    }

    internal static Task<SqlActExtraCommand.DeletionCascade> CaptureDeletionExtrasAsync(string cs,string nonce,
        SqlActSignatureCommand.Original displayed,CancellationToken token=default,SqlWriteFeedCursor? displayedCursor=null)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var h=displayed.Header;
            if(!displayed.HasExtras || SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayedCursor).ProtocolEpoch!=h.Identity.Epoch)
                throw new SqlWriteDependencyException("Изменился контекст удаления КС.");
            var current=SqlActSignatureCommand.Read(conn,tx,h.Identity.ContractId,h.ActId,ct,includeAudit:false,
                captureDeletion:displayed.SignatureLegalScope is null,
                captureSignatureLinkedFinancial:displayed.SignatureLegalScope is not null,forDeletion:true);
            RequireDeletionOriginal(displayed,current);
            if(displayed.DeletionLinesDigest!=ReadNativeDeletionLines(conn,tx,h.ActId,displayed.LineCount,ct))
                throw new SqlWriteDependencyException("Изменились точные исходные строки удаляемой КС-2.");
            return SqlActExtraCommand.ReadDeletionCascade(conn,tx,h.Identity.ContractId,h.ActId,token:ct);
        },token);

    internal static SqlActLifecycleCommand DeleteOwnedSchema32(string nonce,SqlActSignatureCommand.Original original,
        Guid operation,Guid session,SqlActExtraCommand.DeletionCascade? extraCascade=null)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(original.Header.Identity.Signed) throw new ArgumentException("Подписанный акт удалить нельзя.");
        RequireDeletionEligibility(original);
        if(original.DeletionLinesDigest is null)
            throw new SqlWriteDependencyException("Нет точного исходного состава строк удаляемой КС-2.");
        if(original.HasExtras!=(extraCascade is not null))
            throw new SqlWriteDependencyException("Удаление целого акта с доппозициями требует подтверждённого состава каскада.");
        return new(nonce,null,original,null,operation,session,extraCascade);
    }

    private static void RequireSurvivingSpecialForm(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal.Scope identity,SqlActChargeOriginal.FormEvidence expected)
    {
        // The act is gone: its rows_exact was checked before DML. The contract
        // and tag survive, so prove their native form, rules and VAT after
        // the cascade and audit; rounded legal totals cannot prove this.
        using var command=new SqlCommand("""
            SELECT TOP(2) c.form,ft.id,ft.[key],
                CASE WHEN DATALENGTH(ft.rules)<=@maxTextBytes THEN ft.rules END,c.vat_rate
            FROM dbo.contracts c
            LEFT JOIN dbo.tags ft ON DATALENGTH(c.form)>0 AND ft.[key]=c.form
              AND DATALENGTH(ft.[key])=DATALENGTH(c.form)
              AND ft.[key] COLLATE Latin1_General_100_BIN2=c.form COLLATE Latin1_General_100_BIN2
            WHERE c.id=@cid
            """,conn,tx);
        command.Parameters.Add("@cid",SqlDbType.BigInt).Value=identity.ContractId;
        command.Parameters.Add("@maxTextBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength * sizeof(char);
        using var reader=command.ExecuteReader();
        if(!reader.Read() || Enumerable.Range(0,5).Any(reader.IsDBNull) ||
            SqlActChargeOriginal.RequireSpecialForm(reader.GetString(0),SqlInteger.ReadInt64(reader,1),
                reader.GetString(2),reader.GetString(3),reader.GetDouble(4),expected.RowsExact)!=expected ||
            reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Удаление КС-2 изменило исходную особую форму, тег или НДС.");
    }

    internal static string CreationMarker(Guid operation)=>" [S-01:"+operation.ToString("N")+"]";
    private static long ReadCreatedId(SqlConnection conn,SqlTransaction tx,long contractId,Guid operation,
        bool verifyCreatedFields=false,long? previousId=null,long? contractVatRateBits=null,CancellationToken token=default)
    {
        // The existing create audit row is written atomically with the new
        // act and journal. Never infer identity from MAX(id) or next number.
        // On the write path also prove native DS inheritance and empty note,
        // not the normalized display strings. Recovery only checks identity:
        // a subsequent legitimate edit must not invalidate a committed ID.
        var predecessor=verifyCreatedFields ?
            " LEFT JOIN dbo.acts p ON p.id=@previous AND p.contract_id=a.contract_id " : "";
        var fields=verifyCreatedFields ? """
             AND DATALENGTH(a.note)=0
             AND (@previous IS NULL OR p.id IS NOT NULL)
             AND DATALENGTH(a.ds_no)=DATALENGTH(ISNULL(p.ds_no,N''))
             AND CONVERT(varbinary(max),a.ds_no)=CONVERT(varbinary(max),ISNULL(p.ds_no,N''))
             AND DATALENGTH(a.ds_extra)=DATALENGTH(ISNULL(p.ds_extra,N''))
             AND CONVERT(varbinary(max),a.ds_extra)=CONVERT(varbinary(max),ISNULL(p.ds_extra,N''))
             AND ((@previous IS NULL AND DATALENGTH(a.ds_date)=0)
               OR (@previous IS NOT NULL AND ((a.ds_date IS NULL AND p.ds_date IS NULL)
                 OR (DATALENGTH(a.ds_date)=DATALENGTH(p.ds_date)
                   AND CONVERT(varbinary(max),a.ds_date)=CONVERT(varbinary(max),p.ds_date)))))
            """ : "";
        // An empty act projects zero VAT regardless of exact native contract rate;
        // the legal overview's decimal conversion is not a native FLOAT proof.
        var vat=verifyCreatedFields ?
            ",(SELECT c.vat_rate FROM dbo.contracts c WHERE c.id=@cid)" : "";
        using var cmd=new SqlCommand("SELECT TOP(2) l.entity_id,CONVERT(bit,CASE WHEN EXISTS("+
            "SELECT 1 FROM dbo.acts a"+predecessor+" WHERE a.id=l.entity_id AND a.contract_id=@cid "+
            fields+") THEN 1 ELSE 0 END)"+vat+" "+
            "FROM dbo.change_log l WHERE l.contract_id=@cid AND l.entity=N'act' "+
            "AND l.action=N'create' AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker",
            conn,tx);
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=CreationMarker(operation);
        if(verifyCreatedFields)
            cmd.Parameters.Add("@previous",SqlDbType.BigInt).Value=(object?)previousId??DBNull.Value;
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(reader.FieldCount!=(verifyCreatedFields?3:2) || !reader.Read())
            throw new SqlWriteDependencyException("Не найден точный ID созданной КС.");
        var id=SqlInteger.ReadInt64(reader,0);
        var exists=reader.GetBoolean(1);
        if(verifyCreatedFields && NativeVatRateBits(reader,2)!=contractVatRateBits)
            throw new InvalidDataException("Создание КС-2 изменило исходную ставку НДС договора.");
        // Detect duplicate markers even when one points to a missing act.
        if(id<=0 || !exists || reader.Read() || reader.NextResult())
            throw new InvalidDataException("Неоднозначный журнал создания КС.");
        return id;
    }

    internal long ReadReceiptCreatedId(SqlConnection conn,SqlTransaction tx,CancellationToken token,
        byte[]? emitted=null)
    {
        if(creation is null) throw new InvalidOperationException("Not a creation command.");
        var id=ReadCreatedId(conn,tx,creation.ContractId,Intent.OperationId,token:token);
        if(creation.MarksOptionalDeductions &&
            !SqlServerKsExplicitGroups.ReadOptionalDeductionsActIds(conn,tx,creation.AgreementId,token).Contains(id))
            throw new SqlWriteDependencyException("Не подтверждены удержания созданной КС Р4.");
        if(!creation.RequiresProtectedIdentity && emitted is null) return id;
        // A mutable audit marker can corroborate an ID, but must never
        // substitute for the exact operation's protected physical identity.
        var payload=SqlWriteGeneratedIds.Read(conn,tx,Intent,count:1,token);
        return VerifyProtectedCreatedId(payload,emitted,id);
    }

    internal long VerifyProtectedCreatedId(byte[]? payload,byte[]? emitted,long id)
    {
        if(payload is null || emitted is not null && !emitted.AsSpan().SequenceEqual(payload) ||
            SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,expectedCount:1)[0]!=id)
            throw new InvalidDataException("Нет точной защищённой квитанции создания КС-2.");
        return id;
    }

    internal Task<long> ReadConfirmedCreatedIdAsync(string cs,Guid session,SqlWriteExecutionResult result)
    {
        if(creation is null) throw new InvalidOperationException("Not a creation command.");
        var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            if(cursor.ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола создания КС.");
            return ReadReceiptCreatedId(conn,tx,ct,receipt.GeneratedIdentity);
        },default);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact lifecycle intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        ApplyCore(conn,tx,intent,recordReceipt:false);

    internal SqlWriteReceipt ApplyAndRecordCreation(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(!IsCreation) throw new InvalidOperationException("Not a creation command.");
        return ApplyCore(conn,tx,intent,recordReceipt:true);
    }

    internal SqlWriteReceipt ApplyAndRecordDeletion(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(IsCreation) throw new InvalidOperationException("Not a deletion command.");
        return ApplyCore(conn,tx,intent,recordReceipt:true);
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool recordReceipt)
    {
        RequireIntent(intent);
        if(creation is not null)
        {
            var current=ReadCreation(conn,tx,creation.ContractId);
            if(current.Epoch!=creation.Epoch || current.Digest!=creation.Digest ||
                current.RequiresProtectedIdentity!=creation.RequiresProtectedIdentity ||
                !current.Forms.SequenceEqual(creation.Forms) ||
                !SqlServerKsContractScope.MatchesGroupWrite(creation.Scope,current.Scope))
                throw new SqlWriteDependencyException("Состав КС изменился после выбора периода.");
            RequireCreationMetadata(conn,tx,current);
            var numbering=current.Scope.Acts.Select(a=>a with { ExplicitKs3Group=null,ExplicitKs3Date=null,
                Ks3OrderGroup=null,Ks3OrderIndex=null }).ToArray();
            var local=numbering.Where(a=>a.ContractId==creation.ContractId).ToArray();
            var expectedNumber=KsActNumbering.AvoidExplicitGroup(
                KsActNumbering.NextNumber(local,numbering,numbering.Any(a=>a.ContractId!=creation.ContractId)),
                numbering,current.Scope.ExplicitGroups);
            var previous=local.LastOrDefault();
            // Rounded overview totals cannot prove that a trigger left peer
            // quantities, formulas and historical prices unchanged. Reuse the
            // bounded streaming native witness from deletion, inside this write only.
            var id=SqlServerActs.ApplyCreate(conn,tx,creation.ContractId,true,period,current.Scope,intent.OperationId);
            // Record once before the same terminal readback, so a journal
            // trigger cannot change the newly created act or its peers after proof.
            var change=intent.Changes.Single();
            var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)])
            {
                GeneratedIdentity=creation.RequiresProtectedIdentity
                    ? SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[id])
                    : null
            };
            if(recordReceipt) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            // The final legal projection follows creation, business audit and
            // (on the executor route) protected journal insertion.
            var after=SqlServerKsContractScope.Read(conn,creation.ContractId,32,transaction:tx,requireOverview:true);
            var created=after.Acts.SingleOrDefault(a=>a.Id==id);
            if(created is null || created.ContractId!=creation.ContractId || created.Signed ||
                created.Number!=expectedNumber || created.Date!=period!.Date ||
                created.PeriodFrom!=period.From || created.PeriodTo!=period.To ||
                created.Lines!=0 || created.Total!=0m || created.Ks3Net!=0m || created.Vat!=0m ||
                created.Materials!=0m || created.Smr!=0m ||
                created.Transport!=0m || created.Pnr!=0m || created.GrossAdjustmentCents!=0 || created.RowsExact ||
                created.DsNo!=(previous?.DsNo??"") || created.DsDate!=(previous?.DsDate??"") ||
                created.DsExtra!=(previous?.DsExtra??"") ||
                ReadCreatedId(conn,tx,creation.ContractId,intent.OperationId,
                    verifyCreatedFields:true,previousId:previous?.Id,contractVatRateBits:current.ContractVatRateBits)!=id)
                throw new InvalidDataException("Новая КС не соответствует подтверждённой операции.");
            var createdHeader=SqlActChargeOriginal.ReadGroup(conn,tx,creation.ContractId,id,[SqlActChargeField.Pnr],
                requireUnstaged:false,captureUnselected:true,allowSpecialForms:true,allowExtras:true,
                captureSignatureFinancialSettings:true,captureSignatureLinkedFinancial:true).Single();
            if(createdHeader.Identity.SpecialForm!=current.SelectedForm ||
                !createdHeader.Value.Equals(SqlWriteValue.From(0d)) ||
                createdHeader.UnselectedAmounts.Any(amount=>!amount.Equals(SqlWriteValue.From(0d))) ||
                createdHeader.Identity.Epoch!=current.Epoch ||
                createdHeader.Identity.AgreementId!=current.AgreementId ||
                createdHeader.Identity.AgreementVersion!=current.AgreementVersion ||
                BitConverter.DoubleToInt64Bits(createdHeader.Identity.Discount)!=BitConverter.DoubleToInt64Bits(current.ContractDiscount) ||
                BitConverter.DoubleToInt64Bits(createdHeader.Identity.ContractDiscount)!=BitConverter.DoubleToInt64Bits(current.ContractDiscount) ||
                createdHeader.Identity.DiscountOverride || createdHeader.Identity.ManualTotalCents!=-1 ||
                createdHeader.Identity.SectionJson.Length!=0 || createdHeader.Identity.SmrBySystem)
                throw new InvalidDataException("Новая КС не унаследовала точные исходные суммы и скидку договора.");
            // Native numbering may create a new natural group, but must
            // never pull a new act into an existing saved group, remove or
            // modify a previous act, even when no explicit groups exist.
            // A natural group can gain a new member, invalidating a displayed
            // order rank without changing the persisted order ledger.
            static SqlServerActs.ActInfo NativeOrder(SqlServerActs.ActInfo a)=>
                a with { Ks3OrderGroup=null,Ks3OrderIndex=null };
            var expectedStorage=ProjectCreationStorage(current.Scope.Storage!,current.Scope.OptionalDeductionsActIds,
                id,current.MarksOptionalDeductions);
            var expectedOptional=current.MarksOptionalDeductions
                ? current.Scope.OptionalDeductionsActIds.Append(id).ToHashSet() : current.Scope.OptionalDeductionsActIds;
            if(after.Storage!=expectedStorage || !after.OptionalDeductionsActIds.SetEquals(expectedOptional) ||
                current.LegalNativeGraph!=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,after,id) ||
                after.ExplicitGroups.Contains(id) ||
                !SqlServerKsContractScope.MatchesGroupWrite(
                    current.Scope with { Storage=expectedStorage,OptionalDeductionsActIds=expectedOptional,Acts=current.Scope.Acts.Select(NativeOrder).ToArray() },
                    after with { Acts=after.Acts.Where(a=>a.Id!=id).Select(NativeOrder).ToArray() }))
                throw new InvalidDataException("Создание КС изменило предыдущий состав или суммы КС-3.");
            var projectedNative=current.MarksOptionalDeductions
                ? ProjectOptionalStorage(current.NativeStorage,current.AgreementId,expectedStorage.OptionalDeductions!)
                : current.NativeStorage;
            RequireCreationMetadata(conn,tx,current with { NativeStorage=projectedNative });
            if(!current.Forms.SequenceEqual(ReadCreationForms(conn,tx,current.AgreementId,after)))
                throw new SqlWriteDependencyException("Создание КС-2 изменило исходный тег или НДС особой формы.");
            if(recordReceipt && creation.RequiresProtectedIdentity)
                _=VerifyProtectedCreatedId(SqlWriteGeneratedIds.Read(conn,tx,intent,count:1,token:default),receipt.GeneratedIdentity,id);
            return receipt;
        }
        else
        {
            var h=deletion!.Header;
            RequireDeletionStorage(conn,tx,deletion,holdLock:true);
            var current=SqlActSignatureCommand.Read(conn,tx,h.Identity.ContractId,h.ActId,includeAudit:false,
                captureDeletion:false,captureSignatureLinkedFinancial:true,forDeletion:true);
            RequireDeletionOriginal(deletion,current);
            if(deletion.DeletionLinesDigest!=ReadNativeDeletionLines(conn,tx,h.ActId,deletion.LineCount))
                throw new SqlWriteDependencyException("Изменились точные исходные строки удаляемой КС-2.");
            if(extraCascade is not null && SqlActExtraCommand.ReadDeletionCascade(conn,tx,h.Identity.ContractId,h.ActId).Digest!=extraCascade.Digest)
                throw new SqlWriteDependencyException("Состав доппозиций изменился после подтверждения удаления.");
            SqlServerKsExplicitGroups.DraftDeletionPlan? plan=null;
            if(groupedDeletion is not null)
            {
                plan=SqlServerKsExplicitGroups.PrepareDraftDeletion(conn,tx,h.Identity.ContractId,h.ActId,
                    32,groupedDeletion.Before);
                if(plan.LedgerJson!=groupedDeletion.LedgerJson || plan.OrderAfter(h.ActId)!=groupedDeletion.OrderAfter(h.ActId))
                    throw new SqlWriteDependencyException("План удаления КС-2 изменился.");
            }
            var before=plan?.Before ?? current.SignatureLegalScope ?? SqlServerKsContractScope.Read(conn,h.Identity.ContractId,32,transaction:tx,requireOverview:true);
            if(plan is null && SqlServerKsExplicitGroups.ParseOrder(before.Storage?.Order).Values.Any(ids=>ids.Contains(h.ActId)))
                throw new SqlWriteDependencyException("Изменился сохранённый порядок удаляемой КС-2.");
            SqlServerActs.ApplyDelete(conn,tx,h.ActId,h.Identity.ContractId,h.Identity.ActNumber,
                deletion:plan,expectedLines:deletion.LineCount,rehearsalSchema:32);
            // The planned cascade receipt stays provisional until the same
            // native deletion readback proves it after both audit and journal.
            if(recordReceipt)
                SqlWriteReceiptStore.Record(conn,tx,intent,new SqlWriteReceipt(intent,
                    intent.Changes.Select(item=>new SqlWriteAppliedChange(item.Target,item.Expected,item.Desired))));
            using(var gone=new SqlCommand("SELECT (SELECT COUNT_BIG(*) FROM dbo.acts WHERE id=@id)+"+
                "(SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE act_id=@id)",conn,tx))
            {
                gone.Parameters.Add("@id",SqlDbType.BigInt).Value=h.ActId;
                if(SqlInteger.RequireInt64(gone.ExecuteScalar())!=0)
                    throw new InvalidDataException("Удаление КС-2 не подтверждено.");
            }
            if(h.Identity.SpecialForm is { } special)
                RequireSurvivingSpecialForm(conn,tx,h.Identity,special);
            SqlActExtraCommand.DeletionCascade? extrasAfter=null;
            if(extraCascade is not null)
            {
                extrasAfter=SqlActExtraCommand.ReadDeletionCascade(conn,tx,h.Identity.ContractId,h.ActId,extraCascade.Ids);
                extraCascade.VerifyAfter(extrasAfter);
            }
            RequireDeletionStorage(conn,tx,deletion,holdLock:false);
            var after=SqlServerKsContractScope.Read(conn,h.Identity.ContractId,32,transaction:tx,requireOverview:true);
            if(plan is not null) SqlServerKsExplicitGroups.VerifyDraftDeletion(plan,h.ActId,after);
            if(!MatchesDeletionOverview(before,after,plan,h.ActId,h.Identity.AgreementId))
                throw new SqlWriteDependencyException("Удаление КС-2 изменило соседние акты или юридические связи.");
            var applied=new List<SqlWriteAppliedChange>();
            foreach(var item in intent.Changes)
            {
                var actual=item.Target.Entity==SqlWriteEntity.Act ? SqlWriteValue.From(false) :
                    item.Target.Entity==SqlWriteEntity.Position
                        ? item.Target.Field=="extra_exists" ? SqlWriteValue.From(extrasAfter!.Positions.Any(p=>p.Id==item.Target.Id))
                            : SqlWriteValue.From(extrasAfter!.Positions.Single(p=>p.Id==item.Target.Id).Qty)
                    : SqlWriteValue.From(item.Target.Field=="ks3_explicit"
                        ? after.Storage!.Ledger : item.Target.Field=="ks3_optional_deductions"
                            ? after.Storage!.OptionalDeductions : after.Storage!.Order);
                if(!actual.Equals(item.Desired))
                    throw new InvalidDataException("Удаление КС-2 не соответствует точной квитанции.");
                applied.Add(new(item.Target,item.Expected,actual));
            }
            return new(intent,applied);
        }
    }
}
