using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedExcelClipboardTableTests
{
    [Fact]
    public void CompleteExternalRowsKeepDecimalsNotesAndMissingPurchasePrices()
    {
        const string text = "Наименование\tЕд.\tКоличество\tЦена\tЗакупка\tПримечание\r\n" +
            "Хомут\tшт\t2,5\t10,25\t\t\"склад\tстрока\r\nпродолжение\"\r\n" +
            "Труба\tм\t3\t0\t0\tуточнить";
        var parsed = GmcSmeta.Core.Db.PastedPositions.Parse(text);
        var copied = GmcSmeta.Core.Db.PastedPositions.AsOrdinaryCopyRows(parsed);
        Assert.Equal(2, copied.Length);
        Assert.Equal(2.5m, copied[0].Qty);
        Assert.Equal(10.25m, copied[0].Price);
        Assert.Null(copied[0].PurchasePrice);
        Assert.Contains("склад\tстрока", copied[0].Note);
        Assert.Contains("продолжение", copied[0].Note);
        Assert.Equal(0m, copied[1].PurchasePrice);
        Assert.All(copied, row =>
        {
            Assert.Null(row.Children);
            Assert.Null(row.WorkPrice);
            Assert.Equal("", row.Formulas);
        });
    }

    [Fact]
    public void SectionTitlePastesToTheSelectedSectionEndThroughTheProtectedBatch()
    {
        var route = AppResourceSource.ReadSource("EstimateView.ExcelClipboard.cs");
        Assert.Contains("anchor.IsSystem ? null : anchor.Id", route);
        Assert.Contains("в конец раздела", route);
        Assert.Contains("CreateOwnedExcelClipboardTable(", route);
        Assert.Contains("CaptureClipboardBatchCatalogAsync(", route);
        Assert.Contains("ownerBeforeAdmission: BeforeAdmission", route);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 2)]
    [InlineData(3, 2)]
    public void SectionTitleAppendsWithoutShiftingOtherRowsAndUndoUsesItsExactReceipt(int count, int inserted)
    {
        const int contract = 41, system = 17, firstInsertedId = 72;
        var identity = new SqlSectionIdentity(contract, 8, Guid.NewGuid(), "", "kp", null,
            null, null, "", null, null, null, false, true);
        var zero = SqlWriteValue.From(0);
        SqlSectionOrderOriginal.Entry[] members = count == 0 ? [] :
            [new(50, null, 0), new(51, 50, 1), new(52, null, 2)];
        var section = new SqlRootPositionInsertCommand.Original(identity, system, "Раздел", "КП", zero, zero, zero,
            Members: members, RequiresProtectedIdentity: true);
        var row = new CopiedRow("Труба", "м", 1, 21, null, "", "", null);
        var rows = Enumerable.Repeat(row, inserted).ToArray();
        var catalog = Enumerable.Repeat(18L, inserted).ToArray();
        Assert.False(SqlRootPositionInsertCommand.SupportsExcelClipboardTable(section, rows, after: 0));
        Assert.False(SqlRootPositionInsertCommand.SupportsExcelClipboardTable(section with { RequiresProtectedIdentity = false }, rows, after: null));
        Assert.False(SqlRootPositionInsertCommand.SupportsExcelClipboardTable(section with { Members = [new(51, null, 9)] }, rows, after: null));

        var nonce = Guid.NewGuid().ToString("N");
        var session = Guid.NewGuid();
        var command = SqlRootPositionInsertCommand.CreateOwnedExcelClipboardTable(nonce, section, rows,
            catalog, after: null, operation: Guid.NewGuid(), owner: session);
        Assert.Equal(system, Assert.Single(command.Intent.Changes).Target.Id);
        Assert.Contains(command.Intent.Expectations, x => x.Target.Field == "root_creation_after" && x.Expected.MatchesNative(null));
        var projectedRow = new EstimateRow(RowKind.Position, 1, count, firstInsertedId, false, "", "", "м", 1, 21, 21, null, false, "")
            { SystemId = system };
        var projection = new EstimateDocument(contract, "", "", "", "", "", 22, false, false, "",
            1, 1, [projectedRow], [projectedRow], new(contract, "kp", "", 22, 0, 0, 0, 0, 0, 1))
        {
            NativePositionOrders = new Dictionary<int, (int, int?, int?, long?, bool?)>
                { [firstInsertedId] = (system, null, count, null, false) }
        };
        Assert.True(command.MatchesCreatedPositionProjection(projection, firstInsertedId));
        var ids = Enumerable.Range(firstInsertedId, inserted).Select(id => (long)id).ToArray();
        SqlWriteExecutionResult Confirm(SqlRootPositionInsertCommand write, byte[]? payload) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(write.Intent, write.Intent.Changes.Select(x =>
                new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))) { GeneratedIdentity = payload });
        var result = Confirm(command, SqlWriteGeneratedIds.Encode(command.Intent, nonce, ids));
        Assert.Throws<InvalidDataException>(() => command.CreateUndo(session, result, Guid.NewGuid(), firstInsertedId + 1));
        var undo = command.CreateUndo(session, result, Guid.NewGuid(), firstInsertedId);
        Assert.True(undo.RemovesRoot);
        Assert.Single(undo.Intent.Changes);
        Assert.False(undo.CreateRedo(session, Confirm(undo, null), Guid.NewGuid()).RemovesRoot);
    }

    [Fact]
    public void ScopedExternalTableDoesNotEnterLegacyPasteOrNumericWrite()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var code = File.ReadAllText(Path.Combine(app, "EstimateView.Clipboard.cs"));
        var numeric = code.IndexOf("PasteNumbers(values)", StringComparison.Ordinal);
        var scoped = code.IndexOf("await PasteScopedExcelTableAsync(", numeric, StringComparison.Ordinal);
        var legacy = code.IndexOf("await PasteExcelAsync(text)", numeric, StringComparison.Ordinal);
        Assert.True(numeric >= 0 && scoped > numeric && legacy > scoped);
        var route = File.ReadAllText(Path.Combine(app, "EstimateView.ExcelClipboard.cs"));
        Assert.Contains("expectedSequence == ClipboardMenuMetadata.Sequence", route);
        var preview = route.IndexOf("ConfirmExcelPaste(", StringComparison.Ordinal);
        var recheck = route.IndexOf("!Current()", preview, StringComparison.Ordinal);
        var insert = route.IndexOf("await SubmitScopedEstimateAsync(", recheck, StringComparison.Ordinal);
        Assert.True(preview >= 0 && recheck > preview && insert > recheck);
        var gate = route[route.IndexOf("bool BeforeAdmission()", StringComparison.Ordinal)..
            route.IndexOf("bool Current()", StringComparison.Ordinal)];
        Assert.Contains("CommandSelectionCurrent([anchor])", gate);
        // Initial idle-context checks cannot be reused after Submit reserves
        // its own pending state and before it asks the callback for admission.
        Assert.DoesNotContain("CanStartScopedExcelTablePaste", gate);
        Assert.DoesNotContain("ScopedEstimateReady", gate);
        Assert.DoesNotContain("SqlServerDatabase.PastePositions(", route);
    }
}
