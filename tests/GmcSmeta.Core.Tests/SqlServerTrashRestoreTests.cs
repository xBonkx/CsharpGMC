using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// Офлайн-проверки восстановления из корзины SQL Server (trash.py): приведение
/// значений снимка к типам колонок, перепривязка формул объёмов, счётчик дней,
/// пилот-гвард. Живые SQL-операции выполняются только в базе GmcSmetaPilot_*.
/// </summary>
public sealed class SqlServerTrashRestoreTests
{
    private static JsonElement Json(string text) =>
        JsonSerializer.Deserialize<JsonElement>(text);

    [Theory]
    [InlineData("true", "bit", true)]
    [InlineData("false", "bit", false)]
    [InlineData("1", "bit", true)]
    [InlineData("0", "bit", false)]
    [InlineData("123", "bigint", 123L)]
    [InlineData("7", "int", 7)]
    [InlineData("2.5", "float", 2.5)]
    public void JsonToSql_ConvertsNumbersAndBooleansByColumnType(string json, string dataType, object expected)
    {
        var value = SqlServerTrash.JsonToSql(Json(json), dataType);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("1.5", "bigint")]
    [InlineData("7.5", "int")]
    [InlineData("2.5", "smallint")]
    [InlineData("1.1", "tinyint")]
    [InlineData("2", "bit")]
    [InlineData("-1", "bit")]
    [InlineData("0.5", "bit")]
    [InlineData("\"1\"", "bigint")]
    public void JsonToSql_DoesNotRoundOrCoerceInvalidScalar(string json, string type)
    {
        Assert.Throws<InvalidDataException>(() => SqlServerTrash.JsonToSql(Json(json), type));
    }

