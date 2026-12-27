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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoRootSalePricesHaveOneReceiptAndUndoOnlyTheirOwnValues(bool clipboard)
    {
        var epoch = Guid.NewGuid();
        var owner = Guid.NewGuid();
        SqlScopedNumericCell Root(long id, double? price, string? formula, long system = 14, SqlPositionNumericField field = SqlPositionNumericField.SalePrice)
        {
            // The native identity is normally made by SqlDataReader. Everything after it is production code.
            var type = typeof(SqlNoteWriteBaseline);
            var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            void Set(string key, object value) => type.GetField($"<{key}>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(identity, value);
            Set(nameof(identity.Schema32Fixture), true); Set(nameof(identity.ProtocolEpoch), epoch);
            Set(nameof(identity.ContractId), 12L); Set(nameof(identity.ObjectId), 13L);
            Set(nameof(identity.SystemId), system); Set(nameof(identity.PositionId), id);
            Set(nameof(identity.Field), "note"); Set(nameof(identity.Name), SqlWriteValue.From("Фланец"));
            Set(nameof(identity.Unit), SqlWriteValue.From("шт")); Set(nameof(identity.CatalogId), SqlWriteValue.From(null));
            Set(nameof(identity.Form), SqlWriteValue.From(null));
            return new(identity, field, SqlWriteValue.From(price), SqlWriteValue.From(formula));
        }
        var originals = new[] { Root(15, 10d, "\"5*2\""), Root(16, null, null) };
        Guid operation = Guid.NewGuid(), group = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var prices = new Dictionary<long, decimal> { [15] = 12.25m, [16] = 8m };
        var materials = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, originals, operation, owner,
            new Dictionary<long, string> { [15] = "12.25", [16] = "8" }, group, requireInEstimate: true);
        var write = clipboard ? SqlPurchasePriceKeyCommand.CreateOwnedClipboardSalePrices(nonce, originals,
            operation, owner, prices, group) : materials;
        if (clipboard)
        {
            Assert.Equal(materials.Intent.Kind, write.Intent.Kind);
            Assert.Equal(materials.Intent.Changes.ToArray(), write.Intent.Changes.ToArray());
            Assert.NotEqual(materials.Intent.RequestFingerprint, write.Intent.RequestFingerprint);
            Assert.False(SqlWriteReceipt.IsConfirmed(owner, write.Intent, Confirm(materials)));
            Assert.Equal(materials.PrepareScope(materials.Intent).Requests.ToArray(),
                write.PrepareScope(write.Intent).Requests.ToArray());
            Assert.Throws<InvalidOperationException>(() => write.Apply(null!, null!, write.Intent));
            Assert.ThrowsAny<ArgumentException>(() => SqlPurchasePriceKeyCommand.CreateOwnedClipboardSalePrices(nonce,
                [originals[0], Root(16, null, null, field: SqlPositionNumericField.Quantity)], operation, owner, prices, group));
            Assert.ThrowsAny<ArgumentException>(() => SqlPurchasePriceKeyCommand.CreateOwnedClipboardSalePrices(nonce,
                [originals[0], Root(17, null, null)], operation, owner, prices, group));
            var proof = new SqlClipboardPriceTargets(originals);
            var native = originals.Select(r => SqlClipboardPriceTargets.Member.From(r.Identity)).ToArray();
            proof.RequireCurrent(native);
            Assert.Throws<InvalidDataException>(() => proof.RequireCurrent([native[0]]));
            Assert.Throws<InvalidDataException>(() => proof.RequireCurrent([native[0], native[1] with { Position = 17 }]));
            Assert.Throws<InvalidDataException>(() => proof.RequireCurrent([native[0], native[1] with { System = 99 }]));
            Assert.Throws<InvalidDataException>(() => proof.RequireCurrent([native[0], native[1] with { Contract = 88 }]));
            var unchanged = SqlPurchasePriceKeyCommand.CreateOwnedClipboardSalePrices(nonce, [Root(15, 12.25d, null), Root(16, 8d, null)],
                operation, owner, prices, group);
            Assert.All(unchanged.Intent.Changes, change => Assert.Equal(change.Expected, change.Desired));
            Assert.True(unchanged.RequiresOwnedClipboardPriceJournalProof);
            Assert.Throws<InvalidOperationException>(() => unchanged.CreateInverse(owner, Confirm(unchanged), Guid.NewGuid()));
        }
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
        if (clipboard)
        {
            SqlWriteExpectation Witness(SqlPurchasePriceKeyCommand command) =>
                Assert.Single(command.Intent.Expectations.Where(e => e.Target.Field == "clipboard_price_targets"));
            var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
            Assert.Equal(Witness(write), Witness(undo));
            Assert.Equal(Witness(write), Witness(redo));
            Assert.True(undo.RequiresOwnedClipboardPriceJournalProof);
            Assert.True(redo.RequiresOwnedClipboardPriceJournalProof);
            Assert.Equal(write.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());

            var afterUndo = restored.ToDictionary(c => (c.PositionId, "price"));
            Assert.True(undo.MatchesOwnedReadback(Confirm(undo).Receipt!, afterUndo)); // Redo gate.
            Assert.False(write.MatchesOwnedReadback(confirmed.Receipt!, afterUndo));
            var afterRedo = redo.AdvanceOwnedLogicalCells(owner, Confirm(redo)).ToDictionary(c => (c.PositionId, "price"));
            Assert.True(redo.MatchesOwnedReadback(Confirm(redo).Receipt!, afterRedo)); // Subsequent Undo.
            afterRedo[(16, "price")] = Root(16, 8d, "\"4*2\"");
            Assert.False(redo.MatchesOwnedReadback(Confirm(redo).Receipt!, afterRedo)); // Same displayed price, different formula.
            afterRedo.Remove((16, "price"));
            afterRedo[(17, "price")] = Root(17, 8d, null);
            Assert.False(redo.MatchesOwnedReadback(Confirm(redo).Receipt!, afterRedo));
            Assert.False(SqlWriteReceipt.IsConfirmed(owner, undo.Intent, new(SqlWriteExecutionState.Unconfirmed)));
        }
    }

    [Fact]
    public void ClipboardTerminalOwnerAcceptsBothNativeIntAndBigInt()
    {
        using var table = new System.Data.DataTable();
        table.Columns.Add("system_id", typeof(int));
        table.Columns.Add("contract_id", typeof(long));
        table.Columns.Add("object_id", typeof(int));
        var contract = (long)int.MaxValue + 12;
        table.Rows.Add(14, contract, 13);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        Assert.Equal(new SqlClipboardPriceTargets.Member(15, 14, contract, 13),
            SqlClipboardPriceTargets.Member.FromNative(reader, 15, firstOwnerOrdinal: 0));
    }

    [Fact]
    public void ClipboardNativeProofIsBuiltFromTerminalRowsAfterProvisionalJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core"))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string path) => File.ReadAllText(Path.Combine(root!.FullName, "src", path));
        var writer = Read("GmcSmeta.Core/Db/SqlPurchasePriceWriteSql.cs");
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("summarySaleGroup || summaryWorkDirect || independentSummaryMarkup || clipboardPrice || materialPlan", writer[..journal]);
        Assert.Contains("p.system_id,sy.contract_id,c.object_id", writer[..journal]);
        Assert.Contains("PlainOwnedRootReceiptEligibility", writer[..journal]);
        var terminal = writer[journal..];
        Assert.Contains("if (terminalInput is not null)",terminal);
        Assert.Contains("var terminal = terminalGroup is null ? Actual(reader, verifyGroup: false) : Actual(reader, verifyGroup: true)",terminal);
        Assert.Contains("foreach (var _ in terminal) { }",terminal);
        Assert.Contains("if (actualClipboard is not null && reader.FieldCount != 9)",terminal);
        Assert.Contains("actualClipboard[index - 1] = SqlClipboardPriceTargets.Member.FromNative(reader, id, firstOwnerOrdinal: 6)",terminal);
        Assert.Contains("clipboardTargets!.RequireCurrent(actualClipboard)", terminal);
        Assert.Contains("!witness.Matches(reader, 4, afterMap)", terminal);
        var ui = Read("GmcSmeta.App/EstimateView.Work.cs");
        Assert.Contains("!financial && field == \"price\" && edits.Length >= 2", ui);
        Assert.Contains("await Task.Run(() => clipboardPrice", ui);
        Assert.Contains("PrepareScopedClipboardPrices(edits, scopedOriginals!, scopedNonce!, session)", ui);
        Assert.Contains("PrepareScopedNumeric(field, inputs, scopedOriginals!, scopedNonce!, session)", ui);
        Assert.Contains("ownerBeforeAdmission: RangeCurrent", ui);
    }

    [Fact]
    public void ClipboardHistoryRequiresTheSameDisplayedReceiptBeforeExistingFifo()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        var cells = Read("EstimateView.ScopedCells.cs");
        var publication = cells.IndexOf("private bool ClipboardPriceHistoryPublished(", StringComparison.Ordinal);
        var capture = cells.IndexOf("private Func<bool> CaptureClipboardPriceHistoryOwner(", StringComparison.Ordinal);
        var end = cells.IndexOf("private static SqlWritePreparedCommand PrepareScopedNumeric(", StringComparison.Ordinal);
        Assert.True(publication >= 0 && publication < capture && capture < end);
        Assert.Contains("number.MatchesOwnedReadback(step.Result.Receipt!, cells.Numbers)", cells[publication..capture]);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(", cells[publication..capture]);
        Assert.Contains("_scopedUnresolved is null", cells[publication..capture]);
        Assert.Contains("!_saveAwaitingReadback", cells[publication..capture]);
        Assert.Contains("EstimateTablePanel.IsVisible", cells[publication..capture]);
        Assert.DoesNotContain("ScopedEstimateReady(", cells[publication..end]);
        var owner = cells[capture..end];
        foreach (var guard in new[] { "undo ? _scopedUndo : _scopedRedo", "visit == _scopedEstimateVisit",
            "stageVisit == _inlineStagesVersion", "ReferenceEquals(snapshot, _estimate)", "ReferenceEquals(cells, _scopedCells)",
            "ReferenceEquals(steps[^1].Command, step.Command)", "ReferenceEquals(steps[^1].Result, step.Result)",
            "ClipboardPriceHistoryPublished(step)" })
            Assert.Contains(guard, owner);
        Assert.DoesNotContain("SelectedItem", owner);
        Assert.DoesNotContain("CurrentCell", owner);

        var dispatch = Read("EstimateView.ScopedDiscount.cs");
        Assert.Contains("!ClipboardPriceHistoryPublished(steps[^1])) return false;", dispatch);
        var branch = dispatch.IndexOf("numericOwner = CaptureClipboardPriceHistoryOwner(undo, previous);", StringComparison.Ordinal);
        var submit = dispatch.IndexOf("ownerBeforeAdmission: numericOwner ?? identityOwner", StringComparison.Ordinal);
        Assert.True(branch >= 0 && branch < submit);
        Assert.Contains("else if (_visibleEstimateMode", dispatch[branch..submit]);
        var probe = dispatch.IndexOf("ownerBeforeAdmission?.Invoke()", submit, StringComparison.Ordinal);
        var fifo = dispatch.IndexOf("_scopedOrder.Reserve()", probe, StringComparison.Ordinal);
        Assert.True(submit < probe && probe < fifo);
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
        var handoff = dispatch.IndexOf("var reloadScheduled = _reloadTimer.IsEnabled;", StringComparison.Ordinal);
        var status = dispatch.IndexOf("SyncTotalsEditAvailability();", handoff, StringComparison.Ordinal);
        Assert.Contains("await DispatchScopedEstimateAsync(", dispatch[status..]);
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
