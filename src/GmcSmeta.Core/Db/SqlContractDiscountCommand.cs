using System.Data;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One document's final discount, including its inheriting drafts.
/// The existing propagation SQL is reused; protected act rates and exact
/// financial confirmation are rechecked in the caller's scoped transaction.</summary>
internal sealed class SqlContractDiscountCommand : ISqlWriteAdapter
{
    private const int MaxActRateRows=4096;
    internal const string FixtureKind="fixture32_contract_discount";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    internal bool IsStandaloneKp => original.Standalone is not null;

    internal sealed record ActRate(long Id,bool Signed,bool Override,long ManualCents,double Rate)
    {
        public DependentMoney Money { get; init; }
        // Transaction-local witness only for special-form article writes.
        internal string? ArticleDetails { get; init; }
        internal bool Inherits=>DiscountPolicy.InheritsContractRate(Signed,Override,ManualCents);
    }
    internal readonly record struct DependentMoney(double? Smr,double? Transport,double? Pnr);
    internal sealed record Original(Guid Epoch,long ContractId,long ObjectId,long AgreementId,
        string AgreementVersion,long? BaseId,double Rate,ActRate[] Acts,string FinancialDigest)
    {
        public DependentMoney Money { get; init; }
        // Internal evidence is represented by FinancialDigest on the wire;
        // the existing legal command's intent encoding must not change.
        internal StandaloneBasis? Standalone { get; init; }
    }
    internal sealed record StandaloneOwner(long? CompanyId,string? Number,string? AnnexNumber,string Form);
    internal sealed record StandaloneFormPolicy(long TagId,string Key,string Rules,string? ObjectName);
    internal sealed record StandaloneBasis(StandaloneOwner Owner,ContractTotals Totals)
    {
        internal StandaloneFormPolicy? FormPolicy { get; init; }
    }

    private static bool IsDefaultKpForm(string form) => form is "" or "kp";

    // A customer tag is not a legal contract. Only the exact registered tag
    // and ordinary VAT-inclusive policy belong to this standalone writer.
    internal static StandaloneFormPolicy? RequireStandaloneForm(StandaloneOwner owner,long? tagId,
        string? key,string? rules,string? objectName)
    {
        if (!DiscountPolicy.SupportsDiscount(KsFinancialPolicy.HasRule(rules,"vat_top"),
                KsFinancialPolicy.HasRule(rules,"ks_dns"),owner.Form,objectName))
            throw new SqlWriteDependencyException("Итоговая скидка недоступна для этой формы КП.");
        if (IsDefaultKpForm(owner.Form)) return null;
        if (owner.CompanyId is not > 0 || tagId is not > 0 || key is null || key != owner.Form || rules is null)
            throw new SqlWriteDependencyException("Не подтверждена форма заказчика для итоговой скидки.");
        try
        {
            if (rules.Length != 0)
            {
                using var json=JsonDocument.Parse(rules);
                var seen=new HashSet<string>(StringComparer.Ordinal);
                if (json.RootElement.ValueKind!=JsonValueKind.Object || json.RootElement.EnumerateObject().Any(rule =>
                    !seen.Add(rule.Name) || rule.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    rule.Value.ValueKind==JsonValueKind.True && rule.Name is not ("num_manual" or "basis" or "round_rows")))
                    throw new SqlWriteDependencyException("У формы заказчика есть неподдерживаемые правила итоговой скидки.");
            }
        }
        catch (JsonException)
        { throw new SqlWriteDependencyException("Не подтверждены правила формы заказчика для итоговой скидки."); }
        return new(tagId.Value,key,rules,objectName);
    }
    private readonly Original original;
    private readonly decimal percent;
    private readonly SqlWriteScopePlan scope;

