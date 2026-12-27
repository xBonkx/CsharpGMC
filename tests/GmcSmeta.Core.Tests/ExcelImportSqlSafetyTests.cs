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
    public void NewDocumentDuplicateCheckDoesNotRetainHistoricalKeys()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerExcelImport.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var admission = source[source.IndexOf("using var existing", StringComparison.Ordinal)..
            source.IndexOf("using var create", StringComparison.Ordinal)];
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", admission);
        Assert.DoesNotContain("seen.Add(", admission);
        Assert.Contains("FindFirstImportedChoice(reader, workbookName, choices)", admission);
    }

    [Theory]
    [InlineData("book.xlsx", 0)]
    [InlineData("different.xlsx", null)]
    public void NewDocumentDuplicateCheckUsesInputOrderAndNativeHistory(string workbookName, int? expected)
    {
        using var rows = new System.Data.DataTable();
        rows.Columns.Add("file", typeof(string));
        rows.Columns.Add("sheet", typeof(string));
        rows.Rows.Add("book.xlsx", "Other");
        rows.Rows.Add("D:/archive/BOOK.XLSX", "SECOND");
        rows.Rows.Add(@"C:\archive\Book.xlsx", DBNull.Value);
        rows.Rows.Add("book.xlsx", "unselected");
        using var reader = rows.CreateDataReader();
        var choices = new[] { "", "second", "SECOND" }.Select(sheet =>
            new ExcelImportChoice(new ExcelImportBlock { Sheet = sheet }, "kp", "", "", "")).ToArray();
        Assert.Equal(expected, SqlServerExcelImport.FindFirstImportedChoice(reader, workbookName, choices));
        Assert.False(reader.Read());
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
        Assert.Contains("blocks.Sum(b => (long)b.PositionCount)", append);
        var duplicate = append[append.IndexOf("using (var already", StringComparison.Ordinal)..
            append.IndexOf("SqlServerExcelPositionBatch.CreateStaging", StringComparison.Ordinal)];
        Assert.Contains("keys.ToHashSet(StringComparer.OrdinalIgnoreCase)", duplicate);
        Assert.Contains("SqlReadCancellation.Register(already, cancellationToken)", duplicate);
        Assert.Contains("reader.GetChars(0, 0, null, 0, 0) <= maxLength", duplicate);
        Assert.Contains("signatures.Contains(reader.GetString(0))", duplicate);
        Assert.DoesNotContain("signatures.Add(", duplicate);
        Assert.Contains("UPDLOCK,HOLDLOCK", duplicate);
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
    }

    [Fact]
    public void ScopedAppendBindsCompanyIdentityWithoutRequiringSelectedPosition()
    {
        var identity = new SqlSectionIdentity(42, 8, Guid.NewGuid(), "", "kp", 51,
            null, null, "", null, "", null, false, true);
        var original = new SqlExcelAppendCommand.Original(identity, new string('A', 64));
        var section = new ExcelImportSection { Name = "Новый раздел" };
        section.Positions.Add(new ExcelImportPosition { Name = "Строка", Quantity = 2m, SourceRow = 3 });
        var block = new ExcelImportBlock { Sheet = "Лист", FirstRow = 2, LastRow = 3 };
        block.Sections.Add(section);
        var op = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        SqlExcelAppendCommand Prepare(SqlSectionIdentity owner) => SqlExcelAppendCommand.CreateOwnedSchema32(
            nonce, original with { Identity = owner }, "book.xlsx", [block], op, session);

        var command = Prepare(identity);
        var company = Assert.Single(command.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Contract, 42, "company_id"));
        Assert.Equal(SqlWriteValue.From(51L), company.Expected);
        Assert.DoesNotContain(command.Intent.Expectations, e => e.Target.Entity == SqlWriteEntity.Position);
        Assert.NotEqual(command.Intent.RequestFingerprint, Prepare(identity with { CompanyId = 52 }).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(identity with { StageOf = 43 }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(identity with { AgreementId = 3 }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(identity with { Locked = true }));
    }

    [Fact]
    public void ProtectedAppendRejectsReplacedMarkerEvenWhenItsGraphAndDigestAgree()
    {
        var identity = new SqlSectionIdentity(42, 8, Guid.NewGuid(), "", "kp", null,
            null, null, "", null, "", null, false, true);
        var original = new SqlExcelAppendCommand.Original(identity, new string('A', 64));
        var block = new ExcelImportBlock { Sheet = "Лист", FirstRow = 2, LastRow = 4 };
        foreach (var row in new[] { 3, 4 })
        {
            var section = new ExcelImportSection { Name = $"Раздел {row}" };
            section.Positions.Add(new ExcelImportPosition { Name = "Строка", Quantity = 1m, SourceRow = row });
            block.Sections.Add(section);
        }
        var nonce = Guid.NewGuid().ToString("N");
        var operation = Guid.NewGuid();
        var owner = Guid.NewGuid();
        SqlExcelAppendCommand Command(SqlExcelAppendCommand.Original basis, string fixture, Guid op, Guid session) =>
            SqlExcelAppendCommand.CreateOwnedSchema32(fixture, basis, "book.xlsx", [block], op, session);
        var protectedBasis = original with { RequiresProtectedGraph = true };
        var current = Command(protectedBasis, nonce, operation, owner);
        Assert.NotEqual(Command(original, nonce, operation, owner).Intent.RequestFingerprint,
            current.Intent.RequestFingerprint);
        var hash = new string('A', 64);
        var saved = current.EncodeProtectedGraph([18, 19], hash);
        current.VerifyProtectedGraph(saved, [18, 19], hash);
        Assert.Throws<InvalidDataException>(() => current.VerifyProtectedGraph(saved, [18, 20], new string('B', 64)));
        Assert.Throws<InvalidDataException>(() => current.VerifyProtectedGraph(saved, [19, 18], hash));
        Assert.Throws<InvalidDataException>(() => current.VerifyProtectedGraph(saved, [18, 19], hash.ToLowerInvariant()));
        Assert.Throws<InvalidDataException>(() => current.VerifyProtectedGraph(saved, [18, 19], new string('B', 64)));
        Assert.Throws<InvalidDataException>(() => current.VerifyProtectedGraph(null, [18, 19], hash));
        Assert.Throws<InvalidDataException>(() => current.VerifyProtectedGraph(saved[..^1], [18, 19], hash));
        Assert.Throws<InvalidDataException>(() => Command(protectedBasis, Guid.NewGuid().ToString("N"), operation, owner)
            .VerifyProtectedGraph(saved, [18, 19], hash));
        Assert.Throws<InvalidDataException>(() => Command(protectedBasis, nonce, Guid.NewGuid(), owner)
            .VerifyProtectedGraph(saved, [18, 19], hash));
        Assert.Throws<InvalidDataException>(() => Command(protectedBasis, nonce, operation, Guid.NewGuid())
            .VerifyProtectedGraph(saved, [18, 19], hash));
        Assert.Throws<InvalidDataException>(() => Command(protectedBasis with
            { Identity = identity with { ProtocolEpoch = Guid.NewGuid() } }, nonce, operation, owner)
            .VerifyProtectedGraph(saved, [18, 19], hash));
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
        Assert.DoesNotContain("SqlExcelAppendCommand.ReadOriginal(conn, tx, _contractId, ct)", load);
        Assert.DoesNotContain("ExcelAppendOriginal: excelAppend", load);
        var onDemand=Read("EstimateView.Import.Structured.cs");
        Assert.Contains("SqlExcelAppendCommand.ReadOriginal(conn,tx,contract,ct)",onDemand);
        Assert.Contains("checkpoint.Cursor.Version!=floor.Version",onDemand);
        Assert.Contains("original.Identity==owner",onDemand);
        Assert.Contains("ReadExcelAppendCapabilityAsync(snapshot,RouteIdentityCurrent)",Read("EstimateView.Import.cs"));
        Assert.Contains("SqlRootPositionInsertCommand or SqlExcelAppendCommand", load);
        Assert.Contains("_scopedExcelAppendOriginal = loaded.ExcelAppendOriginal", Read("EstimateView.xaml.cs"));
        Assert.Contains("excel.ReadReceiptValues(conn, tx, ct)", Read("EstimateView.ScopedStructure.cs"));
        // Marker and ordinary duplicate-import audit keys must agree after DML/audit.
        var adapter = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlExcelAppendCommand.cs"));
        var apply = adapter.IndexOf("internal SqlWriteReceipt ApplyAndRecord(", StringComparison.Ordinal);
        var writeMarker = adapter.IndexOf("WriteMarker(conn, tx, sectionIds, digest);", apply, StringComparison.Ordinal);
        var journal = adapter.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", writeMarker, StringComparison.Ordinal);
        var proof = adapter.IndexOf("ReadMarker(conn, tx, default, readProtectedProof: original.RequiresProtectedGraph)", journal, StringComparison.Ordinal);
        var receipt = adapter.IndexOf("return receipt;", journal, StringComparison.Ordinal);
        Assert.True(apply >= 0 && writeMarker > apply && journal > writeMarker && proof > journal && receipt > proof,
            "The protected graph stored by the journal must be rechecked before returning the receipt.");
        var owner = adapter.IndexOf("ReadIndependentIdentity(conn, tx, id, default, out _, probe: false) != original.Identity", writeMarker, StringComparison.Ordinal);
        Assert.True(owner > journal && owner < receipt, "Journal-side owner or admission drift must abort the receipt.");
        Assert.Contains("ReadIndependentIdentity(conn, tx, contractId, token, out var protectedGraph)", adapter[..apply]);
        var ownerReader = adapter[adapter.IndexOf("private static SqlSectionIdentity ReadIndependentIdentity", StringComparison.Ordinal)..
            adapter.IndexOf("private static string ExistingDigest", StringComparison.Ordinal)];
        Assert.Contains("SqlSectionOrderOriginal.OwnedIdentitySql", ownerReader);
        Assert.Contains("SqlSectionIdentity.ReadOwned(reader", ownerReader);
        Assert.Contains("reader.NextResult()", ownerReader);
        var marker = adapter[adapter.IndexOf("private (string Sections, string Digest) ReadMarker(", StringComparison.Ordinal)..];
        Assert.Contains("SELECT details,entity_id,object_id,entity,action FROM dbo.change_log", marker);
        Assert.Contains("!reader.NextResult()", marker);
        Assert.Contains("keys.ToHashSet(StringComparer.OrdinalIgnoreCase)", marker);
        Assert.Contains("!string.Equals(detail, key, StringComparison.Ordinal) || !seen.Add(key)", marker);
        Assert.Contains("SqlInteger.ReadInt64(reader, 1) != original.Identity.ContractId", marker);
        Assert.Contains("SqlInteger.ReadInt64(reader, 2) != original.Identity.ObjectId", marker);
        Assert.Contains("seen.Count != expected.Count", marker);
        Assert.Contains("if (reader.NextResult()) throw", marker);
        Assert.Contains("var marker = ReadMarker(conn, tx, token, readProtectedProof: original.RequiresProtectedGraph);", marker);
        Assert.Contains("var markerCount=AddsExistingRoot ? SectionRows : sectionCount;", marker);
        Assert.Contains("ids.Length != markerCount || ids.Length > SqlWriteGeneratedIds.MaxCount", marker);
        var limit = marker.IndexOf("reader.GetChars(0, 0, null, 0, 0) > (long)markerCount * 22 + 256", StringComparison.Ordinal);
        Assert.True(limit >= 0 && limit < marker.IndexOf("var details = reader.GetString(0);", StringComparison.Ordinal));
        var route = Read("EstimateView.Import.Structured.cs");
        Assert.Contains("ReferenceEquals(original, _scopedExcelAppendOriginal)", route);
        var scoped = route.IndexOf("if (nonce is not null)", StringComparison.Ordinal);
        var legacy = route.IndexOf("SqlServerExcelAppend.Append(", StringComparison.Ordinal);
        Assert.True(scoped >= 0 && legacy > scoped);
        Assert.Contains("SubmitScopedEstimateAsync(input.Command", route[scoped..legacy]);
        Assert.Contains("ownerBeforeAdmission: HandoffCurrent", route[scoped..legacy]);
        var preparation = route.IndexOf("private static ScopedExcelAppendInput PrepareScopedExcelAppend", StringComparison.Ordinal);
        var hold = route.IndexOf("FileAccess.Read, FileShare.Read", preparation, StringComparison.Ordinal);
        var compare = route.IndexOf("FileFingerprint(workbook, CancellationToken.None) != parsedFingerprint", hold, StringComparison.Ordinal);
        var prepare = route.IndexOf("SqlWriteExecutor.Prepare(command.Intent, command)", compare, StringComparison.Ordinal);
        var confirm = route.IndexOf("if (dialog.ShowDialog() != true) return;", StringComparison.Ordinal);
        var empty = route.IndexOf("if (blocks.Count == 0) return;", confirm, StringComparison.Ordinal);
        var lease = route.IndexOf("using (var input = await Task.Run", empty, StringComparison.Ordinal);
        var handoff = route.IndexOf("SubmitScopedEstimateAsync(input.Command", lease, StringComparison.Ordinal);
        var awaitResult = route.IndexOf("await submit;", handoff, StringComparison.Ordinal);
        Assert.True(preparation >= 0 && hold > preparation && compare > hold && prepare > compare &&
            confirm > prepare && empty > confirm && lease > empty && handoff > lease && awaitResult > handoff);
        Assert.Contains("routeIdentityCurrent()", route[lease..handoff]);
        Assert.Contains("ScopedOrderViewReady && ScopedIdentityHandoffReady()", route[lease..handoff]);
        Assert.Contains("не отменяется клавишами Ctrl+Z", route);
        Assert.Contains("return;", route[scoped..legacy]);
        var entry = Read("EstimateView.Import.cs");
        Assert.Contains("scoped mode never falls through", entry);
        var capture = entry.IndexOf("bool RouteIdentityCurrent()", StringComparison.Ordinal);
        var commit = entry.IndexOf("GridEditInteraction.TryCommitEditor", StringComparison.Ordinal);
        var picker = entry.IndexOf("picker.ShowDialog", StringComparison.Ordinal);
        var scopedDispatch = entry.IndexOf("ImportStructuredExcelFile(picker.FileName, revision, null, RouteIdentityCurrent)", StringComparison.Ordinal);
        Assert.True(capture >= 0 && commit > capture && picker > commit && scopedDispatch > picker);
        Assert.Contains("nonce == _scopedReadNonce", entry[capture..commit]);
        Assert.Contains("owner == _scopedSession", entry[capture..commit]);
        Assert.Contains("connection == _sqlConnectionString && contract == _contractId", entry[capture..commit]);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", entry[capture..commit]);
        Assert.Contains("ReferenceEquals(original, _scopedExcelAppendOriginal)", entry[capture..commit]);
        Assert.Contains("!RouteIdentityCurrent() || !CanStartScopedExcelAppend(snapshot)", entry[picker..scopedDispatch]);
        Assert.Contains("visit == _scopedEstimateVisit", entry[capture..commit]);
        Assert.Contains("ReferenceEquals(ownerWindow, Window.GetWindow(this))", entry[capture..commit]);
        var menu = Read("EstimateView.DocumentActions.cs");
        Assert.Contains("ToolTipService.SetShowOnDisabled(item, true)", menu);
        Assert.Contains("() => ScopedExcelAppendUnavailableReason(snapshot), kp, scopedOnly: true", menu);
        Assert.Contains("ImportFile_Click, \"Upload\", nav => CanRequestScopedExcelAppend(snapshot, nav)", menu);
        Assert.Contains("ActionOriginCurrent() && scopedReady(actionMode != \"estimate\")", menu);
        Assert.Contains("if (!SourceReady()) return;", menu);
        Assert.Contains("!EstimateTablePanel.IsVisible || !CanTransferDocument || !scopedReady(false)", menu);
        Assert.Contains("handler(s, args);", menu);
        Assert.Contains("Очистите поиск и фильтры", route);
        Assert.Equal(2, entry.Split("ImportStructuredExcelFile(dialog.FileName, revision, baseline, RouteIdentityCurrent)").Length - 1);
        Assert.Contains("mode == MessageBoxResult.Cancel || !RouteIdentityCurrent()", entry);
        Assert.Contains("if (!RouteIdentityCurrent() || (_bulkInsertPreview is not null", entry);
        Assert.Contains("connection, contract, systemId, afterId, copied, revision, baseline", entry);
        Assert.Contains("if (!routeIdentityCurrent() || _estimate is not { } snapshot)", route);
        Assert.Contains("bool Current() => routeIdentityCurrent()", route);
        Assert.Contains("if (!routeIdentityCurrent() || !CommandWriteCurrent(snapshot, revision))", route);
        Assert.Contains("connection, contract, sourcePath, blocks, revision", route);
        var shell = Read("MainWindow.ExcelImport.cs");
        Assert.Contains("!_startupClosed && sourceCurrent?.Invoke() != false && (scopedNonce is null ? SqlWritesEnabled :", shell);
        Assert.Contains("scopedNonce == ScopedShellNonce && ExcelImportPageReady(page)", shell);
        var pageGate = shell[shell.IndexOf("private static bool ExcelImportPageReady(", StringComparison.Ordinal)..
            shell.IndexOf("private bool CanOpenExcelImport", StringComparison.Ordinal)];
        Assert.Contains("page is not EstimateView editor || editor.CanTransferDocument", pageGate);
        var context = shell.IndexOf("bool ContextCurrent()", StringComparison.Ordinal);
        var prePicker = shell.IndexOf("if (scopedNonce is not null && !ContextCurrent()) return;", context, StringComparison.Ordinal);
        var shellPicker = shell.IndexOf("var fileDialog = CreateExcelCreatePicker();", context, StringComparison.Ordinal);
        Assert.True(context >= 0 && prePicker > context && shellPicker > prePicker);
        Assert.Contains("connection == _sqlConnectionString", shell);
        Assert.Contains("scopedNonce == ScopedShellNonce", shell);
        Assert.Contains("ReferenceEquals(server, _serverConn) && ReferenceEquals(page, PageHost.Content)", shell);
        Assert.Contains("visit == _estimateOpenGeneration", shell);
        var progress = shell.IndexOf("var progress = ImportProgressWindow", StringComparison.Ordinal);
        var guard = shell.IndexOf("if (!ContextCurrent()) return;", progress, StringComparison.Ordinal);
        var dispatch = shell.IndexOf("SqlServerExcelImport.Import(", progress, StringComparison.Ordinal);
        var publishGuard = shell.IndexOf("if (!ContextCurrent()) return;", dispatch, StringComparison.Ordinal);
        var publish = shell.IndexOf("ReloadAndSelect(checked((int)saved.ObjectId))", dispatch, StringComparison.Ordinal);
        Assert.True(progress >= 0 && guard > progress && dispatch > guard && publishGuard > dispatch && publish > publishGuard);
        var spec = Read("EstimateView.SpecificationUpdate.cs");
        Assert.Contains("connection == _sqlConnectionString && contract == _contractId && objectId == _objectId", spec);
        Assert.Contains("objectId, connection, path, fingerprint", spec);
        Assert.Contains("SqlServerExcelExistingUpdate.Apply(connection, path, plan", spec);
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
            var start = source.IndexOf(name.Contains("Append") ? "internal static long ApplyInTransaction(" :
                "internal static Applied ApplyInTransaction(", StringComparison.Ordinal);
            Assert.True(start > 0);
            var core = source[start..];
            Assert.DoesNotContain("CheckRevision(", core);
            Assert.DoesNotContain("LockRevision(", core);
            Assert.DoesNotContain("BumpRevision(", core);
            Assert.DoesNotContain("BumpPositionRevision(", core);
            Assert.DoesNotContain("tx.Commit(", core);
            Assert.DoesNotContain("BeginTransaction(", core);
            if (name.Contains("Append", StringComparison.Ordinal))
                Assert.DoesNotContain("SqlServerExcelPositionBatch.Verify(", core);
            else
                Assert.Contains("if (hasArea) SqlServerExcelPositionBatch.Verify(", core);
        }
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
        var areaProof = import.IndexOf("if (hasArea) SqlServerExcelPositionBatch.Verify",StringComparison.Ordinal);
        var collapse = import.IndexOf("CollapseAreaInTransaction(",StringComparison.Ordinal);
        var flush = import.IndexOf("areaWitness?.Flush",StringComparison.Ordinal);
        Assert.True(areaProof>=0 && collapse>areaProof && flush>collapse);
    }

    [Fact]
    public void UncertainSpecificationCommitOnlyUsesItsOwnAuditPairInsideTheExistingGate()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.SpecificationUpdate.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var entry = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var gate = entry.IndexOf("await RunEstimateMutationAsync(", StringComparison.Ordinal);
        var apply = entry.IndexOf("SqlServerExcelExistingUpdate.Apply(connection, path, plan", gate, StringComparison.Ordinal);
        var ambiguous = entry.IndexOf("catch (ExcelExistingCommitUncertainException", apply, StringComparison.Ordinal);
        Assert.True(ambiguous > apply, "Mounted route must reconcile an ambiguous COMMIT rather than retrying Apply.");
        var proof = entry.IndexOf("SqlServerExcelExistingUpdate.TryReconcileCommit(", ambiguous, StringComparison.Ordinal);
        Assert.True(proof > ambiguous);
        Assert.DoesNotContain("WasCommitted(", entry);
        Assert.Single(entry.Split("SqlServerExcelExistingUpdate.Apply(", StringSplitOptions.None).Skip(1));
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
        Assert.Contains("_originalScope, mappings, token, _additionBlocker, DocumentBaseline, _composition);", plan);
        Assert.Contains("_composition = composition", plan);
        Assert.Contains("Composition = new ExcelExistingComposition(contractId, objectId, areaMode, projection.NativeSections)", update);
        Assert.Contains("composition: snapshot.Composition", update);
        var compatibility = update.IndexOf("if (plan.DocumentBaseline is null)", StringComparison.Ordinal);
        var compare = update.IndexOf("plan.MatchesSourceComposition(compatibilityProjection.Rows", StringComparison.Ordinal);
        var stage = update.IndexOf("CREATE TABLE #excel_changes", StringComparison.Ordinal);
        Assert.True(compatibility >= 0 && compare > compatibility && stage > compare);
        Assert.Contains("compatibilityProjection.InsertionSystems, cancellationToken, composition)", update[compare..stage]);
        var receipt = update.IndexOf("var snapshot = new ExcelExistingUndoSnapshot(", StringComparison.Ordinal);
        var commit = update.IndexOf("try { tx.Commit(); }", receipt, StringComparison.Ordinal);
        Assert.True(receipt >= 0 && commit > receipt);
        var undoBoundary = update[receipt..commit];
        Assert.Contains("if (snapshot.CanUndoQuantities)", undoBoundary);
        Assert.Contains("AfterDocumentFingerprintV1 = after.DocumentFingerprintV1()", undoBoundary);
        Assert.Contains("N'excel_snapshot_v1'", undoBoundary);
        Assert.Contains("DocumentBaseline = documentBaseline", plan);
        var legacy = File.ReadAllText(Path.Combine(db, "SqlServerSpecUpdate.cs"));
        Assert.Contains("return new SpecSqlApplyResult(appliedRevision", legacy);
    }

    [Fact]
    public void ExistingUpdateUsesExactTerminalQuantityPerSummary()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerExcelExistingUpdate.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var update = File.ReadAllText(Path.Combine(db, "SqlServerExcelExistingUpdate.cs"));
        var area = File.ReadAllText(Path.Combine(db, "SqlServerExcelExistingUpdate.AreaAdditions.cs"));

        Assert.Contains("hasAreaMoves ? VerifyAreaAdditionsSql", update);
        Assert.Contains("verifyMatched: true, hasAreaMoves: hasAreaMoves", update);
        Assert.Contains("ISNULL((SELECT a.qty FROM #excel_area_summary_after a WHERE a.id=e.id AND e.area_role=2),e.new_qty)", update);
        Assert.Contains("CONVERT(binary(8),p.qty)<>CONVERT(binary(8),", update);
        Assert.DoesNotContain("allowSummaryChanges", update);
        Assert.Contains("a.id=m.parent", area);
        Assert.Contains("SELECT a.system_id,CONVERT(binary(8),a.qty)", area);
    }

    [Fact]
    public void MissingSpecificationRowsCannotEnterTheWriteSetEvenWithAValidEdit()
    {
        var original = new ExcelExistingDbRow(1, 7, null, "П1", "", "1", "Клапан", "шт",
            2m, 150m, 90m, 10m, "Примечание", "", 15, "", false, false, true);
        var omitted = new[]
        {
            original with { Id = 2, Number = "2", Name = "Нет в Excel", Quantity = 5m },
            original with { Id = 3, Number = "3", Name = "Ручная", IsImported = false, SourceRow = null },
            original with { Id = 4, Number = "4", Name = "Связана с КС", HasDependencies = true, HasSignedAct = true },
            original with { Id = 5, Number = "5", Name = "Комплектующая", ParentId = 2, ParentName = "Нет в Excel" }
        };
        var incoming = new ExcelExistingSourceRow(1, null, "П1", "", "1", "Клапан", "шт",
            3m, 150m, 90m, 10m, "Примечание", 15, 1);
        var plan = ExcelExistingUpdatePlan.Build(123, "rev", new string('A', 64),
            new[] { original }.Concat(omitted).ToArray(), new[] { incoming }, new[] { "П1" });
        var missing = plan.Differences.Where(d => d.Kind == ExcelExistingChangeKind.DeletedInSource).ToArray();
        Assert.Equal(omitted.Select(r => r.Id), missing.Select(d => d.Existing!.Id));
        var edit = Assert.Single(plan.Differences.Where(d => d.Source is not null));
        edit.Apply = true;
        Assert.Equal(ExcelExistingAction.ApplyQuantity, edit.Action);
        foreach (var row in missing)
        {
            Assert.Null(row.Source);
            Assert.False(row.SafeToApply);
            Assert.False(row.SafeForBulk);
            Assert.False(row.CanMap);
            row.Apply = true;
            Assert.Equal(ExcelExistingAction.Skip, row.Action);
            foreach (var action in new[] { ExcelExistingAction.ApplyQuantity, ExcelExistingAction.AddPosition })
            {
                row.Action = action; // Even a direct API assignment must fail closed before SQL or file access.
                var refused = Assert.Throws<InvalidOperationException>(() =>
                    SqlServerExcelExistingUpdate.Apply(
                        "Server=localhost;Database=GmcSmetaPilot_Unreachable;Integrated Security=true",
                        "missing-file.xlsx", plan));
                Assert.Contains("Запрещено применять", refused.Message);
                row.Action = ExcelExistingAction.Skip;
            }
        }
        Assert.Same(edit, Assert.Single(plan.Selected()));
    }

    [Fact]
    public void CompatibilityUpdateRechecksCompositionBeforeAnyBusinessWrite()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerExcelExistingUpdate.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var apply = source.IndexOf("public static SqlServerDatabase.SaveResult Apply(", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var writer = source[apply..];
        var guard = writer.IndexOf("if (plan.DocumentBaseline is null)", StringComparison.Ordinal);
        Assert.True(guard > writer.IndexOf("BeginTransaction(IsolationLevel.Serializable)", StringComparison.Ordinal));
        var comparison = writer.IndexOf("plan.MatchesSourceComposition(", StringComparison.Ordinal);
        Assert.InRange(comparison, guard + 1, writer.IndexOf("CREATE TABLE #excel_changes", StringComparison.Ordinal) - 1);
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
        var nextIndex = 0;
        long bufferedTextChars = 0;
        Assert.Equal(2, SqlServerExcelPositionBatch.AddSectionRows(rows, 42, section, ref nextIndex, ref bufferedTextChars,
            _ => throw new InvalidOperationException("Unexpected full buffer."), default));
        Assert.Equal(3, nextIndex);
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
