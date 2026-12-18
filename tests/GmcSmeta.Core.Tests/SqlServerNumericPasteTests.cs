using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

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
    public void TwoRootSalePricesHaveOneReceiptAndUndoOnlyTheirOwnValues()
    {
        var epoch = Guid.NewGuid();
        var owner = Guid.NewGuid();
        SqlScopedNumericCell Root(long id, double? price, string? formula)
        {
            // The native identity is normally made by SqlDataReader. Everything after it is production code.
            var type = typeof(SqlNoteWriteBaseline);
            var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            void Set(string key, object value) => type.GetField($"<{key}>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(identity, value);
            Set(nameof(identity.Schema32Fixture), true); Set(nameof(identity.ProtocolEpoch), epoch);
            Set(nameof(identity.ContractId), 12L); Set(nameof(identity.ObjectId), 13L);
            Set(nameof(identity.SystemId), 14L); Set(nameof(identity.PositionId), id);
            Set(nameof(identity.Field), "note"); Set(nameof(identity.Name), SqlWriteValue.From("Фланец"));
            Set(nameof(identity.Unit), SqlWriteValue.From("шт")); Set(nameof(identity.CatalogId), SqlWriteValue.From(null));
            Set(nameof(identity.Form), SqlWriteValue.From(null));
            return new(identity, SqlPositionNumericField.SalePrice, SqlWriteValue.From(price), SqlWriteValue.From(formula));
        }
        var originals = new[] { Root(15, 10d, "\"5*2\""), Root(16, null, null) };
        var write = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"), originals,
            Guid.NewGuid(), owner, new Dictionary<long, string> { [15] = "12.25", [16] = "8" },
            Guid.NewGuid(), requireInEstimate: true);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent, c.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        decimal Total(SqlScopedNumericCell[] rows, decimal firstQty) => Totals.CalculateOne(new TagRules(),
            new(12, "kp", "", 0, "sum", 0, 0, 0, 0), [new(14, 0)],
            rows.Select(r => new TotalsPosition(14, r.PositionId == 15 ? firstQty : 3m,
                r.Value.Value is double price ? Money.FromDouble(price) : 0m, 0, false, false)).ToArray(), 2).Total;

        var confirmed = Confirm(write);
        var after = write.AdvanceOwnedLogicalCells(owner, confirmed);
        var observed = after.ToDictionary(c => (c.PositionId, "price"));
        Assert.True(write.MatchesOwnedReadback(confirmed.Receipt!, observed));
        observed[(16, "price")] = originals[1];
        Assert.False(write.MatchesOwnedReadback(confirmed.Receipt!, observed));
        Assert.Equal(48.50m, Total(after, 2m));
        Assert.Equal(73m, Total(after, 4m)); // Another employee changed row 15's quantity.
        Assert.Throws<InvalidOperationException>(() => write.CreateInverse(Guid.NewGuid(), confirmed, Guid.NewGuid()));
        var undo = write.CreateInverse(owner, confirmed, Guid.NewGuid());
        Assert.All(undo.Intent.Changes, c => Assert.True(c.Target.Field is "price" or "formula_price"));
        var restored = undo.AdvanceOwnedLogicalCells(owner, Confirm(undo));
        Assert.Equal(originals.Select(r => (r.PositionId, r.Value, r.FormulaEvidence)),
            restored.Select(r => (r.PositionId, r.Value, r.FormulaEvidence)));
        Assert.Equal(40m, Total(restored, 4m));
    }

    [Fact]
    public void ConfirmedPasteRechecksItsOriginalVisitAndExactRangeAfterStatusBeforeFifo()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Work.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App", name));
        var ui = Read("EstimateView.Work.cs");
        var confirm = ui.IndexOf("var confirm = MessageBox.Show", StringComparison.Ordinal);
        Assert.InRange(ui.IndexOf("var visit = _scopedEstimateVisit;", StringComparison.Ordinal), 0, confirm);
        var guard = ui.IndexOf("bool RangeCurrent() =>", confirm, StringComparison.Ordinal);
        var submit = ui.IndexOf("await SubmitScopedCellAsync", confirm, StringComparison.Ordinal);
        Assert.InRange(guard, confirm, submit);
        var checks = ui[guard..submit];
        Assert.Contains("OwnerCurrent() && TargetsCurrent()", checks);
        Assert.Contains("visit == _scopedEstimateVisit", checks);
        Assert.Contains("ReferenceEquals(scopedOriginals, _scopedCells)", checks);
        Assert.Contains("ReferenceEquals(scopedCursor, _scopedCursor)", checks);
        Assert.Contains("if (!RangeCurrent())", checks);
        Assert.Contains("ownerBeforeAdmission: RangeCurrent", ui[submit..ui.IndexOf(';', submit)]);
        var dispatch = Read("EstimateView.ScopedDiscount.cs");
        var status = dispatch.IndexOf("SetStatus($\"Сохранение… ({pending})", StringComparison.Ordinal);
        var probe = dispatch.IndexOf("ownerBeforeAdmission?.Invoke()", status, StringComparison.Ordinal);
        var ticket = dispatch.IndexOf("_scopedOrder.Reserve()", probe, StringComparison.Ordinal);
        Assert.True(status >= 0 && status < probe && probe < ticket);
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
