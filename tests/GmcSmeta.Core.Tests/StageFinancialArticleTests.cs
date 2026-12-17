using System.Reflection;
using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class StageFinancialArticleTests
{
    private static DataTable Table(int columns, params int[] textColumns)
    {
        var table = new DataTable();
        for (var i = 0; i < columns; i++) table.Columns.Add("c" + i, textColumns.Contains(i) ? typeof(string) : typeof(double));
        return table;
    }

    private static string Witness(double? quantity = 2d, string formula = "=1+1", string? note = "note",
        string? metadata = "{}", bool signed = false, double actOwner = 10d, bool omitLine = false,
        double cost = 1d)
    {
        var header = Table(22, 15, 21);
        var values = Enumerable.Repeat<object>(1d, 22).ToArray();
        values[1] = actOwner; values[6] = signed ? 1d : 0d;
        values[15] = (object?)note ?? DBNull.Value; values[21] = "{}";
        header.Rows.Add(values);
        var lines = Table(8, 4);
        if (!omitLine) lines.Rows.Add(1d, 1d, 11d, (object?)quantity ?? DBNull.Value, formula, 3d, 4d, actOwner);
        var rates = Table(8, 7); rates.Rows.Add(10d, 0d, cost, 2d, 3d, 4d, 5d, "stage note");
        var meta = new DataTable(); meta.Columns.Add("key", typeof(string)); meta.Columns.Add("value", typeof(string));
        if (metadata is not null) meta.Rows.Add("initial", metadata);
        using var reader = new DataTableReader([header, lines, rates, meta]);
        return SqlStageTargetCommand.ReadArticleFinancialWitness(reader, true);
    }

    [Fact]
    public void NativePeerWitnessDistinguishesOwnershipSignatureNullFormulaAndMetadata()
    {
        var before = Witness();
        Assert.Equal(before, Witness());
        Assert.NotEqual(before, Witness(actOwner: 12d));
        Assert.NotEqual(before, Witness(signed: true));
        Assert.NotEqual(before, Witness(formula: "=2"));
        Assert.NotEqual(Witness(quantity: null), Witness(quantity: 0d));
        Assert.NotEqual(before, Witness(metadata: "{} "));
        Assert.NotEqual(Witness(metadata: "\ud800"), Witness(metadata: "\ufffd"));
        Assert.NotEqual(before, Witness(cost: Math.BitIncrement(1d)));
        Assert.NotEqual(Witness(metadata: null), Witness(metadata: ""));
        Assert.NotEqual(before, Witness(omitLine: true));
        Assert.NotEqual(Witness(note: null), Witness(note: ""));
        var longNote = new string('n', 100_000);
        Assert.NotEqual(Witness(note: longNote), Witness(note: longNote + " "));
    }

    [Fact]
    public void NativePeerWitnessRejectsIncompleteResultAndHonorsCancellation()
    {
        using var incomplete = new DataTableReader([Table(22, 15, 21), Table(8, 4)]);
        Assert.Throws<InvalidDataException>(() => SqlStageTargetCommand.ReadArticleFinancialWitness(incomplete, false));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        using var reader = new DataTableReader([Table(22), Table(8), Table(8)]);
        Assert.Throws<OperationCanceledException>(() => SqlStageTargetCommand.ReadArticleFinancialWitness(reader, false, cancelled.Token));
    }

    [Theory]
    [InlineData("kp", false)]
    [InlineData("kp", true)]
    [InlineData("main", true)]
    [InlineData("dop", true)]
    public void ArticleCapabilityUsesLegalOwnerAndSignatureInsteadOfAbsenceOfActs(string parentKind, bool acts)
    {
        var epoch = Guid.NewGuid();
        var owner = new SqlSectionIdentity(11, 20, epoch, "DNS", "kp", 1, 2, null, "",
            "version", "", "main", false, true, 10, parentKind);
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        var ctor = typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        SqlTotalsArticleOriginal Original(bool locked, bool target) => (SqlTotalsArticleOriginal)ctor.Invoke(
            [11L, 20L, epoch, SqlWriteValue.From("DNS"), values, SqlWriteValue.From(locked),
                SqlWriteValue.From("sum"), true, SqlWriteValue.From(""), owner, acts, true, true, target]);
        Assert.True(Original(false, false).CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount));
        Assert.True(Original(false, false).CanUseStageMoneyArticle(SqlTotalsArticle.SmrAmount));
        Assert.False(Original(true, false).CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount));
        Assert.False(Original(false, true).CanUseStageMoneyArticle(SqlTotalsArticle.SmrAmount));
        Assert.Throws<SqlWriteDependencyException>(() => Original(false, false).RequireEditable([SqlTotalsArticle.SmrAmount]));
    }

    [Theory]
    [InlineData("kp")]
    [InlineData("main")]
    [InlineData("dop")]
    public void LinkedPercentArticleKeepsStoredNativeMoneyAndUsesCanonicalParentContribution(string kind)
    {
        SqlWriteValue N(object? value) => SqlWriteValue.From(value);
        var epoch = Guid.NewGuid();
        var child = new SqlSectionIdentity(11, 20, epoch, "dns", "kp", null, 2, null, "",
            "version", "", "main", false, true, 10, kind, kind == "dop" ? 9L : null);
        var parent = child with { ContractId = 10, Kind = kind, StageOf = null, ParentKind = null,
            BaseContractId = child.ParentBaseId, ParentBaseId = null };
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => N(null)).ToArray();
        values[(int)SqlTotalsArticle.SmrAmount] = N(99d); // historical native storage, not the calculated 4
        values[(int)SqlTotalsArticle.SmrPercent] = N(20d);
        var displayed = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
                [11L, 20L, epoch, N("dns"), values, N(false), N("percent"), true, N(""), child, true, true, true, false]);
        var stage = new SqlStageTargetCommand.StageMoney(11, false, false, "dns", N(null), N("percent"), N(20d), N(99d), N(null), N(7d));
        var signed = new SqlStageTargetCommand.StageMoney(12, false, false, "dns", N(123d), N("sum"), N(null), N(10d), N(2d), N(null));
        var money = new SqlStageTargetCommand.NativeMoney(N("sum"), N(14d), N(2d), [stage, signed], true);
        var finance = new SqlStageTargetCommand.FinancialOriginal([], new(11, 10, "stage", "percent", 4m, 0m, 20m,
            null, true, false, false), "exact-materials");
        var original = new SqlStageTargetCommand.Original(new(epoch, 20, 10, 11, "parent", "stage", 2, "version", null),
            money, 14m, 2m, "original", [new(11, 4m, 0m), new(12, 10m, 2m)], finance, null)
            { ArticleOwners = new(child, parent) };
        var command = SqlStageTargetCommand.CreateDirectArticleOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            displayed, SqlTotalsArticle.SmrPercent, 30m, Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(N(16d), command.Intent.Changes.Single(c => c.Target.Id == 10 && c.Target.Field == "smr_amount").Desired);
        Assert.Equal(N(30d), command.Intent.Changes.Single(c => c.Target.Id == 11 && c.Target.Field == "smr_percent").Desired);
        Assert.DoesNotContain(command.Intent.Changes, c => c.Target.Id == 12);
        Assert.All(command.Intent.Changes.Where(c => c.Target.Id == 11 && c.Target.Field != "smr_percent"),
            c => Assert.Equal(c.Expected, c.Desired));
    }

    [Fact]
    public void GroupArticleProofSurroundsAllDmlAndTheJournal()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "GmcSmeta.Core"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string Source(string name) => File.ReadAllText(Path.Combine(dir!.FullName, "src", "GmcSmeta.Core", "Db", name));
        var source = Source("SqlStageTargetCommand.cs");
        Assert.Contains("financialArticles: original.ArticleOwners is not null", source);
        Assert.Contains("RequireArticleFinancialWitness(conn, tx", source);
        var parent = Source("SqlStageTargetCommand.ParentArticle.cs");
        var begin = parent.IndexOf("var financialBefore = ReadArticleFinancialWitness", StringComparison.Ordinal);
        var dml = parent.IndexOf("part.ApplyParentArticlePart", begin, StringComparison.Ordinal);
        var journal = parent.IndexOf("SqlWriteReceiptStore.Record", dml, StringComparison.Ordinal);
        var proof = parent.IndexOf("RequireArticleFinancialWitness", journal, StringComparison.Ordinal);
        Assert.True(begin >= 0 && dml > begin && journal > dml && proof > journal);
    }
}
