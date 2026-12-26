using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlStageTargetCommand
{
    internal sealed record ParentArticleMaterial(long Id, decimal Amount, string Evidence);
    internal sealed record ParentArticleOriginal(SqlTotalsArticleOriginal Articles, NativeMoney Money,
        IReadOnlyList<TagWitness> Tags, IReadOnlyList<ParentArticleMaterial> Materials, string Digest);

    private readonly ParentArticlePlan? parentArticlePlan;

    private SqlStageTargetCommand(ParentArticlePlan plan)
    {
        parentArticlePlan = plan;
        FixtureNonce = plan.Nonce;
        Intent = plan.Intent;
        scope = plan.Scope;
        // Only the dedicated parent route consumes this plan. The stage
        // target/dialog constructors continue to use their existing original.
        original = null!;
        expectedStage = null!;
        expectedParts = Array.Empty<SqlServerStages.ParentMoneyPart>();
    }

    internal static Task<ParentArticleOriginal> CaptureOwnedParentMoneyAsync(string cs, string nonce,
        long fullId, SqlTotalsArticle article, CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
            (conn, tx, ct) => ReadParentArticleOriginal(conn, tx, fullId, article, ct), token);

    internal static SqlStageTargetCommand CreateParentArticleOwnedSchema32(string nonce, ParentArticleOriginal original,
        SqlTotalsArticleOriginal displayed, SqlTotalsArticle article, decimal? amount, Guid operation, Guid session)
    {
        RequireDisplayedParentArticle(original, displayed, article);
        return new(new ParentArticlePlan(nonce, original, article, SqlTotalsArticlePolicy.Prepare(article, amount),
            operation, session, Guid.NewGuid()));
    }

    internal static SqlStageTargetCommand CreateParentTransportOwnedSchema32(string nonce, ParentArticleOriginal original,
        SqlTotalsArticleOriginal displayed, decimal? cost, decimal customer, string calculationNote,
        IReadOnlyList<SqlServerCostOperations.SupplierCost> suppliers, Guid operation, Guid session,
        Guid atomicGroup, bool preserveCalculationNote)
    {
        const SqlTotalsArticle article = SqlTotalsArticle.TransportAmount;
        RequireDisplayedParentArticle(original, displayed, article);
        if (!displayed.SameTransportEvidence(original.Articles))
            throw new SqlWriteDependencyException("Показанный транспорт полного КП изменился.");
        var transport = SqlTotalsArticleCommand.CreateParentTransportPart(nonce, displayed, operation, session,
            cost, customer, calculationNote, suppliers, atomicGroup, preserveCalculationNote);
        var sale = transport.Intent.Changes.Single(c => c.Target == displayed.Target(article));
        return new(new ParentArticlePlan(nonce, original, article, sale.Desired, operation, session,
            atomicGroup, groupPart: transport));
    }

    private static void RequireDisplayedParentArticle(ParentArticleOriginal original,
        SqlTotalsArticleOriginal displayed, SqlTotalsArticle article)
    {
        if (!displayed.CanUseParentMoneyArticle(article) || !displayed.SameIdentity(original.Articles) ||
            !displayed.SameStageEditability(original.Articles) ||
            !displayed.SmrMode.Equals(original.Articles.SmrMode) ||
            !displayed.Value(article).Equals(original.Articles.Value(article)))
            throw new SqlWriteDependencyException("Показанная статья полного КП изменилась.");
    }

    internal static ParentArticleOriginal ReadParentArticleOriginal(SqlConnection conn, SqlTransaction tx, long fullId,
        SqlTotalsArticle article, CancellationToken token, SqlTotalsArticleOriginal? articles = null)
    {
        articles ??= SqlTotalsArticleOriginal.Read(conn, tx, fullId, token,
            schema32Fixture: true, includeTransportNote: true, stageGroup: true);
        if (articles.ContractId != fullId || !articles.CanUseParentMoneyArticle(article))
            throw new SqlWriteDependencyException("Полное КП больше не является исходником пропорциональных сумм.");
        // Never allow a protected child through the parent-only guard.
        var money = ReadNative(conn, tx, fullId, fullId, token, expectStage: false, protectWholeGroup: true);
        if (money.Stages.Count == 0 ||
            money.Stages.Any(s => !s.Rest && s.Target.Value is not null) ||
            !money.Mode.Equals(articles.SmrMode) ||
            !money.Smr.Equals(articles.Value(SqlTotalsArticle.SmrAmount)) ||
            !money.Transport.Equals(articles.Value(SqlTotalsArticle.TransportAmount)) ||
            !money.ParentPnr.Equals(articles.Value(SqlTotalsArticle.PnrAmount)) ||
            !money.ParentPercent.Equals(articles.Value(SqlTotalsArticle.SmrPercent)))
            throw new SqlWriteDependencyException("Состав этапов или защищённые документы полного КП изменились.");
        // Percent is calculated on the full KP. The stage calculator owns
        // its own percent/pos mode; only sum, transport and PNR are shared.
        var ids = money.Stages.Where(s => EligibleParentShare(s, article)).Select(s => s.Id)
            .Append(fullId).Order().ToArray();
        var tags = ReadContractMaterialTags(conn, tx, ids, token);
        var basis = SqlServerStages.ReadExactMaterialBasis(conn, tx, ids, token);
        var materials = Array.AsReadOnly(ids.Select(id =>
            new ParentArticleMaterial(id, basis[id].Amount, basis[id].Evidence)).ToArray());
        return new(articles, money, tags, materials, ParentSelectionDigest(articles, money, article, tags, materials));
    }

    internal static string ParentSelectionDigest(SqlTotalsArticleOriginal articles, NativeMoney money,
        SqlTotalsArticle article, IReadOnlyList<TagWitness> tags, IReadOnlyList<ParentArticleMaterial> materials) =>
        SqlActSignatureCommand.Digest(new
        {
            articles.LegalOwner, articles.Locked, money.Mode, Selected = articles.Value(article),
            Stages = money.Stages.Select(s => new
            {
                s.Id, s.Rest, s.Locked, s.Form, s.Target, s.Mode,
                Selected = EligibleParentShare(s, article) ? ParentStageValue(s, article) : null
            }), tags, materials
        });

    internal static SqlWriteValue ProjectParentShare(SqlWriteValue parent, decimal parentMaterials, decimal stageMaterials)
    {
        var amount = parent.Value is double native ? Money.FromDouble(native) : 0m;
        return SqlWriteValue.From((double)StageMoneyAllocation.Proportional(amount,
            StageMoneyAllocation.Share(parentMaterials, stageMaterials)));
    }

    private static bool EligibleParentShare(StageMoney stage, SqlTotalsArticle article) =>
        article != SqlTotalsArticle.SmrPercent && stage.Target.Value is null && (stage.Rest || !stage.Locked);

    private static SqlWriteValue ParentStageValue(StageMoney row, SqlTotalsArticle article) => article switch
    {
        SqlTotalsArticle.SmrAmount => row.Smr,
        SqlTotalsArticle.TransportAmount => row.Transport,
        SqlTotalsArticle.PnrAmount => row.Pnr,
        _ => throw new InvalidOperationException("Статья не распределяется пропорционально.")
    };

    private static StageMoney SetParentStageValue(StageMoney row, SqlTotalsArticle article, SqlWriteValue value) => article switch
    {
        SqlTotalsArticle.SmrAmount => row with { Smr = value },
        SqlTotalsArticle.TransportAmount => row with { Transport = value },
        SqlTotalsArticle.PnrAmount => row with { Pnr = value },
        _ => throw new InvalidOperationException("Статья не распределяется пропорционально.")
    };

    private static NativeMoney SetParentSourceValue(NativeMoney money, SqlTotalsArticle article, SqlWriteValue value) => article switch
    {
        SqlTotalsArticle.SmrAmount => money with { Smr = value },
        SqlTotalsArticle.SmrPercent => money with { ParentPercent = value },
        SqlTotalsArticle.TransportAmount => money with { Transport = value },
        SqlTotalsArticle.PnrAmount => money with { ParentPnr = value },
        _ => throw new InvalidOperationException("Неизвестная исходная статья полного КП.")
    };

    private static bool SameParentNative(NativeMoney before, NativeMoney after) =>
        before.Mode.Equals(after.Mode) && before.Smr.Equals(after.Smr) && before.Transport.Equals(after.Transport) &&
        before.PreservesIndependentParentMoney(after) && before.HasProtectedDocuments == after.HasProtectedDocuments &&
        before.Stages.SequenceEqual(after.Stages);

    // Compare only the actual selected dependency, not an earlier unrelated
    // article. The exact predecessor of unselected money is captured inside
    // the group transaction and must survive the terminal proof.
    private static bool SameParentSelection(ParentArticleOriginal before, ParentArticleOriginal current,
        SqlTotalsArticle article)
    {
        if (before.Digest != current.Digest || !before.Articles.SameIdentity(current.Articles) ||
            !before.Money.Mode.Equals(current.Money.Mode) ||
            !before.Articles.Value(article).Equals(current.Articles.Value(article)) ||
            before.Money.Stages.Count != current.Money.Stages.Count ||
            !before.Tags.SequenceEqual(current.Tags) || !before.Materials.SequenceEqual(current.Materials))
            return false;
        for (var i = 0; i < before.Money.Stages.Count; i++)
        {
            var a = before.Money.Stages[i];
            var b = current.Money.Stages[i];
            if (a.Id != b.Id || a.Rest != b.Rest || a.Locked != b.Locked || a.Form != b.Form ||
                !a.Target.Equals(b.Target) || !a.Mode.Equals(b.Mode) ||
                EligibleParentShare(a, article) && !ParentStageValue(a, article).Equals(ParentStageValue(b, article)))
                return false;
        }
        return true;
    }

    private static NativeMoney ProjectParentNative(NativeMoney current, long fullId,
        SqlTotalsArticle article, IReadOnlyList<SqlWriteChange> changes)
    {
        var parent = changes.Single(c => c.Target == Target(fullId, SqlTotalsArticlePolicy.Column(article)));
        var planned = changes.Where(c => c.Target.Id != fullId).ToDictionary(c => c.Target.Id, c => c.Desired);
        return SetParentSourceValue(current, article, parent.Desired) with
        {
            Stages = Array.AsReadOnly(current.Stages.Select(s => planned.TryGetValue(s.Id, out var after)
                ? SetParentStageValue(s, article, after) : s).ToArray())
        };
    }

    internal static IEnumerable<SqlWriteScopeRequest> ParentArticleScopeRequests(ParentArticleOriginal original,
        SqlTotalsArticleCommand part)
    {
        var fullId=original.Articles.ContractId;
        var requests = part.PrepareScope(part.Intent).Requests.ToList();
        foreach (var id in original.Money.Stages.Select(s => s.Id).Append(fullId))
            requests.Add(new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive));
        requests.Add(new(new(SqlWriteEntity.Contract, fullId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        requests.Add(new(new(SqlWriteEntity.Contract, fullId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        if (original.Articles.LegalOwner!.AgreementId is long agreement)
            requests.Add(new(new(SqlWriteEntity.Agreement, agreement, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        requests.AddRange(MaterialTagScopes(original.Tags));
        return requests;
    }

    internal static bool SameMixedParentTransport(ParentArticleOriginal expected,ParentArticleOriginal actual)=>
        SameParentSelection(expected,actual,SqlTotalsArticle.TransportAmount) && SameParentNative(expected.Money,actual.Money);

    internal static bool MatchesMixedParentGraph(ParentArticleOriginal parent,SqlLinkedFinancialGraph.Snapshot graph)
    {
        var id=parent.Articles.ContractId;
        if(graph.OwnerId!=id || !parent.Articles.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount) ||
            parent.Money.Stages.Count==0 || parent.Money.Stages.Any(s=>!s.Rest && s.Target.Value is not null))return false;
        bool EqualsCell(long contract,string field,SqlWriteValue value)=>graph.Cells.TryGetValue(
            new(SqlWriteEntity.Contract,contract,field),out var actual) && actual.Equals(value);
        bool Native(long contract,string field,object? value)=>EqualsCell(contract,field,SqlWriteValue.From(value));
        if(!EqualsCell(id,"smr_mode",parent.Money.Mode) || !EqualsCell(id,"smr_amount",parent.Money.Smr) ||
            !EqualsCell(id,"transport_amount",parent.Money.Transport) || !EqualsCell(id,"pnr_amount",parent.Money.ParentPnr) ||
            !EqualsCell(id,"smr_percent",parent.Money.ParentPercent))return false;
        var stages=graph.Cells.Where(c=>c.Key is {Entity:SqlWriteEntity.Contract,Field:"stage_of"} && c.Value.MatchesNative(id))
            .Select(c=>c.Key.Id).Order().ToArray();
        if(!stages.SequenceEqual(parent.Money.Stages.Select(s=>s.Id).Order()))return false;
        foreach(var stage in parent.Money.Stages)
            if(!Native(stage.Id,"stage_rest",stage.Rest) || !Native(stage.Id,"locked",stage.Locked) ||
                !Native(stage.Id,"form",stage.Form) || !EqualsCell(stage.Id,"stage_sum",stage.Target) ||
                !EqualsCell(stage.Id,"smr_mode",stage.Mode) || !EqualsCell(stage.Id,"smr_percent",stage.Percent) ||
                !EqualsCell(stage.Id,"smr_amount",stage.Smr) || !EqualsCell(stage.Id,"transport_amount",stage.Transport) ||
                !EqualsCell(stage.Id,"pnr_amount",stage.Pnr))return false;
        var expectedIds=parent.Money.Stages.Where(s=>EligibleParentShare(s,SqlTotalsArticle.TransportAmount))
            .Select(s=>s.Id).Append(id).Order().ToArray();
        if(!parent.Materials.Select(m=>m.Id).SequenceEqual(expectedIds))return false;
        var basis=SqlLinkedFinancialGraph.ProjectExactMaterialBasis(graph,expectedIds);
        return parent.Materials.All(m=>basis[m.Id]==(m.Amount,m.Evidence));
    }

    internal sealed record MixedParentTransportProjection(ParentArticleOriginal Expected,SqlWriteChange[] Shares);

    internal static MixedParentTransportProjection ProjectMixedParentTransport(ParentArticleOriginal before,
        SqlLinkedFinancialGraph.Snapshot graph,SqlLinkedFinancialGraph.Snapshot projected,SqlTotalsArticleOriginal headerAfter)
    {
        const SqlTotalsArticle article=SqlTotalsArticle.TransportAmount;
        if(!MatchesMixedParentGraph(before,graph) || !before.Articles.SameIdentity(headerAfter) ||
            !headerAfter.CanUseParentMoneyArticle(article))throw new SqlWriteDependencyException("Изменился исходный состав долей транспорта.");
        var ids=before.Materials.Select(m=>m.Id).ToArray();
        var material=SqlLinkedFinancialGraph.ProjectExactMaterialBasis(projected,ids);
        var full=before.Articles.ContractId;var after=headerAfter.Value(article);
        var sourceChanged=!before.Articles.Value(article).Equals(after);
        var members=before.Money.Stages.Where(s=>EligibleParentShare(s,article)).ToArray();
        var shares=members.Select(s=>new SqlWriteChange(Target(s.Id,"transport_amount"),s.Transport,
            sourceChanged?ProjectParentShare(after,material[full].Amount,material[s.Id].Amount):s.Transport)).ToArray();
        var all=shares.Prepend(new SqlWriteChange(headerAfter.Target(article),before.Articles.Value(article),after)).ToArray();
        var money=ProjectParentNative(before.Money,full,article,all);
        var materials=Array.AsReadOnly(ids.Select(id=>new ParentArticleMaterial(id,material[id].Amount,material[id].Evidence)).ToArray());
        var expected=new ParentArticleOriginal(headerAfter,money,before.Tags,materials,
            ParentSelectionDigest(headerAfter,money,article,before.Tags,materials));
        return new(expected,shares);
    }

    internal static void WriteMixedParentTransportShares(SqlConnection conn,SqlTransaction tx,long full,
        IReadOnlyList<SqlWriteChange> shares)=>WriteDependentShares(conn,tx,full,SqlTotalsArticle.TransportAmount,shares);

    // One concrete group operation behind the already admitted stage adapter.
    // It owns just the chosen parent scalar and its dependent native shares.
    private sealed class ParentArticlePlan
    {
        private readonly ParentArticleOriginal original;
        private readonly SqlTotalsArticle article;
        private readonly SqlTotalsArticleCommand part;
        private readonly bool canonicalAfter;
        private ParentArticleOriginal? confirmed;

        internal string Nonce { get; }
        internal SqlWriteIntent Intent { get; }
        internal SqlWriteScopePlan Scope { get; }

        internal ParentArticlePlan(string nonce, ParentArticleOriginal original, SqlTotalsArticle article,
            SqlWriteValue desired, Guid operation, Guid session, Guid group, IReadOnlyList<SqlWriteChange>? inverse = null,
            SqlTotalsArticleCommand? groupPart = null)
        {
            Nonce = nonce;
            this.original = original;
            this.article = article;
            part = groupPart ?? SqlTotalsArticleCommand.CreateParentArticlePart(nonce, original.Articles, article, desired,
                operation, session, group);
            var fullId = original.Articles.ContractId;
            var parent = part.Intent.Changes.Single(c => c.Target == original.Articles.Target(article));
            if (part.Intent.OperationId != operation || part.Intent.ClientSessionId != session ||
                part.Intent.AtomicGroupId != group || part.Intent.ProtocolEpoch != original.Articles.ProtocolEpoch ||
                !parent.Expected.Equals(original.Articles.Value(article)) || !parent.Desired.Equals(desired) ||
                part.Intent.Changes.Any(c => c.Target.Entity != SqlWriteEntity.Contract || c.Target.Id != fullId))
                throw new InvalidOperationException("Нет точной части денежной группы полного КП.");
            var materials = original.Materials.ToDictionary(m => m.Id, m => m.Amount);
            var members = original.Money.Stages.Where(s => EligibleParentShare(s, article)).ToArray();
            var inverseByTarget = inverse?.ToDictionary(c => c.Target);
            if (inverseByTarget is not null &&
                (inverseByTarget.Count != members.Length + part.Intent.Changes.Count ||
                 part.Intent.Changes.Any(c => !inverseByTarget.TryGetValue(c.Target, out var actual) || actual != c)))
                throw new InvalidOperationException("Нет точного обратного состава статьи полного КП.");
            var changes = new List<SqlWriteChange>(part.Intent.Changes);
            var planned = new Dictionary<long, SqlWriteValue>();
            foreach (var member in members)
            {
                var target = Target(member.Id, parent.Target.Field);
                var before = ParentStageValue(member, article);
                SqlWriteValue after;
                if (inverseByTarget is not null)
                {
                    if (!inverseByTarget.TryGetValue(target, out var item) || !item.Expected.Equals(before) ||
                        item.Desired.Value is not (null or double))
                        throw new InvalidOperationException("Нет точного обратного значения этапа.");
                    after = item.Desired;
                }
                else
                    after = parent.Expected.Equals(parent.Desired) ? before :
                        ProjectParentShare(desired, materials[fullId], materials[member.Id]);
                planned.Add(member.Id, after);
                changes.Add(new(target, before, after));
            }
            canonicalAfter = !parent.Expected.Equals(parent.Desired) &&
                members.All(s => planned[s.Id].Equals(ProjectParentShare(desired, materials[fullId], materials[s.Id])));
            Intent = new(operation, session, FixtureKind, changes,
                part.Intent.Expectations.Append(new(Target(fullId, "stage_parent_article_snapshot"), SqlWriteValue.From(original.Digest))),
                group, original.Articles.ProtocolEpoch);
            Scope = new(ParentArticleScopeRequests(original,part).Concat(Intent.Expectations.Select(e=>
                SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))).Concat(Intent.Changes.Select(c=>
                SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
            if (Scope.Requests.Count + 2 > SqlWriteScopeLocks.MaxRequests)
                throw new SqlWriteDependencyException("Состав денежных изменений превышает допустимую область блокировок.");
        }

        internal SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool recordTerminal)
        {
            var fullId = original.Articles.ContractId;
            var current = ReadParentArticleOriginal(conn, tx, fullId, article, default);
            if (!SameParentSelection(original, current, article))
                throw new SqlWriteDependencyException("Исходные суммы или материалы полного КП изменились.");
            var expected = ProjectParentNative(current.Money, fullId, article, intent.Changes);
            var financialBefore = ReadArticleFinancialWitness(conn, tx, fullId, current.Articles.LegalOwner!, intent.Changes);
            var written = part.ApplyParentArticlePart(conn, tx);
            WriteDependentShares(conn, tx, fullId, article, intent.Changes);
            if (recordTerminal)
                SqlWriteReceiptStore.Record(conn, tx, intent, new SqlWriteReceipt(intent,
                    intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
            // The parent article writer already proved the business audit.
            // Reuse its exact postimage after the child DML and shared journal.
            var finalArticles = part.RequireStageTransportPostimage(conn, tx, written);
            var after = ReadParentArticleOriginal(conn, tx, fullId, article, default, finalArticles);
            RequireArticleFinancialWitness(conn, tx, fullId, current.Articles.LegalOwner!, financialBefore, intent.Changes);
            if (!SameParentNative(expected, after.Money) || !current.Tags.SequenceEqual(after.Tags) ||
                !current.Materials.SequenceEqual(after.Materials))
                throw new InvalidDataException("Пропорциональные суммы или материальная база полного КП изменились после записи.");
            var values = Values(after);
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, values[c.Target])));
            confirmed = after;
            return receipt;
        }

        internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(SqlConnection conn, SqlTransaction tx,
            CancellationToken token)
        {
            var current = ReadParentArticleOriginal(conn, tx, original.Articles.ContractId, article, token);
            if (!original.Articles.SameIdentity(current.Articles))
                throw new SqlWriteDependencyException("Владелец полного КП изменился после записи.");
            if (canonicalAfter)
            {
                var amounts = current.Materials.ToDictionary(m => m.Id, m => m.Amount);
                var fullId = current.Articles.ContractId;
                var parent = current.Articles.Value(article);
                if (current.Money.Stages.Where(s => EligibleParentShare(s, article)).Any(s =>
                    !ParentStageValue(s, article).Equals(ProjectParentShare(parent, amounts[fullId], amounts[s.Id]))))
                    throw new SqlWriteDependencyException("Текущие пропорциональные суммы этапов не подтверждены.");
            }
            return Values(current);
        }

        private IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> Values(ParentArticleOriginal current)
        {
            var fullId = current.Articles.ContractId;
            var rows = current.Money.Stages.ToDictionary(s => s.Id);
            return Intent.Changes.ToDictionary(c => c.Target, c => c.Target.Id == fullId
                ? ParentReceiptValue(current.Articles, c.Target)
                : rows.TryGetValue(c.Target.Id, out var row) ? ParentStageValue(row, article)
                    : throw new SqlWriteDependencyException("Этап исчез при сверке статьи полного КП."));
        }

        private static SqlWriteValue ParentReceiptValue(SqlTotalsArticleOriginal articles, SqlWriteTarget target)
        {
            if (target == articles.TransportNoteTarget)
                return articles.TransportNote ?? throw new SqlWriteDependencyException("Нет точного примечания транспорта.");
            if (!SqlTotalsArticlePolicy.TryFind(target.Field, out var selected) || target != articles.Target(selected))
                throw new InvalidOperationException("Неверная статья квитанции полного КП.");
            return articles.Value(selected);
        }

        // For this scalar plan the terminal writer proves the exact selected
        // shares and the preserved dependencies in the same journal transaction.
        // The caller already verified this own receipt; no fresh Snapshot is adopted.
        private ParentArticleOriginal RecoverPnrPostimage(SqlWriteReceipt receipt)
        {
            if (article != SqlTotalsArticle.PnrAmount || part.Intent.Changes.Count != 1)
                throw new InvalidOperationException("Нет подтверждённого снимка статьи полного КП.");
            var articles = original.Articles.Advance(receipt);
            var changes = receipt.Changes.Select(c => new SqlWriteChange(c.Target, c.Before, c.After)).ToArray();
            var money = ProjectParentNative(original.Money, articles.ContractId, article, changes);
            return original with { Articles = articles, Money = money,
                Digest = ParentSelectionDigest(articles, money, article, original.Tags, original.Materials) };
        }

        internal ParentArticlePlan CreateInverse(SqlWriteIntent inverse, SqlWriteReceipt receipt)
        {
            var after = confirmed ?? RecoverPnrPostimage(receipt);
            var target = after.Articles.Target(article);
            var parent = inverse.Changes.Single(c => c.Target == target);
            // Restore confirmed native values, including historical NULL or
            // pre-existing unequal shares. Never calculate Undo from new inputs.
            var transport = part.Intent.Changes.Count > 1 ? part.CreateStageTransportInverse(after.Articles, inverse) : null;
            return new(Nonce, after, article, parent.Desired, inverse.OperationId, inverse.ClientSessionId,
                inverse.AtomicGroupId ?? throw new InvalidOperationException("Нет идентификатора денежной группы."),
                inverse.Changes, transport);
        }
    }

    private static void WriteDependentShares(SqlConnection conn, SqlTransaction tx, long fullId,
        SqlTotalsArticle article, IEnumerable<SqlWriteChange> changes)
    {
        // Same per-stage rounding as RefreshMoney; only the selected native
        // field is updated. Locked regular stages and unchanged rows are untouched.
        var field = SqlTotalsArticlePolicy.Column(article);
        foreach (var chunk in changes.Where(c => c.Target.Id != fullId && !c.Expected.Equals(c.Desired)).Chunk(128))
        {
            var pending = new List<SqlBatchCommand>(chunk.Length);
            foreach (var change in chunk)
            {
                if (article == SqlTotalsArticle.SmrPercent || change.Target != Target(change.Target.Id, field))
                    throw new InvalidOperationException("Неверная зависимая статья этапа.");
                var cmd = new SqlBatchCommand("UPDATE dbo.contracts SET [" + field + "]=@after " +
                    "WHERE id=@id AND stage_of=@full AND stage_sum IS NULL AND (stage_rest=1 OR locked=0) " +
                    "AND ([" + field + "]=@before OR ([" + field + "] IS NULL AND @before IS NULL));");
                cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
                cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
                cmd.Parameters.Add("@before", SqlDbType.Float).Value = change.Expected.Value ?? DBNull.Value;
                cmd.Parameters.Add("@after", SqlDbType.Float).Value = change.Desired.Value ?? DBNull.Value;
                pending.Add(cmd);
            }
            if (SqlDmlCount.ExecuteBatch(conn, tx, pending).Any(count => count != 1))
                throw new SqlWriteDependencyException("Пропорциональная статья этапа изменилась до записи.");
        }
    }
}
