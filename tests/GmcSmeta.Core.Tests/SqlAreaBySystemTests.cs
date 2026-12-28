using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAreaBySystemTests
{
    private static readonly Guid Epoch = Guid.NewGuid();
    private const string Nonce = "11223344556677889900aabbccddeeff";

    private static Dictionary<string, object?> Row(long id, long system, int ordinal, string name, double qty,
        string json = "", string formula = "")
    {
        var row = SqlServerDatabase.ProjectAreaSummary(id, system, ordinal,
            new AreaCollapsePlan.Group(system, "dummy", name, []), new(1m, 1m, null));
        row["qty"] = qty;
        row["price"] = 15d;
        row["unit"] = "м";
        row["extra_json"] = json;
        row["formulas"] = formula;
        return row;
    }

    private static SqlAreaBySystemCommand.Original Basis(string formula = "", string mode = "")
    {
        var identity = new SqlSectionIdentity(1, 21, Epoch, "", "kp", null, null, null,
            "", null, null, null, false, true);
        var image = new UndoSnapshot(1, new()
        {
            ["contract"] = [new() { ["id"] = 1L, ["name"] = "КП", ["m2_mode"] = mode }],
            ["systems"] =
            [
                new() { ["id"] = 10L, ["name"] = "П1" },
                new() { ["id"] = 11L, ["name"] = "П2" },
            ],
            ["positions"] =
            [
                Row(17, 10, 4, "Воздуховод 200x100 b=0.5", 2d, " { \"custom\": 7 } ", formula),
                Row(18, 11, 2, "Воздуховод 200x100 b=0.5", 3d),
                Row(19, 10, 9, "Решётка", 1d),
            ],
        });
        return new(identity, new(image, "context"));
    }

    [Fact]
    public void Owned_area_read_admission_requires_physical_incoming_keys_without_permission_screens()
    {
        var proof = SqlAreaBySystemCommand.Original.ReferencePrerequisiteSql;
        foreach (var (table, key) in new[]
        {
            ("contracts","stage_of"), ("contracts","base_contract_id"), ("acts","contract_id"),
            ("systems","contract_id"), ("positions","system_id"), ("positions","stage_src"),
            ("positions","parent_id"), ("act_lines","position_id"), ("procurement","position_id"),
            ("movements","position_id"), ("shipment_lines","position_id")
        })
            Assert.Contains($"(N'{table}',N'{key}')", proof);
        Assert.Contains("ix.key_ordinal=1", proof);
        Assert.Contains("i.has_filter=0", proof);
        Assert.Contains("i.is_disabled=0", proof);
        Assert.Contains("i.allow_row_locks=1", proof);
        Assert.Contains("c.user_type_id=c.system_type_id", proof);
        Assert.DoesNotContain("HAS_PERMS_BY_NAME", proof);
        Assert.DoesNotContain("ALTER TABLE", proof);
        Assert.DoesNotContain("GRANT ", proof);

        var snapshot = SqlAreaBySystemCommand.Original.ExternalReferencesCommand(write: false);
        var writer = SqlAreaBySystemCommand.Original.ExternalReferencesCommand(write: true);
        Assert.Equal(SqlAreaBySystemCommand.Original.ExternalReferencesSql, writer);
        Assert.Equal(snapshot, writer.Replace(" WITH (HOLDLOCK, FORCESEEK)", " WITH (FORCESEEK)", StringComparison.Ordinal));
        Assert.Equal(writer, snapshot.Replace(" WITH (FORCESEEK)", " WITH (HOLDLOCK, FORCESEEK)", StringComparison.Ordinal));
        Assert.Equal(11, System.Text.RegularExpressions.Regex.Matches(snapshot, @"WITH \(FORCESEEK\)").Count);
        Assert.Equal(11, System.Text.RegularExpressions.Regex.Matches(writer, @"WITH \(HOLDLOCK, FORCESEEK\)").Count);
        Assert.DoesNotContain("HOLDLOCK", snapshot);
        foreach (var dependency in new[]
        {
            "WHERE stage_of=@contract)", "WHERE base_contract_id=@contract)", "WHERE contract_id=@contract)",
            "p.stage_src IS NOT NULL", "x.stage_src=p.id)", "x.parent_id=p.id AND x.system_id<>p.system_id)",
            "act_lines a WITH (FORCESEEK) WHERE a.position_id=p.id)",
            "procurement q WITH (FORCESEEK) WHERE q.position_id=p.id)",
            "movements m WITH (FORCESEEK) WHERE m.position_id=p.id)",
            "shipment_lines s WITH (FORCESEEK) WHERE s.position_id=p.id)"
        })
            Assert.Contains(dependency, snapshot);
        Assert.DoesNotContain("stage_of=@contract OR base_contract_id", writer);
    }

    [Fact]
    public void SnapshotAreaDependencySeeksRemainBehindTheExactNativePrerequisiteAndOwner()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var file = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlAreaBySystemCommand.Original.cs"));
        var start = file.IndexOf("internal static Inspection ReadOwned(", StringComparison.Ordinal);
        var end = file.IndexOf("private const string MissingIndexSql", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var owned = file[start..end];
        var prerequisite = owned.IndexOf("RequireReferencePrerequisites(conn, tx, token);", StringComparison.Ordinal);
        var owner = owned.IndexOf("SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contractId, token)", StringComparison.Ordinal);
        var query = owned.IndexOf("ExternalReferencesCommand(write)", StringComparison.Ordinal);
        Assert.True(prerequisite >= 0 && owner > prerequisite && query > owner);
        Assert.Contains("!ReferenceEquals(tx.Connection, conn)", owned);
        Assert.Contains("tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted)", owned);
        Assert.Contains("var write = tx.IsolationLevel == IsolationLevel.ReadCommitted;", owned);
        Assert.Contains("using var linked = new SqlCommand(CapturePrincipalSql + sql, conn, tx);", owned);
        Assert.Contains("if (SqlFlag.Require(SqlReadCancellation.Scalar(linked, token)))", owned);
    }

    [Fact]
    public void Own_area_undo_never_assumes_hidden_cascade_or_unknown_foreign_keys_are_safe()
    {
        var proof = SqlAreaBySystemCommand.Original.ReferencePrerequisiteSql;
        var fk = proof[proof.IndexOf("FROM sys.foreign_keys fk", StringComparison.Ordinal)..];
        Assert.Contains(SqlWriteProtocolAdmission.MetadataVisiblePredicate, proof);
        Assert.Contains("fk.referenced_object_id=OBJECT_ID(N'dbo.positions',N'U')", fk);
        Assert.Contains("fk.is_disabled=1 THEN N'FK_DISABLED'", proof);
        Assert.Contains("fk.is_not_trusted=1 THEN N'FK_UNTRUSTED'", proof);
        Assert.Contains("fk.is_not_for_replication=1 THEN N'FK_REPLICATION'", proof);
        Assert.Contains("fk.delete_referential_action<>0", fk);
        Assert.Contains("fkc.constraint_object_id=fk.object_id)<>1", fk);
        Assert.Contains("t.schema_id=SCHEMA_ID(N'dbo')", fk);
        Assert.Contains("fkc.constraint_object_id=fk.object_id AND r.name=N'id'", fk);
        Assert.Contains("THEN 4 ELSE 0 END", proof);
        var allowed = new (string Table, string Column)[]
        {
            ("positions","parent_id"), ("positions","stage_src"), ("act_lines","position_id"),
            ("procurement","position_id"), ("movements","position_id"), ("shipment_lines","position_id")
        };
        foreach (var (table, column) in allowed)
            Assert.Contains($"(N'{table}',N'{column}')", fk);
        Assert.Equal(allowed.Length, System.Text.RegularExpressions.Regex.Matches(fk, @"\(N'\w+',N'\w+'\)").Count);
    }

    [Theory]
    [InlineData(1, "FROM sys.indexes", "LEADING_INDEX")]
    [InlineData(4, "FROM sys.foreign_keys", "FK_UNREVIEWED")]
    public void DetailsReuseTheAdmissionPredicateAndStayBounded(int state, string marker, string reason)
    {
        var proof = SqlAreaBySystemCommand.Original.ReferencePrerequisiteSql;
        var detail = Assert.IsType<string>(SqlAreaBySystemCommand.Original.ReferenceDetailsSql(state));
        var start = detail.IndexOf("FROM (", StringComparison.Ordinal) + "FROM (".Length;
        var end = detail.IndexOf(") AS x WHERE", StringComparison.Ordinal);
        Assert.True(end > start);
        Assert.Contains(detail[start..end], proof);
        Assert.StartsWith("SELECT TOP (9)", detail);
        Assert.Contains(marker, detail);
        Assert.Contains(reason, detail);
        Assert.Contains(SqlWriteProtocolAdmission.MetadataVisiblePredicate, detail);
        Assert.DoesNotContain("ALTER TABLE", detail);
        Assert.DoesNotContain("GRANT ", detail);
        Assert.Null(SqlAreaBySystemCommand.Original.ReferenceDetailsSql(0));
        Assert.Null(SqlAreaBySystemCommand.Original.ReferenceDetailsSql(3));
    }

    [Fact]
    public void AreaBlockerNamesAnObjectButCannotIntroduceUserVisibleExtraLines()
    {
        var detail = SqlAreaBySystemCommand.Original.DescribeReferenceBlocker("dbo.positions", "parent_id", "LEADING_INDEX");
        var refusal = Assert.Throws<SqlWriteDependencyException>(() =>
            SqlAreaBySystemCommand.Original.RequireReferencePrerequisiteResult(1, [detail]));
        Assert.Contains("dbo.positions (parent_id)", refusal.Message);
        var fk = SqlAreaBySystemCommand.Original.DescribeReferenceBlocker("dbo.special\nnotes", "FK_extra", "FK_DELETE_ACTION");
        Assert.Contains("dbo.special notes (FK_extra)", fk);
        Assert.DoesNotContain("\n", fk);
        Assert.Contains("при удалении", fk);
    }

    [Theory]
    [InlineData(1, "индексы")]
    [InlineData(3, "видимость")]
    [InlineData(4, "внешние ключи")]
    [InlineData(5, "допуск")]
    public void Missing_area_dependency_proofs_refuse_admission(int state, string reason)
    {
        SqlAreaBySystemCommand.Original.RequireReferencePrerequisiteResult(0);
        Assert.Contains(reason, Assert.Throws<SqlWriteDependencyException>(() =>
            SqlAreaBySystemCommand.Original.RequireReferencePrerequisiteResult(state)).Message);
    }

    [Fact]
    public void Missing_optional_area_registration_never_falls_back_to_another_protocol()
    {
        Assert.DoesNotContain(SqlAreaBySystemCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(SqlAreaBySystemCommand.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        var command = SqlAreaBySystemCommand.Prepare(Guid.NewGuid().ToString("N"), Basis(),
            Guid.NewGuid(), Guid.NewGuid());
        if (!SqlWriteProtocolAdmission.IsFixture32Kind(command.Kind))
            Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Prepare(command.Intent, command));
        else
            Assert.NotNull(SqlWriteExecutor.Prepare(command.Intent, command).FixtureNonce);
    }

    [Fact]
    public void OwnAreaCommandRecordsBeforeExactTerminalRead()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var file = Path.Combine(root!.FullName, "src/GmcSmeta.Core/Db/SqlAreaBySystemCommand.cs");
        Assert.True(File.Exists(file), "The by-system command must adopt the scoped writer rather than the legacy wrapper.");
        var cs = File.ReadAllText(file);
        var apply = cs.Split("private SqlWriteReceipt ApplyCore(")[1];
        var record = apply.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        Assert.True(record >= 0);
        Assert.True(apply.IndexOf("RequireCurrent(conn, tx, expected)", StringComparison.Ordinal) > record);
        Assert.DoesNotContain("BumpPositionRevision(", cs);
        Assert.DoesNotContain("tx.Commit(", cs);
    }

    [Fact]
    public void BySystemUsesOwnedChildrenAndPreservesNativeMetadataAndOtherRows()
    {
        var original = Basis();
        var rows = original.ProjectCollapsed([30,31]).Snapshot.Rows("positions");
        Assert.Equal(5, rows.Count);
        Assert.Equal(30L, rows[0]["parent_id"]);
        Assert.Equal(31L, rows[1]["parent_id"]);
        Assert.Equal(10, rows[3]["order"]);
        Assert.Equal(3, rows[4]["order"]);
        Assert.Equal(10L, rows[3]["system_id"]);
        Assert.Equal(11L, rows[4]["system_id"]);
        Assert.Equal(1.2d, rows[3]["qty"]);
        Assert.Equal(25d, rows[3]["price"]);
        Assert.Null(rows[3]["purchase_price"]);
        Assert.Contains("\"custom\":7", (string)rows[0]["extra_json"]!);
        Assert.Equal(4, rows[0]["order"]);
        Assert.Equal((10L,4), AreaCollapsePlan.OriginalLocation((string)rows[0]["extra_json"]!));
        Assert.Same(original.Image.Snapshot.Rows("positions")[2], rows[2]);
        Assert.Equal(" { \"custom\": 7 } ", original.Image.Snapshot.Rows("positions")[0]["extra_json"]);
        Assert.Null(original.Image.Snapshot.Rows("positions")[0]["parent_id"]);
    }

    [Fact]
    public void RectangularBySystemBindsTheExactSubsetModeJournalAndOwnInverse()
    {
        var seed = Basis();
        var tables = seed.Image.Snapshot.TableNames.ToDictionary(key => key, key => seed.Image.Snapshot.Rows(key).ToList());
        tables["positions"].Add(Row(20, 10, 5, "Воздуховод Ø160 b=0.5", 4d));
        var ordinary = new SqlAreaBySystemCommand.Original(seed.Identity,
            new(new UndoSnapshot(1, tables), seed.Image.Context));
        var selected = Assert.IsType<SqlAreaBySystemCommand.Original>(ordinary.RectangularVariant);
        Assert.Same(ordinary.Image, selected.Image);
        Assert.Same(ordinary.Identity, selected.Identity);
        Assert.Contains(ordinary.Groups.SelectMany(group => group.Rows), row => row.Id == 20);
        Assert.Equal(new long[] { 17, 18 }, selected.Groups.SelectMany(group => group.Rows).Select(row => row.Id));

        var owner = Guid.NewGuid();
        var rect = SqlAreaBySystemCommand.Prepare(Nonce, selected, Guid.NewGuid(), owner);
        var intent = rect.Intent;
        Assert.Equal("sys_rect", Assert.Single(intent.Changes).Desired.Value);
        Assert.Equal("sys", Assert.Single(SqlAreaBySystemCommand.Prepare(Nonce, ordinary, Guid.NewGuid(), owner).Intent.Changes).Desired.Value);
        var expected = selected.ProjectCollapsed([30,31]);
        Assert.Equal("sys_rect", expected.Snapshot.Rows("contract").Single()["m2_mode"]);
        Assert.Same(ordinary.Image.Snapshot.Rows("positions").Single(row => (long)row["id"]! == 20),
            expected.Snapshot.Rows("positions").Single(row => (long)row["id"]! == 20));
        var accepted = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(intent, intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)))
            { GeneratedIdentity = rect.EncodeProtectedIds([30,31]) });
        Assert.True(rect.MatchesReadback(new(selected.Identity, expected), accepted));

        var inverse = rect.PrepareOwnExpand(accepted, Guid.NewGuid(), owner);
        Assert.Equal("sys_rect", Assert.Single(inverse.Intent.Changes).Expected.Value);
        Assert.Equal("", Assert.Single(inverse.Intent.Changes).Desired.Value);
        var ownUndo = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new(inverse.Intent, inverse.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        Assert.Equal("sys_rect", Assert.Single(inverse.PrepareOwnRedo(ownUndo, Guid.NewGuid(), owner).Intent.Changes).Desired.Value);
        Assert.Throws<InvalidOperationException>(() => SqlAreaBySystemCommand.Prepare(Nonce, ordinary, intent.OperationId, owner)
            .PrepareOwnExpand(accepted, Guid.NewGuid(), owner));
        expected.Snapshot.Rows("contract").Single()["m2_mode"] = "sys";
        Assert.False(rect.MatchesReadback(new(selected.Identity, expected), accepted));
    }

    [Fact]
    public void CircularOnlyDoesNotPrepareAnEmptyRectangularCommand()
    {
        var seed = Basis();
        var tables = seed.Image.Snapshot.TableNames.ToDictionary(key => key, key => seed.Image.Snapshot.Rows(key)
            .Select(row => new Dictionary<string, object?>(row, StringComparer.Ordinal)).ToList());
        foreach (var row in tables["positions"]) row["name"] = "Воздуховод Ø160 b=0.5";
        var circular = new SqlAreaBySystemCommand.Original(seed.Identity, new(new UndoSnapshot(1, tables), seed.Image.Context));
        Assert.NotEmpty(circular.Groups);
        Assert.Null(circular.RectangularVariant);
    }

    [Fact]
    public void RejectsUnknownAndCollidingIdentitiesAndUnrepresentedDocumentModes()
    {
        var original = Basis();
        Assert.Throws<InvalidDataException>(() => original.ProjectCollapsed([30]));
        Assert.Throws<InvalidDataException>(() => original.ProjectCollapsed([30,30]));
        Assert.Throws<InvalidDataException>(() => original.ProjectCollapsed([17,31]));
        Assert.Throws<SqlWriteDependencyException>(() => Basis(formula: "{\"qty\":\"=2*3\"}"));
        Assert.Throws<SqlWriteDependencyException>(() => Basis(mode: "sys"));
        Assert.Throws<SqlWriteDependencyException>(() => Basis(mode: "sys_rect"));
    }

    [Fact]
    public void ExactComponentArithmeticSurvivesCollapseReopenExpandAndOwnUndo()
    {
        const string sid = "0105000020";
        const string raw = """{ "qty": "=1+1", "purchase_price": "=6/2" }""";
        var seed = Basis();
        var row = seed.Image.Snapshot.Rows("positions").Single(r => Equals(r["id"], 17L));
        row["formulas"] = raw;
        row["purchase_price"] = 3d;
        var basis = new SqlAreaBySystemCommand.Original(seed.Identity, seed.Image, principal: sid);
        var owner = Guid.NewGuid(); var visit = Guid.NewGuid();
        var collapse = SqlAreaBySystemCommand.Prepare(Nonce, basis, Guid.NewGuid(), owner);
        long[] ids = [30, 31];
        var bytes = collapse.EncodeProtectedIds(ids);
        var locator = SqlAreaBySystemCommand.AreaLocator.From(collapse.Intent, bytes.Length);
        var observed = new SqlAreaBySystemCommand.Inspection(basis.Identity, basis.WithMarker(locator.ToString()).ProjectCollapsed(ids), sid);
        var moved = observed.Image.Snapshot.Rows("positions").Single(r => Equals(r["id"], 17L));
        Assert.Contains((long)moved["parent_id"]!, ids);
        Assert.Equal(raw, moved["formulas"]);
        Assert.Equal(2d, moved["qty"]);
        Assert.Equal(3d, moved["purchase_price"]);
        SqlAreaBySystemCommand.ReopenedSource? Reopen() =>
            SqlAreaBySystemCommand.ResolveCommittedArea(Nonce, observed, visit, (key, size) =>
                key == new SqlWriteGeneratedIds.RequestIdentity(collapse.Intent) && size == bytes.Length ? bytes : null);
        var expand = Assert.IsType<SqlAreaBySystemCommand.ReopenedSource>(Reopen()).Prepare(Guid.NewGuid(), visit, null);
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(expand.Intent,
            expand.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        Assert.True(expand.MatchesReadback(new(basis.Identity, basis.Image, sid), ack));
        Assert.False(expand.PrepareOwnRedo(ack, Guid.NewGuid(), visit).IsExpansion);
        Assert.Throws<InvalidOperationException>(() => expand.PrepareOwnRedo(ack, Guid.NewGuid(), owner));
        moved["formulas"] = """{"qty":"=4/2","purchase_price":"=6/2"}""";
        Assert.Null(Reopen()); // Same evaluated numbers are not the same native source.
    }

    [Theory]
    [InlineData("""{"qty":"=[1]+1"}""")]
    [InlineData("""{"qty":"=1+1","qty":"=1+1"}""")]
    [InlineData("""{"price":"=3*5"}""")] // This price formula is not a component formula.
    [InlineData("""{"purchase_price":"=1+1"}""")] // Native NULL is not a cached value.
    public void AreaCollapseDoesNotAssumeEveryFormulaCanMoveWithAComponent(string raw) =>
        Assert.Throws<SqlWriteDependencyException>(() => Basis(formula: raw));

    [Fact]
    public void ProtectedReceiptPreservesNullEmptyObjectAndWhitespaceAsDifferentNativeOriginals()
    {
        var seed = Basis();
        var extra = new string?[] { null, "", "{}", " \t\r\n ", " { \"custom\": 7 } " };
        var tables = seed.Image.Snapshot.TableNames.ToDictionary(key => key, key => seed.Image.Snapshot.Rows(key).ToList());
        tables["positions"] = extra.Select((raw, index) =>
        {
            var row = Row(17 + index, 10, 4 + index, "Воздуховод 200x100 b=0.5", 2d);
            row["extra_json"] = raw;
            return row;
        }).ToList();
        var original = new SqlAreaBySystemCommand.Original(seed.Identity, new(new UndoSnapshot(1, tables), seed.Image.Context));
        var group = Assert.Single(original.Groups);
        var owner = Guid.NewGuid();
        var forward = SqlAreaBySystemCommand.Prepare(Nonce, original, Guid.NewGuid(), owner);
        var payload = forward.EncodeProtectedIds([100]);
        using var buffer = new MemoryStream(payload);
        using var reader = new BinaryReader(buffer);
        Assert.Equal(2, reader.ReadInt32());
        var idSize = reader.ReadInt32();
        Assert.Equal(SqlWriteGeneratedIds.PayloadBytes(1), idSize);
        Assert.Equal(new[] { 100L }, SqlWriteGeneratedIds.Decode(reader.ReadBytes(idSize), forward.Intent, Nonce, 1));
        var expectedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload.AsSpan(8 + idSize)));
        Assert.Contains(forward.Intent.Expectations, e => e.Target.Field == "m2_native_preimage" &&
            Equals(e.Expected.Value, expectedHash));
        Assert.Equal(original.Identity.ContractId, reader.ReadInt64());
        Assert.Equal(original.Identity.ObjectId, reader.ReadInt64());
        Assert.Equal(original.Image.DocumentFingerprintV1(), SqlWriteBinaryCodec.Text(reader));
        Assert.Equal(original.Mode, SqlWriteBinaryCodec.Text(reader));
        Assert.Null(SqlWriteBinaryCodec.Scalar(reader).Value);
        Assert.Null(SqlWriteBinaryCodec.Scalar(reader).Value);
        Assert.Equal(1, reader.ReadInt32());
        Assert.Equal(group.OriginalSystemId, SqlWriteBinaryCodec.Scalar(reader).Value);
        Assert.Equal(group.Key, SqlWriteBinaryCodec.Text(reader));
        Assert.Equal(group.Title, SqlWriteBinaryCodec.Text(reader));
        Assert.Equal(extra.Length, reader.ReadInt32());
        foreach (var (child, index) in group.Rows.Select((child, index) => (child, index)))
        {
            Assert.Equal(child.Id, reader.ReadInt64());
            Assert.Equal(child.SystemId, reader.ReadInt64());
            Assert.Equal(child.Order, reader.ReadInt32());
            Assert.Equal(extra[index], SqlWriteBinaryCodec.Scalar(reader).Value);
        }
        Assert.Equal(buffer.Length, buffer.Position);

        SqlWriteExecutionResult Ack(byte[] native) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(forward.Intent,
                forward.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)))
            { GeneratedIdentity = native });
        Assert.True(forward.MatchesReadback(new(original.Identity, original.ProjectCollapsed([100])), Ack(payload)));
        Assert.True(forward.PrepareOwnExpand(Ack(payload), Guid.NewGuid(), owner).IsExpansion);
        var tampered = (byte[])payload.Clone();
        tampered[^2] ^= 1;
        Assert.Throws<InvalidDataException>(() => forward.PrepareOwnExpand(Ack(tampered), Guid.NewGuid(), owner));
        var old = SqlWriteGeneratedIds.Encode(forward.Intent, Nonce, [100]);
        Assert.Throws<InvalidDataException>(() => forward.PrepareOwnExpand(Ack(old), Guid.NewGuid(), owner));
        // The visible collapsed object would normalize both values identically.
        // Reject even if a stale in-memory Original changes native NULL to "".
        original.Image.Snapshot.Rows("positions")[0]["extra_json"] = "";
        Assert.Throws<SqlWriteDependencyException>(() => forward.ApplyAndRecord(null!, null!, forward.Intent));
    }

    [Fact]
    public void OnlyConfirmedSameSessionMayPrepareInverseAndReadbackRejectsTamper()
    {
        var original = Basis();
        var owner = Guid.NewGuid();
        var forward = SqlAreaBySystemCommand.Prepare(Nonce, original, Guid.NewGuid(), owner);
        var intent = forward.Intent;
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)))
        { GeneratedIdentity = forward.EncodeProtectedIds([30,31]) };
        var accepted = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        var inverse = forward.PrepareOwnExpand(accepted, Guid.NewGuid(), owner);
        Assert.Equal("sys", Assert.Single(inverse.Intent.Changes).Expected.Value);
        Assert.Equal("", Assert.Single(inverse.Intent.Changes).Desired.Value);
        // Without exact executor routing neither direction may use the
        // generic adapter path, even if a database exposes a matching kind.
        Assert.Throws<InvalidOperationException>(() => forward.Apply(null!, null!, forward.Intent));
        Assert.Throws<InvalidOperationException>(() => inverse.Apply(null!, null!, inverse.Intent));
        var undoIntent = inverse.Intent;
        var undo = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new(undoIntent, undoIntent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        Assert.Equal("sys", Assert.Single(inverse.PrepareOwnRedo(undo, Guid.NewGuid(), owner).Intent.Changes).Desired.Value);
        Assert.Throws<ArgumentException>(() => forward.PrepareOwnExpand(accepted, intent.OperationId, owner));
        Assert.Throws<ArgumentException>(() => inverse.PrepareOwnRedo(undo, undoIntent.OperationId, owner));
        Assert.Throws<ArgumentException>(() => inverse.PrepareOwnRedo(undo, intent.OperationId, owner));
        Assert.Throws<InvalidOperationException>(() => inverse.PrepareOwnRedo(undo, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => forward.PrepareOwnExpand(accepted, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => forward.PrepareOwnExpand(
            new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid(), owner));

        var projected = original.ProjectCollapsed([30,31]);
        Assert.True(forward.MatchesReadback(new(original.Identity, projected), accepted));
        projected.Snapshot.Rows("positions")[0]["extra_json"] = "{}";
        Assert.False(forward.MatchesReadback(new(original.Identity, projected), accepted));
    }
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void OwnSelectedExpansionAndItsInverseOnlyRestoreTheChosenGroup(bool rectangular, int selected)
    {
        // Two groups in one system prove that the vacated summary order,
        // not an append order calculated after expansion, is restored.
        var seed = Basis();
        var tables = seed.Image.Snapshot.TableNames.ToDictionary(key => key, key => seed.Image.Snapshot.Rows(key)
            .Select(row => new Dictionary<string, object?>(row, StringComparer.Ordinal)).ToList());
        tables["positions"][1]["system_id"] = 10L;
        tables["positions"][1]["name"] = "Воздуховод 200x100 b=0.7";
        var basis = new SqlAreaBySystemCommand.Original(seed.Identity, new(new UndoSnapshot(1, tables), seed.Image.Context));
        if (rectangular) basis = Assert.IsType<SqlAreaBySystemCommand.Original>(basis.RectangularVariant);
        Assert.Equal(2, basis.Groups.Count);

        var owner = Guid.NewGuid();
        var forward = SqlAreaBySystemCommand.Prepare(Nonce, basis, Guid.NewGuid(), owner);
        long[] ids = [30, 31];
        var collapsed = basis.ProjectCollapsed(ids);
        var accepted = Ack(forward, ids);
        Assert.False(forward.HasOwnSummary(accepted, owner, 99));
        Assert.False(forward.HasOwnSummary(accepted, owner, 0));
        Assert.True(forward.HasOwnSummary(accepted, owner, ids[selected]));
        Assert.Throws<SqlWriteDependencyException>(() => forward.PrepareOwnExpand(accepted, Guid.NewGuid(), owner, 99));
        var expansion = forward.PrepareOwnExpand(accepted, Guid.NewGuid(), owner, ids[selected]);
        Assert.True(expansion.IsExpansion);
        Assert.Equal("m2_group", Assert.Single(expansion.Intent.Changes).Target.Field);
        var expanded = basis.ProjectExpanded(ids, selected);
        Assert.Equal(basis.Mode, expanded.Snapshot.Rows("contract").Single()["m2_mode"]);
        var native = expanded.Snapshot.Rows("positions").ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
        Assert.False(native.ContainsKey(ids[selected]));
        Assert.True(native.ContainsKey(ids[1 - selected]));
        foreach (var child in basis.Groups[selected].Rows)
        {
            var original = basis.Image.Snapshot.Rows("positions").Single(row => Equals(row["id"], child.Id));
            Assert.Equal(original.OrderBy(c => c.Key), native[child.Id].OrderBy(c => c.Key));
        }
        foreach (var child in basis.Groups[1 - selected].Rows)
            Assert.Equal(ids[1 - selected], native[child.Id]["parent_id"]);

        var expandedAck = Ack(expansion);
        Assert.True(expansion.MatchesReadback(new(basis.Identity, expanded), expandedAck));
        Assert.False(expansion.MatchesReadback(new(basis.Identity, collapsed), expandedAck));
        Assert.False(expansion.MatchesReadback(new(basis.Identity, basis.ProjectExpanded(ids, 1 - selected)), expandedAck));
        var undo = expansion.PrepareOwnRedo(expandedAck, Guid.NewGuid(), owner);
        Assert.False(undo.IsExpansion);
        var replacement = (long[])ids.Clone();
        replacement[selected] = 38;
        var undoAck = Ack(undo, replacement);
        var recollapsed = basis.ProjectCollapsed(replacement);
        Assert.True(undo.MatchesReadback(new(basis.Identity, recollapsed), undoAck));
        var replacementRow = recollapsed.Snapshot.Rows("positions").Single(row => Equals(row["id"], 38L));
        var deletedRow = collapsed.Snapshot.Rows("positions").Single(row => Equals(row["id"], ids[selected]));
        Assert.Equal(deletedRow["order"], replacementRow["order"]);
        Assert.True(undo.HasOwnSummary(undoAck, owner, 38));
        Assert.False(undo.HasOwnSummary(undoAck, owner, ids[1 - selected]));
        var redo = undo.PrepareOwnExpand(undoAck, Guid.NewGuid(), owner);
        Assert.True(redo.MatchesReadback(new(basis.Identity, expanded), Ack(redo)));

        static SqlWriteExecutionResult Ack(SqlAreaBySystemCommand command, long[]? generated = null) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent,
                command.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)))
            { GeneratedIdentity = generated is null ? null : command.EncodeProtectedIds(generated) });
    }

    [Fact]
    public void TwoOwnGroupsCanBeExpandedInSequenceWithoutTouchingOtherRows()
    {
        var basis = Basis();
        var owner = Guid.NewGuid();
        long[] ids = [30, 31];
        var collapse = SqlAreaBySystemCommand.Prepare(Nonce, basis, Guid.NewGuid(), owner);
        var first = collapse.PrepareOwnExpand(Ack(collapse, ids), Guid.NewGuid(), owner, ids[0]);
        Assert.True(first.HasOwnSummary(Ack(first), owner, ids[1]));
        Assert.False(first.HasOwnSummary(Ack(first), owner, ids[0]));
        Assert.Throws<SqlWriteDependencyException>(() => first.PrepareOwnExpand(Ack(first), Guid.NewGuid(), owner, ids[0]));
        var second = first.PrepareOwnExpand(Ack(first), Guid.NewGuid(), owner, ids[1]);
        Assert.True(second.MatchesReadback(new(basis.Identity, basis.Image), Ack(second)));

        var undoSecond = second.PrepareOwnRedo(Ack(second), Guid.NewGuid(), owner);
        long[] replaced = [30, 38];
        Assert.True(undoSecond.MatchesReadback(new(basis.Identity, basis.ProjectExpanded(replaced, 0)), Ack(undoSecond, replaced)));
        Assert.False(undoSecond.MatchesReadback(new(basis.Identity, basis.ProjectCollapsed(replaced)), Ack(undoSecond, replaced)));
        var redoSecond = undoSecond.PrepareOwnExpand(Ack(undoSecond, replaced), Guid.NewGuid(), owner);
        Assert.True(redoSecond.MatchesReadback(new(basis.Identity, basis.Image), Ack(redoSecond)));

        static SqlWriteExecutionResult Ack(SqlAreaBySystemCommand command, long[]? generated = null) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent,
                command.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)))
            { GeneratedIdentity = generated is null ? null : command.EncodeProtectedIds(generated) });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WholeAreaUsesOneExistingSectionAcrossSystemsAndRestoresExactNativeHomes(
        bool rectangular, bool emptyDestination)
    {
        var seed = Basis();
        var tables = seed.Image.Snapshot.TableNames.ToDictionary(key => key, key => seed.Image.Snapshot.Rows(key).ToList());
        tables["systems"].Add(WholeSection());
        tables["positions"].Add(Row(20, 11, 6, "Воздуховод Ø160 b=0.5", 1d));
        if (!emptyDestination)
            tables["positions"].Add(Row(21, 12, 8, "Решётка", 1d));
        var original = new SqlAreaBySystemCommand.Original(seed.Identity, new(new UndoSnapshot(1, tables), seed.Image.Context));
        var basis = Assert.IsType<SqlAreaBySystemCommand.Original>(rectangular ? original.WholeRectangularVariant : original.WholeVariant);
        Assert.Equal(12L, basis.ExistingWholeSystemId);
        Assert.Equal(rectangular ? "all_rect" : "all", basis.Mode);
        var group = Assert.Single(basis.Groups);
        Assert.Null(group.OriginalSystemId);
        Assert.Equal(rectangular ? [17L, 18L] : new[] { 17L, 18L, 20L }, group.Rows.Select(row => row.Id));
        var projected = basis.ProjectCollapsed([30]);
        var rows = projected.Snapshot.Rows("positions").ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
        Assert.Equal(emptyDestination ? 0 : 9, rows[30]["order"]);
        Assert.Equal(12L, rows[30]["system_id"]);
        if (rectangular) Assert.Equal(3d, rows[30]["qty"]);
        foreach (var source in group.Rows)
        {
            Assert.Equal(12L, rows[source.Id]["system_id"]);
            Assert.Equal(30L, rows[source.Id]["parent_id"]);
            Assert.Equal((source.SystemId, source.Order),
                AreaCollapsePlan.OriginalLocation((string)rows[source.Id]["extra_json"]!));
        }
        Assert.Equal(rectangular ? 11L : 12L, rows[20]["system_id"]);
        Assert.Same(tables["systems"][2], projected.Snapshot.Rows("systems").Single(row => Equals(row["id"], 12L)));

        var owner = Guid.NewGuid();
        var collapse = SqlAreaBySystemCommand.Prepare(Nonce, basis, Guid.NewGuid(), owner);
        Assert.True(collapse.WholeContract);
        var collapseAck = Ack(collapse, [30]);
        Assert.True(collapse.MatchesReadback(new(seed.Identity, projected), collapseAck));
        var undo = collapse.PrepareOwnExpand(collapseAck, Guid.NewGuid(), owner);
        Assert.True(undo.MatchesReadback(new(seed.Identity, original.Image), Ack(undo)));
        Assert.False(undo.MatchesReadback(new(seed.Identity, projected), Ack(undo)));
        var redo = undo.PrepareOwnRedo(Ack(undo), Guid.NewGuid(), owner);
        Assert.True(redo.MatchesReadback(new(seed.Identity, basis.ProjectCollapsed([31])), Ack(redo, [31])));

        static SqlWriteExecutionResult Ack(SqlAreaBySystemCommand command, long[]? generated = null) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent,
                command.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)))
            { GeneratedIdentity = generated is null ? null : command.EncodeProtectedIds(generated) });
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("nested")]
    [InlineData("foreign")]
    [InlineData("stage")]
    [InlineData("duplicate")]
    public void WholeAreaRequiresExactlyOneNativeIndependentRootSection(string problem)
    {
        var seed = Basis();
        var tables = seed.Image.Snapshot.TableNames.ToDictionary(key => key, key => seed.Image.Snapshot.Rows(key).ToList());
        var section = WholeSection();
        if (problem == "nested") section["parent_id"] = 10L;
        if (problem == "foreign") section["contract_id"] = 9L;
        if (problem == "stage") section["stage_sys_src"] = 10L;
        if (problem != "missing") tables["systems"].Add(section);
        if (problem == "duplicate") tables["systems"].Add(WholeSection(13));
        var original = new SqlAreaBySystemCommand.Original(seed.Identity, new(new UndoSnapshot(1, tables), seed.Image.Context));
        Assert.NotEmpty(original.Groups);
        Assert.Null(original.WholeVariant);
        Assert.Null(original.WholeRectangularVariant);
    }

    private static Dictionary<string, object?> WholeSection(long id = 12) => new()
    {
        ["id"] = id, ["name"] = Area.AllSystems, ["contract_id"] = 1L, ["parent_id"] = null, ["stage_sys_src"] = null,
    };

    [Fact]
    public void OwnAreaExpandsAllRemainingGroupsInOneOperationAndUndoPreservesEarlierExpansion()
    {
        var seed = Basis();
        var tables = seed.Image.Snapshot.TableNames.ToDictionary(key => key, key => seed.Image.Snapshot.Rows(key).ToList());
        tables["positions"].Add(Row(20, 11, 6, "Воздуховод 200x100 b=0.7", 1d));
        var original = new SqlAreaBySystemCommand.Original(seed.Identity, new(new UndoSnapshot(1, tables), seed.Image.Context));
        Assert.Equal(3, original.Groups.Count);
        var owner = Guid.NewGuid();
        var forward = SqlAreaBySystemCommand.Prepare(Nonce, original, Guid.NewGuid(), owner);
        var one = forward.PrepareOwnExpand(Ack(forward, [30, 31, 32]), Guid.NewGuid(), owner, 30);
        Assert.True(one.HasOwnUnexpandedGroups(Ack(one), owner));
        var all = one.PrepareOwnExpand(Ack(one), Guid.NewGuid(), owner);
        Assert.False(all.HasOwnUnexpandedGroups(Ack(all), owner));
        Assert.Equal("m2_mode", Assert.Single(all.Intent.Changes).Target.Field);
        Assert.Equal("", Assert.Single(all.Intent.Changes).Desired.Value);
        Assert.True(all.MatchesReadback(new(original.Identity, original.Image), Ack(all)));
        Assert.Throws<InvalidOperationException>(() => all.PrepareOwnExpand(Ack(all), Guid.NewGuid(), owner));
        var undo = all.PrepareOwnRedo(Ack(all), Guid.NewGuid(), owner);
        long[] recreated = [30, 41, 42];
        Assert.True(undo.MatchesReadback(new(original.Identity, original.ProjectExpanded(recreated, 0)), Ack(undo, recreated)));
        Assert.False(undo.MatchesReadback(new(original.Identity, original.ProjectCollapsed(recreated)), Ack(undo, recreated)));
        var redo = undo.PrepareOwnExpand(Ack(undo, recreated), Guid.NewGuid(), owner);
        Assert.True(redo.MatchesReadback(new(original.Identity, original.Image), Ack(redo)));

        static SqlWriteExecutionResult Ack(SqlAreaBySystemCommand command, long[]? generated = null) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent,
                command.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)))
            { GeneratedIdentity = generated is null ? null : command.EncodeProtectedIds(generated) });
    }

}
