using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>Direct Totals fields; client amounts are separately admitted. Not mode switching.</summary>
public enum SqlTotalsArticle { PnrCost, TransportCost, ConsumablesCost, OtherCost, ReserveCost,
    PnrAmount, TransportAmount, SmrAmount, SmrPercent }

internal static class SqlTotalsArticlePolicy
{
    internal static readonly SqlTotalsArticle[] Articles = Enum.GetValues<SqlTotalsArticle>();

    internal static string Column(SqlTotalsArticle article) => article switch
    {
        SqlTotalsArticle.PnrCost => "pnr_cost",
        SqlTotalsArticle.TransportCost => "transport_cost",
        SqlTotalsArticle.ConsumablesCost => "consumables_cost",
        SqlTotalsArticle.OtherCost => "other_cost",
        SqlTotalsArticle.ReserveCost => "reserve_cost",
        SqlTotalsArticle.PnrAmount => "pnr_amount",
        SqlTotalsArticle.TransportAmount => "transport_amount",
        SqlTotalsArticle.SmrAmount => "smr_amount",
        SqlTotalsArticle.SmrPercent => "smr_percent",
        _ => throw new ArgumentOutOfRangeException(nameof(article))
    };

    internal static bool IsClient(SqlTotalsArticle article)
    {
        _ = Column(article);
        return article is SqlTotalsArticle.PnrAmount or SqlTotalsArticle.TransportAmount or SqlTotalsArticle.SmrAmount or SqlTotalsArticle.SmrPercent;
    }

    // Direct expenses, client amounts and the actual КП footer percentage
    // have native targets separate from root numeric edits. The mode still
    // determines whether fixed or percentage СМР can be changed.
    internal static bool IsMixedRootArticle(SqlTotalsArticle article) =>
        article is SqlTotalsArticle.PnrAmount or SqlTotalsArticle.TransportAmount or SqlTotalsArticle.SmrAmount or SqlTotalsArticle.SmrPercent || ExpenseLine(article) is not null;
    internal static bool AllowsMixedRootMode(SqlTotalsArticle article,object? mode) =>
        IsMixedRootArticle(article) && (RequiredMode(article) is {} required ? mode is string text && text==required :
            mode is ("sum" or "percent" or "pos" or "systems"));
    internal static bool TryFindMixedRootArticle(string field,out SqlTotalsArticle article) =>
        TryFind(field,out article) && IsMixedRootArticle(article);

    // Bound by the actual supported native operands, not an arbitrary number
    // of writes: 1/2 literal estimate roots (the bounded passive row reader),
    // five expense fields + three direct ruble client fields. A percentage
    // remains its existing separate pair case, not a ninth long-series field.
    internal const int MaxMixedArticles = 8;
    internal const int MaxMixedSeries = MaxMixedArticles + 2;
    internal static bool FitsMixedRootSeries(int roots,int articles) =>
        roots is (1 or 2) && articles is >=1 and <=MaxMixedArticles;

    // Clearing an expense is a real SQL NULL write, distinct from zero.
    // Client amounts retain their normal decimal-zero normalization.
    internal static bool IsMixedRootPostimage(SqlTotalsArticle article,SqlWriteValue native) =>
        IsMixedRootArticle(article) &&
        (native.Value is double amount ? double.IsFinite(amount) && amount>=0 &&
            (article!=SqlTotalsArticle.SmrPercent || amount<=(double)NumberText.MaxNumber) :
         native.Value is null && ExpenseLine(article) is not null);

    internal static string? ExpenseLine(SqlTotalsArticle article) => article switch
    {
        SqlTotalsArticle.PnrCost => "pnr", SqlTotalsArticle.TransportCost => "trans",
        SqlTotalsArticle.ConsumablesCost => "consumables", SqlTotalsArticle.OtherCost => "other",
        SqlTotalsArticle.ReserveCost => "reserve", _ => null
    };

    // The sum-mode SMR is a direct sale like PNR/transport; its native
    // mode and full header are checked by the owner of the input.
    internal static bool IsOwnReadbackArticle(SqlTotalsArticle a, int receiptCount = 1) => a is
        SqlTotalsArticle.PnrCost or SqlTotalsArticle.TransportCost or SqlTotalsArticle.ConsumablesCost or
        SqlTotalsArticle.OtherCost or SqlTotalsArticle.ReserveCost or SqlTotalsArticle.TransportAmount or SqlTotalsArticle.PnrAmount or
        SqlTotalsArticle.SmrAmount ||
        a == SqlTotalsArticle.SmrPercent && receiptCount == 1;

    // A ruble edit of PNR/transport/internal expenses is independent of percentage
    // SMR; the SMR row itself still needs its specific writer mode below.
    internal static bool DirectFifoMode(object? mode) => mode is "sum" or "percent";

    // Keep the published PNR expectation name: it is part of the journal fingerprint.
    internal static string? RepeatLink(SqlTotalsArticle article) => article switch
    {
        SqlTotalsArticle.PnrAmount => "pnr_fifo_previous",
        SqlTotalsArticle.TransportAmount => "transport_fifo_previous",
        SqlTotalsArticle.SmrAmount => "smr_fifo_previous",
        SqlTotalsArticle.SmrPercent => "smr_percent_fifo_previous",
        SqlTotalsArticle.PnrCost or SqlTotalsArticle.TransportCost or SqlTotalsArticle.ConsumablesCost or
            SqlTotalsArticle.OtherCost or SqlTotalsArticle.ReserveCost => Column(article) + "_fifo_previous",
        _ => null
    };

    internal static string? RequiredMode(SqlTotalsArticle article) => article switch
    {
        SqlTotalsArticle.SmrAmount => "sum", SqlTotalsArticle.SmrPercent => "percent", _ => null
    };

    internal static bool TryFind(string field, out SqlTotalsArticle article)
    {
        foreach (var candidate in Articles)
            if (Column(candidate) == field) { article = candidate; return true; }
        article = default;
        return false;
    }

    // Shared legacy and scoped input semantics; preserve the distinction
    // between NULL and zero except for the historically normalized percent.
    internal static string? Validate(SqlTotalsArticle article, ref decimal? amount)
    {
        _ = Column(article);
        if (amount < 0m) return "Отрицательные расходы или суммы недопустимы.";
        if (article == SqlTotalsArticle.SmrPercent)
        {
            amount ??= 0m;
            if (amount > NumberText.MaxNumber) return "Слишком большой процент СМР.";
        }
        return null;
    }

    internal static SqlWriteValue Prepare(SqlTotalsArticle article, decimal? amount)
    {
        var problem = Validate(article, ref amount);
        if (problem is not null) throw new ArgumentOutOfRangeException(nameof(amount), problem);
        return Prepare(amount);
    }

    internal static SqlWriteValue Prepare(decimal? amount)
    {
        // Legacy Totals validation rejects negative amounts, but permits NULL
        // and zero distinctly. Do not silently round or impose a new maximum.
        if (amount < 0m) throw new ArgumentOutOfRangeException(nameof(amount));
        return SqlWriteValue.From(amount is null ? null : (object)(double)amount.Value);
    }
}

/// <summary>Exact nine small SQL-native values and editability, captured with document identity.
/// Not a document total or the transport calculator (which also owns its note).</summary>
public sealed partial class SqlTotalsArticleOriginal
{
    public long ContractId { get; }
    public long ObjectId { get; }
    public Guid ProtocolEpoch { get; }
    internal SqlWriteValue Form { get; }
    private readonly SqlWriteValue[] values;
    internal SqlWriteValue Locked { get; }
    internal SqlWriteValue SmrMode { get; }
    // Null reference means not captured; a SqlWriteValue can represent SQL NULL.
    internal SqlWriteValue? TransportNote { get; }
    internal bool Schema32Fixture { get; }
    // Explicit direct-article admission only. Do not widen the KP-only
    // identity used by the SMR mode, transfer, numeric feed or structural paths.
    internal SqlSectionIdentity? LegalOwner { get; }
    internal bool LegalHasActs { get; }
    internal bool StageGroup { get; }
    internal bool ExtendedOwner => StageGroup || LegalOwner?.Kind == "kp";
    internal bool StageGroupAllocated { get; }
    internal bool StageHasTarget { get; }

    private SqlTotalsArticleOriginal(long contractId, long objectId, Guid epoch, SqlWriteValue form, SqlWriteValue[] values, SqlWriteValue locked, SqlWriteValue smrMode,
        bool schema32Fixture = false, SqlWriteValue? transportNote = null,
        SqlSectionIdentity? legalOwner = null, bool legalHasActs = false, bool stageGroup = false,
        bool stageGroupAllocated = false, bool stageHasTarget = false)
    {
        ContractId = contractId; ObjectId = objectId; ProtocolEpoch = epoch; Form = form;
        this.values = values; Locked = locked; SmrMode = smrMode; Schema32Fixture = schema32Fixture;
        TransportNote = transportNote; LegalOwner = legalOwner; LegalHasActs = legalHasActs; StageGroup = stageGroup;
        StageGroupAllocated = stageGroupAllocated; StageHasTarget = stageHasTarget;
    }

    // A transfer may also have captured the bounded transport note. The
    // ordinary mode reader has not requested that separate article role;
    // retain every native owner/value bit and keep its original note shape.
    internal SqlTotalsArticleOriginal WithoutTransportNoteForMode() => TransportNote is null ? this :
        new(ContractId,ObjectId,ProtocolEpoch,Form,values,Locked,SmrMode,Schema32Fixture,
            legalOwner:LegalOwner,legalHasActs:LegalHasActs,stageGroup:StageGroup,
            stageGroupAllocated:StageGroupAllocated,stageHasTarget:StageHasTarget);

    // SmrOwnerSql's OwnedIdentityFrom already proves active object/contract,
    // non-archived KP, no agreement mapping or base-child of KP. Its explicit
    // StageGroup bit proves absence of both incoming and outgoing stages.
    // Only the fresh mode reader may publish this narrower exact ordinary
    // article projection; the full identity stays with the mode operation.
    internal SqlTotalsArticleOriginal? DirectOrdinarySumFromMode(SqlServerSmrMode.ModeEvidence evidence) =>
        Schema32Fixture && ContractId>0 && ObjectId>0 && ProtocolEpoch!=Guid.Empty &&
        Form.Value is string form && form is ("" or "kp") && Locked.Value is false && SmrMode.Value is "sum" &&
        LegalOwner is { Schema32Fixture:true,Kind:"kp",CompanyId:null,AgreementId:null,BaseContractId:null,
            StageOf:null,AnnexNumber:"",AgreementVersion:null,BaseNumber:null,ParentKind:null,ParentBaseId:null,Locked:false } owner &&
        owner.ContractId==ContractId && owner.ObjectId==ObjectId && owner.ProtocolEpoch==ProtocolEpoch && owner.Form==form &&
        !LegalHasActs && !StageGroup && !StageGroupAllocated && !StageHasTarget && TransportNote is null &&
        evidence.ObjectId==ObjectId && evidence.RawMode.Equals(SmrMode) && evidence.RawStored.Equals(Value(SqlTotalsArticle.SmrAmount)) &&
        evidence.Snapshot is { CurrentMode:"sum",Locked:false,IsStageChild:false,StageMoney:false,
            HasActsOrPostedQuantities:false,HasLinkedSupplementaryAgreements:false } && evidence.NativeRootProof is not null
        ? new(ContractId,ObjectId,ProtocolEpoch,Form,values,Locked,SmrMode,Schema32Fixture) : null;

