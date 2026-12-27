using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// Pre-connection validation for SQL Server section writes (no database touched).
/// SQL Server transaction and concurrency tests require an isolated test instance on Windows.
/// </summary>
public sealed class SqlServerSectionsTests
{
    [Theory]
    [InlineData("", false, null, "пустым")]
    [InlineData("    ", true, 2L, "пустым")]
    [InlineData("П1", true, null, "выбери")]
    public void AddSection_RejectsInvalidInputWithoutConnecting(
        string name, bool subsection, long? anchor, string expected)
    {
        var result = SqlServerDatabase.AddSection("not-a-connection-string", 1,
            name, subsection, anchor, "rev");
        Assert.False(result.Saved);
        Assert.Contains(expected, result.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("rev", result.Revision);
    }

    [Fact]
    public void SharedSectionOriginalCheckKeepsExactOwnerTitleNativeFieldsAndRowOrder()
    {
        var owner = new SqlSectionIdentity(18, 12, Guid.NewGuid(), "", "kp", null,
            null, null, "", null, "18", null, false, true);
        var native = new SqlServerDatabase.SectionNativeFields("П1", null, null, "", null);
        var row = new SqlServerDatabase.SectionEntry(5, null, 0, "П1") { Native = native };
        var peer = row with { Id = 7, Order = 1 };
        var before = new SqlSectionCreateCommand.Original(owner, new("kp", null, "", "КП"), [row, peer]);
        bool Same(SqlSectionCreateCommand.Original other) => SqlSectionCreateCommand.SameSections(before, other);

        Assert.True(Same(before with { Sections = [row, peer] }));
        Assert.False(Same(before with { Identity = owner with { ObjectId = 99 } }));
        Assert.False(Same(before with { Title = before.Title with { Name = "КП " } }));
        Assert.False(Same(before with { Sections = [peer, row] }));
        Assert.False(Same(before with { Sections = [row, peer with { ParentId = row.Id }] }));
        Assert.False(Same(before with { Sections = [row with { Native = native with { Heading = "" } }, peer] }));
        Assert.False(Same(before with { Sections = [row with { Native = native with { SmrBits = 0 } }, peer] }));
    }

    [Fact]
    public void ScopedSystemCreationFreezesNativeTreeAndNamesOnlyItsOrderChanges()
    {
        var owner = new SqlSectionIdentity(18, 12, Guid.NewGuid(), "", "kp", null,
            null, null, "", null, "18", null, false, true);
        var native = new SqlServerDatabase.SectionNativeFields("П1 ", null, null, "", null);
        var anchor = new SqlServerDatabase.SectionEntry(5, null, 0, "П1 ")
            { Native = native };
        var peer = new SqlServerDatabase.SectionEntry(7, null, 1, "В1")
            { Native = native with { Name = "В1" } };
        var nonce = Guid.NewGuid().ToString("N");
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var original = new SqlSectionCreateCommand.Original(owner, new("kp", null, "", "КП"), [anchor, peer]);
        SqlSectionCreateCommand Make(SqlSectionCreateCommand.Original baseline, string name = "П2", long? after = 5) =>
            new(nonce, baseline, operation, session, name, after);

        var command = Make(original);
        var changes = command.Intent.Changes;
        Assert.Equal(2, changes.Count);
        Assert.Contains(changes, c => c.Target == new SqlWriteTarget(SqlWriteEntity.System, 7, "order") &&
            c.Expected.Equals(SqlWriteValue.From(1)) && c.Desired.Equals(SqlWriteValue.From(2)));
        Assert.DoesNotContain(changes, c => c.Target.Id == 5 && c.Target.Entity == SqlWriteEntity.System);
        Assert.NotEqual(command.Intent.RequestFingerprint, Make(original, "П3").Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint, Make(original, after: null).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint, Make(original with { Sections = [
            anchor with { Native = native with { Heading = "" } }, peer] }).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint, Make(original with { Sections = [
            anchor with { Native = native with { SmrBits = 0 } }, peer] }).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint,
            Make(original with { Title = original.Title with { Name = "КП " } }).Intent.RequestFingerprint);
        Assert.Single(Make(original with { Sections = [] }, after: null).Intent.Changes);
        Assert.Throws<SqlWriteDependencyException>(() => Make(original, after: 999));
        Assert.Throws<SqlWriteDependencyException>(() => Make(original with { Identity = owner with { AgreementId = 42 } }));
    }

    [Fact]
    public void ScopedSubsectionCreationBindsNativeParentAndExactSiblingOrder()
    {
        var owner = new SqlSectionIdentity(18, 12, Guid.NewGuid(), "", "kp", null,
            null, null, "", null, "18", null, false, true);
        SqlServerDatabase.SectionEntry Entry(long id, long? parent, int order, string name) =>
            new(id, parent, order, name) { Native = new(name, null, "", "", null) };
        var original = new SqlSectionCreateCommand.Original(owner, new("kp", null, "", "КП"),
            [Entry(5, null, 0, "П1"), Entry(6, 5, 1, "Этаж 1"), Entry(7, 5, 2, "Этаж 2"),
                Entry(8, null, 3, "В1")]);
        var nonce = Guid.NewGuid().ToString("N");
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        SqlSectionCreateCommand Make(long? anchor, bool subsection) =>
            new(nonce, original, operation, session, "Новый", anchor, subsection);
        var child = Make(6, true);
        Assert.Equal<long?>(7, child.FollowingSectionId);
        Assert.Equal<long?>(8, Make(6, false).FollowingSectionId);
        Assert.Null(Make(8, false).FollowingSectionId);
        Assert.Equal<long?>(5L, child.CreatedParentId);
        Assert.Null(Make(6, false).CreatedParentId);
        Assert.NotEqual(Make(6, false).Intent.RequestFingerprint, child.Intent.RequestFingerprint);
        Assert.NotEqual(Make(5, true).Intent.RequestFingerprint, child.Intent.RequestFingerprint);
        Assert.Contains(child.Intent.Changes, c => c.Target == new SqlWriteTarget(SqlWriteEntity.System, 7, "order") &&
            c.Expected.Equals(SqlWriteValue.From(2)) && c.Desired.Equals(SqlWriteValue.From(3)));
        Assert.DoesNotContain(child.Intent.Changes, c => c.Target.Entity == SqlWriteEntity.System && c.Target.Id == 5);
        Assert.Throws<SqlWriteDependencyException>(() => Make(null, true));
        Assert.Throws<SqlWriteDependencyException>(() => Make(999, true));
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("parent", false)]
    [InlineData("native-order", false)]
    [InlineData("display-order", false)]
    [InlineData("extra", false)]
    [InlineData("missing", false)]
    [InlineData("contract", false)]
    [InlineData("existing", false)]
    [InlineData("name", false)]
    [InlineData("occupied", false)]
    [InlineData("peer-position", true)]
    [InlineData("placeholder", true)]
    [InlineData("exact", true, false)]
    [InlineData("name", false, false)]
    [InlineData("occupied", false, false)]
    [InlineData("peer-position", true, false)]
    public void ScopedCreatedSubsectionRequiresExactPublishedTree(string drift, bool expected, bool subsection = true)
    {
        const int contract = 18, root = 5, sibling = 7, created = 9;
        var identity = new SqlSectionIdentity(contract, 12, Guid.NewGuid(), "", "kp", null,
            null, null, "", null, "18", null, false, true);
        var original = new SqlSectionCreateCommand.Original(identity, new("kp", null, "", "КП"),
            [new(root, null, 0, "П1") { Native = new("П1", null, "", "", null) },
             new(sibling, null, 1, "В1") { Native = new("В1", null, "", "", null) }]);
        var command = new SqlSectionCreateCommand(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), Guid.NewGuid(), "Этаж", root, subsection);
        EstimateRow Row(int id, int? parent) =>
            new(RowKind.System, parent.HasValue ? 1 : 0, 0, id, false, "", "Section", "", 0, 0, 0, null, false, "")
            { SystemId = id, ParentSystemId = parent };
        var rows = new List<EstimateRow> { Row(root, null), Row(created, !subsection ? null : drift == "parent" ? sibling : root), Row(sibling, null) };
        rows[1] = rows[1] with { Name = drift == "name" ? "Этаж " : "Этаж" };
        if (drift is "occupied" or "peer-position" or "placeholder")
            rows.Add(rows[1] with { Kind = RowKind.Position, Id = drift == "placeholder" ? 0 : 17,
                SystemId = drift == "peer-position" ? sibling : created });
        if (drift == "display-order") (rows[1], rows[2]) = (rows[2], rows[1]);
        if (drift == "extra") rows.Add(Row(99, null));
        if (drift == "missing") rows.RemoveAt(2);
        var native = new Dictionary<int, int?> { [root] = 0, [created] = drift == "native-order" ? 2 : 1, [sibling] = 2 };
        if (drift == "extra") native[99] = 3;
        if (drift == "missing") native.Remove(sibling);
        var document = new EstimateDocument(drift == "contract" ? contract + 1 : contract, "", "", "", "", "", 22,
            false, false, "", rows.Count, 0, rows, [], new(contract, "kp", "", 22, 0, 0, 0, 0, 0, 0))
            { NativeSectionOrders = native };
        Assert.Equal(expected, command.MatchesCreatedProjection(document, drift == "existing" ? root : created));
    }