    private SqlContractDiscountCommand(string nonce,Original original,decimal percent,Guid operation,Guid session)
    {
        if(!Guid.TryParseExact(nonce,"N",out _) || percent is <0m or >100m ||
            AsDecimal((double)percent)!=percent)
            throw new ArgumentException("Точная скидка договора должна быть от 0 до 100%.");
        // Freeze the exact membership at submission. A later UI refresh
        // cannot replace the original array behind an already prepared command.
        original=original with { Acts=original.Acts.ToArray() };
        if (original.Standalone is { } standalone && (original.AgreementId != 0 || original.BaseId is not null ||
            original.Acts.Length != 0 || standalone.Totals.Id != original.ContractId || standalone.Totals.Kind != "kp" ||
            (standalone.FormPolicy is { } policy
                ? RequireStandaloneForm(standalone.Owner,policy.TagId,policy.Key,policy.Rules,policy.ObjectName) != policy
                : !IsDefaultKpForm(standalone.Owner.Form))))
            throw new SqlWriteDependencyException("Нет самостоятельного исходного КП для итоговой скидки.");
        FixtureNonce=nonce; this.original=original; this.percent=percent;
        var desired=(double)percent;
        var changes=new List<SqlWriteChange>
        {
            new(new(SqlWriteEntity.Contract,original.ContractId,"discount_percent"),
                SqlWriteValue.From(original.Rate),SqlWriteValue.From(desired))
        };
        if(original.Rate!=desired)
            changes.AddRange(original.Acts.Where(a=>a.Inherits).Select(a=>
                new SqlWriteChange(new(SqlWriteEntity.Act,a.Id,"discount_percent"),
                    SqlWriteValue.From(a.Rate),SqlWriteValue.From(desired))));
        Intent=new(operation,session,FixtureKind,changes,
            [new(new(SqlWriteEntity.Contract,original.ContractId,"discount_snapshot"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(original)))],protocolEpoch:original.Epoch);
        var requests=new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Object,original.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object,original.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,original.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract,original.ContractId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,original.ContractId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,original.ContractId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)
        };
        if (original.Standalone is null)
            requests.AddRange([
                new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Shared)]);
        if(original.BaseId is long baseId)
            requests.AddRange([
                new(new(SqlWriteEntity.Contract,baseId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Contract,baseId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Contract,baseId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Contract,baseId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)]);
        scope=new(requests);
    }

    private static decimal AsDecimal(double value)=>decimal.Parse(value.ToString("R",CultureInfo.InvariantCulture),
        NumberStyles.Float,CultureInfo.InvariantCulture);

    // Confirm both the parent and its complete ordered act membership in one
    // provider command, including a document with no acts.
    // Direct articles with existing acts reuse this native money witness.
    // Pin the contract row before the dependent act range only on that write
    // path. Ordinary discount already owns its exclusive lifecycle fence.
    internal static string RatesSql(bool lockForArticle=false,bool includeArticleDetails=false,int? maxActRows=null) =>
        "SELECT discount_percent,smr_amount,transport_amount,pnr_amount FROM dbo.contracts" +
        (lockForArticle?" WITH (UPDLOCK,HOLDLOCK)":"") + " WHERE id=@id; "+
        "SELECT " + (maxActRows is int limit ? "TOP (" +
            (ValidateRateRowLimit(limit)+1).ToString(CultureInfo.InvariantCulture) + ") " : "") +
        "id,signed,discount_override,manual_total_cents,discount_percent,smr_amount,transport_amount,pnr_amount" +
        (includeArticleDetails ? ",smr_by_system,section_amounts_json,rows_exact,gross_adjustment_cents,ds_extra" : "") +
        " FROM dbo.acts" + (lockForArticle?" WITH (HOLDLOCK)":"") + " WHERE contract_id=@id ORDER BY id;";

    private static int ValidateRateRowLimit(int maxActRows) =>
        maxActRows is >0 and <=MaxActRateRows ? maxActRows : throw new ArgumentOutOfRangeException(nameof(maxActRows));

    internal static (double Rate,ActRate[] Acts,DependentMoney Money) ReadRates(SqlConnection conn,SqlTransaction tx,long contract,
        CancellationToken token,bool lockForArticle=false)
    {
        using var cmd=new SqlCommand(RatesSql(lockForArticle),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return ReadRatesResult(reader,token);
    }

    internal static (double Rate,ActRate[] Acts,DependentMoney Money) ReadRatesResult(
        System.Data.Common.DbDataReader reader,CancellationToken token,bool expectAdditionalResult=false,
        bool includeArticleDetails=false,int maxActRows=MaxActRateRows)
    {
        _=ValidateRateRowLimit(maxActRows);
        if(!reader.Read() || reader.IsDBNull(0))
            throw new SqlWriteDependencyException("Нет точной ставки договора.");
        var rate=reader.GetDouble(0);
        var money=ReadMoney(reader,1);
        if(!double.IsFinite(rate) || rate is <0 or >100 || reader.Read() || !reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначная ставка договора.");
        var result=new List<ActRate>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(result.Count>=maxActRows || Enumerable.Range(0,5).Any(reader.IsDBNull))
                throw new SqlWriteDependencyException("Нет полного исходного состава ставок КС.");
            var row=new ActRate(SqlInteger.ReadInt64(reader,0),reader.GetBoolean(1),reader.GetBoolean(2),
                SqlInteger.ReadInt64(reader,3),reader.GetDouble(4))
            {
                Money=ReadMoney(reader,5),
                // Do not retain large section JSON for every saved act.
                // Preserve NULL and exact text in the native digest.
                ArticleDetails=includeArticleDetails ? SqlActSignatureCommand.Digest(
                    Enumerable.Range(8,5).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()) : null
            };
            if(!double.IsFinite(row.Rate) || row.Rate is <0 or >100 ||
                row.ManualCents is <-1 or >100000000000000L)
                throw new SqlWriteDependencyException("Некорректная ставка КС.");
            result.Add(row);
        }
        if(reader.NextResult()!=expectAdditionalResult) throw new InvalidDataException("Unexpected contract discount result.");
        return (rate,result.ToArray(),money);
    }

    private static DependentMoney ReadMoney(System.Data.Common.DbDataReader reader,int first)
    {
        double? ReadValue(int index)
        {
            if(reader.IsDBNull(index)) return null;
            var value=reader.GetDouble(index);
            if(!double.IsFinite(value)) throw new InvalidDataException("Некорректная зависимая сумма.");
            return value;
        }
        return new(ReadValue(first),ReadValue(first+1),ReadValue(first+2));
    }

    private static Original Read(SqlConnection conn,SqlTransaction tx,long contract,CancellationToken token=default)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contract,token);
        using var cmd=new SqlCommand($"SELECT pm.epoch,c.object_id,g.id,{SqlSectionOrderOriginal.AgreementVersionHexSql},"+
            "c.base_contract_id,c.discount_percent,o.name,t.rules FROM dbo.contracts c "+
            SqlActChargeOriginal.DocumentJoins+" LEFT JOIN dbo.tags t ON t.[key]=c.form "+
            "WHERE c.id=@id AND c.locked=0 "+SqlActChargeOriginal.DocumentEligibility+
            " AND ("+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+")",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
        cmd.Parameters.Add("@unstaged",SqlDbType.Bit).Value=true;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        Guid epoch; long objectId,agreement; string version; long? baseId; double rate;
        using(var reader=SqlReadCancellation.ExecuteReader(cmd,token))
        {
            if(!reader.Read()) throw new SqlWriteDependencyException("Договор вне проверенного состава скидки.");
            epoch=reader.GetGuid(0); objectId=SqlInteger.ReadInt64(reader,1); agreement=SqlInteger.ReadInt64(reader,2);
            version=reader.GetString(3); baseId=reader.IsDBNull(4)?null:SqlInteger.ReadInt64(reader,4); rate=reader.GetDouble(5);
            var name=reader.IsDBNull(6)?"":reader.GetString(6);
            var rules=reader.IsDBNull(7)?"":reader.GetString(7);
            if(!double.IsFinite(rate) || !DiscountPolicy.SupportsDiscount(
                KsFinancialPolicy.HasRule(rules,"vat_top"),KsFinancialPolicy.HasRule(rules,"ks_dns"),"",name) ||
                reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Скидка доступна только для обычной формы КС.");
        }
        var native=ReadRates(conn,tx,contract,token);
        if(native.Rate!=rate)
            throw new SqlWriteDependencyException("Ставка договора изменилась во время чтения.");
        var rates=native.Acts;
        var (totals,rulesSnapshot)=Totals.ReadOneWithRules(conn,checked((int)contract),token,tx,32);
        var acts=SqlServerActs.ActsOfVersion(conn,contract,tx,32,token);
        if(totals is null || totals.Id!=contract || !rates.Select(a=>a.Id).SequenceEqual(acts.Select(a=>a.Id).OrderBy(id=>id)))
            throw new SqlWriteDependencyException("Нет точного финансового снимка договора.");
        return new(epoch,contract,objectId,agreement,version,baseId,rate,rates,
            SqlActSignatureCommand.Digest(new { totals,rulesSnapshot,Acts=acts })) { Money=native.Money };
    }

    // Existing document scope fences conversion, stage/act creation, and
    // other writers. Lock the exact row on the write path, not unindexed ranges.
    internal static string StandaloneKpSql(bool write) => """
        SELECT pm.epoch,c.object_id,c.company_id,c.number,c.annex_number,c.form,
               c.discount_percent,c.smr_amount,c.transport_amount,c.pnr_amount,o.name,t.rules,t.id,t.[key]
        FROM dbo.contracts c
        """ + (write ? " WITH(UPDLOCK,HOLDLOCK) " : " ") + """
        JOIN dbo.objects o
        """ + (write ? " WITH(HOLDLOCK) " : " ") + """
        ON o.id=c.object_id
        CROSS JOIN dbo.gmc_write_protocol pm
        LEFT JOIN dbo.tags t
        """ + (write ? " WITH(HOLDLOCK) " : " ") + """
        ON t.[key]=c.form
        WHERE c.id=@id AND pm.id=1 AND pm.protocol_version=2
          AND c.kind=N'kp' AND c.locked=0 AND o.archived=0 AND c.stage_rest=0
          AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_sum IS NULL
          AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
          AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0)
          AND (DATALENGTH(c.form)=0 OR (c.form COLLATE Latin1_General_100_BIN2=N'kp' AND DATALENGTH(c.form)=4)
               OR (c.company_id>0 AND t.id IS NOT NULL))
          AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key]=@archive AND m.[value] IS NOT NULL)
          AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links m WHERE m.document_id=c.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)
          AND (
        """ + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ");";

    private static Original ReadStandaloneKp(SqlConnection conn,SqlTransaction tx,long contract,
        bool write,CancellationToken token=default,ContractTotals? displayedTotals=null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contract,token);
        using var cmd=new SqlCommand(StandaloneKpSql(write),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
        cmd.Parameters.Add("@archive",SqlDbType.NVarChar,512).Value="gmc_kp_archived:"+contract.ToString(CultureInfo.InvariantCulture);
        Guid epoch;
        long objectId;
        double rate;
        DependentMoney money;
        StandaloneOwner owner;
        StandaloneFormPolicy? formPolicy;
        using (var cancellation=SqlReadCancellation.Register(cmd,token))
        using (var reader=SqlReadCancellation.ExecuteReader(cmd,token))
        {
            if (!reader.Read() || reader.IsDBNull(6))
                throw new SqlWriteDependencyException("Не подтверждены самостоятельное КП или исходная ставка.");
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            epoch=reader.GetGuid(0);
            objectId=SqlInteger.ReadInt64(reader,1);
            owner=new(reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader,2),Text(3),Text(4),reader.GetString(5));
            rate=reader.GetDouble(6);
            money=ReadMoney(reader,7);
            formPolicy=RequireStandaloneForm(owner,
                reader.IsDBNull(12) ? null : SqlInteger.ReadInt64(reader,12),Text(13),Text(11),Text(10));
            if (!double.IsFinite(rate) || rate is <0 or >100 || reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Итоговая скидка недоступна для этой формы КП.");
        }
        // The editor already calculated these totals in this same Snapshot.
        // On the write path prove them independently with the shared totals reader.
        var totals=displayedTotals ?? Totals.ReadOneWithRules(conn,checked((int)contract),token,tx,32).Totals;
        if (totals is null || totals.Id!=contract || totals.Kind!="kp" ||
            totals.Form!=owner.Form || totals.DiscountPercent!=AsDecimal(rate))
            throw new SqlWriteDependencyException("Нет точного финансового снимка КП.");
        var standalone=new StandaloneBasis(owner,totals) { FormPolicy=formPolicy };
        var financialDigest=formPolicy is null ? SqlActSignatureCommand.Digest(standalone)
            : SqlActSignatureCommand.Digest(new { owner,totals,formPolicy });
        return new(epoch,contract,objectId,0,"",null,rate,[],financialDigest)
            { Money=money, Standalone=standalone };
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contract,
        CancellationToken token=default)=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            return Read(conn,tx,contract,ct);
        },token);

    // Capture the exact discount original in the caller's owned Snapshot. The
    // display and this original share one transaction/cursor, so a later write
    // can be rejected if the document changed while the dialog was open.
    internal static Original CaptureInSnapshot(SqlConnection conn,SqlTransaction tx,long contract,
        CancellationToken token=default,ContractTotals? displayedStandaloneTotals=null)=>
        displayedStandaloneTotals is null ? Read(conn,tx,contract,token)
            : ReadStandaloneKp(conn,tx,contract,write:false,token,displayedStandaloneTotals);

    internal static SqlContractDiscountCommand CreateOwnedSchema32(string nonce,Original original,decimal percent,
        Guid operation,Guid session)=>new(nonce,original,percent,operation,session);

    // Legal rates can propagate into a different act set later; that route
    // remains a structural confirmation without a local inverse. A verified
    // standalone КП has no acts and can reverse exactly its own single rate.
    internal bool CanReverseStandalone(Guid session,SqlWriteExecutionResult result,Original displayed) =>
        original.Standalone is not null && displayed.Standalone is not null &&
        SqlWriteReceipt.IsConfirmed(session,Intent,result) && MatchesReadback(displayed,result.Receipt!) &&
        result.Receipt!.Changes.Single() is { Before.Value: double } change && !change.Before.Equals(change.After);

    internal SqlContractDiscountCommand CreateStandaloneInverse(Guid session,SqlWriteExecutionResult result,
        Original displayed,Guid operation)
    {
        if (operation==Intent.OperationId || !CanReverseStandalone(session,result,displayed))
            throw new SqlWriteDependencyException("Изменились скидка или владелец КП. Отмена недоступна.");
        // Preserve the currently displayed peer prices and amounts. Only the
        // old rate comes from the own receipt; all other proof is current.
        return new(FixtureNonce,displayed,AsDecimal((double)result.Receipt!.Changes[0].Before.Value!),operation,session);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact contract discount intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){RequireIntent(intent);return scope;}
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,recordBeforeNativeProof:false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,recordBeforeNativeProof:true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool recordBeforeNativeProof)
    {
        RequireIntent(intent);
        var current=original.Standalone is not null ? ReadStandaloneKp(conn,tx,original.ContractId,write:true)
            : Read(conn,tx,original.ContractId);
        if(current with { Acts=original.Acts }!=original || !current.Acts.SequenceEqual(original.Acts) ||
            (original.Standalone is not null && (!SameNativeMoney(current.Money,original.Money) ||
                !SqlWriteValue.From(current.Rate).Equals(SqlWriteValue.From(original.Rate)))))
            throw new SqlWriteDependencyException("Скидка, суммы или состав КС изменились после подтверждения.");
        if(SqlServerActs.ApplyContractDiscount(conn,tx,current.ContractId,AsDecimal(current.Rate),percent,
            current.Acts.Count(a=>a.Inherits)) is { } error)
            throw new SqlWriteDependencyException(error);
        // Keep the journal provisional until the exact rates and native
        // money are read after the last write, including a no-op receipt.
        if(recordBeforeNativeProof)
            SqlWriteReceiptStore.Record(conn,tx,intent,new SqlWriteReceipt(intent,intent.Changes.Select(change=>
                new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired))));
        if (current.Standalone is not null)
        {
            var persisted=ReadStandaloneKp(conn,tx,current.ContractId,write:true);
            RequireStandalonePersisted(current,percent,persisted);
            var change=intent.Changes.Single();
            return new(intent,[new(change.Target,change.Expected,SqlWriteValue.From(persisted.Rate))]);
        }
        var (rate,after,money)=ReadRates(conn,tx,current.ContractId,default);
        RequirePersistedRates(current,(double)percent,rate,after,money);
        var afterById=after.ToDictionary(a=>a.Id);
        return new(intent,intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,
            SqlWriteValue.From(change.Target.Entity==SqlWriteEntity.Contract?rate:afterById[change.Target.Id].Rate))));
    }

    private static ContractTotals StandaloneDiscountTotals(ContractTotals before,decimal desired)
    {
        var payable=DiscountPolicy.Payable(before.Net,desired);
        return before with {Total=payable,Vat=Money.VatIncluded(payable,before.VatRate),
            DiscountAmount=DiscountPolicy.Amount(before.Net,desired),DiscountPercent=desired};
    }

    // Only the exact prepared standalone scalar may lend its canonical
    // payable image. This is display evidence, never a native original.
    internal ContractTotals? PreviewStandaloneTotals(ContractTotals displayed) =>
        original.Standalone is {} basis && basis.Totals==displayed &&
        original.ContractId==displayed.Id && original.Rate==(double)displayed.DiscountPercent
            ? StandaloneDiscountTotals(basis.Totals,percent) : null;

    internal static void RequireStandalonePersisted(Original current,decimal desired,Original persisted)
    {
        if (current.Standalone is not { } basis || persisted.Standalone is not { } after ||
            current.ContractId!=persisted.ContractId || current.ObjectId!=persisted.ObjectId ||
            current.Epoch!=persisted.Epoch || basis.Owner!=after.Owner || basis.FormPolicy!=after.FormPolicy ||
            persisted.AgreementId!=0 || persisted.BaseId is not null ||
            !SameNativeMoney(current.Money,persisted.Money) ||
            !SqlWriteValue.From(persisted.Rate).Equals(SqlWriteValue.From((double)desired)))
            throw new InvalidDataException("Ставка или владелец самостоятельного КП не подтверждены.");
        RequirePersistedRates(current,(double)desired,persisted.Rate,persisted.Acts,persisted.Money);
        // Supported standalone forms have VAT included, so net is the exact
        // basis before discount. Compare all remaining totals unchanged.
        if (after.Totals!=StandaloneDiscountTotals(basis.Totals,desired))
            throw new InvalidDataException("Итоги самостоятельного КП после скидки не подтверждены.");
    }

    private static bool SameNativeMoney(DependentMoney a,DependentMoney b) =>
        SqlWriteValue.From(a.Smr).Equals(SqlWriteValue.From(b.Smr)) &&
        SqlWriteValue.From(a.Transport).Equals(SqlWriteValue.From(b.Transport)) &&
        SqlWriteValue.From(a.Pnr).Equals(SqlWriteValue.From(b.Pnr));

    // A later authoritative Snapshot is not the original COMMIT receipt.
    // Compare its owner and the exact submitted rate targets, not unrelated
    // financial edits or a new agreement row version.
    internal bool MatchesReadback(Original observed,SqlWriteReceipt receipt)
    {
        if(observed.Epoch!=original.Epoch || observed.ContractId!=original.ContractId ||
            observed.ObjectId!=original.ObjectId || observed.AgreementId!=original.AgreementId ||
            observed.BaseId!=original.BaseId || observed.Standalone?.Owner!=original.Standalone?.Owner ||
            observed.Standalone?.FormPolicy!=original.Standalone?.FormPolicy ||
            (original.Standalone is not null && observed.Acts.Length!=0) ||
            receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
            receipt.RequestFingerprint!=Intent.RequestFingerprint ||
            receipt.Changes.Count!=Intent.Changes.Count) return false;
        // The observed act list is ordered by native ID. Walk it once;
        // receipt targets are in canonical entity/ID/field order.
        var index=0;
        foreach(var change in receipt.Changes)
        {
            if(change.Target.Field!="discount_percent") return false;
            if(change.Target.Entity==SqlWriteEntity.Contract)
            {
                if(change.Target.Id!=observed.ContractId ||
                    !change.After.Equals(SqlWriteValue.From(observed.Rate))) return false;
            }
            else if(change.Target.Entity==SqlWriteEntity.Act)
            {
                while(index<observed.Acts.Length && observed.Acts[index].Id<change.Target.Id) index++;
                if(index==observed.Acts.Length || observed.Acts[index].Id!=change.Target.Id ||
                    !change.After.Equals(SqlWriteValue.From(observed.Acts[index].Rate))) return false;
            }
            else return false;
        }
        return true;
    }

    internal static void RequirePersistedRates(Original current,double desired,double actual,
        IReadOnlyList<ActRate> after,DependentMoney money)
    {
        if(actual!=desired || money!=current.Money)
            throw new InvalidDataException("Ставка или зависимые суммы договора не подтверждены.");
        var expected=current.Acts.Select(a=>current.Rate!=desired && a.Inherits?a with { Rate=desired }:a);
        if(!after.SequenceEqual(expected))
            throw new InvalidDataException("Ставки или зависимые суммы КС не подтверждены.");
    }
}
