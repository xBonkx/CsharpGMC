using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlServerNumericPasteTests
{
    [Theory]
    [InlineData("qty")]
    [InlineData("price")]
    [InlineData("purchase_price")]
    [InlineData("work_price")]
    public void NumericColumns_AcceptLargeValidInputWithoutSql(string field)
    {
        var edits = Enumerable.Range(1, 2500)
            .Select(id => new NumericPasteEdit(id, id / 10000m)).ToArray();
        Assert.Null(SqlServerDatabase.ValidateNumericPaste(1, field, edits));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(-1, -1, true)]
    [InlineData(0, -1, false)]
    [InlineData(1, -1, false)]
    [InlineData(-1, 0, false)]
    [InlineData(-1, 5000, false)]
    public void NumericPreflight_EnforcesDeclaredAndEnumeratedBounds(
        int countOffset, int actualOffset, bool accepted)
    {
        const int cap = SqlServerDatabase.MaxAtomicNumericPasteRows;
        var edits = new NumericList(cap + countOffset, cap + actualOffset);
        var error = SqlServerDatabase.ValidateNumericPaste(1, "qty", edits);
        Assert.Equal(accepted, error is null);
        Assert.Equal(countOffset > 0 ? 0 : Math.Min(edits.Count + 1, cap + actualOffset), edits.Yielded);
    }

    private sealed class NumericList(int count, int actual) : IReadOnlyList<NumericPasteEdit>
    {
        public int Count => count;
        public int Yielded { get; private set; }
        public NumericPasteEdit this[int index] => new(index + 1L, index / 10000m);

        public IEnumerator<NumericPasteEdit> GetEnumerator()
        {
            for (var index = 0; index < actual; index++)
            {
                Yielded++;
                yield return this[index];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void NumericBatch_RejectsBadIdsDuplicatesAndInvalidValues()
    {
        static string? Check(params NumericPasteEdit[] edits) =>
            SqlServerDatabase.ValidateNumericPaste(1, "price", edits);

        Assert.NotNull(Check());
        Assert.NotNull(Check(new NumericPasteEdit(0, 1m)));
        Assert.NotNull(Check(new NumericPasteEdit(1, 1m), new NumericPasteEdit(1, 2m)));
        Assert.NotNull(Check(new NumericPasteEdit(1, -1m)));
        Assert.NotNull(Check(new NumericPasteEdit(1, NumberText.MaxNumber + 1m)));
        Assert.NotNull(SqlServerDatabase.ValidateNumericPaste(0, "price",
            [new NumericPasteEdit(1, 1m)]));
        Assert.NotNull(SqlServerDatabase.ValidateNumericPaste(1, "note",
            [new NumericPasteEdit(1, 1m)]));
        Assert.NotNull(SqlServerDatabase.ValidateNumericPaste(1, "qty",
            Enumerable.Range(1, SqlServerDatabase.MaxAtomicNumericPasteRows + 1)
                .Select(id => new NumericPasteEdit(id, 1m)).ToArray()));
    }

    [Fact]
    public void ReceiptIsPreparedBeforeCommitAndOnlyOriginalBaselineAllowsScopedPaste()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerNumericPaste.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerNumericPaste.cs"));
        Assert.Contains("RequireDocumentBaseline(conn, tx", source);
        Assert.Contains("EstimateMutationScope.RequireDocument(conn, tx", source);
        var receipt = source.IndexOf("var receipt = DocumentWriteReceipt(conn, tx", StringComparison.Ordinal);
        Assert.True(receipt >= 0 && source.IndexOf("tx.Commit();", receipt, StringComparison.Ordinal) > receipt);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Work.cs"));
        Assert.Contains("_cellWriteBaselineRevision == revision", ui);
        Assert.Contains("edits, revision, baseline", ui);
        Assert.Contains("AcceptMoveReceipt(receipt)", ui);
        Assert.Contains("FillWorkFromCatalogWithReceipt", ui);
    }

    [Fact]
    public void ProductionConnection_CannotReachBatchSql()
    {
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerDatabase.SaveNumericPasteAtomic(
                "Server=.;Database=GmcSmetaProduction;Trusted_Connection=True",
                1, "price", [new NumericPasteEdit(1, 12m)], "rev"));
    }

    [Fact]
    public void ReceiptBackedWritesAndReloadDoNotReadDuplicateUndoSnapshot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        var reload = Read("EstimateView.xaml.cs");
        Assert.Contains("checkpoint = cellBaseline?.ReadbackSnapshot;", reload);
        Assert.DoesNotContain("checkpoint = SqlServerUndo.Snapshot(read", reload);
        var undo = Read("EstimateView.Undo.cs");
        Assert.Contains("_cellWriteBaselineRevision == expectedRevision", undo);
        Assert.Contains("baseline?.ReadbackSnapshot ??", undo);
        Assert.Contains("SqlServerUndo.ReadConsistent", undo);
        var work = Read("EstimateView.Work.cs");
        Assert.Equal(2, work.Split("await _writeLock.WaitWithoutBaselineAsync();", StringSplitOptions.None).Length - 1);
    }

}
