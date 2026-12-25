using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class StageMoneyAllocationTests
{
    [Fact]
    public void ParentAndStageRoundingRemainDistinctAtHalfKopeck()
    {
        Assert.Equal(1.00m, StageMoneyAllocation.RoundParent(1.005m));
        Assert.Equal(-1.00m, StageMoneyAllocation.RoundParent(-1.005m));
        Assert.Equal(1.01m, StageMoneyAllocation.Proportional(2.01m, 0.5m));
        Assert.Equal(-1.01m, StageMoneyAllocation.Proportional(-2.01m, 0.5m));
        Assert.Equal(1.00m, StageMoneyAllocation.ParentPercent(10.05m, 10m));
    }

    [Fact]
    public void SharePreservesZeroThresholdAndDoesNotClampOverAllocation()
    {
        Assert.Equal(0m, StageMoneyAllocation.Share(0m, 10m));
        Assert.Equal(0m, StageMoneyAllocation.Share(-10m, 5m));
        Assert.Equal(0m, StageMoneyAllocation.Share(0.000001m, 1m));
        Assert.Equal(0.25m, StageMoneyAllocation.Share(100m, 25m));
        Assert.Equal(1.2m, StageMoneyAllocation.Share(100m, 120m));
        Assert.Equal(-0.2m, StageMoneyAllocation.Share(100m, -20m));

        // A non-sum stage must retain its exact native SMR, mode and percent.
        var header = new SqlServerStages.StageMoneyRefreshHeader(4, SqlWriteValue.From("percent"),
            SqlWriteValue.From(7d), SqlWriteValue.From(null), SqlWriteValue.From(false),
            SqlWriteValue.From(false), SqlWriteValue.From("percent"), SqlWriteValue.From(100d),
            SqlWriteValue.From(50d), SqlWriteValue.From(20d));
        Assert.Equal(header, header.After(null));
        Assert.Equal(SqlWriteValue.From(25d), header.After(25d).Smr);
        Assert.NotEqual(header.After(null), header with { Smr = SqlWriteValue.From(0d) });
        Assert.NotEqual(header.After(25d), header.After(25d) with { Percent = SqlWriteValue.From(Math.BitIncrement(7d)) });
        Assert.NotEqual(header, header with { Mode = SqlWriteValue.From("percent ") });
        Assert.NotEqual(header, header with { FullTransport = SqlWriteValue.From(Math.BitIncrement(50d)) });
        Assert.NotEqual(header, header with { ObjectId = 5 });
    }

    [Fact]
    public void AllocationMoneyRequiresAllNativeGroupAmountsAndOnlyExactRefreshPlans()
    {
        static SqlWriteValue V(object? value) => SqlWriteValue.From(value);
        var parent = new SqlStageTargetCommand.StageMoney(1, false, false, null, V(null), V("sum"),
            V(0d), V(100d), V(50d), V(20d));
        var selected = parent with { Id = 2, Smr = V(null), Transport = V(0d), Pnr = V(0d) };
        var peer = selected with { Id = 3 };
        var rest = selected with { Id = 4, Rest = true, Locked = true };
        SqlServerStages.StageMoneyRefresh Plan(SqlStageTargetCommand.StageMoney row, double share) =>
            new(row.Id, 100d * share, 50d * share, 20d * share, null,
                new(8, row.Mode, row.Percent, row.Smr, V(row.Locked), V(row.Rest),
                    parent.Mode, parent.Smr, parent.Transport, parent.Pnr));
        var selectedPlan = Plan(selected, .25);
        var restPlan = Plan(rest, .75);
        static SqlStageTargetCommand.StageMoney Saved(SqlStageTargetCommand.StageMoney row,
            SqlServerStages.StageMoneyRefresh plan) => row with
            { Smr = SqlWriteValue.From(plan.Smr), Transport = SqlWriteValue.From(plan.Transport), Pnr = SqlWriteValue.From(plan.Pnr) };
        SqlStageTargetCommand.StageMoney[] before = [parent, selected, peer, rest];
        SqlStageTargetCommand.StageMoney[] after = [parent, Saved(selected, selectedPlan), peer, Saved(rest, restPlan)];
        var touched = new HashSet<long> { selected.Id };
        SqlServerStages.StageMoneyRefresh[] plans = [selectedPlan, restPlan];
        SqlServerStages.RequireAllocationMoney(1, touched, before, after, plans);
        foreach (var change in new[] {
            (0, parent with { Pnr = V(Math.BitIncrement(20d)) }),
            (2, peer with { Smr = V(0d) }),
            (3, after[3] with { Transport = V(0d) }) })
        {
            var bad = after.ToArray(); bad[change.Item1] = change.Item2;
            Assert.Throws<InvalidDataException>(() => SqlServerStages.RequireAllocationMoney(1, touched, before, bad, plans));
        }
        Assert.Throws<InvalidDataException>(() => SqlServerStages.RequireAllocationMoney(1, touched, before, after, [selectedPlan]));
        Assert.Throws<InvalidDataException>(() => SqlServerStages.RequireAllocationMoney(1, touched, before, after,
            [selectedPlan with { Header = selectedPlan.Header with { FullPnr = V(21d) } }, restPlan]));
        var signed = peer with { Target = V(1d) };
        SqlStageTargetCommand.StageMoney[] signedGroup = [parent, selected, signed, rest];
        SqlServerStages.RequireAllocationMoney(1, touched, signedGroup, signedGroup, []);
        Assert.Throws<InvalidDataException>(() => SqlServerStages.RequireAllocationMoney(1, touched, signedGroup, signedGroup, plans));
        Assert.Throws<InvalidDataException>(() => SqlServerStages.RequireAllocationMoney(1, touched, signedGroup,
            [parent, selected with { Smr = V(0d) }, signed, rest], []));

        var systemsParent = parent with { Mode = V("systems") };
        var systemsPlan = selectedPlan with { Smr = null,
            Header = selectedPlan.Header with { FullMode = systemsParent.Mode } };
        var systemsRestPlan = restPlan with { Smr = null,
            Header = restPlan.Header with { FullMode = systemsParent.Mode } };
        SqlServerStages.RequireAllocationMoney(1, touched, [systemsParent, selected, peer, rest],
            [systemsParent, Saved(selected, systemsPlan), peer, Saved(rest, systemsRestPlan)], [systemsPlan, systemsRestPlan]);
    }

    [Fact]
    public void SignedAllocationUsesCanonicalNativeParentWithoutRewritingFixedOrPeerParts()
    {
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var selected=new SqlStageTargetCommand.StageMoney(2,false,false,"",V(null),V("sum"),V(null),V(20d),V(5d),V(2d));
        var signed=selected with{Id=3,Target=V(101d),Locked=true,Smr=V(50d),Transport=V(10d)};
        var rest=selected with{Id=4,Rest=true,Locked=true,Smr=V(30d),Transport=V(5d)};
        var parent=new SqlStageTargetCommand.NativeMoney(V("sum"),V(100d),V(20d),[selected,signed,rest],false);
        // Sum-only canonical verification needs no provider command.
        var before=SqlStageTargetCommand.ReadCanonicalParentMoneyParts(null!,null!,1,parent,default);
        SqlServerStages.ParentMoneyPart[] expected=[new(2,20m,5m),new(3,50m,10m),new(4,30m,5m)];
        Assert.Equal(expected,before);
        Assert.Equal(before,SqlStageTargetCommand.ReadCanonicalParentMoneyParts(null!,null!,1,parent,default));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageTargetCommand.ReadCanonicalParentMoneyParts(null!,null!,1,
            parent with{Smr=V(Math.BitIncrement(100d))},default));
        // A stored parent can be stale by one kopeck even though every header
        // is unchanged; this is the same comparison used with calculated parts.
        var changed=parent with{Stages=[selected with{Smr=V(20.01d)},signed,rest]};
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageTargetCommand.ReadCanonicalParentMoneyParts(null!,null!,1,changed,default));
        // Equal aggregate from compensation is not proof of an untouched peer.
        var compensating=parent with{Stages=[selected with{Smr=V(21d)},signed with{Smr=V(49d)},rest]};
        var actual=SqlStageTargetCommand.ReadCanonicalParentMoneyParts(null!,null!,1,compensating,default);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageTargetCommand.RequireProjectedParentParts(
            actual.Where(p=>p.Id==signed.Id),before.Where(p=>p.Id==signed.Id)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageTargetCommand.ReadCanonicalParentMoneyParts(null!,null!,1,
            parent with{Mode=V("percent")},default));
    }

    [Fact]
    public void SignedAllocationCapturesExactPercentTagsAndCanonicalMoneyBeforeDmlAfterJournalAndLateReceipt()
    {
        var source=Source("SqlStageAllocationCommand.cs");
        Assert.Contains("SqlStageTargetCommand.ReadNative(conn,tx,fullId,targets[0],token,captureMaterialTags:true)",source);
        Assert.Contains("if(Group.Members.Any(m=>!m.Rest && m.HasTarget))return MaterialTags;",source);
        Assert.Contains("!independent.Stages.SequenceEqual(allocationMoney.Where(s=>s.Id!=fullId))",source);
        var apply=source[source.IndexOf("private SqlWriteReceipt ApplyCore",StringComparison.Ordinal)..
            source.IndexOf("private static long[] VerifySectionTransitions",StringComparison.Ordinal)];
        var before=apply.IndexOf("var beforeParts=current.IndependentMoney",StringComparison.Ordinal);
        var record=apply.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent",StringComparison.Ordinal);
        var dml=apply.IndexOf("SqlServerStages.ApplyScopedAllocations(",StringComparison.Ordinal);
        var after=apply.IndexOf("var afterParts=SqlStageTargetCommand.ReadCanonicalParentMoneyParts",StringComparison.Ordinal);
        Assert.True(before>=0 && record>before && dml>record && after>dml);
        Assert.Contains("SqlStageTargetCommand.RequireProjectedParentParts(afterParts.Where(p=>!touchedStages.Contains(p.Id))",apply);
        Assert.DoesNotContain("WriteParentMoney(",apply);
        var late=source[source.IndexOf("internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(",StringComparison.Ordinal)..
            source.IndexOf("internal static bool MatchesReceiptIdentity(",StringComparison.Ordinal)];
        Assert.Contains("SqlStageTargetCommand.RequireCanonicalParentMoney(conn,tx,current.Group.FullId,independent,token)",late);
    }

    [Fact]
    public void StageLifecyclePreservesIndependentNativeParentMoneyWithoutChangingIntentDigest()
    {
        static SqlWriteValue V(object? value) => SqlWriteValue.From(value);
        var before = new SqlStageTargetCommand.NativeMoney(V("sum"), V(100d), V(20d), [], false)
        { ParentPnr = V(null), ParentPercent = V(7d) };
        var allowed = before with { Smr = V(110d) };
        Assert.True(allowed.PreservesIndependentParentMoney(before));
        var pnrDrift = before with { ParentPnr = V(0d) };
        var percentDrift = before with { ParentPercent = V(Math.BitIncrement(7d)) };
        Assert.False(pnrDrift.PreservesIndependentParentMoney(before));
        Assert.False(percentDrift.PreservesIndependentParentMoney(before));
        Assert.Equal(SqlActSignatureCommand.Digest(before), SqlActSignatureCommand.Digest(pnrDrift));
        Assert.Equal(SqlActSignatureCommand.Digest(before), SqlActSignatureCommand.Digest(percentDrift));
        foreach (var file in new[] { "SqlStageTargetCommand.cs", "SqlStageDeleteCommand.cs", "SqlStageRestoreCommand.cs" })
        {
            var source = Source(file);
            var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
            Assert.True(apply >= 0);
            Assert.Contains("!after.PreservesIndependentParentMoney(", source[apply..]);
        }
        var creation = Source("SqlStageCreationCommand.cs");
        Assert.Contains("original.Rest, allocationMoney: beforeMoney", creation);
        Assert.Contains("original.Rest, distribution, beforeMoney", creation);
        var created = Source("SqlServerStages.CreatedReadback.cs");
        Assert.Contains("id=@full OR (@rest=1 AND stage_of=@full AND id<>@stage)", created);
        Assert.Contains("beforeMoney.Where(s => rest || s.Id == fullId)", created);
        Assert.Contains("SqlStageTargetCommand.ReadStageMoneyRow(r) != expected", created);
    }

    [Fact]
    public void MaterialLineHonorsFormRoundingBeforeAggregation()
    {
        Assert.Equal(0.006m, StageMoneyAllocation.MaterialLine(1m, 0.006m, false));
        Assert.Equal(0.01m, StageMoneyAllocation.MaterialLine(1m, 0.006m, true));
        Assert.Equal(-0.01m, StageMoneyAllocation.MaterialLine(-1m, 0.005m, true));
    }

    [Fact]
    public void CancelledParentMoneyReadStopsBeforeOpeningSql()
    {
        using var connection = new Microsoft.Data.SqlClient.SqlConnection();
        var token = new CancellationToken(canceled: true);
        var exception = Assert.Throws<OperationCanceledException>(() =>
            GmcSmeta.Core.Db.SqlServerStages.ReadParentMoneyParts(connection, null!, 1, token: token));
        Assert.Equal(token, exception.CancellationToken);
    }

    [Fact]
    public void StageReceiptCancellationReachesCalculatedParentReads()
    {
        var scoped = Source("SqlStageTargetCommand.cs");
        Assert.Contains("ReadParentMoneyParts(conn, tx, fullId, token: token)", scoped);
        var source = Source("SqlServerStages.MoneyRefresh.cs");
        var parent = source[source.IndexOf("internal static IReadOnlyList<ParentMoneyPart>? ReadParentMoneyParts(", StringComparison.Ordinal)..
            source.IndexOf("internal static ParentMoneyPart ProjectLifecycleRestPart(", StringComparison.Ordinal)];
        Assert.Contains("SqlReadCancellation.ExecuteReader(stageQuery, token)", parent);
        Assert.Contains("Select(s => s.Id), token)", parent);
        Assert.Contains("Select(s => (s.Id, s.Mode)), token)", parent);
        Assert.Contains("batch.ExecuteReaderAsync(token)", source);
        Assert.Contains("reader.NextResultAsync(token)", source);
        var materials = source[source.IndexOf("private static Dictionary<long, decimal> MaterialsOfMany", StringComparison.Ordinal)..];
        Assert.Contains("SqlReadCancellation.ExecuteReader(command, token)", materials);
    }

    [Fact]
    public void StageMaterialReadUsesOneCommandAndPreservesBothScopedProjections()
    {
        var source = Source("SqlServerStages.MoneyRefresh.cs");
        var method = source[source.IndexOf("private static Dictionary<long, decimal> MaterialsOfMany", StringComparison.Ordinal)..];
        Assert.Equal(1, method.Split("new SqlCommand", StringSplitOptions.None).Length - 1);
        Assert.Contains("WHERE c.id IN (", method);
        Assert.Contains("AND p.parent_id IS NULL AND p.out_of_kp=0", method);
        Assert.Contains("AddStageMoneyIds(command, ids)", method);
        Assert.Contains("Transaction = tx", method);
        Assert.Contains("if (!reader.NextResult())", method);
        Assert.Contains("StageMoneyAllocation.MaterialLine(qty, price, rules.GetValueOrDefault(id))", method);
        Assert.Contains("result[id] = Money.Round2(result[id])", method);
        Assert.Contains("MaterialsOfMany(conn, tx, eligible.Prepend(fullId))", source);
        Assert.Contains("s.stage_of=f.id AND s.object_id=f.object_id", source);
        Assert.Contains("WHERE id=@id2 AND stage_of=@full", source);
        Assert.Contains("SqlDmlCount.ExecuteBatch(conn, tx, pending)", source);
        Assert.Contains("if (pending.Count == 128) FlushWrites();", source);
        Assert.Contains("Any(count => count != 1)", source);
        Assert.Contains("ReadStageSmrMany(conn, tx, childStages", source);
        Assert.Contains("TotalParentMoney(parts)", source);
        Assert.Contains("return parts;", source);
        Assert.Contains("stages.Chunk(128)", source);
        Assert.Contains("StageMoneyAllocation.RoundParent(calculatedSmr[stage.Id])", source);
        Assert.Contains("NextResult() != (index + 1 < chunk.Length)", source);
        Assert.Contains("KsFinancialPolicy.HasRule(json, \"round_rows\")", source);
        Assert.Contains("ReadSystemMoneyForStages(conn, tx, fullId, eligible, terminal)", source);
        Assert.Contains("var plans = ReadStageMoneyRefresh(conn, tx, fullId, ids, verify);", source);
        Assert.Contains("ApplyStageMoneyRefresh(conn, tx, fullId, plans, verify && deferred is null);", source);
        Assert.Contains("if (verify) deferred?.AddRange(plans);", source);
        Assert.Contains("a.Header.After(a.Smr) != ReadStageMoneyRefreshHeader(reader, 3)", source);
        Assert.Contains("StageMoneyRefreshFrom + names", source);
        var stages = Source("SqlServerStages.cs");
        var refresh = stages.IndexOf("private static void RefreshAllocationMoneyAndRest", StringComparison.Ordinal);
        var rest = stages.IndexOf("SyncRestCore(conn, tx, fullId, restId, verifyMoney: verify, afterRestMoney: afterFinalWrite, deferredMoney: deferred);", refresh, StringComparison.Ordinal);
        var verify = stages.IndexOf("VerifyRefreshedStageMoney(conn, tx, fullId, chunk);", refresh, StringComparison.Ordinal);
        Assert.True(refresh >= 0 && rest > refresh && verify > rest);
        var allocation = Source("SqlStageAllocationCommand.cs");
        var before = allocation.IndexOf("allocationMoney: beforeMoney", StringComparison.Ordinal);
        var apply = allocation.IndexOf("SqlServerStages.ApplyScopedAllocations(", before, StringComparison.Ordinal);
        var after = allocation.IndexOf("allocationMoney: afterMoney", apply, StringComparison.Ordinal);
        var groupProof = allocation.IndexOf("SqlServerStages.RequireAllocationMoney(", after, StringComparison.Ordinal);
        Assert.True(before >= 0 && apply > before && after > apply && groupProof > after);
        Assert.Contains("ApplyStageMoneyRefresh(conn, tx, fullId, [plan], verify: false)", source);
        Assert.Contains("StageMoneyRefresh plan) => VerifyRefreshedStageMoney(conn, tx, fullId, [plan])", source);
        var money = Source("SqlServerStages.Money.cs");
        Assert.Contains("ReadStageSmrMany(conn, tx, [(stageId, mode)])", money);
        Assert.Contains("if (mode == \"pos\") smr = Money.Round2(smr)", money);
        Assert.Contains("ReadStageMoneyCore(conn, tx, stageId)", money);
        Assert.Contains("var snapshot = tx.IsolationLevel == IsolationLevel.Snapshot;", money);
        Assert.Contains("sibling.stage_of=s.stage_of", money);
        Assert.Contains("ISNULL(sibling.stage_rest,0)=0 AND sibling.stage_sum IS NOT NULL", money);
        Assert.Contains("signedInSnapshot ?? HasSignedStage(conn, tx, fullId)", money);
        Assert.Contains("ReadNativeStageSystems(conn, null, stageId)", money);
        var scoped = Source("SqlStageTargetCommand.cs");
        Assert.Contains("ReadStageMoneyCore(conn, tx, stageId, token, materials.Amount)", scoped);
        Assert.Contains("ReadNativeStageSystems(conn, tx, stageId, token", scoped);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct)", scoped);
        Assert.Contains("MaxSystems = EstimateDragPlan.MaxPositions", scoped);
        Assert.Contains("limit: MaxSystems", scoped);
        Assert.Contains("money.Stages.Select(s => s.Id).Append(h.FullId)", scoped);
        Assert.Contains("SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive", scoped);
        Assert.Contains("intent.Changes.Where(c => c.Target.Entity != SqlWriteEntity.System)", scoped);
        Assert.Contains("intent.Expectations.Where(e => e.Target.Entity != SqlWriteEntity.System)", scoped);
        Assert.Contains("RestoreStageMoneyCore(conn, tx", scoped);
        Assert.Contains("wanted.Money.Mode.Equals(SqlWriteValue.From(\"sum\"))", scoped);
        var receiptStart = scoped.IndexOf("internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(", StringComparison.Ordinal);
        Assert.True(receiptStart >= 0);
        var receiptEnd = scoped.IndexOf("internal SqlStageTargetCommand CreateInverse(", receiptStart, StringComparison.Ordinal);
        Assert.True(receiptEnd > receiptStart);
        var receipt = scoped[receiptStart..receiptEnd];
        Assert.Contains("if (refreshParent)", receipt);
        Assert.Contains("RequireCanonicalParentMoney(conn, tx, h.FullId, current, token)", receipt);
        var proofStart = scoped.IndexOf("internal static void RequireCanonicalParentMoney(", StringComparison.Ordinal);
        Assert.True(proofStart >= 0 && proofStart < receiptStart);
        var proof = scoped[proofStart..receiptStart];
        Assert.Contains("current.Stages.Any(s => s.Mode.Value is \"percent\" or \"pos\" or \"systems\")", proof);
        Assert.Contains("SqlServerStages.ReadParentMoneyParts(conn, tx, fullId, token: token)", proof);
        Assert.Contains("Amount(s.Smr), Amount(s.Transport)", proof);
        Assert.Contains("SqlServerStages.TotalParentMoney(parts)", proof);
        Assert.Contains("!current.Smr.Equals(SqlWriteValue.From((double)parent.Smr))", proof);
        Assert.Contains("!current.Transport.Equals(SqlWriteValue.From((double)parent.Transport))", proof);
        Assert.DoesNotContain("expectedParts", proof);
        Assert.True(receipt.IndexOf("RequireCanonicalParentMoney(", StringComparison.Ordinal) <
            receipt.IndexOf("return Intent.Changes.ToDictionary", StringComparison.Ordinal));
        foreach (var lifecycle in new[] { "SqlStageDeleteCommand.cs", "SqlStageRestoreCommand.cs" })
        {
            var sourceLifecycle = Source(lifecycle);
            var applyStart = sourceLifecycle.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
            Assert.True(applyStart >= 0);
            Assert.Contains("RequireCanonicalParentMoney(", sourceLifecycle[..applyStart]);
            Assert.Contains("RequireCanonicalParentMoney(", sourceLifecycle[applyStart..]);
        }
        Assert.Contains("WriteNativeStageSystemAmounts(conn, tx, stageId", money);
        Assert.Contains("return SyncParentMoney(conn, tx, fullId)", money);
        Assert.Contains("FROM dbo.act_lines al", scoped);
        Assert.Contains("sy.contract_id IN (@full,@stage)", scoped);
        Assert.Contains("scope.Requests.Count + 2 > SqlWriteScopeLocks.MaxRequests", scoped);
        Assert.Contains("amounts.Chunk(500)", Source("SqlServerStages.SystemMoney.cs"));
        foreach (var core in new[] { "SaveStageMoneyCore", "SaveStageSystemsCore" })
        {
            var start = money.IndexOf("internal static IReadOnlyList<ParentMoneyPart>? " + core, StringComparison.Ordinal);
            Assert.True(start >= 0);
            var end = money.IndexOf("\n    }", start, StringComparison.Ordinal);
            Assert.True(end > start);
            var mutation = money[start..end];
            Assert.Contains("RequireEditableStage", mutation);
            Assert.Contains("SyncParentMoney", mutation);
            Assert.DoesNotContain("BumpRevision", mutation);
            Assert.DoesNotContain("tx.Commit()", mutation);
        }
    }

    [Fact]
    public void CreateStageCopiesPercentInInsertWithoutUnusedScalarRead()
    {
        var source = Source("SqlServerStages.cs");
        var start = source.IndexOf("public static long CreateStage(", StringComparison.Ordinal);
        var end = source.IndexOf("public static SqlServerDatabase.SaveResult SetStageQty(", start, StringComparison.Ordinal);
        var method = source[start..end];
        Assert.DoesNotContain("SELECT smr_percent FROM dbo.contracts", method);
        Assert.Contains("CreateStageCore(conn, tx, fullId, fullName, out var nextNo)", method);
        Assert.DoesNotContain("INSERT dbo.contracts", method);
        var coreStart = source.IndexOf("private static long CreateStageCore(", StringComparison.Ordinal);
        var coreEnd = source.IndexOf("private static void Execute(", coreStart, StringComparison.Ordinal);
        var core = source[coreStart..coreEnd];
        Assert.Contains("c.smr_mode,c.smr_percent", core);
        Assert.Contains("SqlServerAgreements.AttachNewDocument(conn, tx, created)", core);
        Assert.Contains("CreateStageCore(conn, tx, fullId, fullName, out _)", source);
        Assert.DoesNotContain("ContractName(conn", core);
        Assert.Contains("IsolationLevel.Serializable", method);
        Assert.Contains("RequireEditableFull(conn, tx, fullId)", method);
    }

    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
    }
}