    [Fact]
    public void StreamedTrashDigestPreservesExactUtf8WithoutBomAcrossChunkBoundaries()
    {
        // The surrogate pair straddles the 4096-character reader buffer.
        var payload = new string('x', 4095) + "😀КП" + new string('я', 8192) + "\r\n";
        string Expected(string value) => Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
        using var source = new StringReader(payload);
        Assert.Equal(Expected(payload), SqlServerTrash.DigestPayload(source));
        using var modified = new StringReader(payload + " ");
        Assert.Equal(Expected(payload + " "), SqlServerTrash.DigestPayload(modified));
        using var empty = new StringReader("");
        Assert.Equal(Expected(""), SqlServerTrash.DigestPayload(empty));
        using var cancelled = new StringReader(payload);
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerTrash.DigestPayload(cancelled, new CancellationToken(true)));
    }

    [Fact]
    public void NativeStagePayloadPreservesJsonAndExactSqlBytes()
    {
        var payload = "{\"name\":\"" + new string('x', 4095) + "😀КП\"}\r\n";
        var bytes = System.Text.Encoding.Unicode.GetBytes(payload);
        using var source = new MemoryStream(bytes);
        var (document, digest) = SqlServerTrash.ReadStagePayload(source);
        using (document)
        {
            Assert.Equal(new string('x', 4095) + "😀КП", document.RootElement.GetProperty("name").GetString());
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), digest);
        }
        using var changed = new MemoryStream(System.Text.Encoding.Unicode.GetBytes(payload + " "));
        var (changedDocument, changedDigest) = SqlServerTrash.ReadStagePayload(changed);
        using (changedDocument) Assert.NotEqual(digest, changedDigest);
        using var bad = new MemoryStream(System.Text.Encoding.Unicode.GetBytes("{"));
        var malformed = Assert.ThrowsAny<JsonException>(() => SqlServerTrash.ReadStagePayload(bad));
        Assert.Equal(0L, malformed.LineNumber);
        Assert.Equal(1L, malformed.BytePositionInLine);
        using var cancelled = new MemoryStream(bytes);
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerTrash.ReadStagePayload(cancelled, new CancellationToken(true)));
    }

    [Fact]
    public void PermanentTrashDeletionIsBoundToOneEntryAndExactSnapshot()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var entry = new SqlServerTrash.TrashEntry(17, "contract", "КП", "Объект", 0, null, "user");
        var original = new SqlTrashForgetCommand.Original(entry, "snapshot", epoch);
        const string nonce = "abcdef0123456789abcdef0123456789";
        var command = SqlTrashForgetCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session);
        var same = SqlTrashForgetCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session);
        var different = SqlTrashForgetCommand.CreateOwnedSchema32(nonce,
            original with { Entry = entry with { Id = 18 } }, Guid.NewGuid(), session);
        var target = Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Trash, 17, "snapshot"), target.Target);
        Assert.Equal(SqlWriteValue.From("snapshot"), target.Expected);
        Assert.Equal(SqlWriteValue.From(null), target.Desired);
        Assert.True(command.PrepareScope(command.Intent).ConflictsWith(same.PrepareScope(same.Intent)));
        Assert.False(command.PrepareScope(command.Intent).ConflictsWith(different.PrepareScope(different.Intent)));
        Assert.Throws<ArgumentException>(() => SqlTrashForgetCommand.CreateOwnedSchema32(
            "bad", original, Guid.NewGuid(), session));
    }

    [Fact]
    public void PermanentDiscardProvesExactAuditAndPhysicalAbsenceOnlyAfterJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        var executor = Source("SqlWriteExecutor.cs");
        var replay = executor.IndexOf("return (prior, prior.State == SqlWriteJournalState.Recorded);", StringComparison.Ordinal);
        var apply = executor.IndexOf("using (StartupTrace.LiveMeasure(\"s01_sql_adapter_apply\")) receipt = adapter.Apply(conn, tx, intent);", StringComparison.Ordinal);
        var journal = executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        var proof = executor.IndexOf("if (adapter is SqlTrashForgetCommand trashForget)", StringComparison.Ordinal);
        var finish = executor.IndexOf("return (SqlWriteJournalResult.Recorded(receipt), false);", StringComparison.Ordinal);
        Assert.True(replay >= 0 && apply > replay && journal > apply && proof > journal && finish > proof);
        Assert.Contains("trashForget.VerifyTerminalForget(conn, tx, default, forWrite: true);", executor[proof..finish]);

        var command = Source("SqlTrashForgetCommand.cs");
        var write = command[command.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal)..];
        Assert.Contains("SqlServerTrash.ForgetCore(conn, tx", write);
        Assert.DoesNotContain("VerifyTerminalForget", write);
        Assert.DoesNotContain("ReadReceiptValues", write);
        Assert.Contains("VerifyTerminalForget(conn, tx, token);", command);
        Assert.Contains("DATALENGTH(details)=DATALENGTH(@marker)", command);
        Assert.Contains("CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@marker)", command);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id=@id)", command);
    }

    [Fact]
    public void StandaloneRestoreProtectedPairPreservesSameNumericIdInTwoTablesAndExactOwner()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var original = new SqlStandaloneTrashRestoreCommand.Original(
            new(17, "contract", "КП", "Объект", 0, null, "user"), "snapshot", epoch,
            11, 21, false, [21], [], [], RequiresProtectedIdentity: true);
        var command = SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), Guid.NewGuid());
        var pair = new SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity(4294967301L, 4294967301L, 4294967301L);
        var payload = pair.Encode(command.Intent, nonce);
        Assert.Equal(pair, SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity.Decode(payload, command.Intent, nonce));
        Assert.Throws<InvalidDataException>(() => SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity.Decode(
            payload, command.Intent, "0123456789abcdef0123456789abcdef"));
        var other = SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), command.Intent.ClientSessionId);
        Assert.Throws<InvalidDataException>(() => SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity.Decode(
            payload, other.Intent, nonce));
        Assert.Throws<InvalidDataException>(() => command.RequireRestoredIdentity(
            pair with { ObjectId = pair.ObjectId + 1 }, payload));
        Assert.Throws<InvalidDataException>(() => command.RequireRestoredIdentity(
            pair with { AuditId = pair.AuditId + 1 }, payload));
        Assert.Throws<InvalidDataException>(() => command.RequireRestoredIdentity(pair, null));
        Assert.Equal(pair, command.RequireRestoredIdentity(pair, payload));
    }

    [Fact]
    public void StandaloneRestoreSharesTrashLockAndProtectsExactDestination()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var entry = new SqlServerTrash.TrashEntry(17, "contract", "КП", "Объект", 0, null, "user");
        var original = new SqlStandaloneTrashRestoreCommand.Original(entry, "snapshot", epoch,
            11, 21, true, [21], [], [31]);
        var restore = SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session);
        var discard = SqlTrashForgetCommand.CreateOwnedSchema32(nonce,
            new(entry, "snapshot", epoch), Guid.NewGuid(), session);
        Assert.True(restore.PrepareScope(restore.Intent).ConflictsWith(discard.PrepareScope(discard.Intent)));
        Assert.True(restore.PrepareScope(restore.Intent).ConflictsWith(new([
            new(new(SqlWriteEntity.Object, 11, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)])));
        Assert.True(restore.PrepareScope(restore.Intent).ConflictsWith(new([
            new(new(SqlWriteEntity.Contract, 31, SqlWriteScopeRole.State), SqlWriteLockMode.Shared)])));
        Assert.False(restore.PrepareScope(restore.Intent).ConflictsWith(new([
            new(new(SqlWriteEntity.Object, 12, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)])));
    }

    [Fact]
    public void SnapshotCaptureOnlyOmitsKnownServerGeneratedRowVersion()
    {
        Assert.False(TrashRestoreSafety.ShouldStoreColumn("agreements", "row_version", new byte[8]));
        Assert.True(TrashRestoreSafety.ShouldStoreColumn("contracts", "name", "КП"));
        Assert.True(TrashRestoreSafety.ShouldStoreColumn("contracts", "payload", null));
        Assert.Throws<InvalidOperationException>(() =>
            TrashRestoreSafety.ShouldStoreColumn("contracts", "payload", new byte[] { 1 }));
        Assert.Throws<InvalidOperationException>(() =>
            TrashRestoreSafety.ShouldStoreColumn("objects", "row_version", new byte[8]));
    }

    [Fact]
    public void SnapshotRestoreRejectsUnknownColumnsAndNonNullBinaryPayload()
    {
        Assert.Throws<InvalidDataException>(() =>
            TrashRestoreSafety.RequireRestorableColumn("contracts", "removed", null, Json("null")));
        Assert.Throws<InvalidDataException>(() =>
            TrashRestoreSafety.RequireRestorableColumn("contracts", "removed", null, Json("123")));
        Assert.Throws<InvalidOperationException>(() =>
            TrashRestoreSafety.RequireRestorableColumn("contracts", "payload", "varbinary", Json("\"AQ==\"")));
        TrashRestoreSafety.RequireRestorableColumn("contracts", "payload", "varbinary", Json("null"));
        TrashRestoreSafety.RequireRestorableColumn("contracts", "name", "nvarchar", Json("\"КП\""));
    }

    [Theory]
    [InlineData("decimal", "123456789012345.6789")]
    [InlineData("numeric", "123456789012345.6789")]
    [InlineData("money", "123456789012345.6789")]
    [InlineData("smallmoney", "123456.6789")]
    public void JsonToSql_PreservesExactDecimalWithoutDoubleRoundTrip(string type, string number)
    {
        Assert.Equal(decimal.Parse(number, System.Globalization.CultureInfo.InvariantCulture),
            SqlServerTrash.JsonToSql(Json(number), type));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ObjectSnapshotRejectsCrossDocumentParent(bool systemParent)
    {
        var systems = systemParent
            ? """[{"id":10,"contract_id":1,"parent_id":11},{"id":11,"contract_id":2}]"""
            : """[{"id":10,"contract_id":1},{"id":11,"contract_id":2}]""";
        var positions = systemParent ? "[]" :
            """[{"id":20,"system_id":10,"parent_id":21},{"id":21,"system_id":11}]""";
        var snapshot = Json("""
            {"objects":[{"id":5,"archived":false}],
             "contracts":[{"id":1,"object_id":5,"kind":"kp","locked":false},
                          {"id":2,"object_id":5,"kind":"kp","locked":false}],
             "systems":
            """ + systems + ",\"positions\":" + positions + "}");
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(snapshot, "object"));
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateForget(snapshot, "object"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("1.5")]
    [InlineData("\"5\"")]
    public void StandaloneContractRequiresValidObjectIdentity(string objectId)
    {
        var snapshot = Json("{\"contracts\":[{\"id\":1,\"object_id\":" + objectId +
            ",\"kind\":\"kp\",\"locked\":false}]}");
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(snapshot, "contract"));
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateForget(snapshot, "contract"));
    }

    [Fact]
    public void SameDocumentParentLinksRemainAllowed()
    {
        var snapshot = Json("""
            {"contracts":[{"id":1,"object_id":5,"kind":"kp","locked":false}],
             "systems":[{"id":10,"contract_id":1},{"id":11,"contract_id":1,"parent_id":10}],
             "positions":[{"id":20,"system_id":10},{"id":21,"system_id":11,"parent_id":20}]}
            """);
        TrashRestoreSafety.ValidateSnapshot(snapshot, "contract");
        TrashRestoreSafety.ValidateForget(snapshot, "contract");
    }

    [Fact]
    public void ParentFirst_OrdersNestedRowsEvenWhenParentIdIsGreater()
    {
        (long Id, long? Parent)[] rows = [(1, 2), (2, 9), (9, null), (3, null)];
        var ordered = TrashRestoreSafety.ParentFirst(rows, r => r.Id, r => r.Parent);
        Assert.Equal(new long[] { 3, 9, 2, 1 }, ordered.Select(r => r.Id));
    }

    [Theory]
    [InlineData("""[{"id":1,"system_id":10,"parent_id":2},{"id":2,"system_id":10,"parent_id":1}]""")]
    [InlineData("""[{"id":1,"system_id":10,"parent_id":1}]""")]
    [InlineData("""[{"id":1,"system_id":10,"parent_id":999}]""")]
    public void InvalidParentGraphRejectedBeforeRestoreOrForget(string positions)
    {
        var snapshot = Json("{\"contracts\":[{\"id\":1,\"object_id\":5,\"kind\":\"kp\",\"locked\":false}]," +
            "\"systems\":[{\"id\":10,\"contract_id\":1}],\"positions\":" + positions + "}");
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(snapshot, "contract"));
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateForget(snapshot, "contract"));
    }

    [Theory]
    [InlineData("""{"id":1,"object_id":5,"kind":"kp","locked":false,"LOCKED":true}""")]
    [InlineData("""{"id":1,"object_id":5,"kind":"kp","locked":false,"STAGE_OF":20}""")]
    [InlineData("""{"id":1,"object_id":5,"kind":"kp","locked":false,"AGREEMENT_ID":20}""")]
    [InlineData("""{"id":1,"object_id":5,"kind":"kp","locked":false,"note":"a","NOTE":"b"}""")]
    public void AmbiguousSnapshotColumnsAreRejectedBeforeRestoreOrForget(string contract)
    {
        var snapshot = Json("{\"contracts\":[" + contract + "]}");
        Assert.Throws<InvalidDataException>(() => TrashRestoreSafety.ValidateSnapshot(snapshot, "contract", allowStage: true));
        Assert.Throws<InvalidDataException>(() => TrashRestoreSafety.ValidateForget(snapshot, "contract"));
    }

    [Fact]
    public void NonCanonicalPositionReferenceIsRejected()
    {
        var snapshot = Json("""
            {"contracts":[{"id":1,"object_id":5,"kind":"kp","locked":false}],
             "systems":[{"id":10,"contract_id":1}],
             "positions":[{"id":20,"system_id":10,"CATALOG_ITEM_ID":99}]}
            """);
        Assert.Throws<InvalidDataException>(() => TrashRestoreSafety.ValidateSnapshot(snapshot, "contract"));
        Assert.Throws<InvalidDataException>(() => TrashRestoreSafety.ValidateForget(snapshot, "contract"));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("\"false\"")]
    public void InvalidOrProtectedStageRestFlagCannotBeRestoredOrForgotten(string flag)
    {
        var snapshot = Json("{\"contracts\":[{\"id\":1,\"object_id\":5,\"kind\":\"kp\",\"locked\":false,\"stage_rest\":" + flag + "}]}");
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(snapshot, "contract", allowStage: true));
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateForget(snapshot, "contract"));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("null")]
    public void CanonicalNonRestFlagRemainsCompatible(string flag)
    {
        var snapshot = Json("{\"contracts\":[{\"id\":1,\"object_id\":5,\"kind\":\"kp\",\"locked\":false,\"stage_rest\":" + flag + "}]}");
        TrashRestoreSafety.ValidateSnapshot(snapshot, "contract");
        TrashRestoreSafety.ValidateForget(snapshot, "contract");
    }

    [Fact]
    public void JsonToSql_ParsesSnapshotDatesLikePythonIsoformat()
    {
        // Python _store пишет date.isoformat()/datetime.isoformat(), C#-снимок — ISO-8601.
        Assert.Equal(new DateTime(2026, 11, 20),
            SqlServerTrash.JsonToSql(Json("\"2026-11-20\""), "date"));
        Assert.Equal(new DateTime(2026, 11, 20, 16, 34, 52),
            SqlServerTrash.JsonToSql(Json("\"2026-11-20T16:34:52\""), "datetime2"));
        Assert.Equal(new DateTime(2026, 11, 20, 16, 34, 52, 420),
            SqlServerTrash.JsonToSql(Json("\"2026-11-20T16:34:52.420\""), "datetime"));
        Assert.Equal(new DateTime(2026, 11, 20, 16, 34, 52).AddTicks(1234567),
            SqlServerTrash.JsonToSql(Json("\"2026-11-20T16:34:52.1234567\""), "datetime2"));
    }

    [Fact]
    public void JsonToSql_NullKeepsDBNullAndTextKeepsText()
    {
        Assert.Equal(DBNull.Value, SqlServerTrash.JsonToSql(Json("null"), "nvarchar"));
        Assert.Equal(DBNull.Value, SqlServerTrash.JsonToSql(Json("null"), "bigint"));
        Assert.Equal("Воздуховод 500×400", SqlServerTrash.JsonToSql(Json("\"Воздуховод 500×400\""), "nvarchar"));
        Assert.Equal(Guid.Parse("5b1d3f4a-6b2c-4e8f-9a01-c2d3e4f50607"),
            SqlServerTrash.JsonToSql(Json("\"5b1d3f4a-6b2c-4e8f-9a01-c2d3e4f50607\""), "uniqueidentifier"));
    }

    [Fact]
    public void RemapIds_RebindsFormulaReferencesToNewPositionIds()
    {
        // trash.restore: STORED.sub — известные id заменяются, неизвестные остаются.
        var map = new Dictionary<long, long> { [5] = 100, [6] = 200 };
        Assert.Equal("@100*1,5", ActQuantityFormulas.RemapIds("@5*1,5", map));
        Assert.Equal("=@100+@200", ActQuantityFormulas.RemapIds("=@5+@6", map));
        Assert.Equal("@100+@999", ActQuantityFormulas.RemapIds("@5+@999", map));
        Assert.Equal("К2*2", ActQuantityFormulas.RemapIds("К2*2", map));
        Assert.Equal("", ActQuantityFormulas.RemapIds("", map));
    }

    [Fact]
    public void TrashEntry_DaysLeftCountsFromDeletion()
    {
        var fresh = new SqlServerTrash.TrashEntry(1, "object", "Объект", "Объект", 3,
            DateTime.Now.AddDays(-1), "user");
        Assert.Equal(29, fresh.DaysLeft);
        var expired = new SqlServerTrash.TrashEntry(2, "object", "Объект", "Объект", 0,
            DateTime.Now.AddDays(-40), "user");
        Assert.Equal(0, expired.DaysLeft);
        var unknown = new SqlServerTrash.TrashEntry(3, "object", "Объект", "Объект", 0, null, "user");
        Assert.Equal(SqlServerTrash.Days, unknown.DaysLeft);
    }

    private static JsonElement LegalSnapshot() => Json("""
        {"objects":[{"id":10,"archived":false}],
         "agreements":[{"id":20,"object_id":10,"archived":false,"number":"D-1"},
                       {"id":21,"object_id":10,"archived":false,"number":"D-2"}]}
        """);

    [Fact]
    public void LegalCardAndEstimateCompanyReferencesShareOneExactDirectorySet()
    {
        var snapshot = Json("""
            {"objects":[{"id":10,"archived":false}],
             "agreements":[{"id":20,"object_id":10,"archived":false,"company_id":7},
                           {"id":21,"object_id":10,"archived":false,"company_id":8}],
             "contracts":[{"id":30,"object_id":10,"kind":"kp","locked":false,"company_id":7}],
             "systems":[{"id":40,"contract_id":30}],
             "positions":[{"id":50,"system_id":40,"catalog_item_id":7,"supplier_id":7}]}
            """);
        TrashRestoreSafety.ValidateSnapshot(snapshot, "object");
        var keys = SqlServerTrash.DirectoryReferences(snapshot);
        Assert.Equal(new long[] { 7, 8 }, keys["companies"]);
        Assert.Equal(new long[] { 7 }, keys["catalog_items"]);
        Assert.Equal(new long[] { 7 }, keys["suppliers"]);
        foreach (var invalid in new[] { "0", "-1", "1.5", "\"7\"" })
        {
            var broken = Json("{\"objects\":[{\"id\":10,\"archived\":false}],\"agreements\":[{\"id\":20,\"object_id\":10,\"archived\":false,\"company_id\":" + invalid + "}]}");
            Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(broken, "object"));
        }
    }

    [Fact]
    public void LegalCardsWithoutAnnexesRequireCompatibleSchema()
    {
        var snapshot = LegalSnapshot();
        TrashRestoreSafety.ValidateSnapshot(snapshot, "object");
        TrashRestoreSafety.ValidateLegalSchema(snapshot, true);
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateLegalSchema(snapshot, false));
    }

    [Fact]
    public void PermanentDeletionOfIndependentLegalCardsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateForget(LegalSnapshot(), "object"));
        TrashRestoreSafety.ValidateForget(Json("""{"objects":[{"id":10,"archived":false}]}"""), "object");
    }

    [Theory]
    [InlineData("""{"id":1,"object_id":10,"kind":"kp","locked":false,"agreement_id":20}""")]
    [InlineData("""{"id":1,"object_id":10,"kind":"kp","locked":false,"annex_number":"1"}""")]
    public void KpCannotCarryLegalAnnexIdentity(string contract)
    {
        var snapshot = Json("{\"contracts\":[" + contract + "]}");
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(snapshot, "contract"));
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateLegalSchema(snapshot, false));
    }

    [Fact]
    public void OnlyReviewedScopedStageMayRetainExternalAgreementIdentity()
    {
        var stage = Json("""
            {"contracts":[{"id":11,"object_id":10,"kind":"kp","locked":false,
                "stage_of":12,"stage_rest":false,"agreement_id":20,"annex_number":""}]}
            """);
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(stage, "contract", allowStage: true));
        TrashRestoreSafety.ValidateSnapshot(stage, "contract", allowStage: true, allowStageAgreement: true);
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateForget(stage, "contract"));
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateLegalSchema(stage, false));
        var annex = Json("""
            {"contracts":[{"id":11,"object_id":10,"kind":"kp","locked":false,
                "stage_of":12,"agreement_id":20,"annex_number":"1"}]}
            """);
        Assert.Throws<InvalidOperationException>(() =>
            TrashRestoreSafety.ValidateSnapshot(annex, "contract", allowStage: true, allowStageAgreement: true));
        var badKey = Json("""
            {"contracts":[{"id":11,"object_id":10,"kind":"kp","locked":false,
                "stage_of":12,"agreement_id":0}]}
            """);
        Assert.Throws<InvalidOperationException>(() =>
            TrashRestoreSafety.ValidateSnapshot(badKey, "contract", allowStage: true, allowStageAgreement: true));
    }

    [Fact]
    public void ArchivedLegalHistoryAndLegalFilesRemainProtected()
    {
        var archived = Json("""{"objects":[{"id":10,"archived":false}],"agreements":[{"id":20,"object_id":10,"archived":true}]}""");
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(archived, "object"));
        var files = Json("""{"objects":[{"id":10,"archived":false}],"agreement_files":[{"id":30,"agreement_id":20}]}""");
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(files, "object"));
    }

    [Fact]
    public void LegalColumnSetMustBeCompleteAndUnambiguous()
    {
        string[] columns = ["id", "object_id", "archived", "number"];
        TrashRestoreSafety.ValidateLegalColumns(LegalSnapshot(), columns);
        Assert.Throws<InvalidOperationException>(() =>
            TrashRestoreSafety.ValidateLegalColumns(LegalSnapshot(), columns.Append("subject")));
        Assert.Throws<InvalidOperationException>(() =>
            TrashRestoreSafety.ValidateLegalColumns(LegalSnapshot(), columns.Take(3)));
        var duplicate = Json("""{"agreements":[{"id":20,"ID":21,"object_id":10,"archived":false,"number":"D-1"}]}""");
        Assert.Throws<InvalidDataException>(() => TrashRestoreSafety.ValidateLegalColumns(duplicate, columns));
    }

    [Fact]
    public void EmptyLegalSectionsAndLegacyKpRemainCompatible()
    {
        var snapshot = Json("""{"contracts":[{"id":1,"object_id":10,"kind":"kp","locked":false,"agreement_id":null,"annex_number":""}],"agreements":[]}""");
        TrashRestoreSafety.ValidateSnapshot(snapshot, "contract");
        TrashRestoreSafety.ValidateLegalSchema(snapshot, false);
        TrashRestoreSafety.ValidateForget(snapshot, "contract");
    }

    [Theory]
    [InlineData(true, true, false, false, 90L, false)]
    [InlineData(false, true, true, true, null, true)]
    [InlineData(false, false, false, true, 5L, false)]
    public void RestoreForeignKey_PreservesIdentity(bool mapped, bool copied, bool nullable,
        bool exists, long? expected, bool deferred)
    {
        var map = mapped ? new Dictionary<long, long> { [5] = 90 } : new Dictionary<long, long>();
        var ids = copied ? new HashSet<long> { 5 } : new HashSet<long>();
        var calls = 0;
        var result = TrashRestoreSafety.ResolveForeignKey(5, map, ids, nullable,
            _ => { calls++; return exists; }, "contract_id");
        Assert.Equal(expected, result.Value);
        Assert.Equal(deferred, result.Deferred);
        Assert.Equal(mapped || copied ? 0 : 1, calls);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void RestoreForeignKey_RejectsMissingOrUnresolvedMandatoryTarget(bool copied, bool nullable, bool exists)
    {
        var ids = copied ? new HashSet<long> { 5 } : new HashSet<long>();
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ResolveForeignKey(5,
            new Dictionary<long, long>(), ids, nullable, _ => exists, "contract_id"));
    }

    [Fact]
    public void RestoreForgetAndPurge_RejectNonPilotCatalogsBeforeConnecting()
    {
        var production = "Server=localhost;Database=Production;Integrated Security=true";
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerTrash.Restore(production, 1, "rev"));
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerTrash.Forget(production, 1, "rev"));
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerTrash.Purge(production));
    }
}