    public SqlWriteValue Value(SqlTotalsArticle article)
    {
        _ = SqlTotalsArticlePolicy.Column(article);
        return values[(int)article];
    }

    internal SqlWriteTarget Target(SqlTotalsArticle article) =>
        new(SqlWriteEntity.Contract, ContractId, SqlTotalsArticlePolicy.Column(article));

    internal SqlWriteTarget SmrModeTarget => new(SqlWriteEntity.Contract, ContractId, "smr_mode");
    internal SqlWriteTarget TransportNoteTarget => new(SqlWriteEntity.Contract, ContractId, "transport_note");
    internal SqlWriteTarget TransportSupplierBasisTarget => new(SqlWriteEntity.Contract, ContractId, "transport_supplier_basis");

    // КП footer, not the ruble SMR row in Итоги. Reprice the captured header only;
    // a projection is never a replacement for the immutable SQL writer preimage.
    internal EstimateDocument? ProjectPercentHeader(EstimateDocument parent, IEnumerable<SqlWriteChange> inputs,
        SqlTotalsArticleOriginal? terminal = null)
    {
        if (!Schema32Fixture || LegalOwner is not null || StageGroup || Locked.Value is not false ||
            SmrMode.Value is not "percent" || parent is not { SmrMode:"percent", Locked:false, MoneyFromStages:false, RoundRows:not null } ||
            parent.ContractId != ContractId || parent.Totals is not { Kind:"kp" } client || client.Id != ContractId ||
            !Form.MatchesNative(parent.Form) || client.Form != parent.Form || client.VatRate != parent.VatRate ||
            parent.Statistics != EstimateReader.Statistics(client)) return null;
        static decimal Number(SqlWriteValue v) => v.Value switch { null => 0m, double d when double.IsFinite(d) => Money.FromDouble(d),
            _ => throw new OverflowException() };
        try
        {
            var next = (SqlWriteValue[])values.Clone();
            decimal V(SqlTotalsArticle a) => Number(next[(int)a]);
            ContractTotals Reprice() => Totals.WithClientArticles(client with
                { Smr = Totals.PercentSmr(client.Materials,V(SqlTotalsArticle.SmrPercent)) },parent.VatTop,
                V(SqlTotalsArticle.TransportAmount),V(SqlTotalsArticle.PnrAmount));
            if (parent.SmrPercent != V(SqlTotalsArticle.SmrPercent) || client != Reprice()) return null;
            foreach (var c in inputs)
            {
                if (!SqlTotalsArticlePolicy.TryFind(c.Target.Field,out var a) ||
                    a is not (SqlTotalsArticle.SmrPercent or SqlTotalsArticle.TransportAmount or SqlTotalsArticle.PnrAmount) ||
                    c.Target != Target(a) || !next[(int)a].Equals(c.Expected)) return null;
                next[(int)a] = c.Desired;
            }
            if (terminal is not null && (!SameIdentity(terminal) || !Locked.Equals(terminal.Locked) ||
                !SmrMode.Equals(terminal.SmrMode) || !next.SequenceEqual(terminal.values))) return null;
            var result = Reprice();
            return parent with { SmrPercent=V(SqlTotalsArticle.SmrPercent), Totals=result, Statistics=EstimateReader.Statistics(result) };
        }
        catch (OverflowException) { return null; }
    }

    internal bool SameTransportEvidence(SqlTotalsArticleOriginal other) =>
        SameIdentity(other) && Locked.Equals(other.Locked) && LegalHasActs == other.LegalHasActs && TransportNote is not null &&
        TransportNote.Equals(other.TransportNote) &&
        Value(SqlTotalsArticle.TransportCost).Equals(other.Value(SqlTotalsArticle.TransportCost)) &&
        Value(SqlTotalsArticle.TransportAmount).Equals(other.Value(SqlTotalsArticle.TransportAmount));

    internal bool SameIdentity(SqlTotalsArticleOriginal other) =>
        ContractId == other.ContractId && ObjectId == other.ObjectId &&
        ProtocolEpoch == other.ProtocolEpoch && Schema32Fixture == other.Schema32Fixture &&
        Form.Equals(other.Form) && StageGroup == other.StageGroup && Equals(LegalOwner, other.LegalOwner);

    // Two separately published header owners may share a mixed financial snapshot
    // only when all nine raw native values and the actual mode agree.
    internal bool SameMixedHeader(SqlTotalsArticleOriginal other) =>
        SameIdentity(other) && LegalOwner is null && !StageGroup && Locked.Equals(other.Locked) &&
        SmrMode.Equals(other.SmrMode) && values.SequenceEqual(other.values);

    internal bool SameStageEditability(SqlTotalsArticleOriginal other) =>
        StageGroupAllocated == other.StageGroupAllocated && StageHasTarget == other.StageHasTarget;

