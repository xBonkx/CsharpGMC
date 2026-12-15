using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelImportSqlSafetyTests
{
    [Theory]
    [InlineData("Server=localhost;Database=master;Integrated Security=true")]
    [InlineData("Server=localhost;Database=RealGmcSmeta;Integrated Security=true")]
    [InlineData("Server=localhost;Database=GmcSmetaProduction;Integrated Security=true")]
    public void NewDocumentImport_NeverWritesOutsidePilot(string cs)
    {
        var block = new ExcelImportBlock { Sheet = "Смета" };
        var selection = new ExcelImportChoice(block, "kp", "", "", "");
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerExcelImport.Import(cs, null, "Объект", "input.xlsx", new[] { selection }, "rev"));
    }

    [Theory]
    [InlineData("Server=localhost;Database=master;Integrated Security=true")]
    [InlineData("Server=localhost;Database=LiveCompanyDB;Integrated Security=true")]
    public void AppendImport_NeverWritesOutsidePilot(string cs)
    {
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerExcelAppend.Append(cs, 1, "input.xlsx", Array.Empty<ExcelImportBlock>(), "rev"));
    }

    [Fact]
    public void AppendAndReplaceCaptureOwnReceiptBeforeCommit()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerExcelAppend.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var append = File.ReadAllText(Path.Combine(db, "SqlServerExcelAppend.cs"));
        Assert.Contains("RequireDocumentBaseline(conn, tx, (int)contractId,", append);
        Assert.Contains("RequireKpActive(conn, tx, contractId)", append);
        Assert.True(append.IndexOf("DocumentWriteReceipt(", StringComparison.Ordinal) <
            append.IndexOf("tx.Commit();", StringComparison.Ordinal));
        Assert.DoesNotContain("SqlServerDatabase.Revision(conn)", append);
        var paste = File.ReadAllText(Path.Combine(db, "SqlServerPaste.cs"));
        var replace = paste[paste.IndexOf("public static SaveResult ReplaceRows(", StringComparison.Ordinal)..
            paste.IndexOf("private static Dictionary<long, long> ReadReplaceTargetSections", StringComparison.Ordinal)];
        Assert.Contains("RequireDocumentBaseline(", replace);
        Assert.Contains("IsKpArchived(", replace);
        Assert.Contains("changed ? BumpPositionRevision(conn, tx) : rev", replace);
        Assert.Contains("DocumentWriteReceipt(", replace);
        var ui = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        Assert.Contains("AcceptMoveReceipt(saved)", File.ReadAllText(Path.Combine(ui, "EstimateView.Import.Structured.cs")));
        Assert.Contains("revision, baseline));", File.ReadAllText(Path.Combine(ui, "EstimateView.Clipboard.cs")));
    }

    [Fact]
    public void ScopedAppendBindsDetachedPayloadAndContractLocalFence()
    {
        var identity = new SqlSectionIdentity(42, 8, Guid.NewGuid(), "", "kp", null,
            null, null, "", null, "", null, false, true);
        var original = new SqlExcelAppendCommand.Original(identity, new string('A', 64));
        var section = new ExcelImportSection { Name = "П1" };
        var root = new ExcelImportPosition { Name = "Root", Quantity = 2m, SourceRow = 3 };
        section.Positions.Add(root);
        var block = new ExcelImportBlock { Sheet = "Лист", FirstRow = 2, LastRow = 3 };
        block.Sections.Add(section);
        var nonce = Guid.NewGuid().ToString("N");
        var operation = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var first = SqlExcelAppendCommand.CreateOwnedSchema32(nonce, original, "book.xlsx", [block], operation, owner);
        var hash = first.Intent.RequestFingerprint;
        root.Quantity = 3m;
        var changed = SqlExcelAppendCommand.CreateOwnedSchema32(nonce, original, "book.xlsx", [block], operation, owner);
        Assert.NotEqual(hash, changed.Intent.RequestFingerprint);
        Assert.Equal(hash, first.Intent.RequestFingerprint);
        Assert.Throws<ArgumentException>(() => first.PrepareScope(changed.Intent));
        var local = first.PrepareScope(first.Intent);
        Assert.True(local.TryGetMode(new(SqlWriteEntity.Contract, 42, SqlWriteScopeRole.Structure), out var mode));
        Assert.Equal(SqlWriteLockMode.Exclusive, mode);
        var other = SqlExcelAppendCommand.CreateOwnedSchema32(nonce,
            original with { Identity = identity with { ContractId = 43 } }, "book.xlsx", [block], Guid.NewGuid(), owner);
        Assert.False(local.ConflictsWith(other.PrepareScope(other.Intent)));
        var receipt = new SqlWriteReceipt(first.Intent, first.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var confirmed = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() =>
            first.CreateInverse(Guid.NewGuid(), confirmed, Guid.NewGuid(), original, undo: true));
        Assert.Throws<SqlWriteDependencyException>(() =>
            first.CreateInverse(owner, confirmed, Guid.NewGuid(), original, undo: false));
        var inverse = first.CreateInverse(owner, confirmed, Guid.NewGuid(), original, undo: true);
        Assert.True(inverse.RemovesImport);
        Assert.Equal(first.Intent.Changes.Single().Desired, inverse.Intent.Changes.Single().Expected);
        Assert.Equal(SqlWriteValue.From(null), inverse.Intent.Changes.Single().Desired);
        Assert.Equal(first.Intent.Expectations.Single(x => x.Target.Field == "excel_append_payload").Expected,
            inverse.Intent.Expectations.Single(x => x.Target.Field == "excel_append_payload").Expected);
        Assert.Throws<SqlWriteDependencyException>(() =>
            first.CreateInverse(owner, confirmed, Guid.NewGuid(), original with
            { Identity = identity with { ContractId = 43 } }, undo: true));
    }

    [Fact]
    public void ScopedAppendUsesDisplayedOriginalAndCommonFifoWithoutLegacyFallback()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        string Read(string name) => File.ReadAllText(Path.Combine(app, name));
        var load = Read("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SqlExcelAppendCommand.ReadOriginal(conn, tx, structureIdentity, ct)", load);
        Assert.Contains("ExcelAppendOriginal: excelAppend", load);
        Assert.Contains("SqlRootPositionInsertCommand or SqlExcelAppendCommand", load);
        Assert.Contains("_scopedExcelAppendOriginal = loaded.ExcelAppendOriginal", Read("EstimateView.xaml.cs"));
        Assert.Contains("excel.ReadReceiptValues(conn, tx, ct)", Read("EstimateView.ScopedStructure.cs"));
        var route = Read("EstimateView.Import.Structured.cs");
        Assert.Contains("ReferenceEquals(original, _scopedExcelAppendOriginal)", route);
        var scoped = route.IndexOf("if (nonce is not null)", StringComparison.Ordinal);
        var legacy = route.IndexOf("SqlServerExcelAppend.Append(", StringComparison.Ordinal);
        Assert.True(scoped >= 0 && legacy > scoped);
        Assert.Contains("SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command)", route[scoped..legacy]);
        Assert.Contains("return;", route[scoped..legacy]);
        Assert.Contains("scoped mode never falls through", Read("EstimateView.Import.cs"));
        Assert.Contains("excel.CreateInverse(_scopedSession, previous.Result, operation, original, undo)", load);
        Assert.Contains("SqlRootPositionInsertCommand or SqlExcelAppendCommand or SqlStageRenameCommand", load);
        Assert.Contains("undo == excel.RemovesImport", load);
    }

    [Fact]
    public void ImportTransactionCoresDoNotOwnRevisionOrCommit()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        foreach (var name in new[] { "SqlServerExcelImport.cs", "SqlServerExcelAppend.cs" })
        {
            var source = File.ReadAllText(Path.Combine(db, name));
            var start = source.IndexOf(name.Contains("Append") ? "internal static void ApplyInTransaction(" :
                "internal static Applied ApplyInTransaction(", StringComparison.Ordinal);
            Assert.True(start > 0);
            var core = source[start..];
            Assert.DoesNotContain("CheckRevision(", core);
            Assert.DoesNotContain("LockRevision(", core);
            Assert.DoesNotContain("BumpRevision(", core);
            Assert.DoesNotContain("BumpPositionRevision(", core);
            Assert.DoesNotContain("tx.Commit(", core);
            Assert.DoesNotContain("BeginTransaction(", core);
            Assert.Contains("SqlServerExcelPositionBatch.Verify(", core);
        }
        var proof = File.ReadAllText(Path.Combine(db, "SqlExcelAppendCommand.Proof.cs"));
        Assert.Contains("DELETE p FROM dbo.positions p", proof);
        Assert.Contains("DELETE s FROM dbo.systems s", proof);
        Assert.Contains("VerifyLive(conn, tx, proof, default)", proof);
        Assert.Contains("VerifyUndone(conn, tx, undone, Intent.OperationId, default)", proof);
        Assert.Contains("N'undo_key'", proof);
        Assert.DoesNotContain("DELETE FROM dbo.change_log", proof);
        Assert.DoesNotContain("DELETE FROM dbo.catalog_items", proof);
        var header = File.ReadAllText(Path.Combine(db, "SqlServerExcelImport.Headers.cs"));
        Assert.Contains("OUTPUT INSERTED.id INTO @made", header);
        Assert.Contains("BindHeader(command, header);", header);
        Assert.Contains("Excel document header differs", header);
        var batch = File.ReadAllText(Path.Combine(db, "SqlServerExcelPositionBatch.cs"));
        Assert.Contains("Unexpected external link to an imported Excel position", batch);
        Assert.Contains("Unexpected external link to an imported Excel section", batch);
        Assert.Contains("COALESCE(m.extra_json,r.extra_json)", batch);
        Assert.Contains("Excel area summary differs from calculated values", batch);
        var import = File.ReadAllText(Path.Combine(db, "SqlServerExcelImport.cs"));
        Assert.True(import.IndexOf("areaWitness?.Flush", StringComparison.Ordinal) <
            import.LastIndexOf("SqlServerExcelPositionBatch.Verify", StringComparison.Ordinal));
    }

    [Fact]
    public void ExistingUpdatePinsPreviewScopeAndPreservesDedicatedUndo()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerExcelExistingUpdate.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var update = File.ReadAllText(Path.Combine(db, "SqlServerExcelExistingUpdate.cs"));
        Assert.Contains("captureBaseline: true", update);
        Assert.Contains("documentBaseline: snapshot.DocumentBaseline", update);
        Assert.Contains("plan.Revision, lockedRevision, plan.DocumentBaseline", update);
        Assert.Contains("RequireKpActive(conn, tx, plan.ContractId)", update);
        Assert.DoesNotContain("DocumentWriteReceipt(", update);
        var plan = File.ReadAllText(Path.Combine(db, "ExcelExistingUpdatePlan.cs"));
        Assert.Contains("token, _additionBlocker, DocumentBaseline);", plan);
        Assert.Contains("DocumentBaseline = documentBaseline", plan);
        var legacy = File.ReadAllText(Path.Combine(db, "SqlServerSpecUpdate.cs"));
        Assert.Contains("return new SpecSqlApplyResult(appliedRevision", legacy);
    }

    [Fact]
    public void SharedBatchKeepsPhysicalOrderAndNativeNullableValues()
    {
        var section = new ExcelImportSection { Name = "П1" };
        var root = new ExcelImportPosition { Name = "Root", Unit = "шт", Quantity = 2m, SourceRow = 5, WorkPrice = 0m };
        root.Children.Add(new ExcelImportPosition { Name = "Kit", Unit = "шт", Quantity = 1m, SourceRow = 6, PurchasePrice = 0m });
        section.Positions.Add(root);
        section.Positions.Add(new ExcelImportPosition { Name = "Other", SourceRow = 7 });
        using var rows = SqlServerExcelPositionBatch.NewTable();
        Assert.Equal(2, SqlServerExcelPositionBatch.AddSectionRows(rows, 42, section, default));
        Assert.Equal(3, rows.Rows.Count);
        Assert.Equal(0, (int)rows.Rows[0]["idx"]);
        Assert.Equal(DBNull.Value, rows.Rows[0]["parent_idx"]);
        Assert.Equal(0, (int)rows.Rows[1]["parent_idx"]);
        Assert.Equal(1, (int)rows.Rows[1]["row_order"]);
        Assert.Equal(42L, (long)rows.Rows[1]["system_id"]);
        Assert.Equal(DBNull.Value, rows.Rows[0]["purchase_price"]);
        Assert.Equal(0d, (double)rows.Rows[1]["purchase_price"]);
        Assert.Equal(0d, (double)rows.Rows[0]["work_price"]);
        Assert.Equal(DBNull.Value, rows.Rows[1]["work_price"]);
        Assert.Equal(6, (int)rows.Rows[1]["source_row"]);
        Assert.Equal(DBNull.Value, rows.Rows[2]["parent_idx"]);
        Assert.Equal(2, (int)rows.Rows[2]["row_order"]);
        var block = new ExcelImportBlock();
        block.Sections.Add(section);
        SqlServerExcelPositionBatch.ValidateBlock(block, default);
        root.Children[0].Children.Add(new ExcelImportPosition { Name = "Nested" });
        Assert.Throws<ArgumentException>(() => SqlServerExcelPositionBatch.ValidateBlock(block, default));
        root.Children[0].Children.Clear();
        section.Parent = "Missing group";
        Assert.Throws<ArgumentException>(() => SqlServerExcelPositionBatch.ValidateBlock(block, default));
        block.Sections.Insert(0, new ExcelImportSection { Name = section.Parent });
        SqlServerExcelPositionBatch.ValidateBlock(block, default);
    }

    [Fact]
    public void NegativeValues_AreRejectedBeforeOpeningPilotConnection()
    {
        var block = new ExcelImportBlock { Sheet = "Смета", FirstRow = 2, LastRow = 4 };
        var section = new ExcelImportSection { Name = "П1" };
        section.Positions.Add(new ExcelImportPosition
        {
            Name = "Позиция с ошибкой", Unit = "шт", Quantity = -1, Price = 100
        });
        block.Sections.Add(section);
        const string cs = "Server=localhost;Database=GmcSmetaPilot_Unreachable;Integrated Security=true";
        Assert.Throws<ArgumentException>(() =>
            SqlServerExcelAppend.Append(cs, 1, "input.xlsx", new[] { block }, "rev"));
        Assert.Throws<ArgumentException>(() =>
            SqlServerExcelImport.Import(cs, null, "Объект", "input.xlsx",
                new[] { new ExcelImportChoice(block, "kp", "", "", "Смета") }, "rev"));
    }
}