    [Fact]
    public void ScopedSubsectionRoutesUseOneWriterAndExactProjection()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string App(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        string Db(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
        Assert.Contains("await CreateScopedSystemAsync(subsection);", App("EstimateView.Sections.cs"));
        Assert.Contains("scopedGuard: CanStartScopedSubsectionCreate", App("EstimateView.xaml.cs"));
        Assert.Contains("writeGuard: _scopedReadNonce is null ? null : CanStartScopedSubsectionCreate", App("EstimateView.TemporaryView.cs"));
        Assert.Contains("if (!CanStartScopedSubsectionCreate()) return;", App("EstimateView.Undo.cs"));
        var route = App("EstimateView.ScopedSectionCreate.cs");
        Assert.Contains("ReferenceEquals(anchorRow, selected ??", route);
        Assert.Contains("owner, submittedName, anchor, subsection)", route);
        Assert.Contains("!proof.Matches(loaded.Estimate, pending.Receipt, pending.Command.Intent.OperationId)", route);
        Assert.Contains("ReferenceEquals(document, Document) && ReferenceEquals(receipt, Receipt) && Receipt.OperationId == operation", route);
        Assert.Contains("command.FixtureNonce != _scopedReadNonce", route);
        Assert.Contains("pending.Command.Intent.ClientSessionId != _scopedSession", route);
        Assert.Contains("createSystem.MatchesCreatedProjection(document, id)", App("EstimateView.ScopedDiscount.cs"));
        var command = Db("SqlSectionCreateCommand.cs");
        Assert.Contains("new(id, plan.ParentId)", command);
        Assert.Equal(2, command.Split("requireIndependentOwner: true", StringSplitOptions.None).Length - 1);
        Assert.Contains("d.stage_of=@contract OR d.base_contract_id=@contract", Db("SqlServerSections.cs"));
    }

    [Fact]
    public void AddSection_RejectsLongNameBeforeNetwork()
    {
        var result = SqlServerDatabase.AddSection("not-a-connection-string", 1,
            new string('П', 256), false, null, "rev");
        Assert.False(result.Saved);
        Assert.Contains("255", result.Error!);
    }

    [Fact]
    public void ScopedSectionCreationRechecksTheFrozenAnchorAtFifoAdmission()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string App(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        var caller = App("EstimateView.ScopedSectionCreate.cs");
        Assert.Contains("ownerBeforeAdmission: OwnerBeforeAdmission", caller);
        var guard = caller.Split("bool OwnerBeforeAdmission()", StringSplitOptions.None)[1]
            .Split("bool Current()", StringSplitOptions.None)[0];
        Assert.Contains("SameOwner()", guard);
        Assert.Contains("ReferenceEquals(window, Window.GetWindow(this))", guard);
        Assert.Contains("ReferenceEquals(original, _scopedSystemCreateOriginal)", guard);
        Assert.Contains("ReferenceEquals(selectedSource, anchorRow?.Source)", guard);
        Assert.Contains("ScopedSystemSelectionCurrent(selection)", guard);
        var selection = caller.Split("private bool ScopedSystemSelectionCurrent(", StringSplitOptions.None)[1]
            .Split("private string? ScopedSystemSelectionIssue()", StringSplitOptions.None)[0];
        Assert.Contains("ReferenceEquals(scope.Primary, EstimateGrid.SelectedItem)", selection);
        Assert.Contains("scope.SystemId is null && scope.Rows.Length == 0 && GridSelectionScope.MatchesRows(EstimateGrid, scope.Rows)", selection);
        Assert.Contains("scope.Primary.Source.SystemId == scope.SystemId", selection);
        Assert.Contains("scope.Rows.Any(row => ReferenceEquals(row, scope.Primary))", selection);
        Assert.Contains("scope.Rows.All(row => row.Source.SystemId == scope.SystemId) && CommandSelectionCurrent(scope.Rows)", selection);
        var grid = App("GridSelectionScope.cs");
        Assert.Contains("grid.SelectedItems.Count != 0 || grid.SelectedCells.Count != 0", grid);
        Assert.Contains("if (expected.Count == 0) return !HasSelection(grid);", grid);
        Assert.Contains("!ReferenceEquals(selected[i], row) || !IsCurrentRow(grid, row)", grid);
        Assert.Contains("IsRealCommandSelection(rows, allowAreaSummary) && GridSelectionScope.MatchesRows(EstimateGrid, rows)", App("EstimateView.CommandSelection.cs"));
        Assert.DoesNotContain("CanStartScopedSectionCreate", guard);
        Assert.DoesNotContain("ScopedEstimateReady", guard);
        var dispatcher = App("EstimateView.ScopedDiscount.cs");
        var handoff = dispatcher.Split("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(", StringSplitOptions.None)[1];
        Assert.True(handoff.IndexOf("ownerBeforeAdmission?.Invoke()", StringComparison.Ordinal) <
                    handoff.IndexOf("GetOrCreateScopedQueue", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0L, 1L, "П1")]
    [InlineData(1L, 0L, "П1")]
    [InlineData(1L, 1L, "   ")]
    public void RenameSection_RejectsInvalidInputWithoutConnecting(long contractId, long systemId, string name)
    {
        var result = SqlServerDatabase.RenameSection("not-a-connection-string", contractId,
            systemId, name, "rev");
        Assert.False(result.Saved);
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData(false, null, null, "", 5)]
    [InlineData(false, 40L, null, "", 3)]
    [InlineData(false, 10L, null, "", 3)]
    [InlineData(true, 10L, 10L, "A", 3)]
    [InlineData(true, 40L, 10L, "A", 2)]
    [InlineData(true, 50L, 10L, "A", 3)]
    [InlineData(true, 20L, 20L, "B", 5)]
    public void SectionInsertPreservesRootAndSiblingOrder(bool subsection, long? anchor,
        long? expectedParent, string expectedParentName, int expectedIndex)
    {
        SqlServerDatabase.SectionEntry[] source =
        [
            new(40, 10, 0, "A1"), new(10, null, 1, "A"), new(20, null, 1, "B"),
            new(30, 20, 2, "B1"), new(50, 10, 2, "A2")
        ];
        Assert.True(SqlServerDatabase.TryPlanSectionInsertion(source, subsection, anchor, out var plan, out var error), error);
        Assert.NotNull(plan);
        Assert.Equal(expectedParent, plan.ParentId);
        Assert.Equal(expectedParentName, plan.ParentName);
        Assert.Equal<long>([10, 40, 50, 20, 30], plan.ExistingRows.Select(row => row.Id));
        Assert.Equal<long?>([null, 10, 10, null, 20], plan.ExistingRows.Select(row => row.ParentId));
        Assert.Equal(expectedIndex, plan.InsertionIndex);
    }

    [Fact]
    public void SectionInsertAllowsTheFirstRootAndRejectsMissingAnchor()
    {
        Assert.True(SqlServerDatabase.TryPlanSectionInsertion([], false, null, out var first, out var error), error);
        Assert.NotNull(first);
        Assert.Null(first.ParentId);
        Assert.Empty(first.ExistingRows);
        Assert.Equal(0, first.InsertionIndex);
        Assert.False(SqlServerDatabase.TryPlanSectionInsertion([], true, 99, out var missing, out error));
        Assert.Null(missing);
        Assert.Contains("отсутствует", error);
        Assert.False(SqlServerDatabase.TryPlanSectionInsertion([new(1, null, 0, "A")], false, 99, out missing, out error));
        Assert.Null(missing);
        Assert.Contains("отсутствует", error);
    }

    [Fact]
    public void SectionInsertRejectsMalformedGraphsBeforeReturningAnyPlan()
    {
        SqlServerDatabase.SectionEntry[][] invalid =
        [
            [new(1, 23, 0, "Orphan")],
            [new(1, 1, 0, "Self-parent")],
            [new(1, 2, 0, "Cycle"), new(2, 1, 1, "Cycle")],
            [new(1, null, 0, "Root"), new(2, 1, 1, "Child"), new(3, 2, 2, "Grandchild")],
            [new(1, null, 0, "Root"), new(1, 1, 1, "Duplicate")],
            [new(0, null, 0, "Invalid ID")],
            [new(2, null, 0, "B"), new(1, null, 0, "A")]
        ];
        foreach (var source in invalid)
        {
            Assert.False(SqlServerDatabase.TryPlanSectionInsertion(source, false, null, out var plan, out var error));
            Assert.Null(plan);
            Assert.Contains("Некорректная структура", error);
        }
    }

    [Fact]
    public void SectionInsertPreservesTheExactSlotInALargeInterleavedTree()
    {
        const int roots = 10_000;
        var source = Enumerable.Range(1, roots).Select(i => new SqlServerDatabase.SectionEntry(i, null, 0, "Root"))
            .Concat(Enumerable.Range(1, roots).Select(i => new SqlServerDatabase.SectionEntry(i + roots, i, 1, "Child")))
            .ToArray();
        Assert.True(SqlServerDatabase.TryPlanSectionInsertion(source, true, roots * 2 - 1, out var plan, out var error), error);
        Assert.NotNull(plan);
        Assert.Equal(roots * 2, plan.ExistingRows.Count);
        Assert.Equal(roots - 1L, plan.ParentId);
        Assert.Equal(roots * 2 - 2, plan.InsertionIndex);
        Assert.Equal(roots * 2 - 1L, plan.ExistingRows[plan.InsertionIndex - 1].Id);
        Assert.Equal((long)roots, plan.ExistingRows[plan.InsertionIndex].Id);
    }

    [Fact]
    public void AddSectionPlansExactOrderBeforeInsertingAnyRow()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerSections.cs"));
        var route = sql[sql.IndexOf("public static InsertSectionResult AddSection(", StringComparison.Ordinal)..
            sql.IndexOf("public static SaveResult RenameSection(", StringComparison.Ordinal)];
        var plan = route.IndexOf("TryPlanSectionInsertion(original, subsection, anchorSystemId", StringComparison.Ordinal);
        Assert.True(plan >= 0);
        Assert.True(plan < route.IndexOf("InsertSectionInTransaction(conn, tx, contractId, cleanName, plan)", StringComparison.Ordinal));
        Assert.DoesNotContain("groups.FirstOrDefault", route);
    }

    [Fact]
    public void SectionInsertUsesTransactionOwnedKernelAndChecksFinalNativeRows()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerSections.cs"));
        var legacy = sql.IndexOf("public static InsertSectionResult AddSection(", StringComparison.Ordinal);
        var kernel = sql.IndexOf("internal static SectionInsertionEvidence InsertSectionInTransaction(", StringComparison.Ordinal);
        var rename = sql.IndexOf("public static SaveResult RenameSection(", StringComparison.Ordinal);
        Assert.True(0 <= legacy && legacy < kernel && kernel < rename);
        var wrapper = sql[legacy..kernel];
        Assert.Contains("InsertSectionInTransaction(conn, tx, contractId, cleanName, plan)", wrapper);
        Assert.Contains("RequireDocumentBaseline(conn, tx", wrapper);
        Assert.Contains("KpArchiveExistsForContractSql", wrapper);
        Assert.Contains("INSERT INTO dbo.change_log", wrapper);
        Assert.Contains("OUTPUT INSERTED.id INTO @audit", wrapper);
        Assert.Contains("auditReader.NextResult()", wrapper);
        var terminal = wrapper.IndexOf("VerifySectionInsertion(conn, tx, contractId, objectId, cleanName, original, inserted,", StringComparison.Ordinal);
        Assert.True(terminal > wrapper.IndexOf("SqlDmlCount.Execute(update)", StringComparison.Ordinal));
        Assert.True(terminal < wrapper.IndexOf("DocumentWriteReceipt(conn, tx", StringComparison.Ordinal));
        Assert.Contains("DocumentWriteReceipt(conn, tx", wrapper);
        Assert.Contains("tx.Commit()", wrapper);
        Assert.DoesNotContain("INSERT INTO dbo.systems", wrapper);
        var dml = sql[kernel..rename];
        Assert.Contains("ReferenceEquals(tx.Connection, conn)", dml);
        Assert.Contains("OUTPUT INSERTED.id INTO @created", dml);
        Assert.Contains("reader.NextResult()", dml);
        Assert.Contains("SqlDmlCount.Execute(renumber, VerifyInsertedSectionSql)", dml);
        Assert.Contains("sy.[order]<>o.ord", dml);
        Assert.Contains("parent_id BIGINT NULL", dml);
        Assert.Contains("sy.parent_id<>o.parent_id", dml);
        Assert.Contains("sy.parent_id IS NULL AND o.parent_id IS NOT NULL", dml);
        Assert.Contains("sy.parent_id IS NOT NULL AND o.parent_id IS NULL", dml);
        Assert.Contains("sy.id=@id", dml);
        Assert.Contains("CONVERT(varbinary(max),CONVERT(nvarchar(max),sy.name))", dml);
        Assert.Contains("sy.parent_id IS NULL AND @parent IS NULL", dml);
        Assert.Contains("BitConverter.DoubleToInt64Bits(reader.GetDouble(4))", sql);
        Assert.Contains("ReadNativeSectionEntry(r)", wrapper);
        Assert.Contains("actual.Native != expectedNative", sql);
        Assert.Contains("actual.Order != order", sql);
        Assert.Contains("inserted.OrderedRows.Count != original.Count + 1", sql);
        Assert.Contains("c.object_id=@object AND c.locked=0", sql);
        Assert.Contains("WHERE p.system_id=@id", sql);
        Assert.Contains("log.id=@audit AND log.entity_id=@id", sql);
        Assert.Contains("log.contract_id=@contract AND log.object_id=@object", sql);
        Assert.Contains("CONVERT(varbinary(max),log.details)=CONVERT(varbinary(max),@details)", sql);
        Assert.Contains("DATALENGTH(log.details)=DATALENGTH(@details)", sql);
        Assert.Contains("WHERE linked.parent_id=@id", sql);
        Assert.Contains("WHERE linked.stage_sys_src=@id", sql);
        Assert.DoesNotContain("Commit(", dml);
        Assert.DoesNotContain("meta.rev", dml);
    }