    internal IEnumerable<SqlWriteExpectation> Dependencies(IEnumerable<SqlTotalsArticle> selected)
    {
        if (LegalOwner is { } legal)
        {
            foreach (var dependency in legal.Dependencies()) yield return dependency;
            if (StageGroup) yield return new(new(SqlWriteEntity.Contract, ContractId, "direct_articles_stage_group"), SqlWriteValue.From(true));
            if (selected.Any(SqlTotalsArticlePolicy.IsClient))
            {
                yield return new(new(SqlWriteEntity.Contract, ContractId, "locked"), Locked);
                yield return new(new(SqlWriteEntity.Contract, ContractId, "direct_articles_has_acts"), SqlWriteValue.From(LegalHasActs));
                if (StageGroup)
                {
                    yield return new(new(SqlWriteEntity.Contract, legal.StageOf ?? ContractId, "stage_money_allocated"), SqlWriteValue.From(StageGroupAllocated));
                    yield return new(new(SqlWriteEntity.Contract, ContractId, "stage_target_present"), SqlWriteValue.From(StageHasTarget));
                }
            }
            if (selected.Any(a => SqlTotalsArticlePolicy.RequiredMode(a) is not null))
                yield return new(SmrModeTarget, SmrMode);
            yield break;
        }
        yield return new(new(SqlWriteEntity.Contract, ContractId, "object_id"), SqlWriteValue.From(ObjectId));
        yield return new(new(SqlWriteEntity.Contract, ContractId, "kind"), SqlWriteValue.From("kp"));
        yield return new(new(SqlWriteEntity.Contract, ContractId, "form"), Form);
        yield return new(new(SqlWriteEntity.Contract, ContractId, "company_id"), SqlWriteValue.From(null));
        if (Schema32Fixture)
        {
            yield return new(new(SqlWriteEntity.Contract, ContractId, "agreement_id"), SqlWriteValue.From(null));
            yield return new(new(SqlWriteEntity.Contract, ContractId, "annex_number"), SqlWriteValue.From(""));
            yield return new(new(SqlWriteEntity.Contract, ContractId, "agreement_mapping_present"), SqlWriteValue.From(false));
        }
        yield return new(new(SqlWriteEntity.Contract, ContractId, "stage_of"), SqlWriteValue.From(null));
        yield return new(new(SqlWriteEntity.Contract, ContractId, "base_contract_id"), SqlWriteValue.From(null));
        yield return new(new(SqlWriteEntity.Contract, ContractId, "stage_rest"), SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Contract, ContractId, "kp_archived"), SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Object, ObjectId, "archived"), SqlWriteValue.From(false));
        if (selected.Any(SqlTotalsArticlePolicy.IsClient))
            yield return new(new(SqlWriteEntity.Contract, ContractId, "locked"), Locked);
        if (selected.Any(a => SqlTotalsArticlePolicy.RequiredMode(a) is not null))
            yield return new(SmrModeTarget, SmrMode);
    }

    // This is a separate capability: never admit these fields through
    // the scalar adapter when the parent aggregate must be updated.
    internal bool CanUseStageMoneyArticle(SqlTotalsArticle article) =>
        StageGroup && StageGroupAllocated && !StageHasTarget &&
        LegalOwner is { StageOf: not null, ParentKind: "kp" or "main" or "dop" } &&
        Locked.Equals(SqlWriteValue.From(false)) &&
        SmrMode.Value is ("sum" or "pos" or "percent" or "systems") &&
        (article == SqlTotalsArticle.TransportAmount ||
            article == SqlTotalsArticle.SmrAmount && SmrMode.Value is "sum" ||
            article == SqlTotalsArticle.SmrPercent && SmrMode.Value is "percent");

    internal void RequireEditable(IEnumerable<SqlTotalsArticle> selected)
    {
        foreach (var article in selected)
        {
            // Before the first target all child PNR/transport/SMR amounts
            // are proportional. Afterwards PNR is independent (not part of
            // SyncParentMoney); the other client fields still need the group.
            if (StageGroup && SqlTotalsArticlePolicy.IsClient(article) &&
                (article != SqlTotalsArticle.PnrAmount || !StageGroupAllocated || StageHasTarget))
                throw new SqlWriteDependencyException("Деньги этапов изменяются через общий расчёт этапов.");
            if (SqlTotalsArticlePolicy.IsClient(article) && !Locked.Equals(SqlWriteValue.From(false)))
                throw new SqlWriteDependencyException("Signed contract cannot change customer amounts.");
            if (SqlTotalsArticlePolicy.RequiredMode(article) is string mode &&
                !string.Equals(SmrMode.Value as string ?? "sum", mode, StringComparison.Ordinal))
                throw new SqlWriteDependencyException("Current SMR mode does not permit this direct amount.");
        }
    }

    internal IEnumerable<SqlWriteScopeRequest> IdentityScopes(bool exclusiveContract = false)
    {
        var contractMode = exclusiveContract ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared;
        if (LegalOwner is { } legal)
        {
            var requests = legal.IdentityScopes(exclusiveContract).Append(
                new(new(SqlWriteEntity.Contract, ContractId, SqlWriteScopeRole.Identity), contractMode));
            if (legal.AgreementId is long agreement)
                requests = requests.Append(new(new(SqlWriteEntity.Agreement, agreement, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Shared));
            return requests;
        }
        return [
        new(new(SqlWriteEntity.Object, ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, ContractId, SqlWriteScopeRole.State), contractMode),
        new(new(SqlWriteEntity.Contract, ContractId, SqlWriteScopeRole.Structure), contractMode),
        new(new(SqlWriteEntity.Contract, ContractId, SqlWriteScopeRole.Membership), contractMode)];
    }

    public static SqlTotalsArticleOriginal Capture(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        return Read(conn, tx, contractId, token);
    }

    public static Task<SqlTotalsArticleOriginal> CaptureAsync(string connectionString, long contractId,
        CancellationToken token = default) =>
        SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => Capture(conn, tx, contractId, ct), token);

    // Shared SQL identity/eligibility projection. The SMR evidence batch uses
    // this same statement rather than a second provider call or a weaker guard.
    internal const string OriginalSql = """
            SELECT pm.epoch,c.object_id,c.form,c.pnr_cost,c.transport_cost,c.consumables_cost,c.other_cost,c.reserve_cost,
                   c.pnr_amount,c.transport_amount,c.smr_amount,c.smr_percent,c.locked,c.smr_mode
            FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id CROSS JOIN dbo.gmc_write_protocol pm
            WHERE c.id=@id AND pm.id=1 AND pm.protocol_version=2
              AND EXISTS(SELECT 1 FROM dbo.meta sv WHERE sv.[key]=N'schema_version' AND sv.[value]=N'28')
              AND c.kind=N'kp' AND c.form IN (N'',N'kp') AND c.company_id IS NULL
              AND c.stage_of IS NULL AND c.base_contract_id IS NULL AND ISNULL(c.stage_rest,0)=0
              AND o.archived=0
              AND NOT EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id);
            """;

    internal static void RequireReadTransaction(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Snapshot))
            throw new InvalidOperationException("Active original-read transaction required.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        token.ThrowIfCancellationRequested();
    }

    internal static Task<SqlTotalsArticleOriginal> CaptureOwnedSchema32Async(string cs, string nonce, long contractId,
        CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
            (conn, tx, ct) => Read(conn, tx, contractId, ct, schema32Fixture: true), token);

    private static readonly string LegalOriginalSql = $"""
        SELECT pm.epoch,c.object_id,c.form,c.pnr_cost,c.transport_cost,c.consumables_cost,c.other_cost,c.reserve_cost,
               c.pnr_amount,c.transport_amount,c.smr_amount,c.smr_percent,c.locked,c.smr_mode,
               c.kind,c.company_id,c.agreement_id,c.base_contract_id,c.annex_number,
               {SqlSectionOrderOriginal.AgreementVersionHexSql},c.number,b.number,
               CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id) THEN 1 ELSE 0 END)
        FROM dbo.contracts c
        """ + " " + SqlActChargeOriginal.DocumentJoins + """
         WHERE c.id=@id AND c.kind IN(N'main',N'dop') AND c.annex_number IS NOT NULL
        """ + " " + SqlActChargeOriginal.DocumentOwnerEligibility.Replace("@unstaged", "0", StringComparison.Ordinal) +
        // An annex's articles do not depend on allocation of its base
        // document. Its own stages still require the group-specific route.
        " AND NOT EXISTS(SELECT 1 FROM dbo.contracts s WHERE s.stage_of=c.id)" +
        " AND (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ");";

    // Explicit linked/special KP and stage-group ownership. Share the
    // document checks, not the heavy position graph or aggregate calculation.
    private static readonly string ExtendedOwnerOriginalSql = $"""
        SELECT pm.epoch,c.object_id,c.form,c.pnr_cost,c.transport_cost,c.consumables_cost,c.other_cost,c.reserve_cost,
               c.pnr_amount,c.transport_amount,c.smr_amount,c.smr_percent,c.locked,c.smr_mode,
               c.kind,c.company_id,c.agreement_id,c.base_contract_id,c.annex_number,
               {SqlSectionOrderOriginal.AgreementVersionHexSql},c.number,b.number,
               CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id) THEN 1 ELSE 0 END),
               c.stage_of,CASE WHEN c.stage_of IS NOT NULL THEN r.kind END,
               CASE WHEN c.stage_of IS NOT NULL THEN r.base_contract_id END,
               CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts s WHERE s.stage_of=r.id
                   AND s.stage_sum IS NOT NULL AND s.stage_rest=0) THEN 1 ELSE 0 END),
               CONVERT(bit,CASE WHEN c.stage_sum IS NOT NULL THEN 1 ELSE 0 END),
               CONVERT(bit,CASE WHEN c.stage_of IS NOT NULL OR EXISTS(
                   SELECT 1 FROM dbo.contracts s WHERE s.stage_of=c.id) THEN 1 ELSE 0 END)
        """ + " " + SqlSectionOrderOriginal.OwnedIdentityFrom + """
          AND (c.kind=N'kp' OR c.stage_of IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.contracts s WHERE s.stage_of=c.id))
          AND (
        """ + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ");";

    // SMR transfer has the legacy article owner, including a legal document
    // without stages. It does not acquire general structural editing rights.
    internal static string SmrOwnerSql(bool includeTransportNote) =>
        ReadSql(true, includeTransportNote, stageGroup: true).Replace(
            "AND (c.kind=N'kp' OR c.stage_of IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.contracts s WHERE s.stage_of=c.id))",
            "AND c.kind IN(N'kp',N'main',N'dop')", StringComparison.Ordinal);

    // Legal articles are an explicit opt-in; callers sharing the original KP
    // projection keep the old eligibility and column shape.
    internal static SqlTotalsArticleOriginal ReadDirectOwned(SqlConnection conn, SqlTransaction tx, long contractId,
        string displayedKind, CancellationToken token = default, bool includeTransportNote = false,
        bool stageGroupHint = false, bool smrOwnerHint = false)
    {
        // Canonical owner metadata can identify a stage group without first
        // issuing a known-ineligible independent-document query.
        if (displayedKind is not ("kp" or "main" or "dop"))
            throw new SqlWriteDependencyException("Document kind is outside direct article scope.");
        SqlTotalsArticleOriginal original;
        if (smrOwnerHint)
        {
            original = Read(conn, tx, contractId, token, schema32Fixture: true,
                includeTransportNote: includeTransportNote, smrOwner: true);
            if (original.LegalOwner?.Kind != displayedKind)
                throw new SqlWriteDependencyException("Displayed SMR document kind changed.");
            return original;
        }
        try
        {
            original = Read(conn, tx, contractId, token, schema32Fixture: true,
                includeTransportNote: includeTransportNote, legalDocument: !stageGroupHint && displayedKind is ("main" or "dop"),
                stageGroup: stageGroupHint);
        }
        catch (SqlWriteDependencyException) when (!stageGroupHint)
        {
            // Only an explicitly verified linked/special KP or stage group
            // can acquire this separate capability.
            original = Read(conn, tx, contractId, token, schema32Fixture: true,
                includeTransportNote: includeTransportNote, stageGroup: true);
        }
        if ((original.LegalOwner?.Kind ?? "kp") != displayedKind)
            throw new SqlWriteDependencyException("Displayed document kind changed.");
        return original;
    }

    internal static string ReadSql(bool schema32Fixture, bool includeTransportNote, bool legalDocument = false,
        bool stageGroup = false)
    {
        if ((legalDocument || stageGroup) && !schema32Fixture || legalDocument && stageGroup)
            throw new InvalidOperationException("Explicit article ownership requires owned schema 32.");
        var sql = stageGroup ? ExtendedOwnerOriginalSql : legalDocument ? LegalOriginalSql :
            schema32Fixture ? SqlPlainPositionRead.WithSchema32Eligibility(OriginalSql) : OriginalSql;
        return includeTransportNote
            ? sql.Replace("c.locked,c.smr_mode", "c.locked,c.smr_mode,c.transport_note", StringComparison.Ordinal)
            : sql;
    }

    internal static SqlTotalsArticleOriginal Read(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default, bool schema32Fixture = false, bool includeTransportNote = false,
        bool legalDocument = false, bool stageGroup = false, bool requireStageTransportKind = false,
        bool smrOwner = false)
    {
        RequireReadTransaction(conn, tx, contractId, token);
        if (smrOwner && !schema32Fixture) throw new InvalidOperationException("Owned SMR identity required.");
        if (smrOwner) stageGroup = true;
        var sql = smrOwner ? SmrOwnerSql(includeTransportNote) : ReadSql(schema32Fixture, includeTransportNote, legalDocument, stageGroup);
        // The compound stage writer enters under the stage kind. Its
        // calculator part must not silently bypass a disabled article kind.
        // Reuse the same provider command while the protocol fence is held.
        if (requireStageTransportKind)
        {
            if (!schema32Fixture || !stageGroup || !includeTransportNote)
                throw new InvalidOperationException("Exact owned stage transport admission required.");
            sql = "IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=N'" +
                SqlTotalsArticleCommand.FixtureKind + "' AND protocol_version=2 AND enabled=1) " +
                "THROW 51006,'Constituent write adapter is not admitted',1; " + sql;
        }
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        var result = ReadCurrentResult(reader, contractId, token, schema32Fixture, includeTransportNote, legalDocument, stageGroup);
        if (reader.NextResult()) throw new InvalidDataException("Unexpected totals article result.");
        token.ThrowIfCancellationRequested();
        return result;
    }

    // Consume exactly one identity row. The caller owns the next result set.
    internal static SqlTotalsArticleOriginal ReadCurrentResult(SqlDataReader reader, long contractId,
        CancellationToken token, bool schema32Fixture = false, bool includeTransportNote = false,
        bool legalDocument = false, bool stageGroup = false)
    {
        token.ThrowIfCancellationRequested();
        if (!reader.Read()) throw new SqlWriteDependencyException("Totals document is missing, protected or outside narrow KP scope.");
        token.ThrowIfCancellationRequested();
        var values = new SqlWriteValue[SqlTotalsArticlePolicy.Articles.Length];
        for (var i = 0; i < values.Length; i++)
            values[i] = SqlWriteValue.From(reader.IsDBNull(i + 3) ? null : reader.GetDouble(i + 3));
        SqlWriteValue? transportNote = null;
        if (includeTransportNote)
        {
            if (!reader.IsDBNull(14) && reader.GetChars(14, 0, null, 0, 0) > SqlWriteBinaryCodec.MaxTextLength)
                throw new SqlWriteDependencyException("Transport note exceeds the bounded text budget.");
            transportNote = SqlWriteValue.From(reader.IsDBNull(14) ? null : reader.GetString(14));
        }
        SqlSectionIdentity? legalOwner = null;
        var legalHasActs = false;
        var stageGroupAllocated = false;
        var stageHasTarget = false;
        var actualStageGroup = false;
        if (legalDocument || stageGroup)
        {
            var first = includeTransportNote ? 15 : 14;
            long? Id(int ordinal) => reader.IsDBNull(ordinal) ? null : SqlInteger.ReadInt64(reader, ordinal);
            string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
            // Lock is a separate native scalar: signed internal costs retain
            // their historical exception, without granting customer edits.
            legalOwner = new(contractId, SqlInteger.ReadInt64(reader, 1), reader.GetGuid(0), reader.GetString(2),
                reader.GetString(first), Id(first + 1), Id(first + 2), Id(first + 3), reader.GetString(first + 4),
                Text(first + 5), Text(first + 6), Text(first + 7), false, true,
                stageGroup ? Id(first + 9) : null, stageGroup ? Text(first + 10) : null,
                stageGroup ? Id(first + 11) : null);
            legalHasActs = SqlFlag.Read(reader, first + 8);
            if (stageGroup)
            {
                stageGroupAllocated = SqlFlag.Read(reader, first + 12);
                stageHasTarget = SqlFlag.Read(reader, first + 13);
                actualStageGroup = SqlFlag.Read(reader, first + 14);
            }
        }
        var result = new SqlTotalsArticleOriginal(contractId, SqlInteger.ReadInt64(reader, 1),
            reader.GetGuid(0), SqlWriteValue.From(reader.GetString(2)), values,
            SqlWriteValue.From(SqlFlag.Read(reader, 12)), SqlWriteValue.From(reader.IsDBNull(13) ? null : reader.GetString(13)),
            schema32Fixture, transportNote, legalOwner, legalHasActs, actualStageGroup, stageGroupAllocated, stageHasTarget);
        if (reader.Read()) throw new InvalidDataException("Ambiguous totals article original.");
        token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Merge only fields named by a ready readback for the same view.
    /// Owner must still check its live publication gate and commit the cursor
    /// only after publishing. Unrequested/pending values remain untouched.</summary>
    public SqlTotalsArticleOriginal MergeObserved(SqlNoteFeedRefreshResult refresh)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        if (refresh.State != SqlNoteFeedRefreshState.Ready || !refresh.Ticket.View.IsTotalsArticles ||
            refresh.Ticket.View.ContractId != ContractId || refresh.Ticket.Cursor.ProtocolEpoch != ProtocolEpoch ||
            (refresh.ArticleFields & ~refresh.Ticket.View.Fields) != 0)
            throw new InvalidOperationException("Exact ready article readback required.");
        if (refresh.ArticleFields == 0)
        {
            if (refresh.ArticleOriginal is not null) throw new InvalidOperationException("Unexpected article original.");
            return this;
        }
        var observed = refresh.ArticleOriginal;
        if (observed is null || !SameIdentity(observed) ||
            (refresh.Ticket.View.Fields & SqlPositionFeedFields.ClientTotalsArticles) != 0 &&
            (!Locked.Equals(observed.Locked) || !SmrMode.Equals(observed.SmrMode)))
            throw new SqlWriteDependencyException("Displayed article identity or client editability changed.");
        var next = (SqlWriteValue[])values.Clone();
        foreach (var article in SqlTotalsArticlePolicy.Articles)
            if ((refresh.ArticleFields & SqlTotalsArticleFeed.GroupFor(article)) != 0)
                next[(int)article] = observed.Value(article);
        return new(ContractId, ObjectId, ProtocolEpoch, Form, next, Locked, SmrMode, Schema32Fixture,
            legalOwner: LegalOwner, legalHasActs: LegalHasActs, stageGroup: StageGroup,
            stageGroupAllocated: StageGroupAllocated, stageHasTarget: StageHasTarget);
    }

    // Extra forward-only witnesses for the ordinary unsigned scalar view. The
    // normal single-article writer/Undo retains its own domain dependencies.
    internal IEnumerable<SqlWriteExpectation> RepeatOnlyDependencies(SqlTotalsArticle a, bool guardPnrMode)
    {
        if (!SqlTotalsArticlePolicy.IsClient(a)) yield return new(new(SqlWriteEntity.Contract,ContractId,"locked"),Locked);
        if ((a != SqlTotalsArticle.PnrAmount || guardPnrMode) && SqlTotalsArticlePolicy.RequiredMode(a) is null)
            yield return new(SmrModeTarget,SmrMode);
    }

    // A proposed FIFO predecessor is not a receipt. This conditional baseline
    // is usable only by the dependent adapter after its direct ACK and journal check.
    internal SqlTotalsArticleOriginal AfterPendingArticle(SqlTotalsArticle a, SqlWriteChange first)
    {
        if (SqlTotalsArticlePolicy.RepeatLink(a) is null || first.Target != Target(a) || !first.Expected.Equals(Value(a)) || first.Expected.Equals(first.Desired))
            throw new SqlWriteDependencyException("Изменилось исходное значение статьи.");
        var next = (SqlWriteValue[])values.Clone();
        next[(int)a] = first.Desired;
        return WithValues(next,TransportNote);
    }

    private SqlTotalsArticleOriginal WithValues(SqlWriteValue[] next, SqlWriteValue? note) =>
        new(ContractId, ObjectId, ProtocolEpoch, Form, next, Locked, SmrMode, Schema32Fixture, note, LegalOwner, LegalHasActs, StageGroup,
            StageGroupAllocated, StageHasTarget);

    internal SqlTotalsArticleOriginal Advance(SqlWriteReceipt receipt)=>AdvanceValues(receipt.Changes);

    internal SqlTotalsArticleOriginal ProjectExpected(SqlWriteIntent intent)=>
        AdvanceValues(intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)).ToArray());

    private SqlTotalsArticleOriginal AdvanceValues(IReadOnlyCollection<SqlWriteAppliedChange> changes)
    {
        var next = (SqlWriteValue[])values.Clone();
        foreach (var article in SqlTotalsArticlePolicy.Articles)
        {
            var target = Target(article);
            var change = changes.SingleOrDefault(c => c.Target == target);
            if (change is null) continue;
            if (!Value(article).Equals(change.Before)) throw new InvalidOperationException("Article receipt lost its original.");
            next[(int)article] = change.After;
        }
        var note = TransportNote;
        var noteChange = changes.SingleOrDefault(change => change.Target == TransportNoteTarget);
        if (noteChange is not null)
        {
            if (note is null || !note.Equals(noteChange.Before))
                throw new InvalidOperationException("Transport note receipt lost its original.");
            note = noteChange.After;
        }
        return WithValues(next,note);
    }
}

