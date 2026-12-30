using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelCreateGeneratedResultTests
{
    private static SqlWriteIntent Intent() => new(Guid.NewGuid(), Guid.NewGuid(), "excel_create_test",
        [new(new(SqlWriteEntity.Object, 15, "excel_create_test"), SqlWriteValue.From(null), SqlWriteValue.From(true))],
        protocolEpoch: Guid.NewGuid());

    [Theory]
    [InlineData("")]
    [InlineData("sys")]
    [InlineData("all")]
    [InlineData("sys_rect")]
    [InlineData("all_rect")]
    public void ExistingObjectCreateAdmitsLegacyAreaModesAndBindsModeToIntent(string mode)
    {
        var block = new ExcelImportBlock { Sheet = "Лист" };
        var section = new ExcelImportSection { Name = "Раздел" };
        var row = new ExcelImportPosition { Name = "Воздуховод", Unit = "м", Quantity = 5m };
        row.Extra["src"] = "Воздуховод ";
        section.Positions.Add(row);
        block.Sections.Add(section);
        var choice = new ExcelImportChoice(block, "kp", "", "", "Смета") { M2Mode = mode };
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 1, 1, 2);
        var basis = new SqlExcelCreateCommand.Basis(15, "Object", "hex", null, null, [], cursor);
        var nonce = Guid.NewGuid().ToString("N");
        var operation = Guid.NewGuid();
        var owner = Guid.NewGuid();
        SqlExcelCreateCommand Create(ExcelImportChoice c) => new(nonce, basis, "book.xlsx", [c], operation, owner);

        var command = Create(choice);
        var other = Create(choice with { M2Mode = mode == "" ? "sys" : "" });
        Assert.NotEqual(command.Intent.RequestFingerprint, other.Intent.RequestFingerprint);
        Assert.Throws<ArgumentException>(() => Create(choice with { M2Mode = "invalid" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(choice with { BaseContractId = 12 }));
        var second = choice with { Block = SqlExcelCreateCommand.Freeze([choice]).Choices[0].Block };
        second.Block.Sheet = "Лист 2";
        if (mode.Length == 0)
            Assert.NotNull(new SqlExcelCreateCommand(nonce, basis, "book.xlsx", [choice, second], operation, owner));
        else
            Assert.Throws<SqlWriteDependencyException>(() =>
                new SqlExcelCreateCommand(nonce, basis, "book.xlsx", [choice, second], operation, owner));
    }

    [Fact]
    public void AreaSummaryRejectsChangedSourceTotalsIncludingNullBecomingZero()
    {
        var row = new AreaCollapsePlan.Position(91, 13, "П1", "Воздуховод 200x100", "м",
            2m, 12.30m, null, null, 0, "{}", false, false, false);
        var grouped = Assert.Single(AreaCollapsePlan.Build([row], true).Groups);
        var source = new Dictionary<long, AreaCollapsePlan.Position> { [row.Id] = row };
        var original = new AreaCollapsePlan.SummaryValues(1.2m, 20.5m, null);
        SqlExcelAreaWitness.VerifySummary(grouped, source, original);
        foreach (var changed in new[] { original with { Qty = 0.6m }, original with { Price = 20.49m },
                     original with { PurchasePrice = 0m } })
            Assert.Throws<System.Data.DBConcurrencyException>(() =>
                SqlExcelAreaWitness.VerifySummary(grouped, source, changed));
    }

    [Fact]
    public void SummaryOrderUsesSheetLocalKitAndMovedOrdersAndLowestMatchingSyntheticId()
    {
        var orders = new SqlExcelAreaWitness.Orders();
        orders.AddSection(21, 0, 7, false); // a kit child is last
        orders.AddSection(33, 1, 0, true);
        orders.AddSection(31, 2, -1, true);
        Assert.Equal(31L, orders.AllSystem);
        Assert.Equal(2, orders.HighestSection);
        Assert.Equal(8, orders.NextSummary(21));
        Assert.Equal(0, orders.NextSummary(31));
        orders.Moved(31, 12); orders.Moved(31, 2);
        Assert.Equal(13, orders.NextSummary(31));
        Assert.Equal(9, orders.NextSummary(21));
    }

    [Fact]
    public void ExactExistingLegalAnnexAdmitsTypedMembershipAndBlocksForeignOrMixedChoices()
    {
        const long id = 15; // agreement and object may have identical physical IDs
        var block = new ExcelImportBlock { Sheet = "Приложение" };
        var section = new ExcelImportSection { Name = "Раздел" };
        section.Positions.Add(new ExcelImportPosition { Name = "Работа" });
        block.Sections.Add(section);
        var target = new ExcelImportLegalTarget(id, id, "Номер", "01.03.2026", 11, false);
        var witness = new SqlExcelCreateCommand.LegalChoice(target, new(11, "Компания", 22m), "raw-exact");
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 1, 1, 2);
        var basis = new SqlExcelCreateCommand.Basis(id, "Object", "hex", null, null, [], cursor)
            { Legal = [witness] };
        var choice = new ExcelImportChoice(block, "main", target.Number, target.Date, "Приложение")
            { AgreementId = id, CompanyId = witness.Company.Id };
        var nonce = Guid.NewGuid().ToString("N"); var operation = Guid.NewGuid(); var session = Guid.NewGuid();
        SqlExcelCreateCommand Create(SqlExcelCreateCommand.Basis snapshot, params ExcelImportChoice[] choices) =>
            new(nonce, snapshot, "book.xlsx", choices, operation, session);
        var command = Create(basis, choice);
        Assert.Contains(command.Intent.Expectations,
            d => d.Target == new SqlWriteTarget(SqlWriteEntity.Agreement, id, "excel_create_legal"));
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            d => d == new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement, id, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        Assert.NotEqual(command.Intent.RequestFingerprint,
            Create(basis with { Legal = [witness with { Native = "changed-vat" }] }, choice).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { Legal = [] }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with
            { Legal = [witness with { Target = target with { ObjectId = 51 } }] }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice with { CompanyId = 12 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice with { M2Mode = "sys" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice, choice with { Kind = "kp", AgreementId = null, CompanyId = null }));
        Assert.Throws<InvalidOperationException>(() => Create(basis, choice with { Number = "Другой" }));
        Assert.True(SqlExcelCreateCommand.MatchesLegal(witness, [witness]));
        Assert.False(SqlExcelCreateCommand.MatchesLegal(witness, [witness with { Native = "changed-vat" }]));
        Assert.False(SqlExcelCreateCommand.MatchesLegal(witness, [witness with { Target = target with { Archived = true } }]));
        Assert.False(SqlExcelCreateCommand.MatchesLegal(witness, []));
    }

    [Fact]
    public void FirstDsBindsExactScopedParentAndRejectsOtherDocumentTypesOrOwnership()
    {
        const int ownerId = 15, main = 27;
        const long agreement = 27, company = 11;
        var block = new ExcelImportBlock { Sheet = "ДС" };
        var section = new ExcelImportSection { Name = "Раздел" };
        section.Positions.Add(new ExcelImportPosition { Name = "Работа" });
        block.Sections.Add(section);
        var target = new ExcelImportLegalTarget(agreement, ownerId, "Договор", "01.03.2026", company, false);
        var legal = new SqlExcelCreateCommand.LegalChoice(target, new(company, "Компания", 22m), "raw-card");
        var doc = new DocRow(main, ownerId, "main", "Приложение", "Приложение", "Основание", "1",
            "01.03.2026", true, 0, 0, 0, 0) { CompanyId = company,
            LegalIdentity = new(agreement, true, target.Number, target.Date, company, "") };
        var baseline = new SqlExcelCreateCommand.LegalBase(doc, "raw-parent");
        var basis = new SqlExcelCreateCommand.Basis(ownerId, "Object", "hex", null, null, [],
            new SqlWriteFeedCursor(Guid.NewGuid(), 1, 1, 2)) { Legal = [legal], Bases = [baseline] };
        var choice = new ExcelImportChoice(block, "dop", "ДС-1", "02.03.2026", "Допработы")
            { BaseContractId = main, CompanyId = company };
        var nonce = Guid.NewGuid().ToString("N"); var op = Guid.NewGuid(); var session = Guid.NewGuid();
        SqlExcelCreateCommand Submit(SqlExcelCreateCommand.Basis b, params ExcelImportChoice[] input) =>
            new(nonce, b, "book.xlsx", input, op, session);
        var command = Submit(basis, choice);
        Assert.Contains(command.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Contract, main, "excel_create_ds_base"));
        Assert.Contains(command.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Agreement, agreement, "excel_create_legal"));
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            d => d == new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, main, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        Assert.NotEqual(command.Intent.RequestFingerprint,
            Submit(basis with { Bases = [baseline with { Native = "changed-parent" }] }, choice).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Submit(basis with { Bases = [] }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Submit(basis, choice with { BaseContractId = 88 }));
        Assert.Throws<SqlWriteDependencyException>(() => Submit(basis, choice with { M2Mode = "sys" }));
        Assert.Throws<SqlWriteDependencyException>(() => Submit(basis, choice, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Submit(basis with { Bases = [baseline with
            { Document = doc with { StageOf = 32 } }] }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Submit(basis with { Bases = [baseline with
            { Document = doc with { ObjectId = 32 } }] }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Submit(basis with { Bases = [baseline with
            { Document = doc with { LegalIdentity = doc.LegalIdentity! with { AgreementId = 89 } } }] }, choice));
    }

    [Fact]
    public void LastWpfSetterIsFollowedByStableOwnerAndCursorFenceBeforeFifo()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.ExcelImport.cs"));
        const string status = "StatusText.Text = \"Запись сметы Excel…\";";
        var afterSetter = source.IndexOf(status, StringComparison.Ordinal) + status.Length;
        var fifo = source.IndexOf("_shellTrashOrder.Reserve()", afterSetter, StringComparison.Ordinal);
        Assert.True(afterSetter >= status.Length && fifo > afterSetter);
        var guarded = source[afterSetter..fifo];
        Assert.Contains("!PublicationCurrent() || ScopedShellCursor is not { IsPartial: false } live", guarded);
        Assert.Contains("!basis.Cursor.IsCompletedContinuationOf(live)) return;", guarded);
        Assert.True(guarded.IndexOf("return;", StringComparison.Ordinal) <
                    guarded.IndexOf("_excelCreatePending = submitted;", StringComparison.Ordinal));
        Assert.DoesNotContain("StatusText.", guarded);
        Assert.DoesNotContain("RootLayout.", guarded);
    }

    [Fact]
    public void RecoveryUsesOwnerCapturedBeforeTheUnknownCreate()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MainWindow.ExcelImport.cs"))
            .ReplaceLineEndings("\n");
        Assert.Contains("long Visit, long DataGeneration, object? Page, NavigationMode Mode", source);
        var recovery = source.IndexOf("if (_excelCreatePending is { } existingOwner)", StringComparison.Ordinal);
        Assert.True(recovery >= 0);
        var acquire = source.IndexOf("generation = existingOwner.Visit;", recovery, StringComparison.Ordinal);
        var publication = source.IndexOf("bool PublicationCurrent()", acquire, StringComparison.Ordinal);
        Assert.True(acquire > recovery && publication > acquire);
        var submit = source.IndexOf("var submitted = new PendingExcelCreate(connection, nonce, command,", StringComparison.Ordinal);
        Assert.True(submit > publication);
        Assert.Contains("generation, dataGeneration, page, mode);", source[submit..]);
        var reconcile = source.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32(connection, nonce, pending.Command.Intent)", StringComparison.Ordinal);
        Assert.True(reconcile > submit);
        var publish = source.IndexOf("var read = await pending.Command.ReadConfirmedAsync", reconcile, StringComparison.Ordinal);
        Assert.True(publish > reconcile);
        var afterRead = source[publish..];
        Assert.Contains("_excelCreatePending = null;\n            if (!PublicationCurrent())", afterRead);
        Assert.Contains("Импорт Excel подтверждён журналом. Открытая страница изменилась; обновите список (F5).", afterRead);
        Assert.DoesNotContain("layoutDisabled = true;\n            RootLayout.IsEnabled = false;\n            if (!PublicationCurrent()) return;", source);
    }

    [Fact]
    public void ContractIdMayEqualObjectIdAndRecoveryPreservesInputOrder()
    {
        var intent = Intent();
        var nonce = Guid.NewGuid().ToString("N");
        var payload = SqlWriteGeneratedIds.Encode(intent, nonce, [15, 11]);
        Assert.Equal(new long[] { 15, 11 }, SqlExcelCreateCommand.ReadContractIds(intent, nonce, payload, payload, 2));
        Assert.Equal(new long[] { 15, 11 }, SqlExcelCreateCommand.ReadContractIds(intent, nonce, payload, null, 2));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, nonce, [15, 15]));
    }

    [Fact]
    public void RejectsWrongOperationOwnerAndReceiptOrShape()
    {
        var intent = Intent();
        var nonce = Guid.NewGuid().ToString("N");
        var payload = SqlWriteGeneratedIds.Encode(intent, nonce, [11, 12]);
        var other = SqlWriteGeneratedIds.Encode(intent, nonce, [12, 11]);
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadContractIds(Intent(), nonce, payload, null, 2));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadContractIds(intent, Guid.NewGuid().ToString("N"), payload, null, 2));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadContractIds(intent, nonce, payload, other, 2));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadContractIds(intent, nonce, payload, null, 1));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadContractIds(intent, nonce, payload[..^1], null, 2));
    }

    [Fact]
    public void FreezePreservesNativeInputsAndDetachesMutableChildrenAndMetadata()
    {
        var block = new ExcelImportBlock { Sheet = "Лист", Smr = 8m, VatRate = 7m };
        var section = new ExcelImportSection { Name = "Раздел", Smr = 8m };
        var parent = new ExcelImportPosition { Name = "Позиция", Quantity = 5m, PurchasePrice = null };
        var child = new ExcelImportPosition { Name = "Деталь", Quantity = 3m, PurchasePrice = 0m };
        child.Extra["src"] = "source text ";
        parent.Children.Add(child);
        section.Positions.Add(parent);
        block.Sections.Add(section);
        var choices = new[] { new ExcelImportChoice(block, "kp", "", "", "Смета") };
        var (frozen, _) = SqlExcelCreateCommand.Freeze(choices);
        child.Extra["src"] = "changed";
        parent.Children.Clear();
        var copy = Assert.Single(frozen);
        Assert.Equal(7m, copy.Block.VatRate);
        var copiedSection = Assert.Single(copy.Block.Sections);
        Assert.Equal(8m, copiedSection.Smr);
        var copiedParent = Assert.Single(copiedSection.Positions);
        Assert.Null(copiedParent.PurchasePrice);
        var copiedChild = Assert.Single(copiedParent.Children);
        Assert.Equal(0m, copiedChild.PurchasePrice);
        Assert.Equal("source text ", copiedChild.Extra["src"]);
        block.Sheet = "\ud800";
        Assert.Throws<System.Text.EncoderFallbackException>(() => SqlExcelCreateCommand.Freeze(choices));
    }

    [Fact]
    public void ConfirmedPeerSupersessionDoesNotInferAnIdFromSameFileAndSheet()
    {
        var member = new SqlExcelCreateCommand.Member(5, 1, "book.xlsx", "Лист");
        Assert.True(SqlExcelCreateCommand.HasCurrentProvenance([5], [member], "book.xlsx", ["Лист"]));
        Assert.False(SqlExcelCreateCommand.HasCurrentProvenance([5], [member with { Id = 7 }], "book.xlsx", ["Лист"]));
        Assert.False(SqlExcelCreateCommand.HasCurrentProvenance([5], [member with { Sheet = "Лист " }], "book.xlsx", ["Лист"]));
        Assert.False(SqlExcelCreateCommand.HasCurrentProvenance([5], [], "book.xlsx", ["Лист"]));
    }

    [Fact]
    public void OwnerWitnessRejectsMembershipAndNativeVatDrift()
    {
        var member = new SqlExcelCreateCommand.Member(5, 1, "book.xlsx", "Лист");
        var basis = new SqlExcelCreateCommand.Basis(15, "Object", "hex", 1, null, [member], null!);
        Assert.True(SqlExcelCreateCommand.Matches(basis, basis with
        { Members = [member, new(7, 2, "new.xlsx", "Лист")] }, new HashSet<long>{7}));
        Assert.False(SqlExcelCreateCommand.Matches(basis, basis with { VatNative = "0000000000000000" }));
        Assert.False(SqlExcelCreateCommand.Matches(basis, basis with { ObjectNative = "changed" }));
        Assert.False(SqlExcelCreateCommand.Matches(basis, basis with { Members = [member with {Sheet = "Лист "}] }));
    }

    [Fact]
    public void NewObjectUsesOneProtectedImportAndPublishesTheActualObjectIdentity()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var core = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlExcelCreateCommand.cs"));
        var apply = core.IndexOf("NewObject ? null : original.ObjectId", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var receipt = core.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", apply, StringComparison.Ordinal);
        var terminal = core.IndexOf("SqlServerExcelImport.VerifyApplied(conn, tx, applied, default)", receipt, StringComparison.Ordinal);
        Assert.True(receipt > apply && terminal > receipt);
        var shell = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.ExcelImport.cs"));
        Assert.Contains("publishObject = checked((int)read.ObjectId)", shell);
        Assert.DoesNotContain("publishObject = checked((int)pending.Command.Intent.Changes.Single().Target.Id)", shell);
    }

    [Fact]
    public void ExcelCreateMandatoryIdentityUsesStaticExactReaderAfterJournalAndAtPublication()
    {
        var source=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlExcelCreateCommand.cs");
        var record=source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)",StringComparison.Ordinal);
        var native=source.IndexOf("SqlServerExcelImport.VerifyApplied(conn, tx, applied, default)",record,StringComparison.Ordinal);
        var stored=source.IndexOf("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), generated.Length, default)",native,StringComparison.Ordinal);
        var readback=source.IndexOf("internal Task<PublishedResult> ReadConfirmedAsync",stored,StringComparison.Ordinal);
        Assert.True(record>=0&&native>record&&stored>native&&readback>stored);
        Assert.Contains("!generated.AsSpan().SequenceEqual(stored)",source[stored..readback]);
        var publication=source[readback..];
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(owner, Intent, result)",publication);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent),",publication);
        Assert.Contains("SqlWriteGeneratedIds.PayloadBytes(firstMain ? choices.Length + 1 : choices.Length) + (NewObject ? ObjectIdentityPrefix : 0)",publication);
        Assert.Contains("ReadNewObjectIds(Intent, FixtureNonce, payload, ack.GeneratedIdentity",publication);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(",source);
    }

    [Fact]
    public void ExcelObjectAndDocumentIdsMayCoincideAcrossTablesButRemainTyped()
    {
        var intent = Intent();
        var nonce = Guid.NewGuid().ToString("N");
        var payload = SqlExcelCreateCommand.EncodeNewObjectIds(intent, nonce, 15, [15, 11]);
        var read = SqlExcelCreateCommand.ReadNewObjectIds(intent, nonce, payload, payload, 2);
        Assert.Equal(15, read.ObjectId);
        Assert.Equal(new long[] { 15, 11 }, read.ContractIds);
        Assert.Equal(15, SqlExcelCreateCommand.ReadNewObjectIds(intent, nonce, payload, null, 2).ObjectId);
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.EncodeNewObjectIds(intent, nonce, 15, [11, 11]));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.EncodeNewObjectIds(intent, nonce, 0, [11]));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadNewObjectIds(Intent(), nonce, payload, null, 2));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadNewObjectIds(intent, nonce, payload, null, 1));
        var differentObject = SqlExcelCreateCommand.EncodeNewObjectIds(intent, nonce, 16, [15, 11]);
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadNewObjectIds(intent, nonce, payload, differentObject, 2));
    }

    [Fact]
    public void NewObjectIntentBindsNameAndOriginalWorkbookAndSharesOnlyTheCreationOwner()
    {
        var block = new ExcelImportBlock { Sheet = "Лист" };
        var section = new ExcelImportSection { Name = "Раздел" };
        section.Positions.Add(new ExcelImportPosition { Name = "Позиция", Unit = "м", Quantity = 5m });
        block.Sections.Add(section);
        var choice = new ExcelImportChoice(block, "kp", "", "", "Смета");
        var basis = new SqlExcelCreateCommand.Basis(15, "Old", "hex", null, null, [],
            new(Guid.NewGuid(), 3, 1, 2)).ForNewObject();
        var nonce = Guid.NewGuid().ToString("N");
        var operation = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var file = new string('a', 64);
        SqlExcelCreateCommand Create(string name, string hash, ExcelImportChoice value) =>
            new(nonce, basis, "book.xlsx", [value], operation, owner, name, hash);

        var command = Create("Новый объект", file, choice);
        Assert.NotEqual(command.Intent.RequestFingerprint, Create("Другой объект", file, choice).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint, Create("Новый объект", new string('b', 64), choice).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Create("Новый объект", "short", choice));
        Assert.Throws<ArgumentException>(() => Create(" ", file, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Create("Новый объект", file, choice with { CompanyId = 12 }));
        var scope = Assert.Single(command.PrepareScope(command.Intent).Requests);
        Assert.Equal(new SqlWriteScopeKey(SqlWriteEntity.Object, 1, SqlWriteScopeRole.Structure, "object_creation"), scope.Key);
        Assert.Equal(SqlWriteLockMode.Exclusive, scope.Mode);
    }

    [Fact]
    public void NewObjectFirstMainRequiresItsOwnCompanyAndAtomicNewDraft()
    {
        var block = new ExcelImportBlock { Sheet = "Приложение" };
        var section = new ExcelImportSection { Name = "Монтаж" };
        section.Positions.Add(new ExcelImportPosition { Name = "Крепёж", Unit = "шт", Quantity = 5m });
        block.Sections.Add(section);
        var choice = new ExcelImportChoice(block, "main", "Д-19", "01.03.2026", "Приложение 1") { CompanyId = 12 };
        var basis = new SqlExcelCreateCommand.Basis(0, "", "", 12, "nativeVat", [], new(Guid.NewGuid(), 3, 1, 2))
            { CanCreateFirstMain = true, CompanyName = "Монтаж" };
        var nonce = Guid.NewGuid().ToString("N"); var op = Guid.NewGuid(); var session = Guid.NewGuid();
        SqlExcelCreateCommand Create(SqlExcelCreateCommand.Basis b, params ExcelImportChoice[] c) =>
            new(nonce, b, "book.xlsx", c, op, session, "Новый объект", new string('A', 64));
        var command = Create(basis, choice);
        Assert.Contains(command.Intent.Expectations, x => x.Target.Field == "excel_create_first_main");
        Assert.NotEqual(command.Intent.RequestFingerprint, Create(basis with { CompanyName = "Иное" }, choice).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { CanCreateFirstMain = false }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice with { CompanyId = 5 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice with { AgreementId = 6 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice with { Kind = "dop", BaseContractId = 13 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice with { M2Mode = "sys" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice with { Date = "31.02.2026" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, choice, choice));
        var draft = SqlExcelCreateCommand.FirstMainDraft(9, "Новый объект", choice);
        Assert.Equal(0, draft.Id);
        Assert.Equal(9, draft.ObjectId);
        Assert.Equal(12, draft.CompanyId);
        Assert.Equal(choice.Number, draft.Number);
        Assert.Equal(choice.Date, draft.Date);
        Assert.Equal("", draft.ContractorName);
    }

    [Fact]
    public void NewAgreementBatchRequiresExplicitLocalBaseAndPreservesOrderedReceipt()
    {
        ExcelImportChoice Sheet(string name, bool dop = false)
        {
            var block = new ExcelImportBlock { Sheet = name };
            var section = new ExcelImportSection { Name = "Монтаж" };
            section.Positions.Add(new ExcelImportPosition { Name = "Крепёж", Unit = "шт", Quantity = 5m });
            block.Sections.Add(section);
            return new(block, dop ? "dop" : "main", dop ? name : "Д-1", "01.03.2026", name, CompanyId: 12)
                { UseFirstImportedMain = dop };
        }
        var a = Sheet("А"); var b = Sheet("Б"); var ds = Sheet("ДС1", true); var next = Sheet("ДС2", true);
        var basis = new SqlExcelCreateCommand.Basis(0, "", "", 12, "nativeVat", [], new(Guid.NewGuid(), 3, 1, 2))
            { CanCreateFirstMain = true, CompanyName = "Монтаж" };
        var nonce = Guid.NewGuid().ToString("N"); var op = Guid.NewGuid(); var session = Guid.NewGuid();
        SqlExcelCreateCommand Create(params ExcelImportChoice[] c) =>
            new(nonce, basis, "book.xlsx", c, op, session, "Новый объект", new string('A', 64));
        var cmd = Create(a, b, ds, next);
        Assert.NotEqual(cmd.Intent.RequestFingerprint, Create(b, a, ds, next).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Create(ds, a));
        Assert.Throws<SqlWriteDependencyException>(() => Create(a, ds with { UseFirstImportedMain = false }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(a, ds with { BaseContractId = 99 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(a, ds with { CompanyId = 13 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(a, b with { Number = "Другой" }));
        Assert.Throws<ArgumentException>(() => ExcelImportAgreementPolicy.Validate(ds));
        var bound = SqlServerExcelImport.BindNewMain(ds, 51, 12);
        Assert.Equal(51L, bound.BaseContractId);
        Assert.False(bound.UseFirstImportedMain);
        Assert.Null(ds.BaseContractId);
        Assert.Throws<InvalidOperationException>(() => SqlServerExcelImport.BindNewMain(ds, 51, 13));
        long[] ids = [51, 51, 52, 54, 57];
        var bytes = SqlExcelCreateCommand.EncodeNewObjectIds(cmd.Intent, nonce, 51, ids, true);
        Assert.Equal(ids, SqlExcelCreateCommand.ReadNewObjectIds(cmd.Intent, nonce, bytes, bytes, 5, true).ContractIds);
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadNewObjectIds(cmd.Intent, nonce, bytes, bytes, 4, true));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.EncodeNewObjectIds(cmd.Intent, nonce, 51, [51, 52, 52], true));
        var proof = SqlEmptyObjectAgreementCreate.CreatedProofSql(false, true, true, true);
        Assert.Contains("agreement_id=a.id AND id NOT IN (SELECT id FROM @docs)", proof);
        Assert.Contains("IX_s1_subject_base(base_contract_id)),HOLDLOCK", proof);
        Assert.Contains("IX_s1_subject_stage(stage_of)),HOLDLOCK", proof);
        Assert.Contains("IX_s1_subject_acts(contract_id)),HOLDLOCK", proof);
    }

    [Fact]
    public void NewObjectFirstMainReceiptSeparatesAllThreeIdsAndChecksItsKindAndOwner()
    {
        var intent = Intent(); var nonce = Guid.NewGuid().ToString("N");
        var payload = SqlExcelCreateCommand.EncodeNewObjectIds(intent, nonce, 7, [7, 7], withAgreement: true);
        var result = SqlExcelCreateCommand.ReadNewObjectIds(intent, nonce, payload, null, 2, withAgreement: true);
        Assert.Equal(7, result.ObjectId);
        Assert.Equal(new long[] { 7, 7 }, result.ContractIds);
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadNewObjectIds(intent, nonce, payload, payload, 2));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadNewObjectIds(Intent(), nonce, payload, null, 2, true));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadNewObjectIds(intent, Guid.NewGuid().ToString("N"), payload, null, 2, true));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.EncodeNewObjectIds(intent, nonce, 7, [9], true));
        var changed = SqlExcelCreateCommand.EncodeNewObjectIds(intent, nonce, 7, [8, 7], true);
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.ReadNewObjectIds(intent, nonce, payload, changed, 2, true));
        var proof = SqlEmptyObjectAgreementCreate.CreatedProofSql(false, withMain: true, lockMain: true);
        Assert.Contains("agreement_id=a.id AND id<>@main", proof);
        Assert.Contains("id=@main AND object_id=@object AND agreement_id=a.id", proof);
        Assert.Contains("IX_s1_subject_migration(agreement_id)),HOLDLOCK", proof);
        Assert.Contains("IX_s1_agreement_files_history(agreement_id)),HOLDLOCK", proof);
        Assert.Contains("IX_s1_attachments_owner(contract_id)),HOLDLOCK", proof);
        Assert.DoesNotContain("HOLDLOCK", SqlEmptyObjectAgreementCreate.CreatedProofSql(false, withMain: true));
    }

    [Fact]
    public void FirstMainVerifiesTheExactAgreementAndPhysicalGraphAfterTheJournalBeforePublication()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var cmd = File.ReadAllText(Path.Combine(db, "SqlExcelCreateCommand.cs"));
        var apply = cmd.Split("internal SqlWriteReceipt ApplyAndRecord(", 2)[1]
            .Split("internal Task<PublishedResult>", 2)[0];
        var journal = apply.IndexOf("SqlWriteReceiptStore.Record", StringComparison.Ordinal);
        Assert.True(journal > apply.IndexOf("SqlServerExcelImport.ApplyInTransaction", StringComparison.Ordinal));
        Assert.Contains("SqlServerExcelPositionBatch.Verify(conn, tx, default, completeContracts: true)", apply[journal..]);
        Assert.Contains("SqlServerExcelImport.VerifyApplied", apply[journal..]);
        Assert.Contains("!generated.AsSpan().SequenceEqual(stored)", apply[journal..]);
        var headers = File.ReadAllText(Path.Combine(db, "SqlServerExcelImport.Headers.cs"));
        Assert.Contains("current.Native != applied.NewAgreementNative", headers);
        Assert.Contains("linkedMain: main.Id", headers);
        Assert.Contains("requireUnlocked: true).ContainsKey(main.Id)", headers);
        var readback = cmd.Split("internal Task<PublishedResult> ReadConfirmedAsync", 2)[1]
            .Split("private static IReadOnlyList<Member>", 2)[0];
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(owner, Intent, result)", readback);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent),", readback);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(", readback);
        var terminal = apply.IndexOf("SqlServerExcelImport.VerifyApplied", journal, StringComparison.Ordinal);
        var stored = apply.IndexOf("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), generated.Length, default)", terminal, StringComparison.Ordinal);
        Assert.True(terminal > journal && stored > terminal);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(", apply);
        Assert.Contains("linkedMain: main", readback);
        Assert.Contains("MatchesFirstMainHeader", readback);
        Assert.DoesNotContain("ApplyInTransaction", readback);
    }

    [Fact]
    public void ConfirmedImportChecksOnlyItsGeneratedIdsInThePublicationSnapshot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlExcelCreateCommand.cs"));
        Assert.Contains("ReadPublicationMembers(conn, tx, original.ObjectId, ids, token)", source);
        Assert.Contains("FROM @ids.nodes('/ids/i')", source);
        Assert.Contains("SqlServerWorkspace.KpArchiveExistsForContractSql", source);
        Assert.Contains("WHERE c.object_id=@object AND o.archived=0 AND c.kind=N'kp'", source);
    }

    [Fact]
    public void PublicationParameterPreservesIdsIncludingValuesBeyondIntAndRejectsBadProof()
    {
        var ids = new[] { long.MaxValue, 1L, 3_000_000_000L };
        var xml = System.Xml.Linq.XElement.Parse(SqlExcelCreateCommand.PublicationIdsXml(ids));
        Assert.Equal(ids, xml.Elements("i").Select(node => (long)node.Attribute("id")!));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.PublicationIdsXml([1, 1]));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.PublicationIdsXml([1, 0]));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.PublicationIdsXml([]));
        Assert.Throws<InvalidDataException>(() => SqlExcelCreateCommand.PublicationIdsXml(
            Enumerable.Range(1, 10_001).Select(id => (long)id).ToArray()));
    }

    [Fact]
    public void MissingSecondGeneratedKpCannotPublishTheFirstAsComplete()
    {
        var first = new SqlExcelCreateCommand.Member(5, null, "book.xlsx", "Лист");
        var second = new SqlExcelCreateCommand.Member(6, null, "book.xlsx", "Лист 2");
        Assert.True(SqlExcelCreateCommand.HasCurrentProvenance([5, 6], [second, first], "book.xlsx", ["Лист", "Лист 2"]));
        Assert.False(SqlExcelCreateCommand.HasCurrentProvenance([5, 6], [first], "book.xlsx", ["Лист", "Лист 2"]));
    }
}
