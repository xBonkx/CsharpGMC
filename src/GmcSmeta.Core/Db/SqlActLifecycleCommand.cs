using System.Data;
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
        internal string? LinkedInitialEvidence { get; init; }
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
                new(new(SqlWriteEntity.Object,doc.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Agreement,create.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract,doc.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract,doc.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
            }.Concat(create.Scope.Documents.Select(d=>new SqlWriteScopeRequest(
                new(SqlWriteEntity.Contract,d.Id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared)))
                .Concat(create.LinkedInitialEvidence is null ? [] : create.Scope.Documents.Select(d=>new SqlWriteScopeRequest(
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
                    RowsExact=h.SignatureFinancialSettings?.RowsExact,initialScope.Documents,initialScope.Acts })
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
                var order=groupedDeletion.OrderAfter(h.ActId);
                if(order.Changed)
                    changes.Add(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,"ks3_act_order"),
                        SqlWriteValue.From(storage.Order),SqlWriteValue.From(order.Json)));
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,"ks3_deletion_snapshot"),
                    SqlWriteValue.From(SqlActSignatureCommand.Digest(new {
                        groupedDeletion.Before.Documents,groupedDeletion.Before.Acts,storage }))));
            }
            if(delete!.LinkedOrdinaryInitialEvidence is { } exact)
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Act,h.ActId,"ordinary_initial_signed_peer"),SqlWriteValue.From(exact)));
            Intent=new(operation,session,FixtureKind,changes,dependencies,protocolEpoch:h.Identity.Epoch);
            scope=new(SqlActChargeCommand.SharedScopeRequests(h)
                .Append(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Agreement,h.Identity.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Contract,h.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Act,h.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
                .Concat(delete!.LinkedOrdinaryInitialEvidence is null ? [] : delete.SignatureLegalScope!.Documents.Select(d=>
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
        SqlActChargeOriginal.FormEvidence? Form,long? BaseId,long ObjectId,string? BaseNumber,string? InitialNet) ReadIdentity(
        SqlConnection conn,SqlTransaction tx,
        long contractId,CancellationToken token,bool requireEnabled=false,bool verifyInitialCostsDeletionOwner=false,
        bool allowOrdinaryInitialOnly=false,bool skipStrict=false)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        if(allowOrdinaryInitialOnly && !skipStrict)
            try { return ReadIdentity(conn,tx,contractId,token,requireEnabled); }
            catch(SqlWriteDependencyException) { /* Exact initial-only admission below. */ }
        var eligibility=verifyInitialCostsDeletionOwner
            ? SqlActChargeOriginal.DocumentOwnerEligibility+" AND DATALENGTH(c.form)=0 AND ((c.kind=N'main' "+
                SqlActChargeOriginal.OrdinaryInitialSignedPeerEligibility+") OR (1=1 "+SqlActChargeOriginal.OrdinaryInitialLinkedOwner+")) "
            : allowOrdinaryInitialOnly
                ? SqlActChargeOriginal.DocumentOwnerEligibility+SqlActChargeOriginal.OrdinaryInitialWorkflowOwner+
                    " AND "+SqlActChargeOriginal.OrdinaryInitialValue+
                    " AND (c.base_contract_id IS NULL OR "+SqlActChargeOriginal.OrdinaryInitialLinkedActCount+
                        "<"+SqlActChargeOriginal.MaxNativePeerActs.ToString(System.Globalization.CultureInfo.InvariantCulture)+")"+
                    " AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@quantity AND protocol_version=2 AND enabled=1)"+
                    " AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@signature AND protocol_version=2 AND enabled=1)"
                : SqlActChargeOriginal.DirectChargeEligibility;
        using var cmd=new SqlCommand("""
            SELECT pm.epoch,g.id,CONVERT(varchar(16),g.row_version,2),c.discount_percent,
                c.vat_rate,c.form,o.name,ft.id,ft.[key],
                CASE WHEN DATALENGTH(ft.rules)<=@maxTextBytes THEN ft.rules END,c.base_contract_id,c.object_id,b.number,
            """+(allowOrdinaryInitialOnly ? "initial_net.[value]" : "CONVERT(nvarchar(max),NULL)")+" "+"""
            FROM dbo.contracts c
            """+" "+SqlActChargeOriginal.DocumentJoins+" "+CreationFormJoin+" "+
            (allowOrdinaryInitialOnly ? SqlActChargeOriginal.LinkedInitialNetJoin : "")+
            " WHERE c.id=@cid "+eligibility+
            " AND ("+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+")"+
            (requireEnabled ? " AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1)" : ""),conn,tx);
        if(requireEnabled) cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=FixtureKind;
        if(allowOrdinaryInitialOnly)
        {
            cmd.Parameters.Add("@quantity",SqlDbType.NVarChar,64).Value=SqlActQuantityCommand.FixtureKind;
            cmd.Parameters.Add("@signature",SqlDbType.NVarChar,64).Value=SqlActSignatureCommand.FixtureKind;
        }
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@unstaged",SqlDbType.Bit).Value=true;
        cmd.Parameters.Add("@maxTextBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength * sizeof(char);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read()) throw new SqlWriteDependencyException("Документ вне проверенного состава КС.");
        var form=reader.GetString(5);
        SqlActChargeOriginal.FormEvidence? evidence=null;
        if(form.Length!=0)
        {
            if(reader.IsDBNull(4) || Enumerable.Range(7,3).Any(reader.IsDBNull))
                throw new SqlWriteDependencyException("Нет точных финансовых правил новой КС.");
            evidence=SqlActChargeOriginal.RequireSpecialForm(form,SqlInteger.ReadInt64(reader,7),
                reader.GetString(8),reader.GetString(9),reader.GetDouble(4),rowsExact:false);
            // R4's special-object creation also changes the deduction ledger.
            // That distinct metadata operation is not part of this receipt.
            var objectName=reader.IsDBNull(6)?"":reader.GetString(6);
            if(form.Equals("r4",StringComparison.OrdinalIgnoreCase) &&
                objectName.Trim().ToLowerInvariant() is ("р4" or "p4" or "r4"))
                throw new SqlWriteDependencyException("Создание КС с изменением удержаний Р4 требует отдельного точного допуска.");
        }
        var result=(reader.GetGuid(0),SqlInteger.ReadInt64(reader,1),reader.GetString(2),reader.GetDouble(3),
            NativeVatRateBits(reader,4),evidence,reader.IsDBNull(10)?(long?)null:SqlInteger.ReadInt64(reader,10),
            SqlInteger.ReadInt64(reader,11),reader.IsDBNull(12)?null:reader.GetString(12),
            reader.IsDBNull(13)?null:reader.GetString(13));
        if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначная принадлежность КС.");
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

    internal static bool IsCreationAdmitted(SqlConnection conn,SqlTransaction tx,long contractId,CancellationToken token)
    {
        try
        {
            _=ReadIdentity(conn,tx,contractId,token,requireEnabled:true);
            return true;
        }
        catch(SqlWriteDependencyException)
        {
            try
            {
                var candidate=ReadIdentity(conn,tx,contractId,token,requireEnabled:true,allowOrdinaryInitialOnly:true,skipStrict:true);
                if(candidate.BaseId is null) return true; // Preserve the lightweight standalone affordance.
                if(candidate.BaseNumber is not { } number || candidate.InitialNet is not { } raw ||
                    !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token))
                    return false;
                SqlActChargeOriginal.RequireOrdinaryInitialStorage(conn,tx,candidate.Agreement,
                    candidate.ObjectId,number,SqlActChargeOriginal.RequireLinkedInitialNet(raw),token);
                return true;
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or FormatException or System.Text.Json.JsonException)
            { return false; }
        }
    }

    internal static CreationOriginal ReadCreation(SqlConnection conn,SqlTransaction tx,long contractId,
        CancellationToken token=default)
    {
        var identity=ReadIdentity(conn,tx,contractId,token,allowOrdinaryInitialOnly:true);
        var scope=SqlServerKsContractScope.Read(conn,contractId,32,token,tx,requireOverview:true);
        var protectedIdentity=SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token);
        if(scope.LegalAgreementId!=identity.Agreement || scope.Storage is null ||
            (scope.Opening is not null || scope.InitialCosts is not null) && !protectedIdentity ||
            scope.Opening is not null && scope.InitialCosts is not null || scope.OptionalDeductionsActIds.Count!=0)
            throw new SqlWriteDependencyException("Неподдерживаемый состав КС-3.");
        string? linkedInitialEvidence=null;
        if(scope.InitialCosts is not null)
        {
            if(!IsOrdinaryInitialOwnerScope(scope,contractId) ||
                !OrdinaryInitialSignedHistoryWithinBounds(scope.Acts) || scope.Acts.Any(a=>a.GrossAdjustmentCents!=0) ||
                scope.Storage is not { Initial: { } raw, Opening:null, OptionalDeductions:null, Ledger:null, Order:null })
                throw new SqlWriteDependencyException("Создание КС-2 требует обычного состава только с начальными стоимостями.");
            SqlActChargeOriginal.RequireOrdinaryInitialStorage(conn,tx,identity.Agreement,scope.Documents.Single(d=>d.Id==contractId).ObjectId,
                scope.AgreementNumber,raw,token,holdLock:tx.IsolationLevel==IsolationLevel.ReadCommitted);
            if(scope.Documents.Single(d=>d.Id==contractId).BaseContractId is long baseId)
                linkedInitialEvidence=ReadOrdinaryInitialSignedPeer(conn,tx,contractId,identity.Agreement,token,baseId);
        }
        var forms=ReadCreationForms(conn,tx,identity.Agreement,scope,token);
        if(forms.SingleOrDefault(form=>form.ContractId==contractId)?.Evidence!=identity.Form)
            throw new SqlWriteDependencyException("Изменились точные правила новой КС.");
        var start=SqlServerKsRequisites.ReadCreationStart(conn,contractId,token,tx);
        // Hash once on the read worker; the UI submits the bounded digest,
        // not another serialization of the entire agreement on confirmation.
        var digest=SqlActSignatureCommand.Digest(new {
            identity.Agreement,identity.Version,identity.Discount,identity.VatRateBits,scope.SelectedDocumentId,scope.AgreementNumber,
            scope.Documents,scope.Acts,scope.Storage,Start=start });
        // Do not change the ordinary creation fingerprint. New special
        // receipts bind the exact native evidence in addition to the old digest.
        if(linkedInitialEvidence is not null) digest=SqlActSignatureCommand.Digest(new { Ordinary=digest,linkedInitialEvidence });
        if(forms.Count!=0) digest=SqlActSignatureCommand.Digest(new { Ordinary=digest,Forms=forms });
        return new(identity.Epoch,identity.Agreement,identity.Version,scope,start,digest,identity.Discount,identity.VatRateBits)
        {
            RequiresProtectedIdentity=protectedIdentity,
            LinkedInitialEvidence=linkedInitialEvidence,
            Forms=forms
        };
    }

    // Existing opening/initial costs are read-only for creation. Recheck
    // and hold the exact legal marker through the terminal proof.
    private static void RequireCreationMetadata(SqlConnection conn,SqlTransaction tx,CreationOriginal original)
    {
        if(original.Scope.Opening is not null)
        {
            var document=original.Scope.Documents.Single(d=>d.Id==original.ContractId);
            RequireCreationMarker(conn,tx,SqlServerKsContractScope.OpeningKey(document.ObjectId,original.Scope.AgreementNumber),
                original.Scope.Storage?.Opening);
        }
    }

    private static void RequireCreationMarker(SqlConnection conn,SqlTransaction tx,string key,string? expected)
    {
        if(key.Length>512 || expected is null)
            throw new SqlWriteDependencyException("Нет точных исходных стоимостей КС-3.");
        using var cmd=new SqlCommand("SELECT [value] FROM dbo.meta WITH (HOLDLOCK) WHERE [key]=@key",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=key;
        using var reader=cmd.ExecuteReader();
        if(!reader.Read() || reader.IsDBNull(0) ||
            !string.Equals(reader.GetString(0),expected,StringComparison.Ordinal) ||
            reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Исходные стоимости КС-3 изменились.");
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
    internal static string ReadNativeDeletionLines(SqlConnection conn,SqlTransaction tx,long actId,int expectedCount,
        CancellationToken token=default,long? agreementId=null,int? expectedPeerActs=null,
        bool signedPeersOnly=false)
    {
        if((expectedPeerActs.HasValue || signedPeersOnly) && !agreementId.HasValue)
            throw new ArgumentException("Native peer headers require an agreement scope.");
        using var cmd=new SqlCommand(agreementId.HasValue ? """
            SELECT l.id,l.position_id,l.qty,l.qty_formula,l.price,l.work_price,l.act_id
            FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id
            JOIN dbo.contracts c ON c.id=a.contract_id
            WHERE c.agreement_id=@agreement AND c.kind IN (N'main',N'dop') AND a.id<>@act
            """+(signedPeersOnly ? " AND a.signed=1" : "")+" ORDER BY l.id" : """
            SELECT id,position_id,qty,qty_formula,price,work_price
            FROM dbo.act_lines WHERE act_id=@act ORDER BY id
            """,conn,tx);
        // Membership writes must also preserve native peer headers: rounded overview
        // money and normalized strings cannot prove their exact persistence.
        // Add a result set to the existing structural read, not another round trip.
        if(expectedPeerActs.HasValue)
            cmd.CommandText+="""
                ;
                SELECT a.id,a.contract_id,a.number,a.[date],a.period_from,a.period_to,a.signed,
                    a.ds_no,a.ds_date,a.ds_extra,a.smr_amount,a.transport_amount,a.pnr_amount,
                    a.rows_exact,a.gross_adjustment_cents,a.note,a.smr_by_system,a.created_at,
                    a.discount_percent,a.discount_override,a.manual_total_cents,a.section_amounts_json
                FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                WHERE c.agreement_id=@agreement AND c.kind IN (N'main',N'dop') AND a.id<>@act
                """+(signedPeersOnly ? " AND a.signed=1" : "")+" ORDER BY a.id";
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        if(agreementId.HasValue) cmd.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreementId.Value;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var count=0;
        try
        {
            var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                SqlWriteBinaryCodec.Text(writer,"act-deletion-native-lines-v1");
                // Agreement witnesses describe the remaining native rows, not
                // the excluded act. Creation compares before ID allocation to after it.
                writer.Write(agreementId.HasValue?0L:actId);
                writer.Write(agreementId.HasValue);
                if(agreementId.HasValue) writer.Write(agreementId.Value);
                writer.Write(expectedCount);
                while(reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if(++count>expectedCount)
                        throw new SqlWriteDependencyException("Изменился исходный состав строк удаляемой КС-2.");
                    writer.Write(SqlInteger.ReadInt64(reader,0));
                    writer.Write(SqlInteger.ReadInt64(reader,1));
                    for(var column=2;column<6;column++)
                        SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(reader.IsDBNull(column)?null:reader.GetValue(column)));
                    if(agreementId.HasValue) writer.Write(SqlInteger.ReadInt64(reader,6));
                }
                if(expectedPeerActs is int expectedHeaders)
                {
                    if(count!=expectedCount || !reader.NextResult() || reader.FieldCount!=22)
                        throw new SqlWriteDependencyException("Изменился исходный состав соседних КС-2.");
                    SqlWriteBinaryCodec.Text(writer,"act-creation-peer-headers-v1");
                    writer.Write(expectedHeaders);
                    var headers=0;
                    while(reader.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if(++headers>expectedHeaders)
                            throw new SqlWriteDependencyException("Изменился исходный состав соседних КС-2.");
                        for(var column=0;column<reader.FieldCount;column++)
                            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(reader.IsDBNull(column)?null:reader.GetValue(column)));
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
        RequireDeletionEligibility(original);
        var h=original.Header;
        var legal=original.LegalScope;
        if(legal is null && SqlServerKsExplicitGroups.ReadActOrder(conn,tx,h.Identity.AgreementId,token)
            .Values.Any(ids=>ids.Contains(h.ActId)))
            legal=SqlServerKsContractScope.Read(conn,h.Identity.ContractId,32,token,tx,requireOverview:true);
        return original with { LegalScope=legal,DeletionLinesDigest=ReadNativeDeletionLines(
            conn,tx,h.ActId,original.LineCount,token) };
    }

    // A linked projection provides read evidence only; it is not permission
    // to delete arbitrary linked forms, a signed target, or saved groups.
    internal static SqlActSignatureCommand.Original CaptureInitialCostsDeletionEvidence(
        SqlConnection conn,SqlTransaction tx,long contractId,long actId,SqlServerActs.ActInfo act,
        SqlServerActs.ActDetails details,SqlServerActs.ActSheetData sheet,CancellationToken token)=>
        CaptureDeletionEvidence(conn,tx,SqlActSignatureCommand.FromProjection(conn,tx,contractId,actId,
            act,details,sheet,token,includeAudit:false,captureDeletion:false,captureSignatureLinkedFinancial:true),token);

    internal static bool OrdinaryInitialSignedHistoryWithinBounds(IEnumerable<SqlServerActs.ActInfo> acts)
    {
        var count=0;
        var lines=0L;
        foreach(var act in acts)
        {
            if(!act.Signed) continue;
            if(++count>SqlActChargeOriginal.MaxNativePeerActs || act.Lines<0 ||
                (lines+=act.Lines)>SqlActChargeOriginal.MaxNativeActLines)
                return false;
        }
        return true;
    }

    internal static bool IsOrdinaryInitialOwnerScope(SqlServerKsContractScope.Scope scope,long contractId)
    {
        if(scope.SelectedDocumentId!=contractId) return false;
        if(scope.Documents.Count==1)
            return scope.Documents[0].Id==contractId && scope.Documents[0].Kind=="main" &&
                scope.Documents[0].Form.Length==0;
        if(scope.Documents.Count!=2) return false;
        var main=scope.Documents.FirstOrDefault(d=>d.Kind=="main" && d.BaseContractId is null);
        var dop=scope.Documents.FirstOrDefault(d=>d.Id==contractId && d.Kind=="dop");
        return main is not null && dop is not null && dop.BaseContractId==main.Id &&
            main.ObjectId==dop.ObjectId && main.Number.Trim()==scope.AgreementNumber &&
            main.Form.Length==0 && dop.Form.Length==0 && main.SmrMode=="sum" && dop.SmrMode=="sum";
    }

    internal static void RequireInitialCostsDeletionScope(SqlServerKsContractScope.Scope scope,
        long agreementId,long contractId,long actId,string? exactStorage)
    {
        if(scope.LegalAgreementId!=agreementId || scope.SelectedDocumentId!=contractId ||
            !IsOrdinaryInitialOwnerScope(scope,contractId) ||
            scope.Acts.Count(a=>a.Id==actId && a.ContractId==contractId && !a.Signed)!=1 || !OrdinaryInitialSignedHistoryWithinBounds(scope.Acts) ||
            scope.Acts.Any(a=>!scope.Documents.Any(d=>d.Id==a.ContractId) || a.GrossAdjustmentCents!=0) ||
            scope.Opening is not null || scope.OptionalDeductionsActIds.Count!=0 ||
            scope.Storage is not { Initial: { } raw, Ledger:null, Order:null, Opening:null, OptionalDeductions:null } ||
            raw.Length>SqlWriteBinaryCodec.MaxTextLength || scope.InitialCosts is null ||
            exactStorage!=SqlActChargeOriginal.ExtraFinancialStorageFingerprint(
                new Dictionary<string,string?> { [SqlServerKsInitialCosts.Key(agreementId)]=raw }))
            throw new SqlWriteDependencyException("Нет точного исходного состава КС-3 только с начальными стоимостями.");
    }

    internal static string? ReadLinkedOrdinaryInitialEvidence(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal header,SqlServerKsContractScope.Scope scope,CancellationToken token=default)
    {
        var h=header.Identity;
        if(h.BaseContractId is not long main || !IsOrdinaryInitialOwnerScope(scope,h.ContractId) ||
            scope.Storage is not { Initial: { } raw, Opening:null, OptionalDeductions:null, Ledger:null, Order:null } ||
            scope.InitialCosts is null || scope.Opening is not null || scope.OptionalDeductionsActIds.Count!=0 ||
            scope.Acts.Any(a=>a.GrossAdjustmentCents!=0) || header.AllowExtras)
            return null;
        RequireLinkedOrdinaryInitialEvidenceOwner(conn,tx,h,token);
        SqlActChargeOriginal.RequireOrdinaryInitialStorage(conn,tx,h.AgreementId,h.ObjectId,
            h.BaseNumber??h.DocumentNumber,raw,token,holdLock:tx.IsolationLevel==IsolationLevel.ReadCommitted);
        return ReadOrdinaryInitialSignedPeer(conn,tx,h.ContractId,h.AgreementId,token,main,header.ActId);
    }

    private static void RequireLinkedOrdinaryInitialEvidenceOwner(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal.Scope h,CancellationToken token)
    {
        var owner=ReadIdentity(conn,tx,h.ContractId,token,verifyInitialCostsDeletionOwner:true);
        if(owner.Epoch!=h.Epoch || owner.Agreement!=h.AgreementId || owner.Version!=h.AgreementVersion ||
            BitConverter.DoubleToInt64Bits(owner.Discount)!=BitConverter.DoubleToInt64Bits(h.ContractDiscount))
            throw new SqlWriteDependencyException("Изменились точные владельцы начальной стоимости КС приложения.");
    }

    private static void RequireInitialCostsDeletionStorage(SqlConnection conn,SqlTransaction tx,
        SqlActSignatureCommand.Original original,bool holdLock)
    {
        if(original.SignatureLegalScope is null) return;
        var h=original.Header;
        if(h.ExtraFinancialStorageDigest!=SqlActChargeOriginal.ReadExtraFinancialStorage(
                conn,tx,h.Identity,default,holdLock))
            throw new SqlWriteDependencyException("Изменились точные исходные стоимости КС-3.");
        if(h.Identity.BaseContractId is not null)
        {
            if(original.LinkedOrdinaryInitialEvidence is null ||
                original.LinkedOrdinaryInitialEvidence!=ReadLinkedOrdinaryInitialEvidence(conn,tx,h,original.SignatureLegalScope))
                throw new SqlWriteDependencyException("Изменились подписанные соседи или исходные данные КС приложения.");
        }
        else if(holdLock && !original.SignatureLegalScope.Acts.Any(a=>a.Signed)) return;
        // The target act may be gone; the legal overview alone cannot prove
        // native VAT/discount or the surviving active, unstaged owner.
        var owner=ReadIdentity(conn,tx,h.Identity.ContractId,default,verifyInitialCostsDeletionOwner:true);
        if(owner.Epoch!=h.Identity.Epoch || owner.Agreement!=h.Identity.AgreementId ||
            owner.Version!=h.Identity.AgreementVersion ||
            BitConverter.DoubleToInt64Bits(owner.Discount)!=BitConverter.DoubleToInt64Bits(h.Identity.ContractDiscount) ||
            owner.VatRateBits!=h.SignatureFinancialSettings?.VatRateBits)
            throw new SqlWriteDependencyException("Удаление изменило точного владельца или финансовые реквизиты договора.");
    }

    private static void RequireDeletionEligibility(SqlActSignatureCommand.Original original)
    {
        var identity=original.Header.Identity;
        if(identity.Signed) throw new SqlWriteDependencyException("Подписанный акт удалить нельзя.");
        if(original.GrossAdjustmentCents!=identity.GrossAdjustmentCents)
            throw new SqlWriteDependencyException("Нет точной корректировки удаляемого акта.");
        if(original.SignatureLegalScope is { } initial)
        {
            if(identity.Form.Length!=0 || identity.ExplicitGroup is not null || original.HasExtras ||
                original.LegalScope is not null || original.Header.SignatureFinancialSettings is null)
                throw new SqlWriteDependencyException("Удаление с начальными стоимостями допущено только для обычного черновика.");
            if(identity.BaseContractId is not null && original.LinkedOrdinaryInitialEvidence is null)
                throw new SqlWriteDependencyException("Нет точных владельцев и подписанной истории КС приложения.");
            RequireInitialCostsDeletionScope(initial,identity.AgreementId,identity.ContractId,original.Header.ActId,
                original.Header.ExtraFinancialStorageDigest);
        }
        if(identity.SpecialForm is { } form)
        {
            // Use the same exact tag/financial evidence already admitted by the
            // signature reader. Do not infer eligibility from a form caption.
            if(SqlActChargeOriginal.RequireSpecialForm(identity.Form,form.Id,form.Key,form.Rules,
                BitConverter.Int64BitsToDouble(form.VatRateBits),form.RowsExact)!=form)
                throw new SqlWriteDependencyException("Нет точных правил удаляемой особой формы КС.");
        }
        else if(identity.Form.Length!=0 || original.GrossAdjustmentCents!=0)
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
                h.SignatureFinancialSettings!=current.Header.SignatureFinancialSettings))
            throw new SqlWriteDependencyException("КС изменилась после подтверждения удаления.");
    }

    internal static Task<SqlActExtraCommand.DeletionCascade> CaptureDeletionExtrasAsync(string cs,string nonce,
        SqlActSignatureCommand.Original displayed,CancellationToken token=default,SqlWriteFeedCursor? displayedCursor=null)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var h=displayed.Header;
            if(!displayed.HasExtras || SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayedCursor).ProtocolEpoch!=h.Identity.Epoch)
                throw new SqlWriteDependencyException("Изменился контекст удаления КС.");
            var current=SqlActSignatureCommand.Read(conn,tx,h.Identity.ContractId,h.ActId,ct,includeAudit:false);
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
            var peerLineCount=current.Scope.Acts.Sum(a=>a.Lines);
            var peerActs=current.Scope.Acts.Count;
            var peerLines=ReadNativeDeletionLines(conn,tx,0,peerLineCount,agreementId:creation.AgreementId,
                expectedPeerActs:peerActs);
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
            var initialOnly=current.Scope.InitialCosts is not null;
            var createdHeader=SqlActChargeOriginal.ReadGroup(conn,tx,creation.ContractId,id,[SqlActChargeField.Pnr],
                requireUnstaged:true,captureUnselected:true,allowSpecialForms:current.SelectedForm is not null,
                allowOrdinaryInitialOnly:initialOnly).Single();
            if(current.LinkedInitialEvidence is not null && current.LinkedInitialEvidence!=ReadOrdinaryInitialSignedPeer(
                    conn,tx,creation.ContractId,creation.AgreementId,default,createdHeader.Identity.BaseContractId))
                throw new SqlWriteDependencyException("Изменились точные владельцы или подписанные КС приложения.");
            if(initialOnly && !string.Equals(createdHeader.Identity.LinkedInitialNet,current.Scope.Storage?.Initial,StringComparison.Ordinal) ||
                createdHeader.Identity.SpecialForm!=current.SelectedForm ||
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
            if(peerLines!=ReadNativeDeletionLines(conn,tx,id,peerLineCount,agreementId:creation.AgreementId,
                expectedPeerActs:peerActs))
                throw new SqlWriteDependencyException("Создание КС-2 изменило точные строки или реквизиты соседних актов.");
            // Native numbering may create a new natural group, but must
            // never pull a new act into an existing saved group, remove or
            // modify a previous act, even when no explicit groups exist.
            // A natural group can gain a new member, invalidating a displayed
            // order rank without changing the persisted order ledger.
            static SqlServerActs.ActInfo NativeOrder(SqlServerActs.ActInfo a)=>
                a with { Ks3OrderGroup=null,Ks3OrderIndex=null };
            if(after.Storage!=current.Scope.Storage || after.ExplicitGroups.Contains(id) ||
                !SqlServerKsContractScope.MatchesGroupWrite(
                    current.Scope with { Acts=current.Scope.Acts.Select(NativeOrder).ToArray() },
                    after with { Acts=after.Acts.Where(a=>a.Id!=id).Select(NativeOrder).ToArray() }))
                throw new InvalidDataException("Создание КС изменило предыдущий состав или суммы КС-3.");
            if(!current.Forms.SequenceEqual(ReadCreationForms(conn,tx,current.AgreementId,after)))
                throw new SqlWriteDependencyException("Создание КС-2 изменило исходный тег или НДС особой формы.");
            if(recordReceipt && creation.RequiresProtectedIdentity)
                _=VerifyProtectedCreatedId(SqlWriteGeneratedIds.Read(conn,tx,intent,count:1,token:default),receipt.GeneratedIdentity,id);
            return receipt;
        }
        else
        {
            var h=deletion!.Header;
            var hasInitialCosts=deletion.SignatureLegalScope is not null;
            RequireInitialCostsDeletionStorage(conn,tx,deletion,holdLock:true);
            var current=SqlActSignatureCommand.Read(conn,tx,h.Identity.ContractId,h.ActId,includeAudit:false,
                captureDeletion:!hasInitialCosts,captureSignatureLinkedFinancial:hasInitialCosts);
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
            var peerActRows=before.Acts.Where(a=>a.Id!=h.ActId).ToArray();
            var peerLineCount=peerActRows.Sum(a=>a.Lines);
            var peerActs=peerActRows.Length;
            var peerLines=ReadNativeDeletionLines(conn,tx,h.ActId,peerLineCount,agreementId:h.Identity.AgreementId,
                expectedPeerActs:peerActs);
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
            RequireInitialCostsDeletionStorage(conn,tx,deletion,holdLock:false);
            var after=SqlServerKsContractScope.Read(conn,h.Identity.ContractId,32,transaction:tx,requireOverview:true);
            if(plan is not null) SqlServerKsExplicitGroups.VerifyDraftDeletion(plan,h.ActId,after);
            var expectedStorage=plan is null ? before.Storage : before.Storage! with {
                Ledger=plan.LedgerJson,Order=plan.OrderAfter(h.ActId).Json };
            static SqlServerActs.ActInfo NativeAct(SqlServerActs.ActInfo a)=>a with {
                ExplicitKs3Group=null,ExplicitKs3Date=null,PreviewKs3Group=null,Ks3OrderGroup=null,Ks3OrderIndex=null };
            if(after.LegalAgreementId!=h.Identity.AgreementId || after.AgreementNumber!=before.AgreementNumber ||
                after.Storage!=expectedStorage || !after.Documents.SequenceEqual(before.Documents) ||
                !after.Acts.Select(NativeAct).OrderBy(a=>a.Id).SequenceEqual(
                    before.Acts.Where(a=>a.Id!=h.ActId).Select(NativeAct).OrderBy(a=>a.Id)) ||
                !after.OptionalDeductionsActIds.SetEquals(before.OptionalDeductionsActIds.Where(id=>id!=h.ActId)) ||
                after.Opening!=before.Opening || after.InitialCosts!=before.InitialCosts)
                throw new SqlWriteDependencyException("Удаление КС-2 изменило соседние акты или юридические связи.");
            // The legal overview omits peer notes and normalizes some header
            // fields. Verify native preservation after the audit and journal.
            if(peerLines!=ReadNativeDeletionLines(conn,tx,h.ActId,peerLineCount,agreementId:h.Identity.AgreementId,
                expectedPeerActs:peerActs))
                throw new SqlWriteDependencyException("Удаление КС-2 изменило точные строки или реквизиты соседних актов.");
            var applied=new List<SqlWriteAppliedChange>();
            foreach(var item in intent.Changes)
            {
                var actual=item.Target.Entity==SqlWriteEntity.Act ? SqlWriteValue.From(false) :
                    item.Target.Entity==SqlWriteEntity.Position
                        ? item.Target.Field=="extra_exists" ? SqlWriteValue.From(extrasAfter!.Positions.Any(p=>p.Id==item.Target.Id))
                            : SqlWriteValue.From(extrasAfter!.Positions.Single(p=>p.Id==item.Target.Id).Qty)
                    : SqlWriteValue.From(item.Target.Field=="ks3_explicit"
                        ? after.Storage!.Ledger : after.Storage!.Order);
                if(!actual.Equals(item.Desired))
                    throw new InvalidDataException("Удаление КС-2 не соответствует точной квитанции.");
                applied.Add(new(item.Target,item.Expected,actual));
            }
            return new(intent,applied);
        }
    }
}