/// <summary>Single or explicit atomic direct article edit, with one guarded
/// update and exact receipt. A change to another article or position is not
/// an expected-value dependency. Existing legacy writers are not switched.</summary>
public sealed partial class SqlTotalsArticleCommand : ISqlWriteAdapter
{
    public const string CommandKind = "totals_internal_articles";
    public const string HistoryKind = "totals_internal_articles_history";
    public const string ClientKind = "totals_client_articles";
    public const string ClientHistoryKind = "totals_client_articles_history";
    internal const string FixtureKind = "fixture32_totals_articles";
    internal string? FixtureNonce { get; }
    private readonly SqlTotalsArticleOriginal original;
    private readonly SqlWriteScopePlan scope;
    private readonly bool stageTransportPart;
    public SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;

    internal sealed record FifoInput(SqlTotalsArticleCommand Command, Task<ContractCellSaveQueue.Receipt> Completion)
    {
        internal SqlWriteReceipt? DirectReceipt(Guid session) => Completion.IsCompletedSuccessfully
            ? Command.DirectResult(Completion.Result,session)?.Receipt : null;
    }
    private (SqlTotalsArticle Article, FifoInput[] Inputs, SqlTotalsArticleOriginal Publication, bool GuardPnrMode,bool CompanyHeaderProof)? Predecessor { get; init; }
    internal int PredecessorSpan => Predecessor?.Inputs.Length ?? 0;
    internal bool RequiresParentSeriesProof => Predecessor.HasValue;
    internal bool IsDirectOwnInverse { get; private init; }
    internal bool BindsRepeatToMode => Predecessor is { } p && (p.Article != SqlTotalsArticle.PnrAmount || p.GuardPnrMode);
    // The existing mode/field admission stays available without an extra
    // witness. Extended repeated direct articles require the *same* exact
    // published native header and never lend it to a mixed-root writer.
    private bool OwnRepeatHeader(SqlTotalsArticleOriginal displayed,SqlServerCostTotals.OwnedTotals? publication) =>
        publication is not null && ReferenceEquals(publication.Original,displayed) &&
        displayed.SmrMode.Value is ("sum" or "percent" or "pos" or "systems") &&
        publication.HasOwnHeaderBasis(FixtureNonce);

    internal bool CanPrecedeArticle(SqlTotalsArticle a, SqlTotalsArticleOriginal displayed, Guid session,bool mixedRoot=false,
        SqlServerCostTotals.OwnedTotals? publication=null) =>
        SqlTotalsArticlePolicy.RepeatLink(a) is not null &&
        (IsIndependentArticle(SqlTotalsArticlePolicy.Column(a)) || !mixedRoot && OwnRepeatHeader(displayed,publication) && CanReadOwnArticle(SqlTotalsArticlePolicy.Column(a))) &&
        ReferenceEquals(Predecessor?.Publication ?? original, displayed) &&
        (mixedRoot ? Predecessor is null && SqlTotalsArticlePolicy.AllowsMixedRootMode(a,displayed.SmrMode.Value) :
            original.LegalOwner is null && (a == SqlTotalsArticle.PnrAmount && Predecessor is null || SqlTotalsArticlePolicy.DirectFifoMode(displayed.SmrMode.Value)) ||
            OwnRepeatHeader(displayed,publication)) &&
        Intent.ClientSessionId == session && Intent.Changes is [var change] && !change.Expected.Equals(change.Desired);

    internal static SqlTotalsArticleCommand FollowingArticle(string nonce, SqlTotalsArticleOriginal displayed, SqlTotalsArticle a,
        SqlTotalsArticleCommand first, Task<ContractCellSaveQueue.Receipt> completion, Guid operation, Guid session, decimal? value, bool mixedPrefix = false,
        IReadOnlyList<FifoInput>? intervening = null,SqlServerCostTotals.OwnedTotals? publication=null)
    {
        if (intervening?.Count >= SqlWriteQueueMode.MaxPendingCommands - 1)
            throw new SqlWriteDependencyException("Превышен размер очереди статей.");
        mixedPrefix |= intervening is { Count: > 0 };
        if (first.FixtureNonce != nonce || first.Intent.OperationId == operation || !first.CanPrecedeArticle(a,displayed,session,publication:publication) ||
            mixedPrefix && !SqlTotalsArticlePolicy.DirectFifoMode(displayed.SmrMode.Value) && !first.OwnRepeatHeader(displayed,publication))
            throw new SqlWriteDependencyException("Не подтверждён контекст предыдущего ввода статьи.");
        var next = first.original.AfterPendingArticle(a,first.Intent.Changes[0]);
        var forward = CreateOwnedSchema32(nonce,next,operation,session,new Dictionary<SqlTotalsArticle,decimal?> { [a]=value });
        var intent = forward.Intent;
        // Preserve the published A→A link. Across other cells bind their ordered, exact
        // intents too; the worker checks their direct completions, without extra SQL.
        FifoInput[] fifo = [new(first,completion), ..intervening ?? []];
        if (fifo.Length > 1)
        {
            var ids = new HashSet<Guid>{operation,first.Intent.OperationId};
            foreach (var item in fifo.AsSpan(1))
                if (item.Command.FixtureNonce != nonce || !ids.Add(item.Command.Intent.OperationId) ||
                    item.Command.Intent.Changes is not [var delta] || !SqlTotalsArticlePolicy.TryFind(delta.Target.Field,out var other) ||
                    other==a || !item.Command.CanPrecedeArticle(other,displayed,session,publication:publication))
                    throw new SqlWriteDependencyException("Промежуточный ввод статьи не принадлежит этой очереди.");
        }
        var link = new SqlWriteExpectation(new(SqlWriteEntity.Contract,next.ContractId,SqlTotalsArticlePolicy.RepeatLink(a)!),
            SqlWriteValue.From(string.Join(";",fifo.Select(i => i.Command.Intent.OperationId.ToString("N") + ":" + i.Command.Intent.RequestFingerprint))));
        // Keep historical fingerprints for pure PNR pairs. The new extended percent
        // chain pins its mode from the third entry, as every mixed chain already does.
        var guardPnrMode = mixedPrefix || first.RequiresParentSeriesProof && displayed.SmrMode.Value is "percent" ||
            !first.CanPrecedeArticle(a,displayed,session);
        var expectations = intent.Expectations.Concat(next.RepeatOnlyDependencies(a,guardPnrMode)).Append(link);
        return new(next,new(operation,session,intent.Kind,intent.Changes,expectations,protocolEpoch:intent.ProtocolEpoch),nonce)
            { Predecessor = (a,fifo,displayed,guardPnrMode,CompanyClientReadback(displayed) && first.OwnRepeatHeader(displayed,publication)) };
    }

