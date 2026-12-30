namespace GmcSmeta.Core.Tests;

public sealed class PeopleMutationLifecycleTests
{
    private static string Source()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","PeopleWindow.xaml.cs")))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","PeopleWindow.xaml.cs"));
    }

    [Theory]
    [InlineData("keys", "PeopleRules.PersonKey", "existingP++")]
    [InlineData("plates", "PeopleRules.PlateKey", "existingC++")]
    public void PeopleImportNeverUpdatesAnAmbiguousNormalizedTarget(
        string index, string normalization, string counted)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, path));
        var import = code[code.IndexOf("public PeopleImportResult Import(", StringComparison.Ordinal)..];
        import = import[..import.IndexOf("private static void Bulk(", StringComparison.Ordinal)];
        Assert.Contains(normalization, import);
        Assert.Contains($"TrackImportTarget({index},", import);
        Assert.Contains("if (!targets.TryAdd(key, (id, nativeText))) targets[key] = (null, null);", import);
        var lookup = import.IndexOf($"{index}.TryGetValue(key, out var found)", StringComparison.Ordinal);
        Assert.True(lookup >= 0);
        var collision = import.IndexOf("if (found.Id is not long id)", lookup, StringComparison.Ordinal);
        var update = import.IndexOf("using var update = Command", lookup, StringComparison.Ordinal);
        var count = import.IndexOf(counted, lookup, StringComparison.Ordinal);
        Assert.True(lookup < collision && collision < update && update < count);
        Assert.Contains("throw new InvalidOperationException", import[collision..update]);
        Assert.Contains("BeginTransaction(IsolationLevel.Serializable)", import);
        Assert.True(count < import.IndexOf("tx.Commit();", StringComparison.Ordinal));
    }

    [Fact]
    public void MutationsUseCapturedRevisionAndGuardWindowUntilReadback()
    {
        var code=Source();
        Assert.Contains("if (_closed || _loading || _operationBusy || !LegacyAdmissionCurrent) return;",code);
        Assert.Contains("if (_operationBusy || _inlinePending) return false;",code);
        Assert.Contains("return _loading || (CommitChecks() && !_inlinePending);",code);
        var submit = code.IndexOf("private async Task<T> MutateAsync<T>", StringComparison.Ordinal);
        var admission = code.IndexOf("if (_closed || !LegacyAdmissionCurrent || string.IsNullOrWhiteSpace(_revision))", submit, StringComparison.Ordinal);
        var capture = code.IndexOf("var revision = _revision;", submit, StringComparison.Ordinal);
        var invalidate = code.IndexOf("_revision = \"\";", capture, StringComparison.Ordinal);
        var dispatch = code.IndexOf("return await Task.Run(() => mutation(revision));", submit, StringComparison.Ordinal);
        Assert.True(submit >= 0 && admission > submit && capture > admission && invalidate > capture && dispatch > invalidate);
        Assert.Contains("await Task.Run(() => _db.Load(showInactive))",code);
        Assert.Contains("await MutateAsync(revision => _db.SavePerson(row, revision))",code);
        Assert.Contains("await MutateAsync(revision => _db.SaveCar(row, revision))",code);
        Assert.Contains("await MutateAsync(expected => _db.SetActiveBatch",code);
        Assert.Contains("await MutateAsync(expected => _db.DeleteOrDeactivateBatch",code);
        Assert.Contains("await MutateAsync(revision => _db.Reorder(person, ids, revision))",code);
        Assert.DoesNotContain("private void Reload(",code);
    }

    [Fact]
    public void ImportReadsWorkbookOnWorkerAndAppliesChecksAfterSingleReadback()
    {
        var code=Source();
        var start=code.IndexOf("private async void Import_Click",StringComparison.Ordinal);
        var end=code.IndexOf("private async Task RefreshHistoryAsync",start,StringComparison.Ordinal);
        Assert.True(start>=0&&end>start);
        var import=code[start..end].ReplaceLineEndings("\n");
        Assert.Contains("await Task.Run(() => PeopleDocuments.ReadImport(path))",import);
        Assert.Contains("await MutateAsync(revision => _db.Import(preview, revision))",import);
        Assert.Equal(1,import.Split("await ReloadMutationAsync()").Length-1);
        const string guard = "if (_closed || !LegacyAdmissionCurrent) return;";
        Assert.Contains("if (picker.ShowDialog(OwnerWindow) != true) return;\n        " + guard, import);
        Assert.Contains("PeopleDocuments.ReadImport(path));\n        " + guard, import);
        Assert.Contains("_db.Import(preview, revision));\n        // One authoritative readback; apply imported checkmarks locally below.\n        " + guard, import);
        Assert.Contains("await ReloadMutationAsync();\n        " + guard, import);
        Assert.Contains("p.Selected = _checkedPeople.Contains(p.Id)",import);
        Assert.Contains("resultImport.PeopleIds.ToHashSet()",import);
        Assert.Contains("resultImport.CarIds.ToHashSet()",import);
        Assert.Contains("p.Active && importedPeople.Contains(p.Id)",import);
        Assert.Contains("c.Active && importedCars.Contains(c.Id)",import);
        Assert.DoesNotContain("PeopleRules.PersonKey",import);
        Assert.DoesNotContain("PeopleRules.PlateKey",import);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("retarget")]
    [InlineData("new-is-old-id")]
    [InlineData("changed-native-key")]
    [InlineData("inactive")]
    [InlineData("zero-id")]
    public void ImportIdentityReadbackRequiresExactExistingAndNewPhysicalIds(string scenario)
    {
        using var table = new System.Data.DataTable();
        table.Columns.Add("id",typeof(long));
        table.Columns.Add("fio",typeof(string));
        table.Columns.Add("active",typeof(bool));
        table.Rows.Add(scenario=="retarget" ? 21L : 11L,"Иванов Иван",true);
        if(scenario!="missing")
            table.Rows.Add(scenario=="new-is-old-id" ? 12L : scenario=="zero-id" ? 0L : 31L,
                scenario=="changed-native-key" ? "петров петр" : "Петров Пётр",scenario!="inactive");
        if(scenario=="duplicate") table.Rows.Add(32L,"Петров Пётр",true);
        table.Rows.Add(99L,"Сидоров Сидор",false);
        var expected=new Dictionary<string,(long? Id,string? NativeText)>(StringComparer.Ordinal)
        {
            [GmcSmeta.Core.Domain.PeopleRules.PersonKey("Иванов Иван")]=(11L,"Иванов Иван"),
            [GmcSmeta.Core.Domain.PeopleRules.PersonKey("Петров Пётр")]=(null,"Петров Пётр")
        };
        var before=new HashSet<long>{11,12,99};
        using var reader=table.CreateDataReader();
        if(scenario=="valid")
            Assert.Equal(new[]{11L,31L},GmcSmeta.Core.Db.SqlServerPeopleAccess.ReadConfirmedImportIds(
                reader,expected,before,GmcSmeta.Core.Domain.PeopleRules.PersonKey));
        else
            Assert.Throws<System.Data.DBConcurrencyException>(()=>GmcSmeta.Core.Db.SqlServerPeopleAccess.ReadConfirmedImportIds(
                reader,expected,before,GmcSmeta.Core.Domain.PeopleRules.PersonKey));
    }

    [Theory]
    [InlineData("Монтажник", "", 31L, true)]
    [InlineData("Монтажник ", "", 31L, false)]
    [InlineData("монтажник", "", 31L, false)]
    [InlineData("Монтажник", "01.01.1990", 31L, false)]
    [InlineData("Монтажник", null, 31L, false)]
    [InlineData("Монтажник", "", null, false)]
    [InlineData("Монтажник", "", 33L, false)]
    public void NewPeopleImportReceiptRequiresExactWorkbookFieldsAndInsertId(string post, string? birth, long? insertId, bool valid)
    {
        using var rows = new System.Data.DataTable();
        rows.Columns.Add("id", typeof(long));
        rows.Columns.Add("fio", typeof(string));
        rows.Columns.Add("active", typeof(bool));
        rows.Columns.Add("post", typeof(string));
        rows.Columns.Add("birth", typeof(string));
        rows.Columns.Add("insert_id", typeof(long));
        // Mixed import: terminal proof only compares workbook fields for the new person.
        rows.Rows.Add(11L, "Иванов Иван", true, "Ручной пост ", "02.02.1991");
        rows.Rows.Add(31L, "Петров Пётр", true, post, birth is null ? DBNull.Value : birth,
            insertId is long witness ? witness : DBNull.Value);
        var normalize = GmcSmeta.Core.Domain.PeopleRules.PersonKey;
        var key = normalize("Петров Пётр");
        var expected = new Dictionary<string, (long? Id, string? NativeText)>
        {
            [normalize("Иванов Иван")] = (11L, "Иванов Иван"),
            [key] = (null, "Петров Пётр")
        };
        var fields = new Dictionary<string, (string Post, string Birth)> { [key] = ("Монтажник", "") };
        using var reader = rows.CreateDataReader();
        var beforeIds = new HashSet<long> { 11 };
        if (valid)
            Assert.Equal(new[] { 11L, 31L }, GmcSmeta.Core.Db.SqlServerPeopleAccess.ReadConfirmedImportIds(
                reader, expected, beforeIds, normalize, fields));
        else
            Assert.Throws<System.Data.DBConcurrencyException>(() =>
                GmcSmeta.Core.Db.SqlServerPeopleAccess.ReadConfirmedImportIds(reader, expected, beforeIds, normalize, fields));
    }

    [Fact]
    public void ImportedCarIdentityUsesTheLegacyPlateKeyButPreservesNativeSpelling()
    {
        using var table=new System.Data.DataTable();
        table.Columns.Add("id",typeof(long));
        table.Columns.Add("plate",typeof(string));
        table.Columns.Add("active",typeof(bool));
        table.Rows.Add(41L,"А 123 ВС",true);
        table.Rows.Add(42L,"X456YZ",true);
        var expected=new Dictionary<string,(long? Id,string? NativeText)>(StringComparer.Ordinal)
        {
            [GmcSmeta.Core.Domain.PeopleRules.PlateKey("A123BC")]=(41L,"А 123 ВС"),
            [GmcSmeta.Core.Domain.PeopleRules.PlateKey("X456YZ")]=(null,"X456YZ")
        };
        using var reader=table.CreateDataReader();
        Assert.Equal(new[]{41L,42L},GmcSmeta.Core.Db.SqlServerPeopleAccess.ReadConfirmedImportIds(
            reader,expected,new HashSet<long>{41},GmcSmeta.Core.Domain.PeopleRules.PlateKey));
    }

    [Theory]
    [InlineData("a.xlsx", "snapshot", "a.xlsx", "snapshot", true)]
    [InlineData("a.xlsx", "snapshot", "b.xlsx", "snapshot", false)]
    [InlineData("a.xlsx", "snapshot", "a.xlsx", "other", false)]
    [InlineData("a.xlsx", "snapshot", "A.xlsx", "snapshot", false)]
    public void ExportReceiptCannotBeReusedForDifferentFileOrSnapshot(
        string storedFile, string storedPayload, string file, string payload, bool expected) =>
        Assert.Equal(expected, GmcSmeta.Core.Db.SqlServerPeopleAccess.MatchesExportReceipt(
            storedFile, storedPayload, file, payload));

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("zero-id")]
    [InlineData("other-object")]
    [InlineData("other-kind")]
    [InlineData("case-kind")]
    [InlineData("other-file")]
    [InlineData("other-payload")]
    [InlineData("null-file")]
    [InlineData("null-payload")]
    public void ExactExportReceiptRequiresOneNativeRow(string scenario)
    {
        using var table = new System.Data.DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("object_id", typeof(long));
        table.Columns.Add("kind", typeof(string));
        table.Columns.Add("file", typeof(string));
        table.Columns.Add("data", typeof(string));
        if (scenario != "missing")
            table.Rows.Add(scenario == "zero-id" ? 0L : 42L,
                scenario == "other-object" ? 8L : 7L,
                scenario == "other-kind" ? "list" : scenario == "case-kind" ? "ORDER" : "order",
                scenario == "null-file" ? (object)DBNull.Value : scenario == "other-file" ? "B" : "A",
                scenario == "null-payload" ? (object)DBNull.Value : scenario == "other-payload" ? "other" : "snapshot");
        if (scenario == "duplicate")
            table.Rows.Add(43L, 7L, "order", "A", "snapshot");
        using var reader = table.CreateDataReader();
        if (scenario is "valid" or "missing")
            Assert.Equal<long?>(scenario == "valid" ? 42L : null,
                GmcSmeta.Core.Db.SqlServerPeopleAccess.ReadMatchingExportReceipt(reader, 7L, "order", "A", "snapshot"));
        else
            Assert.Throws<InvalidOperationException>(() =>
                GmcSmeta.Core.Db.SqlServerPeopleAccess.ReadMatchingExportReceipt(reader, 7L, "order", "A", "snapshot"));
    }

    [Theory]
    [InlineData(true, 4294967301L, true)]
    [InlineData(true, 5L, false)]
    [InlineData(false, 4294967301L, false)]
    public void ExportTerminalProofRequiresTheGeneratedBigintEvenWhenPayloadMatches(
        bool exists, long expectedId, bool matches)
    {
        using var table = new System.Data.DataTable();
        foreach (var column in new[] { "id", "owner" }) table.Columns.Add(column, typeof(long));
        foreach (var column in new[] { "kind", "file", "payload" }) table.Columns.Add(column, typeof(string));
        if (exists) table.Rows.Add(4294967301L, 7L, "list", "A", "snapshot");
        using var reader = table.CreateDataReader();
        long? Verify() => GmcSmeta.Core.Db.SqlServerPeopleAccess.ReadMatchingExportReceipt(
            reader, 7L, "list", "A", "snapshot", expectedId);
        if (matches) Assert.Equal(expectedId, Verify());
        else Assert.Throws<System.Data.DBConcurrencyException>(() => Verify());
    }

    [Fact]
    public void PreparedOrderRejectsMismatchedOperationAndAbsentWordFileBeforeDatabaseWork()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var word = Path.Combine(dir.FullName, "one.docx");
            File.WriteAllText(word, "test");
            var op = Guid.NewGuid();
            var payload = System.Text.Json.JsonSerializer.Serialize(new { OperationId = op, Files = new[] { word } });
            GmcSmeta.Core.Db.SqlServerPeopleAccess.ExportRegistration Prepare(Guid token) =>
                new(7L, "order", dir.FullName, payload, token, null);
            Assert.NotNull(Prepare(op));
            Assert.Throws<ArgumentException>(() => Prepare(Guid.NewGuid()));
            File.Delete(word);
            Assert.Throws<IOException>(() => Prepare(op));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void PeopleSqlMutationGuardRejectsBlankRevisionAndChecksReceiptBeforeInsert()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs"))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs"));
        Assert.Contains("if (!IsSameReadRevision(expected, rev))", sql);
        Assert.Equal(5, sql.Split("SqlDmlCount.Execute(cmd) != 1", StringSplitOptions.None).Length - 1);
        var reorder = sql[sql.IndexOf("public string Reorder(", StringComparison.Ordinal)..];
        reorder = reorder[..reorder.IndexOf("public string DeleteOrDeactivate(", StringComparison.Ordinal)];
        var legacyApply = reorder.IndexOf("ApplyDirectoryOrderCore(conn,tx,person,ids.Select((id,i)=>new DirectoryOrderWrite(id,i+1,null)).ToArray());", StringComparison.Ordinal);
        var legacyVerify = reorder.IndexOf("VerifyDirectoryMutation(conn, tx, person, ids, sortOrder: true);", StringComparison.Ordinal);
        Assert.True(legacyApply >= 0 && legacyVerify > legacyApply && reorder.IndexOf("tx.Commit();", StringComparison.Ordinal) > legacyVerify);
        var shared = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.Reorder.cs"));
        Assert.Contains("WHERE wanted.[original] IS NULL OR actual.sort_order=wanted.[original]", shared);
        Assert.Contains("if(SqlDmlCount.Execute(cmd)!=writes.Count)throw DirectoryReorderChanged();", shared);
        var scoped = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlDirectoryReorderCommand.cs"));
        Assert.Contains("SqlServerPeopleAccess.ApplyDirectoryOrderCore(conn,tx,IsPerson,writes);", scoped);
        Assert.Contains("RequireNativeTerminal(native,terminal);", scoped);
        foreach (var (command, saveProof) in new[]
        {
            ("SavePerson", "VerifySavedPerson(conn, tx, row with { Id = id })"),
            ("SaveCar", "VerifySavedCar(conn, tx, row with { Id = id })")
        })
        {
            var start = sql.IndexOf($"public (long Id, string Revision) {command}(", StringComparison.Ordinal);
            var saveBump = sql.IndexOf("var rev = Bump(conn, tx);", start, StringComparison.Ordinal);
            var verify = sql.IndexOf(saveProof, start, StringComparison.Ordinal);
            var saveCommit = sql.IndexOf("tx.Commit();", start, StringComparison.Ordinal);
            Assert.True(start >= 0 && saveBump > start && verify > saveBump && saveCommit > verify);
        }
        var import = sql[sql.IndexOf("public PeopleImportResult Import(", StringComparison.Ordinal)..];
        import = import[..import.IndexOf("private static void Bulk(", StringComparison.Ordinal)];
        Assert.Equal(2, import.Split("SqlDmlCount.Execute(update) != 1", StringSplitOptions.None).Length - 1);
        Assert.True(import.IndexOf("SqlDmlCount.Execute(update) != 1", StringComparison.Ordinal) <
            import.IndexOf("existingP++;", StringComparison.Ordinal));
        Assert.True(import.LastIndexOf("SqlDmlCount.Execute(update) != 1", StringComparison.Ordinal) <
            import.IndexOf("existingC++;", StringComparison.Ordinal));
        Assert.Contains("post=CASE WHEN DATALENGTH(post)=0 THEN @post ELSE post END", import);
        Assert.Contains("birth=CASE WHEN DATALENGTH(birth)=0 THEN @birth ELSE birth END", import);
        var bulkCars=import.IndexOf("Bulk(conn, tx, \"dbo.cars\", addCars)",StringComparison.Ordinal);
        var importBump=import.IndexOf("Bump(conn, tx);",bulkCars,StringComparison.Ordinal);
        var identityProof=import.IndexOf("ConfirmImportIdentities(conn, tx,",importBump,StringComparison.Ordinal);
        var importCommit=import.IndexOf("tx.Commit();",identityProof,StringComparison.Ordinal);
        Assert.True(bulkCars>=0 && importBump>bulkCars && identityProof>importBump && importCommit>identityProof);
        Assert.Contains("PeopleIds = personIds, CarIds = carIds",import);
        var peopleReadback = File.ReadAllText(
            Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.Snapshot.cs"));
        Assert.Contains("newPeopleFields.Count == 0 ? null : newPeopleFields", peopleReadback);
        Assert.Contains("peopleFields is null ? \"SELECT id,fio,active FROM dbo.people;\"", peopleReadback);
        Assert.Contains("PeopleRules.PersonKey, peopleFields", peopleReadback);

        var capturePeople = import.IndexOf("InsertImportedPeople(conn, tx, addPeople)", StringComparison.Ordinal);
        Assert.True(capturePeople >= 0 && capturePeople < bulkCars);
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.fio INTO #people_import_made(id,fio)", sql);
        Assert.Contains("WHERE ordinal > @offset AND ordinal <= @offset + 500", sql);
        Assert.Contains("DATALENGTH(m.fio)=DATALENGTH(p.fio)", peopleReadback);
        Assert.Contains("CONVERT(varbinary(max),m.fio)=CONVERT(varbinary(max),p.fio)", peopleReadback);

        var register = sql[sql.IndexOf("public (long Id, string Revision) RegisterExport(", StringComparison.Ordinal)..];
        var revision = register.IndexOf("CheckRevision(conn, tx, expectedRevision)", StringComparison.Ordinal);
        var apply = register.IndexOf("registration.Apply(conn, tx)", StringComparison.Ordinal);
        var replay = register.IndexOf("if (existing)", StringComparison.Ordinal);
        var bump = register.IndexOf("var rev = Bump(conn, tx);", StringComparison.Ordinal);
        var proof = register.IndexOf("registration.RequireRegisteredExport(conn, tx, id)", StringComparison.Ordinal);
        var commit = register.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(revision >= 0 && revision < apply && apply < replay && replay < bump && bump < proof && proof < commit);
        var body = sql[sql.IndexOf("internal (long Id, bool Existing) Apply(", StringComparison.Ordinal)..];
        body = body[..body.IndexOf("internal void RequireRegisteredExport(", StringComparison.Ordinal)];
        var receipt = body.IndexOf("FindExportReceipt(", StringComparison.Ordinal);
        var insert = body.IndexOf("INSERT dbo.access_lists", StringComparison.Ordinal);
        Assert.True(receipt >= 0 && receipt < body.IndexOf("UPDATE dbo.objects", StringComparison.Ordinal) && receipt < insert);
        Assert.Contains("OUTPUT INSERTED.id INTO @made(id)", body);
        Assert.DoesNotContain("Bump(", body);
        Assert.DoesNotContain("Commit(", body);
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", sql);
        Assert.Contains("WITH (READCOMMITTEDLOCK)", sql);
        Assert.Contains("WHERE object_id=@oid AND kind=@kind", sql);
        Assert.Contains("Обнаружены дубли записи экспорта", sql);
        Assert.Contains("SELECT TOP (2) id,object_id,kind,[file],[data]", sql);
        Assert.Contains("return FindExportReceipt(conn, null, objectId, kind, file, payloadJson, operationId);", register);
        Assert.Contains("System.Transactions.Transaction.Current is not null", register);
    }

    [Theory]
    [InlineData("public string SetActiveBatch(", "VerifyDirectoryMutation(conn, tx, person, selected, active: active)")]
    [InlineData("public string Reorder(", "VerifyDirectoryMutation(conn, tx, person, ids, sortOrder: true)")]
    [InlineData("public (string Revision, int Deleted, int Deactivated) DeleteOrDeactivateBatch(",
        "VerifyDirectoryMutation(conn, tx, person, selected, removed: removed)")]
    public void DirectoryMutationChecksItsFinalPhysicalRowsBeforeCommit(string method, string witness)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, path));
        var member = sql[sql.IndexOf(method, StringComparison.Ordinal)..];
        var bump = member.IndexOf("var rev = Bump(conn, tx);", StringComparison.Ordinal);
        var verify = member.IndexOf(witness, StringComparison.Ordinal);
        var commit = member.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(bump >= 0 && verify > bump && commit > verify, method);

        var snapshot = File.ReadAllText(Path.Combine(root!.FullName, Path.ChangeExtension(path, ".Snapshot.cs")));
        Assert.Contains("LEFT JOIN dbo.{table} actual ON actual.id=expected.id", snapshot);
        Assert.Contains("actual.id IS NOT NULL", snapshot); // Removed IDs must still be absent.
        Assert.Contains("actual.id IS NULL", snapshot); // Expected survivors must still exist.
        Assert.Contains("actual.active IS NULL OR actual.active<>expected.active", snapshot);
        Assert.Contains("actual.sort_order IS NULL OR actual.sort_order<>expected.sort_order", snapshot);
    }

    [Fact]
    public void RemovedDirectoryIdsAreRecheckedAgainstListAndOrderHistoryAfterRevision()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, path));
        var start = sql.IndexOf("public (string Revision, int Deleted, int Deactivated) DeleteOrDeactivateBatch(", StringComparison.Ordinal);
        var end = sql.IndexOf("private static bool DeleteOrDeactivateCore(", start, StringComparison.Ordinal);
        var batch = sql[start..end];
        var bump = batch.IndexOf("var rev = Bump(conn, tx);", StringComparison.Ordinal);
        var rows = batch.IndexOf("VerifyDirectoryMutation(conn, tx, person, selected, removed: removed)", StringComparison.Ordinal);
        var refs = batch.IndexOf("removed.Count != 0 && HasDirectoryReferences(conn, tx, person, removed)", StringComparison.Ordinal);
        var reject = batch.IndexOf("throw new DBConcurrencyException", refs, StringComparison.Ordinal);
        var commit = batch.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(bump >= 0 && rows > bump && refs > rows && reject > refs && commit > reject);
        Assert.Contains("var used = HasDirectoryReferences(conn, tx, person, [id]);", sql);
        var queryStart = sql.IndexOf("private static bool HasDirectoryReferences(", end, StringComparison.Ordinal);
        var queryEnd = sql.IndexOf("public PeopleImportResult Import(", queryStart, StringComparison.Ordinal);
        var query = sql[queryStart..queryEnd];
        Assert.Contains("OPENJSON(@ids) WITH (id bigint 'strict $.id')", query);
        Assert.Contains("JOIN refs ON refs.id=wanted.id", query);
        Assert.Contains("person ? \"$.people\" : \"$.cars\"", query);
        Assert.Contains("person ? \"$.People\" : \"$.Cars\"", query);
        Assert.Contains("WITH (person_id BIGINT '$.id')", query);
        Assert.Contains("WITH (person_id BIGINT '$.Id')", query);
        Assert.Contains("'$.person_id'", query);
        Assert.Contains("'$.PersonId'", query);
        Assert.Contains("WHERE @person=1 AND a.kind=N'order'", query);
        Assert.Contains("JsonSerializer.Serialize(ids.Select(id => new { id }))", query);
        Assert.Equal(1, query.Split("check.ExecuteScalar()", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void AccessExportRetainsValidationAndUnknownRegistrationGuard()
    {
        var code=Source();
        var export = code.IndexOf("private async void Export_Click", StringComparison.Ordinal);
        var dialog = code.IndexOf("if (picker.ShowDialog(OwnerWindow) != true) return;", export, StringComparison.Ordinal);
        var admission = code.IndexOf("if (_closed || !LegacyAdmissionCurrent || _revision != revision)", export, StringComparison.Ordinal);
        var file = code.IndexOf("PeopleDocuments.ExportAccessList(path, company, req, intro, people, cars, signer)", export, StringComparison.Ordinal);
        Assert.True(export >= 0 && dialog > export && admission > dialog && file > admission);
        Assert.Contains("_db.Site(objectId) != site || !_db.Companies().SequenceEqual(companies)",code);
        Assert.Contains("await MutateAsync(expected => _db.RegisterExport",code);
        Assert.Contains("var json = JsonSerializer.Serialize(snapshot);", code);
        Assert.Contains("payload, operation, expected));", code);
        Assert.Contains("_db.FindRegisteredExport(objectId, \"list\", path, payload, operation)", code);
        Assert.Contains("registeredId = recoveredId.Value;", code);
        Assert.Contains("if (_closed || !LegacyAdmissionCurrent) return;\n        HintText.Text = \"Список создан и зарегистрирован в SQL Server.\";", code.Replace("\r\n", "\n"));
        Assert.Contains("_registrationUncertain = true;",code);
        Assert.Contains("await RefreshHistoryAsync(registeredId);",code);
        Assert.Contains("registeredId = registered.Id;",code);
        Assert.Contains("ApplyHistory(history, registeredId);",code);
        Assert.Contains("h.History.Id == registeredId.Value",code);
        Assert.Contains("if (!history.Any(h => h.Id == registeredId))",code);
        Assert.Contains("CommitChecks()",code);
    }
}
