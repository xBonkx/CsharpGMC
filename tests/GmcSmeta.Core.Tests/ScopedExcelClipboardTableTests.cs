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

    [Theory]
    [InlineData(50L,50L)]
    [InlineData(null,52L)]
    public void ExcelPreviewAfterACompleteFamilyOrAtHeadingUsesTheRealWriterPredecessor(long? anchor,long expected)
    {
        var section=new SqlRootPositionInsertCommand.Original(
            new(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true),
            17,"Раздел","КП",SqlWriteValue.From(0),SqlWriteValue.From(0),SqlWriteValue.From(0),
            Members:[new(50,null,0,null,false),new(51,50,1,null,false),new(52,null,2,null,false)],RequiresProtectedIdentity:true);
        var row=new CopiedRow("Труба","м",1,2,null,"","",null);
        var writer=SqlRootPositionInsertCommand.CreateOwnedExcelClipboardTable(Guid.NewGuid().ToString("N"),section,
            [row,row],[18,18],anchor,Guid.NewGuid(),Guid.NewGuid());
        Assert.Equal(expected,writer.RootBeforeInsertion);
        Assert.Equal(writer.RootBeforeInsertion,anchor ?? SqlRootPositionInsertCommand.RootBeforeOrder(section,int.MaxValue));
        Assert.False(SqlRootPositionInsertCommand.SupportsExcelClipboardTable(section,[row],51));
        Assert.False(SqlRootPositionInsertCommand.SupportsExcelClipboardTable(section with {
            Members=[new(50,null,0,null,false),new(52,null,1,null,false),new(51,50,2,null,false)]},[row],50));
    }

    [Fact]
    public void NewCatalogIdentityIsProtectedSeparatelyFromEveryPositionAndRetainedForRedo()
    {
        var row = new CopiedRow("Новая труба", "м", 1, 21, null, "", "", null);
        var existing = row with { Name = "Известная", Price = 17, PurchasePrice = 0 };
        var identity = new SqlSectionIdentity(41, 8, Guid.NewGuid(), "", "kp", null,
            null, null, "", null, null, null, false, true);
        var zero = SqlWriteValue.From(0);
        var section = new SqlRootPositionInsertCommand.Original(identity, 17, "Раздел", "КП", zero, zero, zero,
            Members: [], RequiresProtectedIdentity: true);
        var nonce = Guid.NewGuid().ToString("N");
        var owner = Guid.NewGuid();
        var command = SqlRootPositionInsertCommand.CreateOwnedExcelClipboardTable(nonce, section, [row, existing, row],
            [0, 81, 0], null, Guid.NewGuid(), owner);
        Assert.Contains(command.Intent.Expectations, x => x.Target.Entity == SqlWriteEntity.System &&
            x.Target.Field == "clipboard_key_0");
        var positions = new long[] { 70, 81, 72 };
        var catalog = new long[] { 70, 81, 70 };
        var request = new SqlWriteGeneratedIds.RequestIdentity(command.Intent);
        var bytes = command.EncodeClipboardBatchIdentity(command.Intent, positions, catalog);
        var decoded = command.DecodeClipboardBatchIdentity(bytes, request);
        Assert.Equal(positions, decoded.Ids);
        Assert.Equal(catalog, decoded.Catalog);
        Assert.Throws<SqlWriteDependencyException>(() => command.EncodeClipboardBatchIdentity(command.Intent, positions, [70, 82, 70]));
        Assert.Throws<SqlWriteDependencyException>(() => command.EncodeClipboardBatchIdentity(command.Intent, positions, [81, 81, 81]));
        Assert.Throws<SqlWriteDependencyException>(() => command.EncodeClipboardBatchIdentity(command.Intent, positions, [70, 81, 73]));
        Assert.Throws<InvalidDataException>(() => command.DecodeClipboardBatchIdentity(
            SqlWriteGeneratedIds.Encode(command.Intent, nonce, positions), request));
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(x =>
            new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))) { GeneratedIdentity = bytes };
        var undo = command.CreateUndo(owner, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid(), 70);
        Assert.True(undo.RemovesRoot);
        Assert.All(undo.Intent.Changes, change => Assert.NotEqual(SqlWriteEntity.CatalogItem, change.Target.Entity));
        var sql = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Batch.cs");
        Assert.Contains("ReadBatchRemoved(conn,tx,redo.ConfirmedIdentity", sql);
        Assert.True(sql.IndexOf("VerifyNewExcelCatalogRows(conn,tx", StringComparison.Ordinal) >
            sql.IndexOf("SqlWriteReceiptStore.Record(conn,tx", StringComparison.Ordinal));
    }

    [Fact]
    public void NativeCopyMapRequiresTheCatalogIdInEachSqlOutputOrdinal()
    {
        using var map = new System.Data.DataTable();
        map.Columns.Add("idx", typeof(int));
        map.Columns.Add("id", typeof(long));
        map.Columns.Add("catalog_id", typeof(long));
        map.Rows.Add(0, 100L, 100L);
        map.Rows.Add(1, 200L, 100L);
        var catalog = new long[2];
        using (var reader = map.CreateDataReader())
            Assert.Equal(new long[] { 100, 200 }, SqlServerDatabase.DecodeBatchInsertedIds(reader, 2, catalog));
        Assert.Equal(new long[] { 100, 100 }, catalog);
        map.Rows[1]["catalog_id"] = DBNull.Value;
        using var invalid = map.CreateDataReader();
        Assert.Throws<System.Data.DBConcurrencyException>(() =>
            SqlServerDatabase.DecodeBatchInsertedIds(invalid, 2, catalog));
    }

    [Theory]
    [InlineData("EstimateView.ScopedCatalogInsert.cs","MessageBox.Show(", "command.RootBeforeInsertion")]
    [InlineData("EstimateView.ScopedCatalogFirstSection.cs","MessageBox.Show(", "display.Prepare(CatalogDisplayRows(data), null)")]
    public void ConfirmedStructuralPasteSharesOnlyThePassiveProjection(string filename, string confirm, string prepare)
    {
        var route=AppResourceSource.ReadSource(filename);
        var build=route.IndexOf(prepare,StringComparison.Ordinal);
        var ask=route.IndexOf(confirm,StringComparison.Ordinal);
        var publish=route.IndexOf("displayAccepted: display.Begin, cellOutcome: display.Settle",StringComparison.Ordinal);
        Assert.True(build>=0 && ask>build && publish>ask);
        Assert.DoesNotContain("display.Begin();",route);
        Assert.DoesNotContain("_bulkInsertPreview =",route);
    }

    [Fact]
    public void ExcelAsksBeforeShowingDraftsAndPaintsBeforeCatalogReadWithRollback()
    {
        var route=AppResourceSource.ReadSource("EstimateView.ExcelClipboard.cs").Split("private bool CanStartScopedFirstClipboard")[0];
        var ask=route.IndexOf("!ConfirmExcelPaste(",StringComparison.Ordinal);
        var freeze=route.IndexOf("display.Prepare(copies, after ?? SqlRootPositionInsertCommand.RootBeforeOrder(section,int.MaxValue))",StringComparison.Ordinal);
        var show=route.IndexOf("display.Begin();",StringComparison.Ordinal);
        var read=route.IndexOf("CaptureClipboardBatchCatalogAsync(",StringComparison.Ordinal);
        var submit=route.IndexOf("SubmitScopedEstimateAsync(prepared",StringComparison.Ordinal);
        Assert.True(ask>=0 && ask<freeze && freeze<show && show<read && read<submit);
        Assert.Contains("var outcome = PendingCellOutcome.Rejected",route);
        Assert.Contains("finally { display.Settle(outcome); }",route);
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