    internal bool MatchesRepeatOwner(SqlWriteValue locked, SqlWriteValue mode) => Predecessor is null ||
        original.Locked.Equals(locked) && (!BindsRepeatToMode || original.SmrMode.Equals(mode));

    internal bool FollowsArticle(int offset, SqlTotalsArticleCommand command, SqlWriteReceipt own) =>
        Predecessor is { } p && (uint)offset < (uint)p.Inputs.Length && ReferenceEquals(command,p.Inputs[offset].Command) &&
        ReferenceEquals(p.Inputs[offset].DirectReceipt(Intent.ClientSessionId),own);

    // One predicate for the reopened editor, the worker and the document ledger.
    // RequiresScopedReconciliation checks the exact intent instance, receipt/session,
    // error, conflict and unknown outcome; a recovered ACK is not a direct predecessor.
    internal SqlWriteExecutionResult? DirectResult(ContractCellSaveQueue.Receipt ack, Guid session) =>
        ack is { Saved:true, ScopedResult:{ AlreadyRecorded:false } result } &&
        !ack.RequiresScopedReconciliation(session,Intent) ? result : null;

    internal SqlWriteReceipt? DirectArticleAcknowledgement()
    {
        if (Predecessor is not { } p || p.Inputs[0].DirectReceipt(Intent.ClientSessionId) is not { Changes:[var delta] } receipt ||
            p.Inputs.Skip(1).Any(i => i.DirectReceipt(Intent.ClientSessionId) is null) ||
            delta.Target != Intent.Changes[0].Target || !delta.After.Equals(Intent.Changes[0].Expected)) return null;
        return receipt;
    }

    internal bool MatchesReadbackOwner(SqlTotalsArticleOriginal observed) =>
        original.SameIdentity(observed);

    internal static bool CompanyArticle(SqlTotalsArticleOriginal owner, SqlTotalsArticle article) =>
        owner is { Schema32Fixture:true, StageGroup:false, Locked.Value:false,
            LegalOwner:{ Kind:"kp", CompanyId:>0, StageOf:null, AgreementId:null, BaseContractId:null, Locked:false } } &&
        (article is SqlTotalsArticle.TransportAmount or SqlTotalsArticle.PnrAmount ||
         !owner.LegalHasActs && !owner.StageGroupAllocated && !owner.StageHasTarget &&
            (SqlTotalsArticlePolicy.ExpenseLine(article) is not null ||
             article == SqlTotalsArticle.SmrAmount && owner.SmrMode.Value is "sum")) &&
        !owner.CanUseParentMoneyArticle(article) && !owner.CanUseStageMoneyArticle(article);

    internal bool IsIndependentArticle(string field) => original.LegalOwner is null && CanQueueArticle(field);

    // Receipt/readback only. Direct unlinked company articles retain their
    // actual legal owner; never turn it into a generic independent writer.
    internal static bool CompanyClientReadback(SqlTotalsArticleOriginal owner) =>
        CompanyArticle(owner,SqlTotalsArticle.PnrAmount) && !owner.LegalHasActs &&
        !owner.StageGroupAllocated && !owner.StageHasTarget;

    internal bool CanReadOwnArticle(string field) => IsIndependentArticle(field) ||
        CompanyClientReadback(original) && CanQueueArticle(field);

    internal bool MatchesOwnReadbackOwner(SqlTotalsArticleOriginal observed) => MatchesReadbackOwner(observed) &&
        (original.LegalOwner is null || CompanyClientReadback(original) && CompanyClientReadback(observed) &&
            original.LegalHasActs==observed.LegalHasActs && original.SameStageEditability(observed));

    internal bool CanQueueArticle(string field) =>
        FixtureNonce is not null && original is { StageGroup: false, Locked.Value: false } &&
        Intent.AtomicGroupId is null && Intent.Changes is [var change] &&
        SqlTotalsArticlePolicy.TryFind(field, out var article) && change.Target == original.Target(article) &&
        (original.LegalOwner is null || CompanyArticle(original,article)) &&
        (article is SqlTotalsArticle.PnrCost or SqlTotalsArticle.TransportCost or SqlTotalsArticle.ConsumablesCost or
            SqlTotalsArticle.OtherCost or SqlTotalsArticle.ReserveCost or SqlTotalsArticle.TransportAmount or SqlTotalsArticle.PnrAmount ||
         article == SqlTotalsArticle.SmrAmount && original.SmrMode.Value is "sum" ||
         article == SqlTotalsArticle.SmrPercent && original.SmrMode.Value is "percent");

    internal bool MatchesIndependentArticle(SqlWriteReceipt receipt, SqlTotalsArticleOriginal observed) =>
        receipt.OperationId == Intent.OperationId && receipt.ClientSessionId == Intent.ClientSessionId &&
        receipt.RequestFingerprint == Intent.RequestFingerprint && MatchesReadbackOwner(observed) &&
        receipt.Changes is [var change] && CanQueueArticle(change.Target.Field) &&
        Intent.Changes[0].Expected.Equals(change.Before) && Intent.Changes[0].Desired.Equals(change.After) &&
        SqlTotalsArticlePolicy.TryFind(change.Target.Field, out var article) &&
        (!SqlTotalsArticlePolicy.IsClient(article) || observed.Locked.Value is false) &&
        (article != SqlTotalsArticle.SmrAmount || observed.SmrMode.Value is "sum") &&
        (article != SqlTotalsArticle.SmrPercent || observed.SmrMode.Value is "percent") &&
        change.Target == observed.Target(article) && change.After.Equals(observed.Value(article));

    private SqlTotalsArticleCommand(SqlTotalsArticleOriginal original, SqlWriteIntent intent, string? fixtureNonce = null,
        bool stageTransportPart = false, bool parentArticlePart = false)
    {
        FixtureNonce = fixtureNonce;
        this.stageTransportPart = stageTransportPart;
        this.parentArticlePart = parentArticlePart;
        this.original = original;
        Intent = intent;
        // Legal lifecycle already takes the same Agreement Membership /
        // Aggregate and Contract State scopes exclusively. Keep these shared
        // here; independent article fields on a main/annex remain compatible.
        scope = new(original.IdentityScopes()
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    public static SqlTotalsArticleCommand Create(SqlTotalsArticleOriginal original, Guid operationId, Guid session,
        IReadOnlyDictionary<SqlTotalsArticle, decimal?> amounts, Guid? atomicGroupId = null) =>
        CreateCore(original, operationId, session, amounts, atomicGroupId, null);

    internal static SqlTotalsArticleCommand CreateOwnedSchema32(string nonce, SqlTotalsArticleOriginal original,
        Guid operationId, Guid session, IReadOnlyDictionary<SqlTotalsArticle, decimal?> amounts, Guid? atomicGroupId = null)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new InvalidOperationException("Exact owned fixture nonce required.");
        return CreateCore(original, operationId, session, amounts, atomicGroupId, nonce);
    }

    // Manual transport purchase in Summary historically clears the calculator
    // note and accepts signed numeric amounts (unlike the Totals entry field).
    // Both changes and their exact inverse belong to the same existing writer.
    internal static SqlTotalsArticleCommand CreateOwnedSummaryTransportCost(string nonce, SqlTotalsArticleOriginal original,
        Guid operationId, Guid session, decimal? amount, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!Guid.TryParseExact(nonce, "N", out _) || !original.Schema32Fixture ||
            original.TransportNote is not { } note || atomicGroupId == Guid.Empty)
            throw new ArgumentException("Exact owned transport amount/note evidence required.");
        if (amount is > NumberText.MaxNumber or < -NumberText.MaxNumber)
            throw new ArgumentOutOfRangeException(nameof(amount));
        var article = SqlTotalsArticle.TransportCost;
        original.RequireEditable([article]);
        return new(original, new(operationId, session, FixtureKind,
            [new(original.Target(article), original.Value(article),
                SqlWriteValue.From(amount is null ? null : (object)(double)amount.Value)),
             new(original.TransportNoteTarget, note, SqlWriteValue.From(""))],
            original.Dependencies([article]), atomicGroupId, original.ProtocolEpoch), nonce);
    }

    // The existing Materials calculator owns these three values together.
    // Even an unchanged customer amount is exact evidence, not a second write.
    internal static SqlTotalsArticleCommand CreateOwnedTransport(string nonce, SqlTotalsArticleOriginal original,
        Guid operationId, Guid session, decimal? cost, decimal customer, string calculationNote,
        IReadOnlyList<SqlServerCostOperations.SupplierCost> suppliers, Guid atomicGroupId,
        bool preserveCalculationNote = false) =>
        CreateTransportCore(nonce, original, operationId, session, cost, customer, calculationNote,
            suppliers, atomicGroupId, preserveCalculationNote, stageTransportPart: false);

    // Only the stage group adapter can apply this part, in its existing
    // transaction; it is not an independently dispatchable writer.
    internal static SqlTotalsArticleCommand CreateStageTransportPart(string nonce, SqlTotalsArticleOriginal original,
        Guid operationId, Guid session, decimal? cost, decimal customer, string calculationNote,
        IReadOnlyList<SqlServerCostOperations.SupplierCost> suppliers, Guid atomicGroupId,
        bool preserveCalculationNote) =>
        CreateTransportCore(nonce, original, operationId, session, cost, customer, calculationNote,
            suppliers, atomicGroupId, preserveCalculationNote, stageTransportPart: true);

