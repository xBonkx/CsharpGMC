using System.Data;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class StageProportionalTerminalTests
{
    [Fact]
    public void LinkedMoneyChangesWithoutLosingSourceIdentity()
    {
        var before = new SqlServerStages.StageSystemMoneyWitness(42, SqlWriteValue.From(null));
        var after = SqlServerStages.ProjectStageSystemMoneyWitness(before, 0m);
        Assert.Equal(42L, after.SourceId);
        Assert.Equal(SqlWriteValue.From(0d), after.Amount);
        Assert.NotEqual(before, after);
        Assert.NotEqual(after, after with { SourceId = 43 });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(17.00000123d)]
    public void UnlinkedSystemKeepsExactNativeAmount(double? native)
    {
        var before = new SqlServerStages.StageSystemMoneyWitness(null, SqlWriteValue.From(native));
        Assert.Equal(before, SqlServerStages.ProjectStageSystemMoneyWitness(before, null));
    }

    [Fact]
    public void MissingActualSourceAndUnplannedWriteBothFailClosed()
    {
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerStages.ProjectStageSystemMoneyWitness(
            new(42, SqlWriteValue.From(0d)), null));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerStages.ProjectStageSystemMoneyWitness(
            new(null, SqlWriteValue.From(0d)), 10m));
    }

    [Fact]
    public void TerminalSystemProjectionProvesNativeLinksAndUntouchedAmounts()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "src", "GmcSmeta.Core", "Db");
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); !Directory.Exists(path); dir = dir.Parent!)
        {
            if (dir.Parent is null) throw new DirectoryNotFoundException("Repository sources not found.");
            path = Path.Combine(dir.FullName, "src", "GmcSmeta.Core", "Db");
        }

        var refresh = File.ReadAllText(Path.Combine(path, "SqlServerStages.MoneyRefresh.cs"));
        Assert.Contains("SELECT contract_id,id,stage_sys_src,smr_amount FROM dbo.systems", refresh);
        Assert.Contains("expectedSystem != ReadStageSystemMoneyWitness(reader, 2)", refresh);
        Assert.Contains("byStage.Value.Count", refresh);
        Assert.Contains("systems.Add(fullId, source ??", refresh);
        Assert.Contains("names + \",@full\"", refresh);
        var systemMoney = File.ReadAllText(Path.Combine(path, "SqlServerStages.SystemMoney.cs"));
        Assert.Contains("terminal?[fullId].Add(id, ReadStageSystemMoneyWitness(reader, 2));", systemMoney);
        var target = File.ReadAllText(Path.Combine(path, "SqlStageTargetCommand.cs"));
        Assert.Contains("terminal.Count != finance.Systems.Count", target);
        Assert.Contains("if (systems.TryGetValue(system.Id, out var amount))", target);
        Assert.Contains("amounts.TryGetValue(s.Id, out var amount)", target);
        Assert.Contains("ReadExactMaterialBasis(reader", refresh);
        Assert.Contains("MaterialBasisSql(materialNames)", refresh);
        Assert.Contains("plan.SourceMaterials != materialBasis[fullId].Evidence", refresh);
    }

    [Fact]
    public void MaterialBasisDistinguishesCompensatingRowsNativeNullAndRawRules()
    {
        var before = Basis(2d, 3d, null);
        var sameSum = Basis(1d, 6d, null);
        Assert.Equal(before.Amount, sameSum.Amount);
        Assert.NotEqual(before.Evidence, sameSum.Evidence);
        Assert.NotEqual(Basis(null, 3d, null).Evidence, Basis(0d, 3d, null).Evidence);
        Assert.NotEqual(Basis(2d, 3d, [0x00, 0xd8], calculate: false).Evidence,
            Basis(2d, 3d, [0xfd, 0xff], calculate: false).Evidence);
        Assert.Throws<InvalidDataException>(() => Basis(2d, 3d, [0x00, 0xd8]));
        Assert.NotEqual(before.Evidence, Basis(2d, 3d, null, position: 13).Evidence);
        Assert.NotEqual(before.Evidence, Basis(2d, 3d, null, system: 14).Evidence);
        Assert.Equal(before.Evidence, Basis(2d, 3d, null, calculate: false).Evidence);
        var rules = System.Text.Encoding.Unicode.GetBytes("{\"round_rows\":true}");
        Assert.Equal(2.48m, Basis(1.235d, 1d, rules, second: true).Amount);
        Assert.Equal(2.47m, Basis(1.235d, 1d, null, second: true).Amount);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void MaterialBasisRejectsDuplicatesWrongOrderAndOverlongRules(bool duplicate, bool reverse, bool longRules)
    {
        Assert.Throws<InvalidDataException>(() => Basis(2d, 3d, null, second: duplicate || reverse,
            duplicate: duplicate, reverse: reverse, longRules: longRules));
    }

    [Fact]
    public void LinkedPriceProofChecksExactPostimageAndRetainsOtherOperands()
    {
        var before = Basis(2d, 3d, null);
        var witness = new SqlServerStages.LinkedMaterialPriceWitness(12, SqlWriteValue.From(3d), SqlWriteValue.From(5d));
        var projected = Basis(2d, 5d, null, priceWitness: witness);
        Assert.Equal(10m, projected.Amount);
        Assert.Equal(before.Evidence, projected.Evidence);
        Assert.NotEqual(before.Evidence, Basis(3d, 5d, null, priceWitness: witness).Evidence);
        Assert.NotEqual(before.Evidence, Basis(2d, 5d, null, system: 99, priceWitness: witness).Evidence);
        Assert.Throws<InvalidDataException>(() => Basis(2d, 4d, null, priceWitness: witness));
        Assert.Throws<InvalidDataException>(() => Basis(2d, 5d, null, position: 99, priceWitness: witness));
        Assert.Throws<InvalidDataException>(() => Basis(2d, 0d, null,
            priceWitness: witness with { Actual = SqlWriteValue.From(null) }));
        Assert.NotEqual(before.Evidence, Basis(2d, 5d, null,
            priceWitness: witness with { Anchor = SqlWriteValue.From(null) }).Evidence);
        var guarded = witness with { Baseline = before.Evidence };
        Assert.Equal(projected, Basis(2d, 5d, null, priceWitness: guarded));
        Assert.Throws<InvalidDataException>(() => Basis(3d, 5d, null, priceWitness: guarded));
        var differentTag = System.Text.Encoding.Unicode.GetBytes("{\"round_rows\":true}");
        Assert.Throws<InvalidDataException>(() => Basis(2d, 5d, differentTag, priceWitness: guarded));
    }

    private static (decimal Amount, string Evidence) Basis(double? qty, double price, byte[]? rules,
        long position = 12, long system = 11, bool calculate = true, bool second = false,
        bool duplicate = false, bool reverse = false, bool longRules = false,
        SqlServerStages.LinkedMaterialPriceWitness? priceWitness = null)
    {
        static DataTable Columns(params Type[] types)
        {
            var table = new DataTable();
            foreach (var type in types) table.Columns.Add(null, type);
            return table;
        }
        var tags = Columns(typeof(long), typeof(byte[]), typeof(long), typeof(byte[]), typeof(byte[]), typeof(int));
        tags.Rows.Add(42L, new byte[] { 65, 0 }, 7L, new byte[] { 65, 0 },
            (object?)rules ?? DBNull.Value, longRules ? 1 : 0);
        tags.Rows.Add(43L, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, 0);
        var rows = Columns(typeof(long), typeof(long), typeof(long), typeof(double), typeof(double));
        rows.Rows.Add(42L, position, system, (object?)qty ?? DBNull.Value, price);
        if (second) rows.Rows.Add(42L, duplicate ? position : reverse ? position - 1 : position + 1,
            system, (object?)qty ?? DBNull.Value, price);
        using var reader = new DataTableReader([tags, rows]);
        var result = SqlServerStages.ReadExactMaterialBasis(reader, [43L, 42L], calculate,
            priceWitnesses: priceWitness is null ? null : new Dictionary<long, SqlServerStages.LinkedMaterialPriceWitness> { [42L] = priceWitness });
        Assert.Equal(0m, result[43L].Amount);
        return result[42L];
    }

    [Fact]
    public void IndependentStageFinanceUsesExactMaterialBasisBeforeAndAfterJournal()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlStageTargetCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var finance = source[source.IndexOf("private static FinancialOriginal ReadFinance(", StringComparison.Ordinal)..
            source.IndexOf("internal static Original Read(", StringComparison.Ordinal)];
        Assert.Contains("ReadExactMaterialBasis(conn, tx, [stageId], token)[stageId]", finance);
        Assert.Contains("ReadStageMoneyCore(conn, tx, stageId, token, materials.Amount)", finance);
        Assert.Contains("display, materials.Evidence", finance);
        Assert.Contains("parts, finance, proportional, money.MaterialTags", source);
        var apply = source[source.IndexOf("private SqlWriteReceipt ApplyCore(", StringComparison.Ordinal)..
            source.IndexOf("internal static void RequireCanonicalParentMoney(", StringComparison.Ordinal)];
        var record = apply.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, provisional);", StringComparison.Ordinal);
        var proof = apply.IndexOf("confirmed.MaterialEvidence != finance.MaterialEvidence", StringComparison.Ordinal);
        var receipt = apply.IndexOf("var receipt = new SqlWriteReceipt", StringComparison.Ordinal);
        Assert.True(record >= 0 && proof > record && receipt > proof);
        var money = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlServerStages.Money.cs"));
        Assert.Contains("exactMaterials ?? MaterialsOf(conn, tx, stageId)", money);
    }

    [Fact]
    public void StageTransportUsesOneOuterIntentAndVerifiesAfterJournal()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlStageTargetCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var apply = source[source.IndexOf("private SqlWriteReceipt ApplyCore(", StringComparison.Ordinal)..
            source.IndexOf("internal static void RequireCanonicalParentMoney(", StringComparison.Ordinal)];
        var part = apply.IndexOf("transportPart.ApplyStageTransportPart(conn, tx)", StringComparison.Ordinal);
        var parent = apply.IndexOf("SqlServerStages.WriteParentMoney(conn, tx, h.FullId, expectedParent.Smr", StringComparison.Ordinal);
        var record = apply.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, provisional);", StringComparison.Ordinal);
        var proof = apply.IndexOf("RequireStageTransportPostimage(conn, tx, transportWritten)", StringComparison.Ordinal);
        Assert.True(part >= 0 && parent > part && record > parent && proof > record);
        Assert.Contains("else if (restoring)", apply);
        Assert.Contains("changes.AddRange(transportPart.Intent.Changes.Where", source);
        Assert.Contains("dependencies.Concat(transportPart.Intent.Expectations)", source);
        Assert.Contains("transportPart.PrepareScope(transportPart.Intent).Requests", source);
        Assert.Contains("transportPart?.CreateStageTransportInverse(confirmedTransport", source);
        var totals = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlTotalsArticleCommand.cs"));
        Assert.Contains("Транспорт этапа требует атомарного пересчёта полного КП.", totals);
        Assert.Contains("!current.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount)", totals);
        Assert.Contains("requireStageTransportKind: stageTransportPart", totals);
        Assert.Contains("Constituent write adapter is not admitted", totals);
        Assert.Contains("written.Discount.Equals(observed.Discount)", totals);
        Assert.Contains("!before.Value(article).Equals(after.Value(article))", totals);
        Assert.Contains("VerifyTransportSupplierBasis(conn, tx);", totals);
    }

    [Theory]
    [InlineData(100d, 10, 3, 30d)]
    [InlineData(null, 10, 3, 0d)]
    [InlineData(100d, 0, 3, 0d)]
    [InlineData(10d, 3, 1, 3.33d)]
    public void ParentArticleUsesCanonicalStageShare(double? native, int materials, int stageMaterials, double expected)
    {
        Assert.Equal(SqlWriteValue.From(expected), SqlStageTargetCommand.ProjectParentShare(
            SqlWriteValue.From(native.HasValue ? (object)native.Value : null), materials, stageMaterials));
    }

    [Fact]
    public void ParentArticleHasOneGroupAndExactTerminalProof()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlStageTargetCommand.ParentArticle.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var apply = source[source.IndexOf("internal SqlWriteReceipt Apply(", StringComparison.Ordinal)..
            source.IndexOf("internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(", StringComparison.Ordinal)];
        var parent = apply.IndexOf("part.ApplyParentArticlePart(conn, tx)", StringComparison.Ordinal);
        var children = apply.IndexOf("WriteDependentShares(conn, tx, fullId, article", StringComparison.Ordinal);
        var journal = apply.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent", StringComparison.Ordinal);
        var proof = apply.IndexOf("part.RequireStageTransportPostimage(conn, tx, written)", StringComparison.Ordinal);
        Assert.True(parent >= 0 && children > parent && journal > children && proof > journal);
        Assert.Contains("protectWholeGroup: true", source);
        Assert.Contains("ReadExactMaterialBasis(conn, tx, ids, token)", source);
        Assert.Contains("!current.Materials.SequenceEqual(after.Materials)", apply);
        Assert.Contains("SameParentSelection(original, current, article)", apply);
        Assert.Contains("ProjectParentNative(current.Money, fullId, article, intent.Changes)", apply);
        Assert.DoesNotContain("SameParentNative(original.Money, current.Money)", apply);
        Assert.Contains("stage.Target.Value is null && (stage.Rest || !stage.Locked)", source);
        Assert.Contains("!c.Expected.Equals(c.Desired)).Chunk(128)", source);
        Assert.Contains("inverse.Changes", source);
        Assert.Contains("SqlWriteScopeRole.Aggregate", source);
        var db = Path.GetDirectoryName(Path.Combine(root.FullName, relative))!;
        var totals = File.ReadAllText(Path.Combine(db, "SqlTotalsArticleCommand.ParentGroup.cs"));
        Assert.Contains("StageGroup && !StageGroupAllocated && !StageHasTarget && !LegalHasActs", totals);
        Assert.Contains("parentArticlePart: true", totals);
        Assert.Contains("CreateParentTransportPart", totals);
        Assert.Contains("part.CreateStageTransportInverse(after.Articles, inverse)", source);
        Assert.Contains("ParentReceiptValue(current.Articles, c.Target)", source);
        var dispatcher = File.ReadAllText(Path.Combine(db, "SqlStageTargetCommand.cs"));
        Assert.Contains("parentArticlePlan.Apply(conn, tx, intent, recordTerminal)", dispatcher);
        Assert.Contains("parentArticlePlan.ReadReceiptValues(conn, tx, token)", dispatcher);
        Assert.Contains("SqlWriteUndoStep.FromConfirmed(owner, Intent, result)", dispatcher);
        Assert.Contains("parentArticlePlan.CreateInverse(inverse, result.Receipt!)", dispatcher);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs"));
        Assert.Contains("original.CanUseParentMoneyArticle(article)", ui);
        Assert.Contains("SqlStageTargetCommand.CaptureOwnedParentMoneyAsync(connection, nonce, contract, article)", ui);
        Assert.Contains("SqlStageTargetCommand.CreateParentArticleOwnedSchema32(nonce, parent, original,", ui);
    }

    [Fact]
    public void ExecutorUsesSingleStagePostimageAfterProvisionalJournal()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlStageTargetCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var apply = source[source.IndexOf("private SqlWriteReceipt ApplyCore(", StringComparison.Ordinal)..
            source.IndexOf("internal static void RequireCanonicalParentMoney(", StringComparison.Ordinal)];
        var dml = apply.IndexOf("SqlServerStages.ApplyProportionalStageMoney(", StringComparison.Ordinal);
        var record = apply.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, provisional);", StringComparison.Ordinal);
        var basis = apply.IndexOf("SqlServerStages.VerifyProportionalStageMoney(", StringComparison.Ordinal);
        var native = apply.IndexOf("var after = ReadNative(", StringComparison.Ordinal);
        var history = apply.IndexOf("confirmedReadback = BuildOriginal(", StringComparison.Ordinal);
        Assert.True(dml >= 0 && record > dml && basis > record && native > basis && history > native);
        Assert.Single(apply.Split("VerifyProportionalStageMoney(", StringSplitOptions.None).Skip(1));
        Assert.Single(apply.Split("var after = ReadNative(", StringSplitOptions.None).Skip(1));
        Assert.Contains("new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)", apply);
        var db = Path.GetDirectoryName(Path.Combine(root.FullName, relative))!;
        var money = File.ReadAllText(Path.Combine(db, "SqlServerStages.MoneyRefresh.cs"));
        Assert.Contains("ApplyStageMoneyRefresh(conn, tx, fullId, [plan], verify: false);", money);
        var executor = File.ReadAllText(Path.Combine(db, "SqlWriteExecutor.cs"));
        Assert.Contains("if (adapter is SqlStageTargetCommand stageTarget)", executor);
        Assert.Contains("Recorded(stageTarget.ApplyAndRecord(conn, tx, intent))", executor);
    }
}