    [Fact]
    public void LegacyAddSectionReusesTheExactOwnerTitleProofBeforePublishingReceipt()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerSections.cs"));
        var route = sql.Split("public static InsertSectionResult AddSection(", StringSplitOptions.None)[1]
            .Split("internal sealed record SectionAuditTitleBasis(", StringSplitOptions.None)[0];
        var capture = route.IndexOf("titleBasis = SectionAuditTitleBasis.ReadLegacy(r, start: 2)", StringComparison.Ordinal);
        var insert = route.IndexOf("InsertSectionInTransaction(conn, tx", StringComparison.Ordinal);
        var audit = route.IndexOf("InsertSectionAudit(conn, tx", StringComparison.Ordinal);
        var revision = route.IndexOf("SqlDmlCount.Execute(update)", StringComparison.Ordinal);
        var verify = route.IndexOf("titleBasis: titleBasis", StringComparison.Ordinal);
        var receipt = route.IndexOf("DocumentWriteReceipt(conn, tx", StringComparison.Ordinal);
        var commit = route.IndexOf("tx.Commit()", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < insert && insert < audit && audit < revision &&
            revision < verify && verify < receipt && receipt < commit);
        Assert.Contains("var title = titleBasis.Display;", route);
        var proof = sql.Split("internal static void VerifySectionInsertion(", StringSplitOptions.None)[1]
            .Split("internal static SectionInsertionEvidence InsertSectionInTransaction(", StringSplitOptions.None)[0];
        Assert.Contains("SELECT c.kind,c.number,c.[date],c.name FROM dbo.contracts", proof);
        Assert.Contains("titleBasis.LegacyNativeDate is null", proof);
        Assert.Contains("SectionAuditTitleBasis.Read(reader) : SectionAuditTitleBasis.ReadLegacy(reader)", proof);
        Assert.Single(proof.Split("new SqlCommand(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void LegacySectionAuditTitlePreservesDisplayedFormatButProvesExactSqlDateAndNullText()
    {
        var native = new DateTime(2026, 12, 17, 1, 2, 3).AddTicks(123);
        var first = Read(2, "main", "01", native, "Договор");
        Assert.Equal(first, Read(0, "main", "01", native, "Договор"));
        Assert.Equal(Documents.ContractTitleText("main", "01",
            Convert.ToString(native, System.Globalization.CultureInfo.InvariantCulture)!, "Договор"), first.Display);
        var sameDisplay = Read(0, "main", "01", native.AddTicks(1), "Договор");
        Assert.Equal(first.Display, sameDisplay.Display);
        Assert.NotEqual(first, sameDisplay);
        Assert.Equal(SqlWriteValue.From(native), first.LegacyNativeDate);
        Assert.NotEqual(Read(0, "kp", "01", null, "Договор"), Read(0, "kp", "01", "", "Договор"));
        Assert.NotEqual(Read(0, "kp", null, "", null), Read(0, "kp", "", "", ""));
        Assert.NotEqual(Read(0, "kp", "01", " 17.12.2026 ", "Договор"), Read(0, "kp", "01", "17.12.2026", "Договор"));

        static SqlServerDatabase.SectionAuditTitleBasis Read(int start, string? kind, string? number,
            object? date, string? name)
        {
            using var table = new System.Data.DataTable();
            for (var i = 0; i < start + 4; i++) table.Columns.Add($"c{i}", typeof(object));
            var values = Enumerable.Repeat<object>(-1L, start).Concat(new[] {
                (object?)kind ?? DBNull.Value, (object?)number ?? DBNull.Value,
                date ?? DBNull.Value, (object?)name ?? DBNull.Value
            }).ToArray();
            table.Rows.Add(values);
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            return SqlServerDatabase.SectionAuditTitleBasis.ReadLegacy(reader, start);
        }
    }

    [Fact]
    public void SectionWritersUseOriginalDocumentAndOwnTransactionReceipt()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerSections.cs"))
            .Replace("\r\n", "\n");
        Assert.Equal(2, sql.Split("RequireDocumentBaseline(conn, tx, (int)contractId, expectedRevision, currentRev, documentBaseline)").Length - 1);
        // AddSection admission and terminal readback, plus RenameSection admission.
        Assert.Equal(3, sql.Split("SqlServerWorkspace.KpArchiveExistsForContractSql").Length - 1);
        Assert.Equal(2, sql.Split("var receipt = DocumentWriteReceipt(conn, tx, (int)contractId, expectedRevision, currentRev, newRev, before);\n        tx.Commit();").Length - 1);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Sections.cs"));
        Assert.Contains("name, subsection, anchorId, revision, baseline", ui);
        Assert.Contains("systemId, name, revision, baseline", ui);
        Assert.Contains("if (result.WriteReceipt is { } receipt) AcceptMoveReceipt(receipt);", ui);
        Assert.Contains("AcceptMoveReceipt(result);", ui);
    }

    [Fact]
    public void SectionDeletionAndFirstInsertUsePinnedScopeAndReceipts()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        foreach (var name in new[] { "SqlServerSectionActions.cs", "SqlServerPositions.cs", "SqlServerDatabase.cs" })
        {
            var source = File.ReadAllText(Path.Combine(db, name));
            Assert.Contains("RequireDocumentBaseline(conn, tx, (int)contractId, expectedRevision", source);
            var archiveGuardSource = source;
            if (name == "SqlServerDatabase.cs")
            {
                Assert.Contains("ApplyAddPosition(conn, tx, contractId, systemId, afterId, parentId, createFirstSection)", source);
                archiveGuardSource = File.ReadAllText(Path.Combine(db, "SqlServerPositions.Insert.cs"));
            }
            Assert.Contains("IsKpArchived(conn, tx, contractId)", archiveGuardSource);
            Assert.Contains("var receipt = DocumentWriteReceipt(conn, tx, (int)contractId, expectedRevision", source);
        }
        var deletion = File.ReadAllText(Path.Combine(db, "SqlServerSectionActions.cs"));
        Assert.Contains("LoadContractSections(conn, tx, contractId, native: true)", deletion);
        Assert.Contains("INTO #doomed_aux", deletion);
        Assert.Contains("CREATE UNIQUE CLUSTERED INDEX IX_doomed_aux ON #doomed_aux(kind,id)", deletion);
        Assert.Contains("a.kind=1 AND a.id=t.id AND a.position_id=t.position_id", deletion);
        Assert.Contains("a.kind=2 AND a.id=t.id AND a.position_id=t.position_id", deletion);
        Assert.Contains("a.kind=3 AND a.id=t.id AND a.position_id=t.position_id", deletion);
        Assert.Contains("WHERE t.shipment_id IS NULL", deletion);
        Assert.Contains("sh.id=t.shipment_id AND sh.fixed=1", deletion);
        Assert.Contains("r.system_id=p.system_id AND r.parent_id=p.parent_id", deletion);
        Assert.Contains("Section deletion dependencies changed after positions", deletion);
        var log = deletion.IndexOf("InsertSectionLifecycleAudit(conn, tx, contractId", StringComparison.Ordinal);
        var bump = deletion.IndexOf("var newRev = BumpPositionRevision(conn, tx);", log, StringComparison.Ordinal);
        var terminal = deletion.IndexOf("VerifySectionDeletion(conn, tx, contractId, contract.Value.ObjectId, remaining, sectionId, audit, details);", bump, StringComparison.Ordinal);
        var receipt = deletion.IndexOf("var receipt = DocumentWriteReceipt", terminal, StringComparison.Ordinal);
        var commit = deletion.IndexOf("tx.Commit();", receipt, StringComparison.Ordinal);
        Assert.True(log >= 0 && bump > log && terminal > bump && receipt > terminal && commit > receipt);
        var proof = deletion[deletion.IndexOf("private static void VerifySectionDeletion(", StringComparison.Ordinal)..];
        Assert.Contains("Section deletion owner changed", proof);
        Assert.Contains("JOIN #doomed_sections s ON s.id=sy.id", proof);
        Assert.Contains("JOIN #doomed_rows r ON r.id=p.id", proof);
        Assert.Contains("JOIN #doomed_aux a ON a.kind=1 AND a.id=t.id", proof);
        Assert.Contains("JOIN #doomed_aux a ON a.kind=2 AND a.id=t.id", proof);
        Assert.Contains("JOIN #doomed_aux a ON a.kind=3 AND a.id=t.id", proof);
        Assert.Contains("actual.Order != order || actual.Native != expected.Native", proof);
        Assert.Contains("if (reader.Read())", proof);
        Assert.Contains("RequireSectionAuditId(reader, audit.Id", proof);
        Assert.Contains("if (reader.NextResult())", proof);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Sections.cs"));
        Assert.Contains("_sqlConnectionString, _contractId, revision, baseline));", ui);
        Assert.Contains("sectionId, revision, baseline)", ui);
        Assert.Contains("if (sqlAttempted && !receiptReceived) MainWindow.Undo?.Forget(_contractId);", ui);
    }

    [Fact]
    public void DeleteSectionRequiresItsOwnNativeAuditAfterTheRevisionTrigger()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Db(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
        var deletion = Db("SqlServerSectionActions.cs");
        Assert.Contains("var audit = InsertSectionLifecycleAudit(conn, tx, contractId", deletion);
        var readback = deletion.Split("private static void VerifySectionDeletion(", StringSplitOptions.None)[1];
        Assert.Contains("SectionLifecycleAuditReadSql(", readback);
        Assert.Contains("RequireSectionAuditId(reader, audit.Id", readback);
        var audit = Db("SqlServerSections.cs");
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.ts INTO @audit", audit);
        Assert.Contains("log.ts=@audit_ts", audit);
        Assert.Contains("DATALENGTH(log.[user])=DATALENGTH(@audit_user)", audit);
        Assert.Contains("WHERE log.id=@audit AND log.entity_id=@id", audit);
    }

    [Fact]
    public void RenameSection_RejectsLongNameBeforeNetwork()
    {
        var result = SqlServerDatabase.RenameSection("not-a-connection-string", 1,
            1, new string('П', 256), "rev");
        Assert.False(result.Saved);
        Assert.Contains("255", result.Error!);
    }
}