    private static SqlTotalsArticleCommand CreateTransportCore(string nonce, SqlTotalsArticleOriginal original,
        Guid operationId, Guid session, decimal? cost, decimal customer, string calculationNote,
        IReadOnlyList<SqlServerCostOperations.SupplierCost> suppliers, Guid atomicGroupId,
        bool preserveCalculationNote, bool stageTransportPart, bool parentArticlePart = false)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(calculationNote);
        ArgumentNullException.ThrowIfNull(suppliers);
        if (!Guid.TryParseExact(nonce, "N", out _) || !original.Schema32Fixture ||
            original.TransportNote is not { } note || atomicGroupId == Guid.Empty)
            throw new ArgumentException("Exact owned transport evidence required.");

        var costArticle = SqlTotalsArticle.TransportCost;
        var saleArticle = SqlTotalsArticle.TransportAmount;
        var beforeCost = original.Value(costArticle);
        var beforeSale = original.Value(saleArticle);
        var desiredCost = SqlTotalsArticlePolicy.Prepare(costArticle, cost);
        var desiredSale = SqlTotalsArticlePolicy.Prepare(saleArticle, customer);
        // Keep SQL-native NULL and float when the displayed amount is unchanged.
        if (cost == (beforeCost.Value is double rawCost ? Convert.ToDecimal(rawCost) : (decimal?)null))
            desiredCost = beforeCost;
        if (customer == (beforeSale.Value is double rawSale ? Convert.ToDecimal(rawSale) : 0m))
            desiredSale = beforeSale;
        if (stageTransportPart || parentArticlePart)
        {
            if (beforeSale.Equals(desiredSale) || !(stageTransportPart
                ? original.CanUseStageMoneyArticle(saleArticle) : original.CanUseParentMoneyArticle(saleArticle)))
                throw new SqlWriteDependencyException("Изменение транспорта требует допустимого денежного режима группы этапов.");
            original.RequireEditable([costArticle]);
        }
        else if (!beforeSale.Equals(desiredSale)) original.RequireEditable([saleArticle]);

