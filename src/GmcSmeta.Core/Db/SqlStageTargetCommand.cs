using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Stage target confirmation and its derived parent money are one
/// operation. The original signed-target policy is retained: assigning a
/// non-null target is a lifecycle barrier, not a reversible cell edit.</summary>
internal sealed partial class SqlStageTargetCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_stage_target";
    internal const int MaxSystems = EstimateDragPlan.MaxPositions;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;

    internal sealed record StageMoney(long Id, bool Rest, bool Locked, string? Form,
        SqlWriteValue Target, SqlWriteValue Mode, SqlWriteValue Percent, SqlWriteValue Smr, SqlWriteValue Transport, SqlWriteValue Pnr);
    internal sealed record TagWitness(long ContractId, string? Form, long? Id, string? Key,
        string? Rules, bool Oversized);
    internal sealed record NativeMoney(SqlWriteValue Mode, SqlWriteValue Smr, SqlWriteValue Transport,
        IReadOnlyList<StageMoney> Stages, bool HasProtectedDocuments)
    {
        // Transaction-local witnesses only: the independent parent fields
        // are not owned by stage money or lifecycle intents. Internal
        // properties preserve the existing serialized display fingerprint.
        internal IReadOnlyList<TagWitness> MaterialTags { get; init; } = Array.Empty<TagWitness>();
        internal SqlWriteValue ParentPnr { get; init; } = SqlWriteValue.From(null);
        internal SqlWriteValue ParentPercent { get; init; } = SqlWriteValue.From(null);
        internal bool PreservesIndependentParentMoney(NativeMoney before) =>
            ParentPnr.Equals(before.ParentPnr) && ParentPercent.Equals(before.ParentPercent);
    }
    internal sealed record FinancialOriginal(IReadOnlyList<SqlServerStages.StageSystemMoneyOriginal> Systems,
        SqlServerStages.StageMoneyInfo Display, string MaterialEvidence)
    {
        // Transaction-local canonical proof, not another display baseline or
        // a reason to block unrelated financial inputs before the write.
        internal ClientMoneyPair? ClientAmounts { get; init; }
    }
    internal sealed record DialogOriginal(Original Original, SqlWriteFeedCursor Cursor)
    {
        internal SqlServerStages.StageMoneyInfo Money => Original.Finance!.Display;
        internal IReadOnlyList<SqlServerStages.StageSystemMoney> Systems =>
            Original.Finance!.Systems.Select(s => s.Presentation).ToArray();
        internal bool CanSubmit => Money.CanEdit && !Original.Money.HasProtectedDocuments;
    }
    internal sealed record Original(SqlStageRenameCommand.Original Identity, NativeMoney Money,
        decimal ParentSmr, decimal ParentTransport, string Digest,
        IReadOnlyList<SqlServerStages.ParentMoneyPart> Parts, FinancialOriginal? Finance,
        SqlServerStages.StageMoneyRefresh? Proportional)
    {
        internal ArticleOwnerPair? ArticleOwners { get; init; }
    }
    private readonly Original original;
    private readonly decimal? sum;
    private readonly (decimal Smr, decimal Transport, bool WriteSmr, bool WriteTransport)? moneyEdit;
    private readonly IReadOnlyDictionary<long, decimal>? systemEdit;
    private readonly IReadOnlySet<long>? changedSystemIds;
    private readonly SqlServerStages.StageSystemMoneyPlan? systemPlan;
    private readonly SqlServerStages.StageMoneyRefresh? proportional;
    private readonly StageMoney expectedStage;
    private readonly (decimal Smr, decimal Transport) expectedParent;
    private readonly IReadOnlyList<SqlServerStages.ParentMoneyPart> expectedParts;
    private readonly bool refreshParent;
    private readonly bool restoring;
    private readonly IReadOnlyDictionary<long, SqlWriteValue>? restoreSystems;
    private readonly SqlWriteScopePlan scope;
    private readonly SqlTotalsArticleCommand? transportPart;
    private Original? confirmedReadback;
    private SqlTotalsArticleOriginal? confirmedTransport;
    private ClientMoneyPair? confirmedBeforeClientAmounts;
    private decimal? restorePosSmr;

    private SqlStageTargetCommand(string nonce, Original original, decimal? sum, Guid operation, Guid session,
        (decimal Smr, decimal Transport, bool WriteSmr, bool WriteTransport)? moneyEdit = null,
        IReadOnlyDictionary<long, decimal>? systemEdit = null, IReadOnlySet<long>? changedSystemIds = null)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || sum is < 0m || sum > NumberText.MaxNumber)
            throw new ArgumentException("Недопустимая сумма договора или идентификатор стенда.");
        FixtureNonce = nonce;
        this.original = original;
        this.sum = sum;
        var h = original.Identity;
        var money = original.Money;
        if (money.HasProtectedDocuments)
            throw new SqlWriteDependencyException("У этапа или полного КП есть КС либо связанный документ. Сначала проверьте зависимые суммы.");
        refreshParent = sum is not null || money.Stages.Any(s => !s.Rest && s.Target.Value is not null);
        var stage = money.Stages.Single(s => s.Id == h.StageId);
        expectedStage = stage with { Target = SqlWriteValue.From(sum is null ? null : (object)(double)sum.Value) };
        expectedParent = (original.ParentSmr, original.ParentTransport);
        expectedParts = original.Parts;
        var changes = new List<SqlWriteChange>
        {
            new(Target(h.StageId, "stage_sum"), stage.Target, expectedStage.Target)
        };
        if (moneyEdit is not null || systemEdit is not null)
        {
            if (original.Finance is not { } finance || finance.Systems.Count > MaxSystems ||
                moneyEdit is not null && systemEdit is not null || !refreshParent && systemEdit is not null)
                throw new SqlWriteDependencyException("Самостоятельные суммы этапа или связанные документы вне проверенной области.");
            var part = original.Parts.Single(p => p.Id == h.StageId);
            if (moneyEdit is { } edit)
            {
                if (edit.Smr is < 0m or > NumberText.MaxNumber || edit.Transport is < 0m or > NumberText.MaxNumber ||
                    stage.Mode.Value is not ("sum" or "pos" or "percent" or "systems"))
                    throw new ArgumentException("Недопустимые деньги этапа.");
                this.moneyEdit = (Money.Round2(edit.Smr), Money.Round2(edit.Transport), edit.WriteSmr, edit.WriteTransport);
                var rounded = this.moneyEdit.Value;
                if (!refreshParent)
                {
                    proportional = original.Proportional ??
                        throw new SqlWriteDependencyException("Нет исходного пропорционального расчёта этапа.");
                    expectedStage = expectedStage with
                    {
                        Smr = proportional.Smr is double smr ? SqlWriteValue.From(smr) : stage.Smr,
                        Transport = SqlWriteValue.From(proportional.Transport),
                        Pnr = SqlWriteValue.From(proportional.Pnr)
                    };
                    changes.Add(new(Target(h.StageId, "pnr_amount"), stage.Pnr, expectedStage.Pnr));
                    if (proportional.Systems is { } systems)
                    {
                        if (proportional.TerminalSystems is not { } terminal ||
                            terminal.Count != finance.Systems.Count ||
                            finance.Systems.Any(s => !terminal.ContainsKey(s.Id)))
                            throw new SqlWriteDependencyException("Состав систем пропорционального расчёта изменился.");
                        foreach (var system in finance.Systems)
                            if (systems.TryGetValue(system.Id, out var amount))
                                changes.Add(new(new(SqlWriteEntity.System, system.Id, "smr_amount"), system.Amount,
                                    SqlWriteValue.From((double)amount)));
                    }
                }
                else
                {
                    var mode = stage.Mode.Value is "systems" ? "systems" : "sum";
                    expectedStage = expectedStage with { Mode = SqlWriteValue.From(mode),
                        Smr = rounded.WriteSmr ? SqlWriteValue.From((double)rounded.Smr) : stage.Smr,
                        Transport = rounded.WriteTransport ? SqlWriteValue.From((double)rounded.Transport) : stage.Transport };
                    part = part with { Smr = mode == "systems" || !rounded.WriteSmr ? part.Smr : Money.FromDouble((double)rounded.Smr),
                        Transport = rounded.WriteTransport ? Money.FromDouble((double)rounded.Transport) : part.Transport };
                }
            }
            else
            {
                if (sum is not null) throw new ArgumentException("Нельзя подписать этап из редактора систем.");
                this.systemEdit = systemEdit!.ToDictionary(p => p.Key, p => p.Value);
                this.changedSystemIds = changedSystemIds?.ToHashSet();
                systemPlan = SqlServerStages.PlanStageSystemMoney(finance.Systems.Select(s => (s.Id, s.Amount)),
                    this.systemEdit, this.changedSystemIds);
                expectedStage = expectedStage with { Mode = SqlWriteValue.From("systems"),
                    Smr = SqlWriteValue.From((double)systemPlan.HeaderTotal) };
                // Reuse the captured native SQL SUM when no system changed.
                // With mixed precision the parent uses native FLOATs, not the
                // stored sum of individually rounded kopecks. SyncParentMoney
                // still proves the projection against the actual SQL aggregate.
                if (systemPlan.Writes.Count != 0 || stage.Mode.Value is not "systems")
                {
                    var basis = systemPlan.Writes.Count == finance.Systems.Count ? (double)systemPlan.HeaderTotal :
                        systemPlan.Terminal.Values.Sum(v => v.Value is double d ? d : 0d);
                    part = part with { Smr = StageMoneyAllocation.RoundParent(Money.FromDouble(basis)) };
                }
                foreach (var system in finance.Systems)
                    changes.Add(new(new(SqlWriteEntity.System, system.Id, "smr_amount"), system.Amount,
                        systemPlan.Terminal[system.Id]));
            }
            if (refreshParent)
            {
                expectedParts = Array.AsReadOnly(original.Parts.Select(p => p.Id == part.Id ? part : p).ToArray());
                expectedParent = SqlServerStages.TotalParentMoney(expectedParts);
            }
            changes.Add(new(Target(h.StageId, "smr_mode"), stage.Mode, expectedStage.Mode));
            changes.Add(new(Target(h.StageId, "smr_amount"), stage.Smr, expectedStage.Smr));
            changes.Add(new(Target(h.StageId, "transport_amount"), stage.Transport, expectedStage.Transport));
        }
        if (refreshParent)
        {
            changes.Add(new(Target(h.FullId, "smr_mode"), money.Mode, SqlWriteValue.From("sum")));
            changes.Add(new(Target(h.FullId, "smr_amount"), money.Smr, SqlWriteValue.From((double)expectedParent.Smr)));
            changes.Add(new(Target(h.FullId, "transport_amount"), money.Transport, SqlWriteValue.From((double)expectedParent.Transport)));
        }
        Intent = new(operation, session, FixtureKind, changes,
            [new(Target(h.FullId, "stage_target_snapshot"), SqlWriteValue.From(original.Digest))],
            protocolEpoch: h.Epoch);
        scope = BuildScope(original, Intent);
    }

    private SqlStageTargetCommand(string nonce, Original current, Original wanted, SqlWriteIntent inverse,
        SqlTotalsArticleCommand? transportPart = null)
    {
        FixtureNonce = nonce;
        original = current;
        this.transportPart = transportPart;
        var h = current.Identity;
        // A non-null target is a signature barrier. A previously inconsistent
        // parent total must not be restored merely because it was in a receipt.
        if (wanted.Identity != h || current.Finance is not { } finance ||
            wanted.Finance is not { } prior || wanted.ArticleOwners != current.ArticleOwners ||
            current.ArticleOwners is null && (wanted.Money.HasProtectedDocuments || current.Money.HasProtectedDocuments) ||
            !wanted.Money.Mode.Equals(SqlWriteValue.From("sum")) ||
            !wanted.Money.Smr.Equals(SqlWriteValue.From((double)wanted.ParentSmr)) ||
            !wanted.Money.Transport.Equals(SqlWriteValue.From((double)wanted.ParentTransport)) ||
            !current.Money.Stages.Any(s => !s.Rest && s.Target.Value is not null))
            throw new InvalidOperationException("Нет точного обратимого независимого денежного режима.");
        expectedStage = wanted.Money.Stages.Single(s => s.Id == h.StageId);
        if (expectedStage.Mode.Value is "pos" && current.Money.Stages.Single(s=>s.Id==h.StageId).Mode.Value is not "pos")
            restorePosSmr = prior.ClientAmounts?.Stage.Totals.Smr;
        if (expectedStage.Target.Value is not null ||
            expectedStage.Mode.Value is not ("sum" or "pos" or "percent" or "systems") ||
            !finance.Systems.Select(s => (s.Id, s.Name, s.SourceSystemId))
                .SequenceEqual(prior.Systems.Select(s => (s.Id, s.Name, s.SourceSystemId))))
            throw new InvalidOperationException("Не подтверждён исходный состав систем или режим этапа.");
        if (inverse.Changes.Any(c => c.Target.Entity == SqlWriteEntity.System))
        {
            restoreSystems = prior.Systems.ToDictionary(s => s.Id, s => s.Amount);
            if (restoreSystems.Count != inverse.Changes.Count(c => c.Target.Entity == SqlWriteEntity.System))
                throw new InvalidOperationException("Нет точного состава обратной операции.");
        }
        restoring = refreshParent = true;
        expectedParent = (wanted.ParentSmr, wanted.ParentTransport);
        expectedParts = wanted.Parts;
        var dependencies = new[] { new SqlWriteExpectation(Target(h.FullId, "stage_target_snapshot"), SqlWriteValue.From(current.Digest)) };
        Intent = new(inverse.OperationId, inverse.ClientSessionId, FixtureKind, inverse.Changes,
            transportPart is null ? dependencies : dependencies.Concat(transportPart.Intent.Expectations),
            inverse.AtomicGroupId, h.Epoch);
        scope = BuildScope(current, Intent, transportPart);
    }

    private static SqlWriteScopePlan BuildScope(Original original, SqlWriteIntent intent,
        SqlTotalsArticleCommand? transportPart = null)
    {
        var h = original.Identity;
        var money = original.Money;
        var requests = SqlStageRenameCommand.IdentityScopes(h).ToList();
        requests.AddRange(MaterialTagScopes(money.MaterialTags));
        // The parent aggregate genuinely depends on every member, not the
        // rest of the database. All stage writers must share these fences.
        foreach (var id in money.Stages.Select(s => s.Id).Append(h.FullId))
            requests.Add(new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive));
        requests.Add(new(new(SqlWriteEntity.Contract, h.FullId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        requests.Add(new(new(SqlWriteEntity.Contract, h.FullId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        if (h.AgreementId is long agreement)
            requests.Add(new(new(SqlWriteEntity.Agreement, agreement, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        // All existing section, stage-allocation and finance writers take
        // the member Contract State fence at least shared. We already hold it
        // exclusively for every member because the parent aggregate depends
        // on all of them. The exact system list and all native values remain
        // in the intent/readback; thousands of additional system field locks
        // are redundant under this fence. Future system writers must honor it.
        if (transportPart is not null) requests.AddRange(transportPart.PrepareScope(transportPart.Intent).Requests);
        var scope = new SqlWriteScopePlan(requests
            .Concat(intent.Expectations.Where(e => e.Target.Entity != SqlWriteEntity.System)
                .Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Where(c => c.Target.Entity != SqlWriteEntity.System)
                .Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        if (scope.Requests.Count + 2 > SqlWriteScopeLocks.MaxRequests)
            throw new ArgumentException("Состав денежных изменений превышает допустимую область блокировок.");
        return scope;
    }

    internal static IEnumerable<SqlWriteScopeRequest> MaterialTagScopes(IReadOnlyList<TagWitness> witnesses)
    {
        foreach (var tag in witnesses)
        {
            // Blank/null forms can have no generated key. A nonempty
            // unmatched form could acquire one via creation; no tag ID
            // is available to fence that absence.
            if (tag.Id is null && (tag.Form is null or "") && tag.Key is null && tag.Rules is null && !tag.Oversized)
                continue;
            if (tag.Id is not long id || id <= 0 || string.IsNullOrEmpty(tag.Key) || tag.Oversized)
                throw new SqlWriteDependencyException("Не подтверждён точный тег расчёта материалов этапа.");
            yield return new(new(SqlWriteEntity.Tag, id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared);
        }
    }

    private const string MaterialTagColumns = ",t.id,t.[key],CASE WHEN DATALENGTH(t.rules)<=32000 THEN t.rules END," +
        "CASE WHEN DATALENGTH(t.rules)>32000 THEN 1 ELSE 0 END";

    // One bounded, set-based lookup by selected contract PKs; retain
    // the same SQL form collation and raw tag payload as the native reader.
    internal static IReadOnlyList<TagWitness> ReadContractMaterialTags(SqlConnection conn, SqlTransaction tx,
        IEnumerable<long> contracts, CancellationToken token, bool exactNativeText = false, bool protectNativeKeys = false)
    {
        var ids = contracts.Distinct().OrderBy(id => id).ToArray();
        if (ids.Length is < 1 or > 201 || ids[0] <= 0)
            throw new SqlWriteDependencyException("Некорректный состав форм этапов.");
        if (exactNativeText && ids.Length > 2 ||
            protectNativeKeys && (!exactNativeText || ids.Length != 1 || tx.IsolationLevel != IsolationLevel.ReadCommitted))
            throw new InvalidOperationException("The native tag fence requires one parent in an active write transaction.");
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        var parameters = new string[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            parameters[i] = $"@contract{i}";
            cmd.Parameters.Add(parameters[i], SqlDbType.BigInt).Value = ids[i];
        }
        // The reviewed, unfiltered unique tags.key supports a seek under the
        // calculator's native collation, including an absent blank-form key.
        var projection = exactNativeText
            ? "CONVERT(varbinary(max),c.form),t.id,CONVERT(varbinary(max),t.[key])," +
              "CASE WHEN DATALENGTH(t.rules)<=32000 THEN CONVERT(varbinary(max),t.rules) END," +
              "CASE WHEN DATALENGTH(t.rules)>32000 THEN 1 ELSE 0 END"
            : "c.form" + MaterialTagColumns;
        cmd.CommandText = "SELECT c.id," + projection +
            " FROM dbo.contracts c LEFT JOIN dbo.tags t" +
            (protectNativeKeys ? " WITH (HOLDLOCK,FORCESEEK)" : "") +
            " ON t.[key]=c.form WHERE c.id IN (" + string.Join(",", parameters) + ") ORDER BY c.id";
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var result = new TagWitness[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != ids[i])
                throw new SqlWriteDependencyException("Не подтверждён состав форм этапов.");
            result[i] = ReadMaterialTag(reader, ids[i], ReadTagText(reader, 1, exactNativeText), 2, exactNativeText);
        }
        if (reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначный состав форм этапов.");
        return Array.AsReadOnly(result);
    }

    internal static TagWitness ReadSnapshotMaterialTag(SqlConnection conn, SqlTransaction tx, long contractId,
        string? form, CancellationToken token)
    {
        using var cmd = new SqlCommand("SELECT requested.form" + MaterialTagColumns +
            " FROM (VALUES(@form)) requested(form) LEFT JOIN dbo.tags t ON t.[key]=requested.form", conn, tx);
        cmd.Parameters.Add("@form", SqlDbType.NVarChar, 64).Value = form ?? "";
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) throw new SqlWriteDependencyException("Не подтверждён тег снимка этапа.");
        var tag = ReadMaterialTag(reader, contractId, form, 1);
        if (reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначный тег снимка этапа.");
        return tag;
    }

    private static TagWitness ReadMaterialTag(System.Data.Common.DbDataReader reader, long contractId,
        string? form, int start, bool exactNativeText = false) => new(contractId, form,
        reader.IsDBNull(start) ? null : SqlInteger.ReadInt64(reader, start),
        ReadTagText(reader, start + 1, exactNativeText), ReadTagText(reader, start + 2, exactNativeText),
        reader.GetInt32(start + 3) != 0);

    private static string? ReadTagText(System.Data.Common.DbDataReader reader, int ordinal, bool exactNativeText) =>
        reader.IsDBNull(ordinal) ? null : exactNativeText
            ? DecodeRestTagText(reader.GetFieldValue<byte[]>(ordinal)) : reader.GetString(ordinal);

    private static readonly System.Text.UnicodeEncoding StrictTagEncoding = new(false, false, true);

    internal static string DecodeRestTagText(byte[] bytes)
    {
        if (bytes.Length > 32000) throw new InvalidDataException("Слишком длинное значение тега остатка.");
        try { return StrictTagEncoding.GetString(bytes); }
        catch (System.Text.DecoderFallbackException ex)
        {
            throw new InvalidDataException("Некорректный UTF-16 в форме или теге остатка.", ex);
        }
    }

    private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Contract, id, field);

    // Keep SQL-native NULL and float values in the receipt and membership
    // proof. Rounded arithmetic is only used by the shared legacy calculator.
    private static SqlWriteValue ReadMoneyText(System.Data.Common.DbDataReader reader, int col) =>
        SqlWriteValue.From(reader.IsDBNull(col) ? null : reader.GetString(col));
    private static SqlWriteValue ReadMoneyNumber(System.Data.Common.DbDataReader reader, int col) =>
        SqlWriteValue.From(reader.IsDBNull(col) ? null : (object)reader.GetDouble(col));

    internal static StageMoney ReadStageMoneyRow(System.Data.Common.DbDataReader reader) =>
        new(SqlInteger.ReadInt64(reader, 0), SqlFlag.Read(reader, 1), SqlFlag.Read(reader, 2),
            reader.IsDBNull(3) ? null : reader.GetString(3), ReadMoneyNumber(reader, 4), ReadMoneyText(reader, 5),
            ReadMoneyNumber(reader, 6), ReadMoneyNumber(reader, 7), ReadMoneyNumber(reader, 8), ReadMoneyNumber(reader, 9));

    internal static NativeMoney ReadNative(SqlConnection conn, SqlTransaction tx,
        SqlStageRenameCommand.Original h, CancellationToken token, bool expectStage = true) =>
        ReadNative(conn, tx, h.FullId, h.StageId, token, expectStage, h);

    internal static NativeMoney ReadNative(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, CancellationToken token, bool expectStage = true,
        SqlStageRenameCommand.Original? expectedOwner = null, bool captureMaterialTags = false,
        bool includeMoney = false, bool? includeFullMaterials = null,
        bool captureLifecycleTags = false, bool lifecycleHasRestDigest = false,
        bool protectWholeGroup = false)
    {
        // Preserve the calculator's SQL equality (including the database
        // collation), but compare the actual returned values ordinally.
        var parentTag = captureMaterialTags && (includeMoney || captureLifecycleTags) ? ",c.form" + MaterialTagColumns : "";
        var stageTag = captureMaterialTags ? MaterialTagColumns : "";
        var groupProtection = protectWholeGroup ? """
                    OR EXISTS(SELECT 1 FROM dbo.acts a JOIN dbo.contracts child ON child.id=a.contract_id
                        WHERE child.stage_of=@full)
                    OR EXISTS(SELECT 1 FROM dbo.contracts d JOIN dbo.contracts child ON child.id=d.base_contract_id
                        WHERE child.stage_of=@full)
                    OR EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id
                        JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts child ON child.id=sy.contract_id
                        WHERE child.stage_of=@full)
            """ : "";
        using var cmd = new SqlCommand($"""
            SELECT smr_mode,smr_amount,transport_amount,
                CASE WHEN EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id IN (@full,@stage))
                    OR EXISTS(SELECT 1 FROM dbo.contracts WHERE base_contract_id IN (@full,@stage))
                    OR EXISTS(SELECT 1 FROM dbo.act_lines al
                        JOIN dbo.positions p ON p.id=al.position_id
                        JOIN dbo.systems sy ON sy.id=p.system_id
                        WHERE sy.contract_id IN (@full,@stage))
                    {groupProtection}
                    THEN 1 ELSE 0 END,pnr_amount,smr_percent,c.object_id,c.agreement_id,c.company_id
            """ + parentTag + " FROM dbo.contracts c " +
            (parentTag.Length > 0 ? "LEFT JOIN dbo.tags t ON t.[key]=c.form " : "") + """
            WHERE c.id=@full;
            SELECT s.id,s.stage_rest,s.locked,s.form,s.stage_sum,s.smr_mode,s.smr_percent,s.smr_amount,s.transport_amount,s.pnr_amount,
                CASE WHEN s.object_id=f.object_id AND s.kind=N'kp' AND s.base_contract_id IS NULL
                    AND (s.agreement_id=f.agreement_id OR (s.agreement_id IS NULL AND f.agreement_id IS NULL))
                    AND (s.company_id=f.company_id OR (s.company_id IS NULL AND f.company_id IS NULL))
                    AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                        WHERE ml.document_id=s.id AND (f.agreement_id IS NULL OR ml.agreement_id<>f.agreement_id))
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta m
                        WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),s.id) AND m.[value] IS NOT NULL)
                    THEN 1 ELSE 0 END
            """ + stageTag + " FROM dbo.contracts s JOIN dbo.contracts f ON f.id=s.stage_of " +
            (captureMaterialTags ? "LEFT JOIN dbo.tags t ON t.[key]=s.form AND " +
                "((s.smr_mode COLLATE Latin1_General_100_BIN2=N'percent' AND LEN(s.smr_mode+N'#')=8) " +
                "OR (@money=1 AND s.id=@stage)" +
                (captureLifecycleTags ? " OR (s.stage_rest=1 AND " +
                    "((s.smr_mode COLLATE Latin1_General_100_BIN2=N'pos' AND LEN(s.smr_mode+N'#')=4) " +
                    "OR NOT EXISTS(SELECT 1 FROM dbo.contracts signed WHERE signed.stage_of=f.id " +
                    "AND ISNULL(signed.stage_rest,0)=0 AND signed.stage_sum IS NOT NULL)))" : "") + ") " : "") + """
            WHERE f.id=@full ORDER BY s.id;
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        if (captureMaterialTags) cmd.Parameters.Add("@money", SqlDbType.Bit).Value = includeMoney;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) throw new SqlWriteDependencyException("Нет полного КП для расчёта суммы этапа.");
        var mode = ReadMoneyText(reader, 0); var smr = ReadMoneyNumber(reader, 1); var transport = ReadMoneyNumber(reader, 2);
        var protectedDocuments = reader.GetInt32(3) != 0;
        var pnr = ReadMoneyNumber(reader, 4); var percent = ReadMoneyNumber(reader, 5);
        long? NullableId(int i) => reader.IsDBNull(i) ? null : SqlInteger.ReadInt64(reader, i);
        if (expectedOwner is { } owner && (NullableId(6) != owner.ObjectId ||
            NullableId(7) != owner.AgreementId || NullableId(8) != owner.CompanyId))
            throw new SqlWriteDependencyException("Изменилась принадлежность полного КП после записи этапа.");
        var parentWitness = parentTag.Length == 0 ? null : ReadMaterialTag(reader, fullId,
            reader.IsDBNull(9) ? null : reader.GetString(9), 10);
        if (reader.Read() || !reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначный состав полного КП.");
        var rows = new List<StageMoney>();
        var witnesses = new List<TagWitness>();
        var lifecycleRestTags = new List<TagWitness>();
        var seen = new HashSet<long>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count >= 200 || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.GetInt32(10) != 1)
                throw new SqlWriteDependencyException("Состав этапов вне проверенной области.");
            var row = ReadStageMoneyRow(reader);
            if (!seen.Add(row.Id)) throw new SqlWriteDependencyException("Неоднозначный тег этапа.");
            rows.Add(row);
            if (captureMaterialTags && (row.Mode.Value is "percent" || includeMoney && row.Id == stageId))
                witnesses.Add(ReadMaterialTag(reader, row.Id, row.Form, 11));
            else if (captureLifecycleTags && row.Rest)
                lifecycleRestTags.Add(ReadMaterialTag(reader, row.Id, row.Form, 11));
        }
        if (reader.NextResult() || rows.Count(s => s.Id == stageId) != (expectStage ? 1 : 0))
            throw new SqlWriteDependencyException("Этап изменил принадлежность.");
        var signed = rows.Any(s => !s.Rest && s.Target.Value is not null);
        if (captureLifecycleTags)
            witnesses.AddRange(lifecycleRestTags.Where(tag => !signed ||
                rows.Any(s => s.Id == tag.ContractId && s.Mode.Value is "pos")));
        // The complete client verification also depends on the parent's
        // actual VAT/rounding form, even when its SMR comes from signed stages.
        if (parentWitness is not null &&
            (includeMoney && fullId is >0 and <=int.MaxValue && stageId is >0 and <=int.MaxValue ||
             (captureLifecycleTags ? lifecycleHasRestDigest || rows.Any(s => s.Rest) : includeFullMaterials ?? !signed)))
            witnesses.Add(parentWitness);
        return new(mode, smr, transport, Array.AsReadOnly(rows.ToArray()), protectedDocuments)
        { ParentPnr = pnr, ParentPercent = percent, MaterialTags = witnesses.AsReadOnly() };
    }

    private static FinancialOriginal ReadFinance(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, CancellationToken token, bool captureClientAmounts = false)
    {
        // Use the exact native material basis for both the displayed total and
        // the transaction witness. Equal totals can hide compensating row changes.
        var materials = SqlServerStages.ReadExactMaterialBasis(conn, tx, [stageId], token)[stageId];
        var display = SqlServerStages.ReadStageMoneyCore(conn, tx, stageId, token, materials.Amount);
        if (display.StageId != stageId || display.FullId != fullId)
            throw new SqlWriteDependencyException("Этап изменил принадлежность.");
        return new(SqlServerStages.ReadNativeStageSystems(conn, tx, stageId, token, limit: MaxSystems),
            display, materials.Evidence)
        { ClientAmounts = captureClientAmounts ? ReadCanonicalClientAmounts(conn,tx,fullId,stageId,token) : null };
    }

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        CancellationToken token = default, bool includeMoney = false, bool captureLifecycleTags = false,
        bool financialArticles = false, bool captureClientAmounts = false)
    {
        var articleIdentity = financialArticles ? ReadArticleIdentity(conn, tx, fullId, stageId, token) : default;
        var h = financialArticles ? articleIdentity.Identity : SqlStageRenameCommand.Read(conn, tx, fullId, stageId, token);
        var money = ReadNative(conn, tx, fullId, stageId, token, expectedOwner: h,
            captureMaterialTags: true, includeMoney: includeMoney, captureLifecycleTags: captureLifecycleTags);
        var stage = money.Stages.Single(s => s.Id == stageId);
        if (stage.Rest || stage.Locked || stage.Target.Value is not null)
            throw new SqlWriteDependencyException("Сумма подписанного этапа не изменяется.");
        var parts = SqlServerStages.ReadParentMoneyParts(conn, tx, fullId, force: true)
            ?? throw new SqlWriteDependencyException("Нет расчётного состава этапов.");
        var finance = includeMoney ? ReadFinance(conn, tx, fullId, stageId, token, captureClientAmounts) : null;
        var proportional = includeMoney && !money.Stages.Any(s => !s.Rest && s.Target.Value is not null)
            ? SqlServerStages.ReadProportionalStageMoney(conn, tx, fullId, stageId) : null;
        token.ThrowIfCancellationRequested();
        return WithArticleOwners(BuildOriginal(h, money, parts, finance, proportional), articleIdentity.Owners);
    }

    private static Original BuildOriginal(SqlStageRenameCommand.Original h, NativeMoney money,
        IReadOnlyList<SqlServerStages.ParentMoneyPart> parts, FinancialOriginal? finance,
        SqlServerStages.StageMoneyRefresh? proportional = null)
    {
        var plan = SqlServerStages.TotalParentMoney(parts);
        return new(h, money, plan.Smr, plan.Transport,
            SqlActSignatureCommand.Digest(new { h, money, parts, finance, proportional, money.MaterialTags }), parts, finance, proportional);
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce, long fullId, long stageId,
        CancellationToken token = default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
        (conn, tx, ct) => Read(conn, tx, fullId, stageId, ct), token);

    internal static SqlStageTargetCommand CreateOwnedSchema32(string nonce, Original original, decimal? sum,
        Guid operation, Guid session) => new(nonce, original, sum, operation, session);

    internal static Task<Original> CaptureOwnedMoneyAsync(string cs, string nonce, long fullId, long stageId,
        CancellationToken token = default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
        (conn, tx, ct) => Read(conn, tx, fullId, stageId, ct, includeMoney: true), token);

    internal static Task<Original> CaptureOwnedArticleMoneyAsync(string cs, string nonce, long fullId, long stageId,
        CancellationToken token = default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
        (conn, tx, ct) => Read(conn, tx, fullId, stageId, ct, includeMoney: true, financialArticles: true), token);

    internal static Task<DialogOriginal> CaptureOwnedDialogAsync(string cs, string nonce, long fullId, long stageId,
        CancellationToken token = default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
            var original = Read(conn, tx, fullId, stageId, ct, includeMoney: true);
            return new DialogOriginal(original, cursor);
        }, token);

    internal static SqlStageTargetCommand CreateMoneyOwnedSchema32(string nonce, Original original,
        decimal smr, decimal transport, decimal? sum, Guid operation, Guid session,
        bool writeSmr = true, bool writeTransport = true) =>
        new(nonce, original, sum, operation, session, moneyEdit: (smr, transport, writeSmr, writeTransport));

    // Direct header/Totals input changes one native amount, not the pair
    // of rounded dialog values and never the current SMR mode. Reuse the
    // exact native money restoration DML, parent calculation and history.
    internal static SqlStageTargetCommand CreateDirectArticleOwnedSchema32(string nonce, Original original,
        SqlTotalsArticleOriginal displayed, SqlTotalsArticle article, decimal? amount, Guid operation, Guid session) =>
        CreateDirectArticleCore(nonce, original, displayed, article, SqlTotalsArticlePolicy.Prepare(article, amount),
            operation, session);

    internal static SqlStageTargetCommand CreateTransportOwnedSchema32(string nonce, Original original,
        SqlTotalsArticleOriginal displayed, decimal? cost, decimal customer, string calculationNote,
        IReadOnlyList<SqlServerCostOperations.SupplierCost> suppliers, Guid operation, Guid session,
        Guid atomicGroupId, bool preserveCalculationNote)
    {
        var transport = SqlTotalsArticleCommand.CreateStageTransportPart(nonce, displayed, operation, session,
            cost, customer, calculationNote, suppliers, atomicGroupId, preserveCalculationNote);
        var sale = transport.Intent.Changes.Single(c => c.Target == displayed.Target(SqlTotalsArticle.TransportAmount));
        return CreateDirectArticleCore(nonce, original, displayed, SqlTotalsArticle.TransportAmount, sale.Desired,
            operation, session, transport);
    }

    private static SqlStageTargetCommand CreateDirectArticleCore(string nonce, Original original,
        SqlTotalsArticleOriginal displayed, SqlTotalsArticle article, SqlWriteValue desired, Guid operation, Guid session,
        SqlTotalsArticleCommand? transportPart = null)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || !displayed.CanUseStageMoneyArticle(article) ||
            displayed.LegalOwner is not { } owner || original.Finance is not { } finance ||
            original.ArticleOwners is null && original.Money.HasProtectedDocuments)
            throw new SqlWriteDependencyException("Статья этапа недоступна для независимого ввода.");
        var h = original.Identity;
        var stage = original.Money.Stages.Single(s => s.Id == h.StageId);
        if (displayed.ContractId != h.StageId || owner.StageOf != h.FullId ||
            displayed.ProtocolEpoch != h.Epoch || displayed.ObjectId != h.ObjectId ||
            owner.AgreementId != h.AgreementId ||
            owner.AgreementVersion != h.AgreementVersion ||
            owner.CompanyId != h.CompanyId ||
            !displayed.Form.Equals(SqlWriteValue.From(stage.Form)) ||
            !displayed.SmrMode.Equals(stage.Mode) || stage.Locked || stage.Rest || stage.Target.Value is not null ||
            !displayed.Value(SqlTotalsArticle.SmrPercent).Equals(stage.Percent) ||
            !displayed.Value(SqlTotalsArticle.SmrAmount).Equals(stage.Smr) ||
            !displayed.Value(SqlTotalsArticle.TransportAmount).Equals(stage.Transport))
            throw new SqlWriteDependencyException("Показанные суммы или принадлежность этапа изменились.");
        // Do not turn a pre-existing inconsistent parent into an Undo entry
        // that could later restore incorrect derived money.
        if (!original.Money.Mode.Equals(SqlWriteValue.From("sum")) ||
            !original.Money.Smr.Equals(SqlWriteValue.From((double)original.ParentSmr)) ||
            !original.Money.Transport.Equals(SqlWriteValue.From((double)original.ParentTransport)))
            throw new SqlWriteDependencyException("Сначала сверить денежные итоги полного КП.");
        var wantedStage = article switch
        {
            SqlTotalsArticle.SmrAmount => stage with { Smr = desired },
            SqlTotalsArticle.SmrPercent => stage with { Percent = desired },
            _ => stage with { Transport = desired }
        };
        var part = original.Parts.Single(p => p.Id == h.StageId);
        var native = desired.Value is double value ? Money.FromDouble(value) : 0m;
        part = article switch
        {
            SqlTotalsArticle.SmrAmount => part with { Smr = native },
            SqlTotalsArticle.SmrPercent => part with { Smr = StageMoneyAllocation.ParentPercent(
                finance.Display.Materials, native) },
            _ => part with { Transport = native }
        };
        var parts = original.Parts.Select(p => p.Id == part.Id ? part : p).ToArray();
        var parent = SqlServerStages.TotalParentMoney(parts);
        var wantedMoney = original.Money with
        {
            Smr = SqlWriteValue.From((double)parent.Smr), Transport = SqlWriteValue.From((double)parent.Transport),
            Stages = Array.AsReadOnly(original.Money.Stages.Select(s => s.Id == stage.Id ? wantedStage : s).ToArray())
        };
        var wanted = original with { Money = wantedMoney, Parts = parts,
            ParentSmr = parent.Smr, ParentTransport = parent.Transport };
        var changes = new List<SqlWriteChange>
            {
                new(Target(h.StageId, "smr_mode"), stage.Mode, wantedStage.Mode),
                new(Target(h.StageId, "smr_amount"), stage.Smr, wantedStage.Smr),
                new(Target(h.StageId, "transport_amount"), stage.Transport, wantedStage.Transport),
                new(Target(h.FullId, "smr_mode"), original.Money.Mode, wantedMoney.Mode),
                new(Target(h.FullId, "smr_amount"), original.Money.Smr, wantedMoney.Smr),
                new(Target(h.FullId, "transport_amount"), original.Money.Transport, wantedMoney.Transport)
            };
        if (article == SqlTotalsArticle.SmrPercent)
            changes.Add(new(Target(h.StageId, "smr_percent"), stage.Percent, wantedStage.Percent));
        if (transportPart is not null)
            changes.AddRange(transportPart.Intent.Changes.Where(c => c.Target != Target(h.StageId, "transport_amount")));
        var intent = new SqlWriteIntent(operation, session, FixtureKind, changes,
            atomicGroupId: transportPart?.Intent.AtomicGroupId, protocolEpoch: h.Epoch);
        return new(nonce, original, wanted, intent, transportPart);
    }

    internal static SqlStageTargetCommand CreateSystemsOwnedSchema32(string nonce, Original original,
        IReadOnlyDictionary<long, decimal> amounts, Guid operation, Guid session, IReadOnlySet<long>? changedIds = null) =>
        new(nonce, original, null, operation, session, systemEdit: amounts, changedSystemIds: changedIds);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact stage target intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordTerminal: false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordTerminal: true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool recordTerminal)
    {
        RequireIntent(intent);
        if (parentArticlePlan is not null) return parentArticlePlan.Apply(conn, tx, intent, recordTerminal);
        var h = original.Identity;
        var current = Read(conn, tx, h.FullId, h.StageId, includeMoney: restoring || moneyEdit is not null || systemEdit is not null,
            financialArticles: original.ArticleOwners is not null, captureClientAmounts: true);
        if (current.Digest != original.Digest || current.Identity != h ||
            !current.Money.Stages.SequenceEqual(original.Money.Stages))
            throw new SqlWriteDependencyException("Состав этапов или суммы изменились после подтверждения.");
        IReadOnlyList<SqlServerStages.ParentMoneyPart>? actualParts = null;
        var financialBefore = current.ArticleOwners is { } owners
            ? ReadArticleFinancialWitness(conn, tx, h.FullId, owners.Parent, intent.Changes) : null;
        SqlTotalsArticleCommand.StageTransportPostimage? transportWritten = null;
        if (transportPart is not null)
        {
            // Existing calculator DML, no second FIFO or second stage UPDATE.
            transportWritten = transportPart.ApplyStageTransportPart(conn, tx);
            actualParts = SqlServerStages.ReadParentMoneyParts(conn, tx, h.FullId);
            if (actualParts is null || !actualParts.SequenceEqual(expectedParts))
                throw new InvalidDataException("Расчёт транспорта полного КП не подтверждён.");
            SqlServerStages.WriteParentMoney(conn, tx, h.FullId, expectedParent.Smr, expectedParent.Transport);
        }
        else if (restoring)
            actualParts = SqlServerStages.RestoreStageMoneyCore(conn, tx, h.FullId, h.StageId, expectedStage, restoreSystems,
                restorePercent: intent.Changes.Any(c => c.Target == Target(h.StageId, "smr_percent")),
                articleOwner: current.ArticleOwners?.Stage);
        else if (proportional is not null)
            SqlServerStages.ApplyProportionalStageMoney(conn, tx, h.FullId, current.Proportional!);
        else if (moneyEdit is { } edit)
            actualParts = SqlServerStages.SaveStageMoneyCore(conn, tx, h.FullId, h.StageId, edit.Smr, edit.Transport, sum,
                edit.WriteSmr, edit.WriteTransport);
        else if (systemEdit is not null)
            actualParts = SqlServerStages.SaveStageSystemsCore(conn, tx, h.FullId, h.StageId, systemEdit, changedSystemIds);
        else
        {
            if (sum is not null) SqlServerStages.WriteStageTarget(conn, tx, h.FullId, h.StageId, sum);
            if (refreshParent)
                SqlServerStages.WriteParentMoney(conn, tx, h.FullId, current.ParentSmr, current.ParentTransport);
        }
        if (current.Finance is not null && refreshParent && (actualParts is null ||
            !actualParts.SequenceEqual(expectedParts)))
            throw new InvalidDataException("Расчёт денежных итогов полного КП не подтверждён.");
        // A journal trigger is a write too. Record an exact provisional receipt
        // inside the same transaction, then use the original native validators
        // once after the INSERT. Constructing the actual receipt below proves
        // every submitted value; neither receipt escapes if any proof fails.
        if (recordTerminal)
        {
            var provisional = new SqlWriteReceipt(intent, intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            SqlWriteReceiptStore.Record(conn, tx, intent, provisional);
        }
        if (proportional is not null)
            SqlServerStages.VerifyProportionalStageMoney(conn, tx, h.FullId, current.Proportional!);

        var after = ReadNative(conn, tx, h.FullId, h.StageId, default, expectedOwner: h,
            captureMaterialTags: true, includeMoney: current.Finance is not null,
            includeFullMaterials: current.Proportional is not null);
        var expectedRows = current.Money.Stages.Select(s => s.Id == h.StageId ? expectedStage : s);
        if ((current.ArticleOwners is null ? after.HasProtectedDocuments :
                after.HasProtectedDocuments != current.Money.HasProtectedDocuments) ||
            !after.PreservesIndependentParentMoney(current.Money) ||
            !after.MaterialTags.SequenceEqual(current.Money.MaterialTags) ||
            !after.Stages.SequenceEqual(expectedRows) ||
            !after.Mode.Equals(refreshParent ? SqlWriteValue.From("sum") : current.Money.Mode) ||
            !after.Smr.Equals(refreshParent ? SqlWriteValue.From((double)expectedParent.Smr) : current.Money.Smr) ||
            !after.Transport.Equals(refreshParent ? SqlWriteValue.From((double)expectedParent.Transport) : current.Money.Transport))
            throw new InvalidDataException("Сумма этапа или пересчёт полного КП не подтверждены.");
        // SyncParentMoney calculates the parts before UPDATE of the parent.
        // A parent trigger can change calculated quantities/rates/system sums
        // without changing any contract header. Reuse the canonical projection
        // after that UPDATE, only when such calculated dependencies exist.
        if (refreshParent && after.Stages.Any(s => s.Mode.Value is "percent" or "pos" or "systems"))
        {
            var finalParts = SqlServerStages.ReadParentMoneyParts(conn, tx, h.FullId);
            if (finalParts is null || !finalParts.SequenceEqual(expectedParts))
                throw new InvalidDataException("Зависимые суммы этапов изменились после пересчёта полного КП.");
            if (actualParts is not null) actualParts = finalParts;
        }
        var savedStage = after.Stages.Single(s => s.Id == h.StageId);
        IReadOnlyDictionary<long, SqlWriteValue>? savedSystems = null;
        FinancialOriginal? confirmed = null;
        if (current.Finance is { } finance)
        {
            confirmed = ReadFinance(conn, tx, h.FullId, h.StageId, default, captureClientAmounts: true);
            var amounts = proportional?.Systems;
            var expectedSystems = finance.Systems.Select(s => restoreSystems is not null
                ? s with { Amount = restoreSystems[s.Id] }
                : systemPlan is not null ? s with { Amount = systemPlan.Terminal[s.Id] }
                : amounts is not null && amounts.TryGetValue(s.Id, out var amount)
                    ? s with { Amount = SqlWriteValue.From((double)amount) } : s).ToArray();
            if (confirmed.MaterialEvidence != finance.MaterialEvidence ||
                confirmed.Display.Materials != finance.Display.Materials || !confirmed.Systems.SequenceEqual(expectedSystems))
                throw new InvalidDataException("Не подтверждены суммы систем или зависимые документы этапа.");
            RequireCanonicalClientAmounts(finance.ClientAmounts,confirmed.ClientAmounts,savedStage,expectedSystems,
                refreshParent ? expectedParent : null,restorePosSmr);
            savedSystems = confirmed.Systems.ToDictionary(s => s.Id, s => s.Amount);
        }
        var transportAfter = transportWritten is not null
            ? transportPart!.RequireStageTransportPostimage(conn, tx, transportWritten) : null;
        if (current.ArticleOwners is { } articleOwners)
        {
            if (ReadArticleIdentity(conn, tx, h.FullId, h.StageId, default).Owners != articleOwners)
                throw new SqlWriteDependencyException("Юридическая принадлежность этапа изменилась после записи.");
            RequireArticleFinancialWitness(conn, tx, h.FullId, articleOwners.Parent, financialBefore!, intent.Changes);
        }
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected,
            c.Target.Entity == SqlWriteEntity.System ? savedSystems![c.Target.Id] :
            c.Target.Id == h.StageId ? c.Target.Field switch
            {
                "stage_sum" => savedStage.Target, "smr_mode" => savedStage.Mode, "smr_amount" => savedStage.Smr,
                "transport_amount" => savedStage.Transport, "pnr_amount" => savedStage.Pnr, "smr_percent" => savedStage.Percent,
                "transport_cost" => transportAfter!.Value(SqlTotalsArticle.TransportCost),
                "transport_note" => transportAfter!.TransportNote!,
                _ => throw new InvalidDataException("Unexpected stage receipt target.")
            } : c.Target.Field switch { "smr_mode" => after.Mode, "smr_amount" => after.Smr,
                "transport_amount" => after.Transport, _ => throw new InvalidDataException("Unexpected parent receipt target.") })));
        // Keep only the transaction's actual post-write money projection.
        // Never reconstruct history from a later UI refresh or another user's read.
        if (confirmed is not null && actualParts is not null && sum is null)
        {
            confirmedReadback = WithArticleOwners(BuildOriginal(h, after, actualParts, confirmed), current.ArticleOwners);
            confirmedTransport = transportAfter;
            confirmedBeforeClientAmounts = current.Finance!.ClientAmounts;
        }
        return receipt;
    }

    // Shared for target and lifecycle receipts, on the caller's transaction.
    // Later readback checks current contributions, not stale peer values. Lifecycle
    // Apply can also prove its projected parts so compensating drift cannot
    // pass just because the aggregate stayed the same. Sum-only needs no SQL.
    internal static void RequireCanonicalParentMoney(SqlConnection conn, SqlTransaction tx,
        long fullId, NativeMoney current, CancellationToken token,
        IEnumerable<SqlServerStages.ParentMoneyPart>? projected = null) =>
        _ = ReadCanonicalParentMoneyParts(conn,tx,fullId,current,token,projected);

    // Allocation also needs the individual contributions to rule out equal
    // totals obtained by changing someone else's stage.
    internal static IReadOnlyList<SqlServerStages.ParentMoneyPart> ReadCanonicalParentMoneyParts(
        SqlConnection conn,SqlTransaction tx,long fullId,NativeMoney current,CancellationToken token,
        IEnumerable<SqlServerStages.ParentMoneyPart>? projected=null)
    {
        if (!current.Mode.Equals(SqlWriteValue.From("sum")) ||
            !current.Stages.Any(s => !s.Rest && s.Target.Value is not null))
            throw new SqlWriteDependencyException("Изменился расчётный режим полного КП.");
        static decimal Amount(SqlWriteValue value) =>
            value.Value is double native ? Money.FromDouble(native) : 0m;
        IReadOnlyList<SqlServerStages.ParentMoneyPart> parts =
            current.Stages.Any(s => s.Mode.Value is "percent" or "pos" or "systems")
                ? SqlServerStages.ReadParentMoneyParts(conn, tx, fullId, token: token)
                    ?? throw new SqlWriteDependencyException("Нет расчётного состава этапов.")
                : current.Stages.Select(s => new SqlServerStages.ParentMoneyPart(s.Id,
                    Amount(s.Smr), Amount(s.Transport))).ToArray();
        token.ThrowIfCancellationRequested();
        var parent = SqlServerStages.TotalParentMoney(parts);
        if (projected is not null) RequireProjectedParentParts(parts, projected);
        if (!current.Smr.Equals(SqlWriteValue.From((double)parent.Smr)) ||
            !current.Transport.Equals(SqlWriteValue.From((double)parent.Transport)))
            throw new SqlWriteDependencyException("Денежные итоги полного КП не совпадают с расчётом этапов.");
        return parts;
    }

    internal static void RequireProjectedParentParts(IEnumerable<SqlServerStages.ParentMoneyPart> actual,
        IEnumerable<SqlServerStages.ParentMoneyPart> projected)
    {
        if (!actual.SequenceEqual(projected))
            throw new SqlWriteDependencyException("Изменились вклады этапов в денежные итоги полного КП.");
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (parentArticlePlan is not null) return parentArticlePlan.ReadReceiptValues(conn, tx, token);
        var h = original.Identity;
        // A newly confirmed target can lock the stage; do not use the
        // pre-edit eligibility reader to confirm the successful write.
        var current = ReadNative(conn, tx, h, token);
        if (original.ArticleOwners is { } articleOwners &&
            ReadArticleIdentity(conn, tx, h.FullId, h.StageId, token).Owners != articleOwners)
            throw new SqlWriteDependencyException("Изменился владелец подтверждённой статьи этапа.");
        var stage = current.Stages.Single(s => s.Id == h.StageId);
        if (refreshParent)
            RequireCanonicalParentMoney(conn, tx, h.FullId, current, token);
        Dictionary<long, SqlWriteValue>? systems = null;
        if (Intent.Changes.Any(c => c.Target.Entity == SqlWriteEntity.System))
        {
            var expectedSystems = (confirmedReadback?.Finance ?? original.Finance)?.Systems
                ?? throw new SqlWriteDependencyException("Нет исходных связей систем этапа.");
            var readSystems = SqlServerStages.ReadNativeStageSystems(conn, tx, h.StageId, token, limit: MaxSystems);
            if (!readSystems.Select(s => (s.Id, s.SourceSystemId))
                .SequenceEqual(expectedSystems.Select(s => (s.Id, s.SourceSystemId))))
                throw new SqlWriteDependencyException("Связи систем этапа изменились.");
            systems = readSystems.ToDictionary(s => s.Id, s => s.Amount);
        }
        var transport = transportPart?.ReadStageTransportPostimage(conn, tx, token).Articles;
        return Intent.Changes.ToDictionary(c => c.Target, c => c.Target.Entity == SqlWriteEntity.System
            ? systems!.GetValueOrDefault(c.Target.Id) ?? throw new SqlWriteDependencyException("Система этапа исчезла.")
            : c.Target.Id == h.StageId ? c.Target.Field switch
            {
                "stage_sum" => stage.Target, "smr_mode" => stage.Mode, "smr_amount" => stage.Smr,
                "transport_amount" => stage.Transport, "pnr_amount" => stage.Pnr, "smr_percent" => stage.Percent,
                "transport_cost" => transport!.Value(SqlTotalsArticle.TransportCost),
                "transport_note" => transport!.TransportNote!,
                _ => throw new InvalidDataException("Unexpected stage receipt target.")
            } : c.Target.Field switch
            {
                "smr_mode" => current.Mode, "smr_amount" => current.Smr, "transport_amount" => current.Transport,
                _ => throw new InvalidDataException("Unexpected parent receipt target.")
            });
    }

    internal SqlStageTargetCommand CreateInverse(Guid owner, SqlWriteExecutionResult result, Guid operation)
    {
        var inverse = SqlWriteUndoStep.FromConfirmed(owner, Intent, result).CreateInverse(operation, FixtureKind);
        if (parentArticlePlan is not null) return new(parentArticlePlan.CreateInverse(inverse, result.Receipt!));
        var after = confirmedReadback ?? throw new InvalidOperationException("Нет обратимого подтверждённого снимка денег этапа.");
        var transport = transportPart?.CreateStageTransportInverse(confirmedTransport ??
            throw new InvalidOperationException("Нет подтверждённого исходного транспорта этапа."), inverse);
        // Preserve the actual pre-DML canonical amount when undoing a
        // change from positional SMR to a fixed sum. No later UI draft is authority.
        var wanted=original.Finance is {} finance ? original with
            {Finance=finance with {ClientAmounts=confirmedBeforeClientAmounts}} : original;
        return new(FixtureNonce, after, wanted, inverse, transport);
    }
}
