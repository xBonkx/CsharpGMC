using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedOrderIssueTests
{
    private static readonly string Nonce = Guid.NewGuid().ToString("N");

    private static SqlWriteFeedCursor Cursor() => new(Guid.NewGuid(), 20, 1, 7);

    private static AccessSite Site() => new(7, "Объект", "Адрес", "Стройка", "Работы", "C:\\docs",
        "Заказчик", "№ 1", "01.02.2026")
    {
        LegalAgreementRequired = true, AgreementId = 11, AgreementCompanyId = 21
    };

    private static PeoplePerson Person(long id = 3, string fio = "Иванов Иван") =>
        new(id, fio, "Прораб", "", "", "", "", true, 1);

    private static AccessCompany Company(long id = 21, string name = "ООО Ромашка") =>
        new(id, name, "Адрес", "ИНН", "Директор", "Петров Пётр");

    private static SqlOrderIssueCommand.Snapshot Basis(SqlWriteFeedCursor cursor,
        AccessSite? site = null, IReadOnlyList<PeoplePerson>? people = null,
        IReadOnlyList<AccessCompany>? companies = null, IReadOnlyList<AccessHistory>? history = null)
    {
        site ??= Site();
        people ??= [Person(), Person(4, "Другой Сотрудник")];
        companies ??= [Company(), Company(22, "Другая Организация")];
        history ??= [new AccessHistory(100, 7, "order", new DateTime(2026, 12, 23), "C:\\docs", "user", "{}")];
        return new(cursor, 7, 22, site, people, companies, history,
            SqlServerPeopleAccess.OrderSiteDigest(site),
            SqlServerPeopleAccess.OrderStateDigest("document", "none"),
            people.ToDictionary(p => p.Id, SqlServerPeopleAccess.OrderPersonDigest),
            companies.ToDictionary(c => c.Id, SqlServerPeopleAccess.OrderCompanyDigest));
    }

    private static (string Folder, string Payload, Guid Operation) Published(string folder, params string[] files)
    {
        Directory.CreateDirectory(folder);
        foreach (var file in files) File.WriteAllText(Path.Combine(folder, file), "fake docx");
        var operation = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new OrderSnapshot(3, "Иванов Иван",
            files.Select(f => Path.Combine(folder, f)).ToArray(), "01/02-01", operation)
        {
            DocumentId = 22, AgreementId = 11, AgreementCompanyId = 21, ContractReference = "№ 1"
        });
        return (folder, payload, operation);
    }

    [Fact]
    public void CommandCarriesFourLocalCourtsAndOneAtomicOrderChange()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var (folder, payload, operation) = Published(dir.FullName, "one.docx", "two.docx");
            var command = SqlOrderIssueCommand.Create(Nonce, Basis(Cursor()), 3, 21, folder, payload, "Стройка",
                operation, Guid.NewGuid());
            var change = Assert.Single(command.Intent.Changes);
            Assert.Equal(SqlWriteEntity.Object, change.Target.Entity);
            Assert.Equal(7, change.Target.Id);
            Assert.Equal(SqlOrderIssueCommand.OrderField, change.Target.Field);
            Assert.Null(change.Expected.Value);
            Assert.Equal(SqlOrderIssueCommand.OrderProof(folder, payload), change.Desired.Value);
            Assert.Equal(5, command.Intent.Expectations.Count);
            Assert.Contains(command.Intent.Expectations, e => e.Target.Field == SqlOrderIssueCommand.OrderField && e.Target.Id == 7);
            Assert.Contains(command.Intent.Expectations, e => e.Target.Field == SqlOrderIssueCommand.PersonField && e.Target.Id == 3);
            Assert.Contains(command.Intent.Expectations, e => e.Target.Field == SqlOrderIssueCommand.CompanyField && e.Target.Id == 21);
            Assert.Contains(command.Intent.Expectations, e => e.Target.Field == SqlOrderIssueCommand.SiteField && e.Target.Id == 7);
            Assert.Contains(command.Intent.Expectations, e => e.Target.Field == SqlOrderIssueCommand.DocumentField && e.Target.Id == 7);
            Assert.True(command.PrepareScope(command.Intent).ConflictsWith(
                new SqlWriteScopePlan([new(new SqlWriteScopeKey(SqlWriteEntity.Object, 7, SqlWriteScopeRole.Field, SqlOrderIssueCommand.OrderField), SqlWriteLockMode.Exclusive)])));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void UnrelatedPersonOrCompanyDoesNotChangeTheSubmittedOperation()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var (folder, payload, operation) = Published(dir.FullName, "one.docx");
            var session = Guid.NewGuid();
            var cursor = Cursor();
            var first = Basis(cursor);
            var otherPerson = Basis(cursor, people: [Person(), Person(4, "Совсем другой")]);
            var otherCompany = Basis(cursor, companies: [Company(), Company(22, "Новое имя")]);
            var a = SqlOrderIssueCommand.Create(Nonce, first, 3, 21, folder, payload, "Стройка", operation, session);
            var b = SqlOrderIssueCommand.Create(Nonce, otherPerson, 3, 21, folder, payload, "Стройка", operation, session);
            var c = SqlOrderIssueCommand.Create(Nonce, otherCompany, 3, 21, folder, payload, "Стройка", operation, session);
            Assert.Equal(a.Intent.RequestFingerprint, b.Intent.RequestFingerprint);
            Assert.Equal(a.Intent.RequestFingerprint, c.Intent.RequestFingerprint);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void SelectedPersonCompanyOrSiteChangeChangesLocalExpectation()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var (folder, payload, operation) = Published(dir.FullName, "one.docx");
            var session = Guid.NewGuid();
            var cursor = Cursor();
            var original = SqlOrderIssueCommand.Create(Nonce, Basis(cursor), 3, 21, folder, payload, "Стройка",
                operation, session);
            var changedPerson = SqlOrderIssueCommand.Create(Nonce,
                Basis(cursor, people: [Person(3, "Иванов Иван Изменённый"), Person(4, "Другой")]), 3, 21,
                folder, payload, "Стройка", operation, session);
            var changedCompany = SqlOrderIssueCommand.Create(Nonce,
                Basis(cursor, companies: [Company(21, "ООО Изменено"), Company(22, "Другая")]), 3, 21,
                folder, payload, "Стройка", operation, session);
            var changedSite = SqlOrderIssueCommand.Create(Nonce,
                Basis(cursor, site: Site() with { Address = "Новый адрес" }), 3, 21,
                folder, payload, "Стройка", operation, session);
            foreach (var changed in new[] { changedPerson, changedCompany, changedSite })
                Assert.NotEqual(original.Intent.RequestFingerprint, changed.Intent.RequestFingerprint);
            Assert.NotEqual(
                original.Intent.Expectations.Single(e => e.Target.Field == SqlOrderIssueCommand.PersonField).Expected,
                changedPerson.Intent.Expectations.Single(e => e.Target.Field == SqlOrderIssueCommand.PersonField).Expected);
            Assert.NotEqual(
                original.Intent.Expectations.Single(e => e.Target.Field == SqlOrderIssueCommand.CompanyField).Expected,
                changedCompany.Intent.Expectations.Single(e => e.Target.Field == SqlOrderIssueCommand.CompanyField).Expected);
            Assert.NotEqual(
                original.Intent.Expectations.Single(e => e.Target.Field == SqlOrderIssueCommand.SiteField).Expected,
                changedSite.Intent.Expectations.Single(e => e.Target.Field == SqlOrderIssueCommand.SiteField).Expected);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void MissingGeneratedDocumentOrForeignOperationIsRejectedBeforeSql()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var missing = dir.FullName;
            var operation = Guid.NewGuid();
            var payload = JsonSerializer.Serialize(new OrderSnapshot(3, "Иванов Иван",
                [Path.Combine(missing, "absent.docx")], "1", operation));
            Assert.Throws<IOException>(() => SqlOrderIssueCommand.Create(Nonce, Basis(Cursor()), 3, 21,
                missing, payload, "Стройка", operation, Guid.NewGuid()));
            var (folder, valid, op) = Published(dir.FullName, "one.docx");
            var wrong = JsonSerializer.Serialize(new OrderSnapshot(3, "Иванов Иван",
                [Path.Combine(folder, "one.docx")], "1", Guid.NewGuid()));
            Assert.Throws<ArgumentException>(() => SqlOrderIssueCommand.Create(Nonce, Basis(Cursor()), 3, 21,
                folder, wrong, "Стройка", op, Guid.NewGuid()));
            Assert.False(string.IsNullOrWhiteSpace(valid));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ExistingUnrelatedFilesAreNotTouchedByCommandCreation()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var existing = Path.Combine(dir.FullName, "Приказ №01.docx");
            File.WriteAllText(existing, "old");
            var (folder, payload, operation) = Published(dir.FullName, "Приказ №01 (2).docx");
            _ = SqlOrderIssueCommand.Create(Nonce, Basis(Cursor()), 3, 21, folder, payload, "Стройка",
                operation, Guid.NewGuid());
            Assert.True(File.Exists(existing));
            Assert.Equal("old", File.ReadAllText(existing));
            Assert.True(File.Exists(Path.Combine(folder, "Приказ №01 (2).docx")));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void OrderAdapterUsesLocalLocksAndTerminalProofWithoutGlobalRevision()
    {
        var core = CoreSources();
        var command = File.ReadAllText(Path.Combine(core, "SqlOrderIssueCommand.cs"));
        Assert.Contains("SqlServerPeopleAccess.ExportRegistration", command);
        Assert.Contains("registration.Apply(conn, tx)", command);
        Assert.Equal(1, command.Split("SqlWriteReceiptStore.Record(").Length - 1);
        var record = command.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        var proof = command.IndexOf("registration.RequireRegisteredExport(conn, tx, id)", record, StringComparison.Ordinal);
        Assert.True(record >= 0 && proof > record);
        Assert.Contains("ReadOrderPersonStateForUpdate", command);
        Assert.Contains("ReadOrderCompanyStateForUpdate", command);
        Assert.Contains("ReadOrderSiteTx", command);
        Assert.Contains("ReadOrderDocumentStateTx", command);
        Assert.Contains("lockRows: true", command);
        Assert.Contains("AssessReadback", command);
        Assert.Contains("row.Data, Payload", command);
        Assert.Contains(SqlOrderIssueCommand.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlOrderIssueCommand.FixtureKind));
        Assert.DoesNotContain("meta.rev", command);
        Assert.DoesNotContain("Bump(", command);
        Assert.DoesNotContain("CheckRevision", command);
        Assert.DoesNotContain("RegisterExport(", command);
        var reads = File.ReadAllText(Path.Combine(core, "SqlServerPeopleAccess.OrderIssue.cs"));
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", reads);
        Assert.DoesNotContain("!r.Read() || r.Read()", reads);
        Assert.Contains("private long terminalRegistration;", command);
        Assert.Contains("Interlocked.CompareExchange(ref terminalRegistration, id, 0)", command);
        Assert.DoesNotContain("meta.rev", reads);
        Assert.DoesNotContain("Bump(", reads);
        Assert.DoesNotContain("CheckRevision", reads);
        Assert.DoesNotContain("AppLock(", reads);
    }

    [Fact]
    public void ScopedUiRoutesGenerationAndHistoryThroughOneLocalSnapshot()
    {
        var app = AppResourceSource.AppDirectory();
        var window = File.ReadAllText(Path.Combine(app, "OrdersWindow.Scoped.cs"));
        Assert.Contains("SqlOrderIssueCommand.CaptureOwnedSchema32Async", window);
        Assert.Contains("SqlOrderIssueCommand.Create(", window);
        Assert.Contains("new ContractCellSaveQueue(new SqlWriteQueueMode(_scopedSession, cursor.ProtocolEpoch", window);
        Assert.Contains("await queue.EnqueueScoped(prepared, reservation)", window);
        Assert.Contains("await queue.SealScopedAndDrainAsync()", window);
        Assert.Contains("_scopedOrder.Reserve()", window);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32", window);
        Assert.Contains("RequiresScopedReconciliation", window);
        Assert.Contains("AttachmentFileRecovery.Disposition(result, queriedJournal: false)", window);
        Assert.Contains("BeforeCommitRejected", window);
        Assert.Contains("IsConfirmedNonApplication", window);
        Assert.Contains("ApplyHistory(fresh.History)", window);
        Assert.Contains("_scopedBasis = fresh", window);
        Assert.Contains("ScopedOrderIssueService.DeleteOwnedFiles", window);
        Assert.DoesNotContain("RegisterExport", window);
        Assert.DoesNotContain("db.Load(", window);
        Assert.DoesNotContain("OrderReadRevision", window);
        Assert.DoesNotContain("RevisionAsync", window);
        Assert.DoesNotContain("meta.rev", window);
        var owner = File.ReadAllText(Path.Combine(app, "OrdersWindow.xaml.cs"));
        Assert.Contains("if (IsScoped) { await MakeScopedAsync(); return; }", owner);
        Assert.Contains("if (IsScoped) await InitializeScopedAsync();", owner);
        var service = File.ReadAllText(Path.Combine(app, "ScopedOrderIssueService.cs"));
        Assert.Contains("PeopleDocuments.FillDocx(choice.Path, current, mapping)", service);
        Assert.Contains("PeopleDocuments.UniquePath(request.Folder, name, \".docx\")", service);
        Assert.Contains("PeopleDocuments.OrderMapping(", service);
        Assert.Contains("generated.Add(current);", service);
        var register = service.IndexOf("catch", StringComparison.Ordinal);
        Assert.True(register >= 0 && service.IndexOf("File.Delete(path)", register, StringComparison.Ordinal) > register);
        Assert.DoesNotContain("RegisterExport", service);
        var cards = File.ReadAllText(Path.Combine(app, "MainWindow.ObjectCards.cs"));
        Assert.Contains("ObjectOrdersButton.Content = \"Приказы\";", cards);
        var main = File.ReadAllText(Path.Combine(app, "MainWindow.Passports.cs"));
        Assert.Contains("OpenScopedOrders(selected", main);
        Assert.DoesNotContain("showOrders: true", main);
    }

    [Fact]
    public void PendingOperationNeverRegistersTwiceOrDeletesFilesUnderUnknownCommit()
    {
        var app = AppResourceSource.AppDirectory();
        var window = File.ReadAllText(Path.Combine(app, "OrdersWindow.Scoped.cs"));
        Assert.Contains("private sealed record PendingScopedOrder(", window);
        Assert.Contains("if (_pendingScopedOrder is not null) { await RecoverScopedAsync(); return; }", window);
        Assert.Contains("if (pending.Confirmed is null) RequireScopedGeneration(pending.Cursor);", window);
        var notConfirmed = window.IndexOf("if (!SqlWriteReceipt.IsConfirmed(_scopedSession, pending.Command.Intent, result))",
            StringComparison.Ordinal);
        var throwUnknown = window.IndexOf("throw new InvalidOperationException(", notConfirmed, StringComparison.Ordinal);
        var keep = window[notConfirmed..throwUnknown];
        Assert.DoesNotContain("DeleteOwnedFiles", keep);
        Assert.Contains("_registrationUncertain = true", keep);
        Assert.Contains("Файлы оставлены", keep);
        var queueReject = window.IndexOf("if (!unknown && !ack.Saved)", StringComparison.Ordinal);
        var disposition = window.IndexOf("AttachmentFileRecovery.Disposition(result, queriedJournal: false)", queueReject, StringComparison.Ordinal);
        Assert.True(queueReject >= 0 && disposition > queueReject);
        Assert.Contains("result is null ||", window[queueReject..disposition]);
        Assert.Contains("if (!unknown && !ack.Saved)", window);
        Assert.Contains("if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, pending.Command.Intent, result,", window);
        Assert.Contains("journalOnly: true", window);
        Assert.Contains("_pendingScopedOrder = null;", window);
    }

    [Fact]
    public void RepeatedIssueUsesTheSameExactVisiblePersonAdmissionAndConfirmedReadback()
    {
        var app = AppResourceSource.AppDirectory();
        var window = File.ReadAllText(Path.Combine(app, "OrdersWindow.Scoped.cs"));
        var controls = window[window.IndexOf("private bool IsScopedPersonCurrent(", StringComparison.Ordinal)..
            window.IndexOf("private async Task MakeScopedAsync()", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(PersonBox.ItemsSource, _people)", controls);
        Assert.Contains("_scopedBasis?.People.Any(p => ReferenceEquals(p, person)) == true", controls);
        Assert.Contains("IsScopedPersonCurrent(person)", controls);
        Assert.Contains("_historyOpenCancellation is null", controls);
        Assert.Contains("(pending || canIssue)", controls);
        var issue = window[window.IndexOf("private async Task MakeScopedAsync()", StringComparison.Ordinal)..
            window.IndexOf("private async Task RecoverScopedAsync()", StringComparison.Ordinal)];
        var admission = issue.IndexOf("if (!IsScopedPersonCurrent(person)", StringComparison.Ordinal);
        var generation = issue.IndexOf("Task.Run(() => ScopedOrderIssueService.Generate(request))", StringComparison.Ordinal);
        Assert.True(admission >= 0 && generation > admission);
        Assert.True(issue.IndexOf("OrderAgreementPolicy.BlockReason", StringComparison.Ordinal) < admission);
        var resolve = window[window.IndexOf("private async Task<bool> ResolveScopedOrderAsync()", StringComparison.Ordinal)..];
        var confirmed = resolve.IndexOf("if (!SqlWriteReceipt.IsConfirmed(_scopedSession", StringComparison.Ordinal);
        var readback = resolve.IndexOf("CaptureReadbackAsync(", StringComparison.Ordinal);
        var rebind = resolve.IndexOf("BindScopedPeople(fresh.People, selectedPersonId, chooseDefault: false)", StringComparison.Ordinal);
        Assert.True(confirmed >= 0 && readback > confirmed && rebind > readback);
        Assert.Contains("BindScopedSite(fresh.Site, initial: false)", resolve);
        Assert.Contains("template.CheckedChanged += UpdateScopedControls", window);
    }
    private static string CoreSources()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
    }
}