        if (preserveCalculationNote && !beforeCost.Equals(desiredCost))
            throw new ArgumentException("Cannot preserve the previous calculation note for a changed cost.");
        var desiredNote = preserveCalculationNote ? note : SqlWriteValue.From(calculationNote);
        var dependencies = original.Dependencies([costArticle, saleArticle]);
        if (!preserveCalculationNote && calculationNote.Length != 0)
            dependencies = dependencies.Append(new(original.TransportSupplierBasisTarget,
                SqlWriteValue.From(SqlServerCostOperations.SupplierCostsFingerprint(suppliers))));
        return new(original, new(operationId, session, FixtureKind,
            [new(original.Target(costArticle), beforeCost, desiredCost),
             new(original.Target(saleArticle), beforeSale, desiredSale),
             new(original.TransportNoteTarget, note, desiredNote)],
            dependencies, atomicGroupId, original.ProtocolEpoch), nonce, stageTransportPart, parentArticlePart);
    }

    // Only the combined receipt supplies the exact native inverse.
    internal SqlTotalsArticleCommand CreateStageTransportInverse(SqlTotalsArticleOriginal current, SqlWriteIntent inverse)
    {
        if ((!stageTransportPart && !parentArticlePart) || !original.SameIdentity(current) ||
            !(stageTransportPart ? current.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount) :
                current.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount)))
            throw new InvalidOperationException("Нет обратимого подтверждённого транспорта группы этапов.");
        var cost = current.Target(SqlTotalsArticle.TransportCost);
        var sale = current.Target(SqlTotalsArticle.TransportAmount);
        var note = current.TransportNoteTarget;
        var changes = inverse.Changes.Where(c => c.Target == cost || c.Target == sale || c.Target == note).ToArray();
        if (changes.Length != 3 || current.TransportNote is null ||
            !changes.Single(c => c.Target == cost).Expected.Equals(current.Value(SqlTotalsArticle.TransportCost)) ||
            !changes.Single(c => c.Target == sale).Expected.Equals(current.Value(SqlTotalsArticle.TransportAmount)) ||
            !changes.Single(c => c.Target == note).Expected.Equals(current.TransportNote))
            throw new InvalidOperationException("Нет точных исходных значений транспорта этапа.");
        return new(current, new(inverse.OperationId, inverse.ClientSessionId, FixtureKind, changes,
            current.Dependencies([SqlTotalsArticle.TransportCost, SqlTotalsArticle.TransportAmount]),
            inverse.AtomicGroupId, current.ProtocolEpoch), FixtureNonce, stageTransportPart, parentArticlePart);
    }

    private static SqlTotalsArticleCommand CreateCore(SqlTotalsArticleOriginal original, Guid operationId, Guid session,
        IReadOnlyDictionary<SqlTotalsArticle, decimal?> amounts, Guid? atomicGroupId, string? fixtureNonce)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Schema32Fixture != (fixtureNonce is not null))
            throw new ArgumentException("Article original belongs to a different schema route.", nameof(original));
        ArgumentNullException.ThrowIfNull(amounts);
        if (amounts.Count is < 1 or > 9 || amounts.Count > 1 && atomicGroupId is null)
            throw new ArgumentException("Explicit identity required for a bounded article group.");
        var selected = amounts.Keys.ToArray();
        original.RequireEditable(selected);
        var client = selected.Any(SqlTotalsArticlePolicy.IsClient);
        var changes = amounts.Select(pair => new SqlWriteChange(original.Target(pair.Key),
            original.Value(pair.Key), SqlTotalsArticlePolicy.Prepare(pair.Key, pair.Value)));
        return new(original, new(operationId, session, fixtureNonce is not null ? FixtureKind : client ? ClientKind : CommandKind,
            changes, original.Dependencies(selected), atomicGroupId, original.ProtocolEpoch), fixtureNonce);
    }

    public SqlTotalsArticleCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
    {
        if (stageTransportPart) throw new InvalidOperationException("Транспорт этапа отменяется только общей операцией.");
        if (parentArticlePart) throw new InvalidOperationException("Статья полного КП отменяется только общей операцией.");
        var inverse = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result).CreateInverse(operationId,
            FixtureNonce is not null ? FixtureKind : Intent.Kind is ClientKind or ClientHistoryKind ? ClientHistoryKind : HistoryKind);
        // Undo/redo restores confirmed native values; it never recalculates
        // old transport using the current supplier purchases.
        if (inverse.Expectations.Any(e => e.Target == original.TransportSupplierBasisTarget))
            inverse = new(inverse.OperationId, inverse.ClientSessionId, inverse.Kind, inverse.Changes,
                inverse.Expectations.Where(e => e.Target != original.TransportSupplierBasisTarget),
                inverse.AtomicGroupId, inverse.ProtocolEpoch);
        // Undo is a freshly guarded individual edit; remove only the extra forward witnesses.
        if (Predecessor is { } p)
            inverse = new(inverse.OperationId,inverse.ClientSessionId,inverse.Kind,inverse.Changes,
                inverse.Expectations.Except(original.RepeatOnlyDependencies(p.Article,p.GuardPnrMode)).Where(e =>
                    e.Target.Field != SqlTotalsArticlePolicy.RepeatLink(p.Article)),inverse.AtomicGroupId,inverse.ProtocolEpoch);
        return new(original.Advance(result.Receipt!), inverse, FixtureNonce) { IsDirectOwnInverse = !result.AlreadyRecorded };
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact prepared totals article intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        // Apply reads/validates once, under the same already acquired scopes.
    }

    // Only actual legal client-money changes need this transaction-local
    // witness. Read the five agreement-local keys in the existing dependent
    // batch, without loading an agreement's acts, lines or parsed KS tree.
    internal static string LegalStorageSql(bool lockForWrite) =>
        "SELECT [key],[value] FROM dbo.meta" + (lockForWrite ? " WITH (HOLDLOCK)" : "") +
        " WHERE [key] IN (@ksLedger,@ksOrder,@ksInitial,@ksOpening,@ksDeductions);";

    internal static void BindLegalStorage(SqlCommand command, SqlSectionIdentity owner)
    {
        var agreement = owner.AgreementId!.Value;
        var number = (owner.BaseNumber ?? owner.Number ?? "").Trim();
        void Add(string parameter, string key) =>
            command.Parameters.Add(parameter, SqlDbType.NVarChar, 512).Value = key;
        Add("@ksLedger", SqlServerKsExplicitGroups.Key(agreement));
        Add("@ksOrder", SqlServerKsExplicitGroups.OrderKey(agreement));
        Add("@ksInitial", SqlServerKsInitialCosts.Key(agreement));
        Add("@ksOpening", SqlServerKsContractScope.OpeningKey(owner.ObjectId, number));
        Add("@ksDeductions", SqlServerKsExplicitGroups.OptionalDeductionsKey(agreement));
    }

    internal static string ReadLegalStorage(System.Data.Common.DbDataReader reader)
    {
        var values = SqlServerKsContractScope.ReadStorageValues(reader, default);
        if (reader.NextResult()) throw new InvalidDataException("Unexpected KS storage witness result.");
        // Keep only a deterministic witness across DML, not copies of
        // potentially large group/act-order JSON in the command or history.
        return SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            writer.Write(values.Count);
            foreach (var pair in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                SqlWriteBinaryCodec.Text(writer, pair.Key);
                using var value = pair.Value is null ? null : new StringReader(pair.Value);
                SqlNativeValueWitness.WriteTextEvidence(writer, value);
            }
        });
    }

    internal sealed record StageTransportPostimage(SqlTotalsArticleOriginal Articles, SqlWriteValue Discount);

    private bool IsDirectTransportCalculator => FixtureNonce is not null && !stageTransportPart && !parentArticlePart &&
        Intent.Changes.Count==3 &&
        Intent.Changes.Any(c=>c.Target==original.TransportNoteTarget) &&
        Intent.Changes.Any(c=>c.Target==original.Target(SqlTotalsArticle.TransportAmount)) &&
        Intent.Changes.Any(c=>c.Target==original.Target(SqlTotalsArticle.TransportCost));

    internal bool RequiresLegalTransportJournalProof => IsDirectTransportCalculator &&
        original.LegalOwner is {AgreementId:>0};

    internal SqlWriteReceipt ApplyAndRecordLegalTransport(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(!RequiresLegalTransportJournalProof) throw new InvalidOperationException("Нет отдельного финансового оригинала транспорта.");
        var owner=original.LegalOwner!;
        var full=owner.StageOf??owner.ContractId;
        var legal=SqlStageTargetCommand.ReadArticleFinancialWitness(conn,tx,full,owner,intent.Changes,preserveDirectTransportPeers:true);
        var receipt=ApplyCore(conn,tx,intent,out var postimage);
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        RequireTransportPostimage(conn,tx,postimage??throw new InvalidDataException("Нет подтверждённых сумм транспорта."));
        if(legal!=SqlStageTargetCommand.ReadArticleFinancialWitness(conn,tx,full,owner,intent.Changes,preserveDirectTransportPeers:true))
            throw new SqlWriteDependencyException("Изменились связанные КС или финансовые реквизиты при записи транспорта.");
        return receipt;
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        if(RequiresLegalTransportJournalProof)
            throw new InvalidOperationException("Транспорт договора требует окончательной сверки после журнала.");
        if (stageTransportPart)
            throw new InvalidOperationException("Транспорт этапа требует атомарного пересчёта полного КП.");
        if (parentArticlePart) throw new InvalidOperationException("Статья полного КП требует атомарного пересчёта этапов.");
        return ApplyCore(conn, tx, intent, out _);
    }

    internal StageTransportPostimage ApplyStageTransportPart(SqlConnection conn, SqlTransaction tx)
    {
        if (!stageTransportPart) throw new InvalidOperationException("Ожидалась часть транспорта этапа.");
        _ = ApplyCore(conn, tx, Intent, out var postimage);
        return postimage ?? throw new InvalidDataException("Нет подтверждённого транспорта этапа.");
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        out StageTransportPostimage? postimage,bool captureTransportPostimage=false)
    {
        postimage = null;
        RequireIntent(intent);
        if (Predecessor is { } p)
        {
            // No wait, retry, or inferred success. The existing ordered worker
            // settles the first completion before physically dispatching this entry.
            var ack = DirectArticleAcknowledgement();
            if (ack is null) throw new SqlWriteDependencyException("Предыдущий ввод статьи не подтверждён своей квитанцией.");
            SqlWriteReceiptStore.RequireAcknowledgedArticle(conn,tx,p.Article,p.Inputs[0].Command,ack,p.CompanyHeaderProof);
        }
        var note = intent.Changes.SingleOrDefault(change => change.Target == original.TransportNoteTarget);
        var readNote = note is not null || parentArticlePart;
        var current = SqlTotalsArticleOriginal.Read(conn, tx, original.ContractId,
            schema32Fixture: FixtureNonce is not null, includeTransportNote: readNote,
            legalDocument: original.LegalOwner is not null && !original.ExtendedOwner, stageGroup: original.ExtendedOwner,
            requireStageTransportKind: stageTransportPart || parentArticlePart);
        if (!original.SameIdentity(current)) throw new SqlWriteDependencyException("Totals document identity changed.");
        SqlWriteConflict? conflict = null;
        var conflicts = 0;
        var articleChanges = intent.Changes.Where(change => change.Target != original.TransportNoteTarget).ToArray();
        var articles = articleChanges.Select(c => SqlTotalsArticlePolicy.Articles.Single(a => original.Target(a) == c.Target)).ToArray();
        var transportGroup = note is not null && articles.Length == 2 &&
            articles.Contains(SqlTotalsArticle.TransportCost) && articles.Contains(SqlTotalsArticle.TransportAmount);
        // Signed transport permits our cost/note, but never a changed customer
        // amount. The unchanged sale is still in CAS, receipt and lock evidence.
        if (stageTransportPart)
        {
            if (!transportGroup || !current.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount))
                throw new SqlWriteDependencyException("Денежный режим транспорта этапа изменился.");
            current.RequireEditable([SqlTotalsArticle.TransportCost]);
        }
        else if (parentArticlePart)
        {
            if (transportGroup)
            {
                if (!current.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount))
                    throw new SqlWriteDependencyException("Денежный режим полного КП изменился.");
                current.RequireEditable([SqlTotalsArticle.TransportCost]);
            }
            else if (note is not null || articles.Length != 1 || !current.CanUseParentMoneyArticle(articles[0]))
                throw new SqlWriteDependencyException("Денежный режим полного КП изменился.");
        }
        else
            current.RequireEditable(transportGroup
                ? articles.Where((article, index) => article != SqlTotalsArticle.TransportAmount ||
                    !articleChanges[index].Expected.Equals(articleChanges[index].Desired))
                : articles);
        if (!MatchesRepeatOwner(current.Locked,current.SmrMode) || articles.Any(SqlTotalsArticlePolicy.IsClient) &&
                (!original.Locked.Equals(current.Locked) || original.LegalHasActs != current.LegalHasActs ||
                 !original.SameStageEditability(current)) ||
            articles.Any(a => SqlTotalsArticlePolicy.RequiredMode(a) is not null) && !original.SmrMode.Equals(current.SmrMode))
            throw new SqlWriteDependencyException("Displayed client article editability changed.");
        for (var i = 0; i < articles.Length; i++)
        {
            var change = articleChanges[i];
            var observed = current.Value(articles[i]);
            if (observed.Equals(change.Expected)) continue;
            conflict ??= new(change.Target, change.Expected, observed, change.Desired, Isolated: false);
            conflicts++;
        }
        if (note is not null && !note.Expected.Equals(current.TransportNote))
        {
            conflict ??= new(note.Target, note.Expected, current.TransportNote!, note.Desired, Isolated: false);
            conflicts++;
        }
        if (conflict is not null) throw new SqlWriteConflictException(conflict with { Isolated = conflicts == 1 });
        var supplierBasis = intent.Expectations.SingleOrDefault(e => e.Target == original.TransportSupplierBasisTarget);
        if (supplierBasis is not null && !transportGroup)
            throw new InvalidOperationException("Unexpected transport supplier proof.");
        var noChange = intent.Changes.All(c => c.Expected.Equals(c.Desired));
        // Direct contract articles do not reprice saved acts. Their remaining
        // charges are derived at read time. For a real client change, pin the
        // native act amounts in this transaction, not in the old UI snapshot.
        // This permits already confirmed peer act edits and preserves them.
        var changesClientMoney = articleChanges.Where((change, index) => SqlTotalsArticlePolicy.IsClient(articles[index]))
            .Any(change => !change.Expected.Equals(change.Desired));
        var verifyStorage = changesClientMoney && current.LegalOwner is { Kind: "main" or "dop", AgreementId: not null };
        var verifyActs = changesClientMoney && current.LegalOwner is not null &&
            (current.LegalHasActs || verifyStorage);
        var verifyActDetails = verifyActs && current.Form.Value is string { Length: > 0 };
        (double Rate, SqlContractDiscountCommand.ActRate[] Acts, SqlContractDiscountCommand.DependentMoney Money) dependentBefore = default;
        string? storageBefore = null;
        if (verifyActs)
        {
            using var dependent = new SqlCommand(SqlContractDiscountCommand.RatesSql(lockForArticle: true, includeArticleDetails: verifyActDetails) +
                (verifyStorage ? LegalStorageSql(lockForWrite: true) : ""), conn, tx);
            dependent.Parameters.Add("@id", SqlDbType.BigInt).Value = original.ContractId;
            if (verifyStorage) BindLegalStorage(dependent, current.LegalOwner!);
            using var proof = dependent.ExecuteReader();
            dependentBefore = SqlContractDiscountCommand.ReadRatesResult(proof, default, expectAdditionalResult: verifyStorage,
                includeArticleDetails: verifyActDetails);
            if ((dependentBefore.Acts.Length != 0) != current.LegalHasActs)
                throw new SqlWriteDependencyException("Dependent act membership changed.");
            if (verifyStorage)
                storageBefore = ReadLegalStorage(proof);
        }
        RequireSupplierBasis();
        if (noChange)
        {
            if (parentArticlePart) postimage = ReadStageTransportPostimage(conn, tx);
            else if(RequiresLegalTransportJournalProof || captureTransportPostimage) postimage=ReadTransportPostimage(conn,tx,default);
            return new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        }

        using var cmd = new SqlCommand { Connection = conn, Transaction = tx, CommandTimeout = 30 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        if (verifyStorage) BindLegalStorage(cmd, current.LegalOwner!);
        var setters = new List<string>();
        var guards = new List<string>();
        var output = new List<string>();
        var audit = new List<string>();
        for (var i = 0; i < articles.Length; i++)
        {
            var change = articleChanges[i];
            var column = "[" + SqlTotalsArticlePolicy.Column(articles[i]) + "]";
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            var before = "@before" + suffix;
            cmd.Parameters.Add(before, SqlDbType.Float).Value = change.Expected.Value ?? DBNull.Value;
            guards.Add("(" + column + "=" + before + " OR (" + column + " IS NULL AND " + before + " IS NULL))");
            output.Add("deleted." + column);
            output.Add("inserted." + column);
            if (change.Expected.Equals(change.Desired)) continue;
            var after = "@after" + suffix;
            cmd.Parameters.Add(after, SqlDbType.Float).Value = change.Desired.Value ?? DBNull.Value;
            setters.Add(column + "=" + after);
            var details = "@details" + suffix;
            cmd.Parameters.Add(details, SqlDbType.NVarChar, -1).Value =
                change.Target.Field + ": «" + Display(change.Expected) + "» → «" + Display(change.Desired) + "»";
            audit.Add("(@ts,@user,N'contract',@id,N'update'," + details + ",@id,NULL)");
        }
        if (note is not null)
        {
            cmd.Parameters.Add("@beforeNote", SqlDbType.NVarChar, -1).Value = note.Expected.Value ?? DBNull.Value;
            guards.Add("((CONVERT(varbinary(max),transport_note)=CONVERT(varbinary(max),@beforeNote) " +
                "AND DATALENGTH(transport_note)=DATALENGTH(@beforeNote)) OR (transport_note IS NULL AND @beforeNote IS NULL))");
            if (!note.Expected.Equals(note.Desired))
            {
                cmd.Parameters.Add("@afterNote", SqlDbType.NVarChar, -1).Value = note.Desired.Value ?? DBNull.Value;
                setters.Add("transport_note=@afterNote");
                audit.Add("(@ts,@user,N'contract',@id,N'update',N'transport_note: manual cost/history',@id,NULL)");
            }
        }
        // A different article may commit before this row is actually updated.
        // Deleted values at our UPDATE (not the earlier read) pin the real
        // unselected predecessor without an extra lock or SQL round trip.
        var unselected = SqlTotalsArticlePolicy.Articles.Where(a => !articles.Contains(a)).ToArray();
        foreach (var article in unselected)
            output.Add("deleted.[" + SqlTotalsArticlePolicy.Column(article) + "]");
        var actualColumns = Enumerable.Range(0, output.Count).Select(i => "v" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        // Preserve the actual UPDATE predecessor of unrelated financial metadata,
        // not an older UI snapshot. Keep an unselected note entirely server-side.
        var noteColumns = ",note_before nvarchar(max) NULL" + (note is null ? "" : ",note_after nvarchar(max) NULL");
        var noteOutput = ",deleted.transport_note" + (note is null ? "" : ",inserted.transport_note");
        var noteSelect = note is null ? "" : ",note_before,note_after";
        // Schema28 has no contract discount column. Preserve its original
        // physical projection; only the schema32 route can witness discount.
        var discountOutput = FixtureNonce is null ? ",CAST(NULL AS float)" : ",deleted.discount_percent";
        var discountSelect = FixtureNonce is null ? ",CAST(NULL AS float)," : ",c.discount_percent,";
        var protectedNote = note is null
            ? "CONVERT(bit,CASE WHEN (CONVERT(varbinary(max),c.transport_note)=CONVERT(varbinary(max),a.note_before) " +
                "AND DATALENGTH(c.transport_note)=DATALENGTH(a.note_before)) OR (c.transport_note IS NULL AND a.note_before IS NULL) " +
                "THEN 1 ELSE 0 END)"
            : "CONVERT(bit,1)";
        cmd.CommandText = "SET NOCOUNT ON; DECLARE @actual TABLE(" +
            string.Join(",", actualColumns.Select(c => c + " float NULL")) +
            ",locked_before bit NULL,mode_before nvarchar(max) NULL,discount_before float NULL" + noteColumns + "); UPDATE dbo.contracts SET " +
            string.Join(",", setters) + " OUTPUT " + string.Join(",", output) +
            ",deleted.locked,deleted.smr_mode" + discountOutput + noteOutput + " INTO @actual WHERE id=@id AND object_id=@object AND " +
            string.Join(" AND ", guards) + "; IF @@ROWCOUNT<>1 THROW 51007,'Guarded totals article changed',1; " +
            "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) VALUES " +
            string.Join(",", audit) + "; IF @@ROWCOUNT<>" + audit.Count.ToString(CultureInfo.InvariantCulture) +
            " THROW 51007,'Totals audit incomplete',1; SELECT " + string.Join(",", actualColumns) + ",locked_before,mode_before" + noteSelect +
            ",a.discount_before" + discountSelect + protectedNote + " FROM @actual a JOIN dbo.contracts c ON c.id=@id;" +
            SqlTotalsArticleOriginal.ReadSql(FixtureNonce is not null, readNote,
                original.LegalOwner is not null && !original.ExtendedOwner, original.ExtendedOwner) +
            (verifyActs ? SqlContractDiscountCommand.RatesSql(includeArticleDetails: verifyActDetails) : "") +
            (verifyStorage ? LegalStorageSql(lockForWrite: false) : "");
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException("Missing totals article receipt.");
        var actual = new SqlWriteAppliedChange[articles.Length];
        for (var i = 0; i < actual.Length; i++)
            actual[i] = new(articleChanges[i].Target, ReadValue(i * 2), ReadValue(i * 2 + 1));
        var untouched = new SqlWriteValue[unselected.Length];
        for (var i = 0; i < untouched.Length; i++) untouched[i] = ReadValue(actual.Length * 2 + i);
        var lockedBefore = SqlWriteValue.From(SqlFlag.Read(reader, actualColumns.Length));
        var modeBefore = SqlWriteValue.From(reader.IsDBNull(actualColumns.Length + 1)
            ? null : reader.GetString(actualColumns.Length + 1));
        var actualNote = note is null ? null : new SqlWriteAppliedChange(note.Target,
            ReadText(actualColumns.Length + 2), ReadText(actualColumns.Length + 3));
        var metadataOrdinal = actualColumns.Length + 2 + (note is null ? 0 : 2);
        var discountBefore = ReadValue(metadataOrdinal);
        var discountAfter = ReadValue(metadataOrdinal + 1);
        var protectedNoteUnchanged = reader.GetBoolean(metadataOrdinal + 2);
        if (reader.Read() || !reader.NextResult()) throw new InvalidDataException("Ambiguous totals article receipt.");
        // OUTPUT reflects the UPDATE, not later writes by contract or audit triggers.
        // Reuse the same bounded eligibility/identity projection after all DML.
        var final = SqlTotalsArticleOriginal.ReadCurrentResult(reader, original.ContractId, default,
            schema32Fixture: FixtureNonce is not null, includeTransportNote: readNote,
            legalDocument: original.LegalOwner is not null && !original.ExtendedOwner, stageGroup: original.ExtendedOwner);
        if (verifyActs)
        {
            if (!reader.NextResult())
                throw new InvalidDataException("Missing dependent act financial verification.");
            var dependentAfter = SqlContractDiscountCommand.ReadRatesResult(reader, default, expectAdditionalResult: verifyStorage,
                includeArticleDetails: verifyActDetails);
            if (dependentAfter.Rate != dependentBefore.Rate ||
                !dependentAfter.Acts.SequenceEqual(dependentBefore.Acts))
                throw new SqlWriteDependencyException("Dependent act amounts or discount changed during direct article write.");
            if (verifyStorage)
            {
                var storageAfter = ReadLegalStorage(reader);
                if (!string.Equals(storageBefore, storageAfter, StringComparison.Ordinal))
                    throw new SqlWriteDependencyException("KS group storage changed during direct article write.");
            }
        }
        else if (reader.NextResult()) throw new InvalidDataException("Unexpected totals article verification result.");
        if (!current.SameIdentity(final) || !lockedBefore.Equals(final.Locked) || !modeBefore.Equals(final.SmrMode) ||
            !MatchesRepeatOwner(lockedBefore,modeBefore) ||
            articles.Any(SqlTotalsArticlePolicy.IsClient) && (current.LegalHasActs != final.LegalHasActs ||
                !current.SameStageEditability(final)))
            throw new SqlWriteDependencyException("Totals document dependencies changed during the write.");
        foreach (var article in SqlTotalsArticlePolicy.Articles)
        {
            var index = Array.IndexOf(articles, article);
            var expected = index >= 0 ? actual[index].After : untouched[Array.IndexOf(unselected, article)];
            if (!final.Value(article).Equals(expected))
                throw new SqlWriteDependencyException("Totals article verification changed a selected or unrelated value.");
        }
        if (!discountBefore.Equals(discountAfter) || !protectedNoteUnchanged)
            throw new SqlWriteDependencyException("Totals article verification changed unrelated financial metadata.");
        if (actualNote is not null && !actualNote.After.Equals(final.TransportNote))
            throw new SqlWriteDependencyException("Transport note verification changed the selected value.");
        // OUTPUT is pre-trigger. Recheck the calculation basis after audit
        // as well, while holding the same transaction-owned source locks.
        reader.Close();
        // The group route performs the same second supplier verification
        // after its parent UPDATE and journal, not once here and again later.
        if (stageTransportPart || parentArticlePart || RequiresLegalTransportJournalProof) postimage = new(final, discountAfter);
        else
        {
            RequireSupplierBasis();
            if(captureTransportPostimage)postimage=new(final,discountAfter);
        }
        return new(intent, actualNote is null ? actual : actual.Append(actualNote));

        void RequireSupplierBasis() => VerifyTransportSupplierBasis(conn, tx);

        SqlWriteValue ReadValue(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal));
        SqlWriteValue ReadText(int ordinal)
        {
            if (!reader.IsDBNull(ordinal) && reader.GetChars(ordinal, 0, null, 0, 0) > SqlWriteBinaryCodec.MaxTextLength)
                throw new SqlWriteDependencyException("Transport note receipt exceeds the bounded text budget.");
            return SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal));
        }
        static string Display(SqlWriteValue value) => value.Value is double d ? d.ToString("R", CultureInfo.InvariantCulture) : "";
    }

    private void VerifyTransportSupplierBasis(SqlConnection conn, SqlTransaction tx)
    {
        var basis = Intent.Expectations.SingleOrDefault(e => e.Target == original.TransportSupplierBasisTarget);
        if (basis is null) return;
        var costs = SqlServerCostOperations.ReadSupplierCosts(conn, tx, original.ContractId, true, default);
        if (!basis.Expected.Equals(SqlWriteValue.From(SqlServerCostOperations.SupplierCostsFingerprint(costs))))
            throw new SqlWriteDependencyException("Закуп поставщиков изменился. Пересчитайте транспорт.");
    }

    // The parent UPDATE and journal may also have triggers. Verify the
    // same exact stage articles/discount, using the existing owner projection.
    internal StageTransportPostimage ReadStageTransportPostimage(SqlConnection conn, SqlTransaction tx,
        CancellationToken token = default)
    {
        if (!stageTransportPart && !parentArticlePart)
            throw new InvalidOperationException("Ожидалась часть денежной операции этапов.");
        return ReadTransportPostimage(conn,tx,token);
    }

    private StageTransportPostimage ReadTransportPostimage(SqlConnection conn,SqlTransaction tx,CancellationToken token)=>
        ReadTransportPostimage(conn,tx,original,token);

    private static StageTransportPostimage ReadTransportPostimage(SqlConnection conn,SqlTransaction tx,
        SqlTotalsArticleOriginal original,CancellationToken token)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, original.ContractId, token);
        var legalDocument=original.LegalOwner is not null && !original.ExtendedOwner;
        using var cmd = new SqlCommand(SqlTotalsArticleOriginal.ReadSql(true,true,legalDocument:legalDocument,stageGroup:original.ExtendedOwner) +
            "SELECT discount_percent FROM dbo.contracts WHERE id=@id;", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.ContractId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        var observed = SqlTotalsArticleOriginal.ReadCurrentResult(reader, original.ContractId, token,
            schema32Fixture:true,includeTransportNote:true,legalDocument:legalDocument,stageGroup:original.ExtendedOwner);
        if (!original.SameIdentity(observed) || !reader.NextResult() || !reader.Read())
            throw new SqlWriteDependencyException("Принадлежность транспорта этапа изменилась.");
        var discount = SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetDouble(0));
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Неоднозначный транспорт этапа.");
        return new(observed, discount);
    }

    internal SqlTotalsArticleOriginal RequireStageTransportPostimage(SqlConnection conn, SqlTransaction tx,
        StageTransportPostimage written)
    {
        if(!stageTransportPart && !parentArticlePart) throw new InvalidOperationException("Ожидалась часть денежной операции этапов.");
        return RequireTransportPostimage(conn,tx,written);
    }

    private SqlTotalsArticleOriginal RequireTransportPostimage(SqlConnection conn,SqlTransaction tx,StageTransportPostimage written)
    {
        var observed=ReadTransportPostimage(conn,tx,default);
        var before = written.Articles;
        var after = observed.Articles;
        if (!before.SameIdentity(after) || !before.SameStageEditability(after) ||
            !before.Locked.Equals(after.Locked) || before.LegalHasActs != after.LegalHasActs ||
            !before.SmrMode.Equals(after.SmrMode) || !Equals(before.TransportNote, after.TransportNote) ||
            !written.Discount.Equals(observed.Discount) ||
            SqlTotalsArticlePolicy.Articles.Any(article => !before.Value(article).Equals(after.Value(article))))
            throw new SqlWriteDependencyException(parentArticlePart
                ? "Статьи полного КП изменились после записи пропорциональных сумм."
                : "Транспорт этапа или его финансовые данные изменились после записи полного КП.");
        VerifyTransportSupplierBasis(conn, tx);
        return after;
    }
}
