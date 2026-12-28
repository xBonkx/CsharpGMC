using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlContractHeaderCommandTests
{
    private static SqlWriteReceipt Receipt(Command c) => new(c.Intent,
        c.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)));

    private static Command.Basis Original(string? name = "КП", string? note = null)
    {
        var info = new ContractInfo(10, 4, "kp", "", "", name ?? "", null, null, 20, note ?? "", "",
            false, null, "", 0, 0, 0, "", 0, null, "", "");
        return new(Guid.NewGuid(), 10, new(4, "", "", null, 20, null, null), new(info, name, note, null));
    }
    private static Command? Create(Command.Basis basis, ContractProperties properties) =>
        Command.Create(Guid.NewGuid().ToString("N"), basis, properties, Guid.NewGuid(), Guid.NewGuid());

    [Theory]
    [InlineData("main", null)]
    [InlineData("dop", 17L)]
    public void LinkedFormRequiresFamilyAndOnlyChangesTheSelectedForm(string kind, long? parent)
    {
        var seed = Original();
        var basis = seed with
        {
            Identity = seed.Identity with { DocumentKind = kind },
            Row = seed.Row with { Display = seed.Row.Display with { Kind = kind, BaseContractId = parent } },
            Card = new(7, "0000000000000001"), Family = "family",
            FormOptions = [new("",null,null), new("dns","ДНС",null,11)]
        };
        var input = new ContractProperties(Kind:kind, Name:"КП", BaseContractId:parent, Form:"dns") { AgreementId = 7 };
        var cmd = Create(basis, input)!;
        var change = Assert.Single(cmd.Intent.Changes);
        Assert.Equal("form", change.Target.Field);
        Assert.Equal(basis.Id, change.Target.Id);
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { Family = null },input));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis,input with { CompanyId = 12 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis,input with { Note = "другая" }));
        var inverse = cmd.CreateInverse(cmd.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, Receipt(cmd)), Guid.NewGuid());
        Assert.Null(Assert.Single(inverse.Intent.Changes).Desired.Value);
    }

    [Fact]
    public void ContractorKeepsNativeNullAndWhitespaceAndDoesNotTargetContractVat()
    {
        var basis = new SqlAgreementCompanyCommand.Basis(Guid.NewGuid(),4,7,"0000000000000001","members",
            new(null,null,"До ",""));
        var cmd = new SqlAgreementCompanyCommand(Guid.NewGuid().ToString("N"),basis,
            new(8,"Краткое"," ","После","ФИО"),Guid.NewGuid());
        Assert.Equal(4,cmd.Intent.Changes.Count);
        Assert.All(cmd.Intent.Changes,c => Assert.Equal(SqlWriteEntity.Agreement,c.Target.Entity));
        var full = Assert.Single(cmd.Intent.Changes,c => c.Target.Field == "contractor_full");
        Assert.Null(full.Expected.Value);
        Assert.Equal("Краткое",full.Desired.Value);
        Assert.Equal("До ",Assert.Single(cmd.Intent.Changes,c => c.Target.Field == "contractor_post").Expected.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Form_only_writes_one_native_field_and_round_trips_its_exact_original(string? form)
    {
        var basis = Original() with { NumberEligible = true, Identity = Original().Identity with { Form = form },
            FormOptions = [new("", null, null), new("dns", "ДНС", "{\"vat_top\":true}", 11)] };
        var command = Create(basis, new(Name: "КП", Form: "dns"))!;
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("form", change.Target.Field);
        Assert.Equal(SqlWriteValue.From(form), change.Expected);
        Assert.Equal(SqlWriteValue.From("dns"), change.Desired);
        Assert.Contains(command.Intent.Expectations, x => x.Target.Field == "form_directory");
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            x => x.Key == new SqlWriteScopeKey(SqlWriteEntity.Tag, 11, SqlWriteScopeRole.Identity) && x.Mode == SqlWriteLockMode.Shared);
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        var after = basis with { Identity = basis.Identity with { Form = "dns" } };
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { Form = "DNS" } }, receipt));
        var inverse = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Equal(SqlWriteValue.From(form), Assert.Single(inverse.Intent.Changes).Desired);
        Assert.True(inverse.MatchesReadback(basis,
            new SqlWriteReceipt(inverse.Intent, [new(change.Target, change.Desired, change.Expected)])));
    }

    [Fact]
    public void Form_does_not_consume_a_compound_edit_or_an_unobserved_tag()
    {
        var baseline = Original();
        var basis = baseline with { NumberEligible = true, FormOptions = [new("", null, null), new("dns", "ДНС", "{}", 11)] };
        var input = new ContractProperties(Name: "КП", Form: "dns");
        Assert.Null(Create(basis, input with { Form = "" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(baseline, input));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { NumberEligible = false }, input));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, input with { Form = "DNS" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, input with { Note = "Другая запись" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, input with { CompanyId = 99L }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, input with { VatRate = 10m }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with
        {
            Identity = basis.Identity with { DocumentKind = "dop" }, Row = basis.Row with { Display = basis.Row.Display with { Kind = "dop" } }
        }, input with { Kind = "dop" }));
    }

    [Fact]
    public void Linked_numbered_main_can_edit_its_own_name_and_note_without_changing_the_card()
    {
        var old = Original("A");
        var doc = old.Row.Display with { Kind = "main" };
        var basis = old with { Identity = old.Identity with { DocumentKind = "main", AnnexNumber = "2" }, Row = old.Row with { Display = doc }, Card = new(19, "0011223344556677") };
        var request = new ContractProperties(Kind: "main", Name: "B", Note: "Новая запись") { AgreementId = 19L, AnnexNumber = "2" };
        var command = Create(basis, request)!;
        Assert.Equal(new[] { "name", "note" }, command.Intent.Changes.Select(c => c.Target.Field).ToArray());
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var inverse = command.CreateInverse(command.Intent.ClientSessionId, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Null(inverse.Intent.Changes.Single(c => c.Target.Field == "note").Desired.Value);
        var updated = basis with { Row = basis.Row with { Name = "B", Note = "Новая запись" } };
        Assert.True(command.MatchesReadback(updated, receipt));
        Assert.False(command.MatchesReadback(updated with { Card = new(19, "0011223344556678") }, receipt));
        Assert.False(command.MatchesReadback(updated with { Card = new(20, "0011223344556677") }, receipt));
        Assert.Contains(command.Intent.Expectations, x => x.Target.Entity == SqlWriteEntity.Agreement && x.Target.Id == 19 && x.Target.Field == "row_version");
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { Card = null }, request));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis with { Row = basis.Row with { Display = doc with { Locked = true } } }, request));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, request with { CompanyId = 7L }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, request with { AgreementId = 20L }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(basis, request with { AnnexNumber = "3" }));
    }

    [Fact]
    public void Application_text_write_and_post_journal_verify_the_same_card_and_all_its_signed_acts()
    {
        var app = AppResourceSource.AppDirectory();
        var src = File.ReadAllText(Path.Combine(app, "..", "GmcSmeta.Core", "Db", "SqlServerWorkspace.ContractHeaderCommand.cs"));
        Assert.Contains("WHERE g.id=@agreement AND g.object_id=@object AND g.archived=0", src);
        Assert.Contains("ON a.contract_id=member.id", src);
        Assert.Contains("WHERE member.agreement_id=@agreement AND (a.signed IS NULL OR a.signed<>0)", src);
        var apply = src[src.IndexOf("private SqlWriteReceipt ApplyCore", StringComparison.Ordinal)..];
        Assert.Contains("before.Card != original.Card", apply);
        var terminal = apply[apply.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal)..];
        Assert.Contains("original.Epoch, true, default, AgreementId)", terminal);
        Assert.Contains("after.Card != before.Card", terminal);
        var readback = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedDiscount.cs"));
        Assert.Contains("expectedAgreementId: header.AgreementId", readback);
    }

    [Fact]
    public void Existing_kp_owner_evidence_keeps_the_original_wire_digest()
    {
        var before = Original() with
        {
            Identity = new(4, "01", "29.02.2028", 3, 12.5, "QA", "", " 01 ", " 29.02.2028 "),
        };
        var command = Create(before, new(Number: "01", Date: "29.02.2028",
            Name: "Other", CompanyId: 3, Form: "QA"))!;
        var header = Assert.Single(command.Intent.Expectations, item => item.Target.Field == "header_owner");
        Assert.Equal("header_owner", header.Target.Field);
        Assert.Equal("31E0ACB203B63ECE7BBFFD0F69F03994552ED9E046CCD3273696F768F5B40D26", header.Expected.Value);
    }

    [Fact]
    public void Company_picker_intent_and_inverse_preserve_the_native_header_pair()
    {
        var rate = Math.BitIncrement(20d);
        var original = Original() with { Companies = [new(new(2, "Directory", 20m), rate)] };
        var command = Create(original, new(Name: "КП", CompanyId: 2L, VatRate: 20m))!;
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("company_id", change.Target.Field);
        Assert.Null(change.Expected.Value);
        Assert.Equal(2L, change.Desired.Value);
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        var selected = original with { Identity = original.Identity with { CompanyId = 2L } };
        Assert.True(command.MatchesReadback(selected, receipt));
        Assert.False(command.MatchesReadback(selected with { Identity = selected.Identity with { VatRate = rate } }, receipt));
        var inverse = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Null(Assert.Single(inverse.Intent.Changes).Desired.Value);
    }

    [Fact]
    public void Unlinked_ds_company_change_keeps_its_document_kind_and_undoes_only_the_company_pair()
    {
        var native = Math.BitIncrement(20d);
        var kp = Original(" КП ");
        var ds = kp with
        {
            Identity = kp.Identity with { DocumentKind = "dop", VatRate = native },
            Row = kp.Row with { Display = kp.Row.Display with { Kind = "dop", VatRate = native } },
            Companies = [new(new(2, "Directory", 18m), 18d)],
        };
        var requested = new ContractProperties(Kind: "dop", Name: "КП", CompanyId: 2L, VatRate: 18m);
        var command = Create(ds, requested)!;
        Assert.Equal(new[] { "company_id", "vat_rate" },
            command.Intent.Changes.Select(c => c.Target.Field).OrderBy(f => f));
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var after = ds with { Identity = ds.Identity with { CompanyId = 2L, VatRate = 18d } };
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { DocumentKind = "kp" } }, receipt));
        var inverse = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Equal(SqlWriteValue.From(native), inverse.Intent.Changes.Single(c => c.Target.Field == "vat_rate").Desired);
        Assert.Throws<SqlWriteDependencyException>(() => Create(ds, requested with { BaseContractId = 30 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(ds, requested with { AgreementId = 30 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(ds, requested with { Name = "не компания" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(ds, requested with { Kind = "kp" }));
    }

    [Fact]
    public void Unlinked_ds_direct_vat_keeps_exact_owner_and_its_own_inverse()
    {
        var native = Math.BitIncrement(20d);
        var kp = Original(" КП ");
        var ds = kp with
        {
            Identity = kp.Identity with { DocumentKind = "dop", CompanyId = 2L, VatRate = native },
            Row = kp.Row with { Display = kp.Row.Display with { Kind = "dop", CompanyId = 2L, VatRate = native } },
        };
        var requested = new ContractProperties(Kind: "dop", Name: "КП", CompanyId: 2L, VatRate: 22m);
        var command = Create(ds, requested)!;
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("vat_rate", change.Target.Field);
        Assert.Equal(SqlWriteValue.From(native), change.Expected);
        Assert.Equal(SqlWriteValue.From(22d), change.Desired);
        Assert.Equal(new[] { "header_owner", "vat_rate" }, command.Intent.Expectations.Select(e => e.Target.Field).OrderBy(f => f));
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        var after = ds with { Identity = ds.Identity with { VatRate = 22d } };
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { CompanyId = 3L } }, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { DocumentKind = "kp" } }, receipt));
        var inverse = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        var undo = Assert.Single(inverse.Intent.Changes);
        Assert.Equal(change.Desired, undo.Expected);
        Assert.Equal(change.Expected, undo.Desired);
        var undoReceipt = new SqlWriteReceipt(inverse.Intent, [new(undo.Target, undo.Expected, undo.Desired)]);
        Assert.True(inverse.MatchesReadback(ds, undoReceipt));
        Assert.False(inverse.MatchesReadback(after, undoReceipt));
        var redo = inverse.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, undoReceipt), Guid.NewGuid());
        var repeated = Assert.Single(redo.Intent.Changes);
        Assert.Equal(change.Expected, repeated.Expected);
        Assert.Equal(change.Desired, repeated.Desired);
        Assert.Throws<SqlWriteDependencyException>(() => Create(ds, requested with { BaseContractId = 30 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(ds, requested with { Name = "чужой реквизит" }));
        Assert.Null(Create(ds, requested with { VatRate = null }));
    }

    [Theory]
    [InlineData(null, "КП-002")]
    [InlineData("", "КП-002")]
    [InlineData("  КП-001  ", "")]
    [InlineData("КП-001", "КП-002")]
    public void Standalone_number_undo_redo_keep_exact_native_value_and_owner(string? beforeNumber, string next)
    {
        var before = Original(" КП ");
        before = before with { NumberEligible = true,
            Identity = before.Identity with { Number = beforeNumber ?? "", NativeNumber = beforeNumber } };
        var request = new ContractProperties(Name: "КП", Number: next);
        var command = Create(before, request)!;
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("number", change.Target.Field);
        Assert.Equal(SqlWriteValue.From(beforeNumber), change.Expected);
        Assert.Equal(SqlWriteValue.From(next), change.Desired);
        foreach (var role in new[] { SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
            Assert.Contains(command.PrepareScope(command.Intent).Requests,
                s => s == new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, before.Id, role), SqlWriteLockMode.Exclusive));
        var after = before with { Identity = before.Identity with { Number = next, NativeNumber = next } };
        var receipt = Receipt(command);
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { NativeNumber = next + " " } }, receipt));
        var undo = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        var undone = Receipt(undo);
        Assert.True(undo.MatchesReadback(before, undone));
        var redo = undo.CreateInverse(undo.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, undone), Guid.NewGuid());
        Assert.True(redo.MatchesReadback(after, Receipt(redo)));
        Assert.Throws<SqlWriteDependencyException>(() => Create(before with { NumberEligible = false }, request));
    }

    [Fact]
    public void Standalone_number_date_name_note_and_vat_are_one_guarded_edit()
    {
        var before = Original() with { NumberEligible = true };
        var input = new ContractProperties(Name: "Новое КП", Number: "123", Date: "05.01.2027", Note: "А", VatRate: 22m);
        Assert.Throws<SqlWriteDependencyException>(() => Create(before with { NumberEligible = false }, input));
        var command = Create(before, input)!;
        Assert.Equal(5, command.Intent.Changes.Count);
        var after = before with
        {
            Identity = before.Identity with { Number = "123", NativeNumber = "123", Date = input.Date, NativeDate = input.Date, VatRate = 22d },
            Row = before.Row with { Name = input.Name, Note = input.Note }
        };
        var receipt = Receipt(command);
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { VatRate = 20d } }, receipt));
        var undo = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.True(undo.MatchesReadback(before, Receipt(undo)));
    }

    [Fact]
    public void Standalone_number_untouched_spacing_is_not_written()
    {
        var before = Original() with { NumberEligible = true };
        before = before with { Identity = before.Identity with { Number = "  КП-1  ", NativeNumber = "  КП-1  " } };
        Assert.Null(Create(before, new(Name: "КП", Number: "КП-1")));
        Assert.Throws<ArgumentException>(() => Create(before, new(Name: "КП", Number: new string('Я', 65))));
        Assert.Throws<SqlWriteDependencyException>(() => Create(before with
            { Identity = before.Identity with { DocumentKind = "dop" } }, new(Kind: "dop", Name: "КП", Number: "КП-2")));
    }

    [Theory]
    [InlineData(null, "29.02.2028")]
    [InlineData("", "29.02.2028")]
    [InlineData(" 27.02.2028 ", "")]
    [InlineData("27.02.2028", "1.3.2028")]
    public void Direct_date_uses_one_exact_field_and_undo_restores_the_native_original(string? originalDate, string newDate)
    {
        var before = Original(" КП ");
        before = before with { Identity = before.Identity with { Date = originalDate ?? "", NativeDate = originalDate } };
        var command = Create(before, new(Name: "КП", Date: newDate))!;
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("date", change.Target.Field);
        Assert.Equal(SqlWriteValue.From(originalDate), change.Expected);
        Assert.Equal(SqlWriteValue.From(newDate), change.Desired);
        var writeScope = Assert.Single(command.PrepareScope(command.Intent).Requests,
            request => request.Mode == SqlWriteLockMode.Exclusive);
        Assert.Equal(new SqlWriteScopeKey(SqlWriteEntity.Contract, before.Id, SqlWriteScopeRole.Field, "date"), writeScope.Key);
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        var after = before with { Identity = before.Identity with { Date = newDate, NativeDate = newDate } };
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { NativeDate = null } }, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { NativeNumber = "stale" } }, receipt));
        var undo = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        var inverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal(change.Desired, inverse.Expected);
        Assert.Equal(change.Expected, inverse.Desired);
        var undoReceipt = new SqlWriteReceipt(undo.Intent, [new(inverse.Target, inverse.Expected, inverse.Desired)]);
        Assert.True(undo.MatchesReadback(before, undoReceipt));
    }

    [Fact]
    public void Direct_date_preserves_blank_and_unedited_native_values_and_rejects_compound_and_invalid_changes()
    {
        var before = Original();
        Assert.Null(Create(before, new(Name: "КП", Date: "")));
        var spaced = before with { Identity = before.Identity with { Date = " 27.02.2028 ", NativeDate = " 27.02.2028 " } };
        Assert.Null(Create(spaced, new(Name: "КП", Date: "27.02.2028")));
        Assert.Throws<ArgumentException>(() => Create(before, new(Name: "КП", Date: "29.02.2027")));
        Assert.Throws<SqlWriteDependencyException>(() => Create(before, new(Name: "КП", Date: "29.02.2028", Number: "1")));
        Assert.Equal(2, Create(before, new(Name: "КП", Date: "29.02.2028", VatRate: 22m))!.Intent.Changes.Count);
        var ds = before with { Identity = before.Identity with { DocumentKind = "dop" } };
        Assert.Throws<SqlWriteDependencyException>(() => Create(ds, new(Kind: "dop", Name: "КП", Date: "29.02.2028")));
    }

    [Fact]
    public void Date_name_and_note_share_one_header_intent_and_exact_inverse()
    {
        var before = Original(" КП ");
        var command = Create(before, new(Name: "КП 2", Date: "29.02.2028", Note: "другое"))!;
        var changes = command.Intent.Changes.ToDictionary(c => c.Target.Field);
        Assert.Equal(3, changes.Count);
        Assert.Equal(SqlWriteValue.From(null), changes["date"].Expected);
        Assert.Equal(SqlWriteValue.From(" КП "), changes["name"].Expected);
        Assert.Equal(SqlWriteValue.From(null), changes["note"].Expected);
        Assert.Equal(changes.Keys.Select(field =>
                new SqlWriteScopeKey(SqlWriteEntity.Contract, before.Id, SqlWriteScopeRole.Field, field).Resource).Order(),
            command.PrepareScope(command.Intent).Requests
                .Where(r => r.Mode == SqlWriteLockMode.Exclusive).Select(r => r.Key.Resource).Order());
        var after = before with
        {
            Identity = before.Identity with { Date = "29.02.2028", NativeDate = "29.02.2028" },
            Row = before.Row with { Name = "КП 2", Note = "другое" }
        };
        var receipt = Receipt(command);
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Row = after.Row with { Note = "чужое" } }, receipt));
        var undo = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        var undone = Receipt(undo);
        Assert.True(undo.MatchesReadback(before, undone));
        var redo = undo.CreateInverse(undo.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, undone), Guid.NewGuid());
        Assert.True(redo.MatchesReadback(after, Receipt(redo)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17.347125)]
    [InlineData(100)]
    public void Direct_vat_writes_one_native_field_without_directory_and_undo_restores_exact_bits(double rate)
    {
        var native = Math.BitIncrement(20d);
        var original = Original(" КП ") with { Identity = Original().Identity with { CompanyId = 2L, VatRate = native } };
        var command = Create(original, new(Name: "КП", CompanyId: 2L, VatRate: (decimal)rate))!;
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("vat_rate", change.Target.Field);
        Assert.Equal(SqlWriteValue.From(native), change.Expected);
        Assert.Equal(SqlWriteValue.From(rate), change.Desired);
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        Assert.True(command.MatchesReadback(original with { Identity = original.Identity with { VatRate = rate } }, receipt));
        Assert.False(command.MatchesReadback(original with { Identity = original.Identity with { VatRate = rate, CompanyId = 3L } }, receipt));
        var inverse = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Equal(SqlWriteValue.From(native), Assert.Single(inverse.Intent.Changes).Desired);
    }

    [Fact]
    public void Direct_vat_keeps_existing_bounds_and_noop()
    {
        Assert.Null(Create(Original(), new(Name: "КП", VatRate: 20m)));
        Assert.Throws<ArgumentException>(() => Create(Original(), new(Name: "КП", VatRate: -0.01m)));
        Assert.Throws<ArgumentException>(() => Create(Original(), new(Name: "КП", VatRate: 100.01m)));
    }

    [Theory]
    [InlineData(false, 720, 720, 120, 144)]
    [InlineData(true, 864, 900, 144, 180)]
    public void Direct_vat_keeps_existing_gross_or_net_calculation(bool vatTop, int oldTotal, int newTotal,
        int oldVat, int newVat)
    {
        using var table = new System.Data.DataTable();
        table.Columns.Add("key", typeof(string));
        table.Columns.Add("rules", typeof(string));
        table.Rows.Add("qa", vatTop ? "{\"vat_top\":true}" : "{}");
        using var reader = table.CreateDataReader();
        var rules = TagRules.Read(reader);
        var owner = Original() with { Identity = Original().Identity with { Form = "qa" } };
        var command = Create(owner, new(Name: "КП", Form: "qa", VatRate: 25m))!;
        var change = Assert.Single(command.Intent.Changes);
        ContractTotals Calculate(decimal rate) => Totals.CalculateOne(rules,
            new(10, "kp", "qa", rate, "sum", 80m, 0m, 30m, 10m),
            [new(1, 0m)], [new(1, 2m, 300m, 0m, false, false)], 1);
        var before = Calculate((decimal)(double)change.Expected.Value!);
        var after = Calculate((decimal)(double)change.Desired.Value!);
        Assert.Equal(720m, before.Net);
        Assert.Equal(before.Net, after.Net);
        Assert.Equal((decimal)oldTotal, before.Total);
        Assert.Equal((decimal)newTotal, after.Total);
        Assert.Equal((decimal)oldVat, before.Vat);
        Assert.Equal((decimal)newVat, after.Vat);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", true)]
    [InlineData(" 27.02.2028 ", true)]
    public void Standalone_date_and_company_share_one_intent_and_restore_the_exact_native_tuple(string? priorDate, bool clear)
    {
        var before = Original(" КП ", "исходное примечание");
        var oldCompany = clear ? 2L : (long?)null;
        var nativeVat = Math.BitIncrement(20d);
        var selectedRate = Math.BitIncrement(22d);
        var nextCompany = clear ? (long?)null : 2L;
        const string next = "29.02.2028";
        before = before with
        {
            Identity = before.Identity with { Date = priorDate ?? "", NativeDate = priorDate,
                CompanyId = oldCompany, VatRate = nativeVat, Form = "qa" },
            Companies = [new(new(2, "Directory", 22m), selectedRate)],
            NumberEligible = true,
        };
        var requested = new ContractProperties(Date: next, Name: "КП", Note: "исходное примечание",
            CompanyId: nextCompany, VatRate: clear ? 18m : null, Form: "qa");
        var command = Create(before, requested)!;
        var intent = command.Intent;
        var expectedRate = clear ? 18d : selectedRate;
        Assert.Equal(new[] { "company_id", "date", "vat_rate" }, intent.Changes.Select(x => x.Target.Field).OrderBy(f => f));
        Assert.Contains(intent.Changes, c => c.Target.Field == "date" && c.Expected.Equals(SqlWriteValue.From(priorDate)));
        Assert.Contains(intent.Changes, c => c.Target.Field == "vat_rate" && c.Expected.Equals(SqlWriteValue.From(nativeVat)) &&
            c.Desired.Equals(SqlWriteValue.From(expectedRate)));
        Assert.Equal(!clear, intent.Expectations.Any(x => x.Target.Field == "company_directory"));
        var writes = command.PrepareScope(intent).Requests.Where(r => r.Mode == SqlWriteLockMode.Exclusive)
            .Select(r => r.Key).ToHashSet();
        Assert.True(writes.SetEquals(new[] { "company_id", "date", "vat_rate" }.Select(field =>
            new SqlWriteScopeKey(SqlWriteEntity.Contract, before.Id, SqlWriteScopeRole.Field, field))));

        var after = before with { Identity = before.Identity with
            { Date = next, NativeDate = next, CompanyId = nextCompany, VatRate = expectedRate } };
        var receipt = Receipt(command);
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { Form = "else" } }, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { NativeDate = next + " " } }, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { VatRate = nativeVat } }, receipt));
        var undo = command.CreateInverse(intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        var undone = Receipt(undo);
        Assert.True(undo.MatchesReadback(before, undone));
        var redo = undo.CreateInverse(intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, undone), Guid.NewGuid());
        Assert.True(redo.MatchesReadback(after, Receipt(redo)));
        var renumbered = Create(before, requested with { Number = "новый номер" })!;
        Assert.True(renumbered.MatchesReadback(after with { Identity = after.Identity with
            { Number = "новый номер", NativeNumber = "новый номер" } }, Receipt(renumbered)));
        Assert.Throws<SqlWriteDependencyException>(() => Create(before, requested with { Form = "иная форма" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(before, requested with { BaseContractId = 30 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(before, requested with { AgreementId = 30 }));
    }

    [Fact]
    public void Company_change_uses_native_vat_without_explicit_value_and_clear_uses_displayed_override()
    {
        var native = Math.BitIncrement(20d);
        var original = Original() with { Companies = [new(new(2, "Directory", 20m), native)] };
        var chosen = Create(original, new(Name: "КП", CompanyId: 2L))!;
        var vat = Assert.Single(chosen.Intent.Changes, c => c.Target.Field == "vat_rate");
        Assert.Equal(SqlWriteValue.From(native), vat.Desired);

        var assigned = original with { Identity = original.Identity with { CompanyId = 2L, VatRate = native } };
        var clear = Create(assigned, new(Name: "КП", CompanyId: null, VatRate: 20m))!;
        Assert.Null(Assert.Single(clear.Intent.Changes, c => c.Target.Field == "company_id").Desired.Value);
        Assert.Equal(SqlWriteValue.From(20d), Assert.Single(clear.Intent.Changes, c => c.Target.Field == "vat_rate").Desired);
        Assert.Throws<SqlWriteDependencyException>(() => Create(original, new(Name: "КП", CompanyId: 3L, VatRate: 20m)));
    }

    [Fact]
    public void Scoped_properties_dialog_uses_the_snapshot_picker_without_implicit_first_company()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string path = "src/GmcSmeta.App/EstimateView.ScopedContractHeader.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, path));
        Assert.Contains("includeCompanies: true", source);
        Assert.Contains("dialog.RestoreScopedCompanyDraft(draft.CompanyId, vatText)", source);
        Assert.Contains("changedCompany || changedVat ? dialog.VatBox.Text : null", source);
        Assert.Contains("if (info.CompanyId is null) dialog.CompanyCombo.SelectedIndex = 0;", source);
        Assert.Contains("if (linkedApplication)", source);
        Assert.Contains("dialog.CompanyCombo.IsEnabled = false;", source);
        Assert.Contains("includeNumberAdmission: true", source);
        Assert.Contains("dialog.NumberBox.IsReadOnly = !basis.NumberEligible;", source);
        Assert.Contains("basis.NumberEligible && StringComparer.Ordinal.Equals(draft.BasisNumber, basis.Identity.NativeNumber)", source);
        Assert.Contains("if (historicalDs)\n            {", source.ReplaceLineEndings("\n"));
        Assert.Contains("dialog.NameBox.IsReadOnly = dialog.NoteBox.IsReadOnly = dialog.DateBox.IsReadOnly = true;", source);
        Assert.Contains("new(Kind: info.Kind, Number: changedNumber ? value.Number : info.Number, Date: value.Date,", source);
        Assert.Contains("StringComparer.Ordinal.Equals(draft.BasisDate, basis.Identity.NativeDate)", source);
        Assert.Contains("dialog.VatBox.IsReadOnly = !historicalDs && !sameCompany;", source);
        Assert.Contains("if (sameCompany) dialog.VatBox.Text = initialVatText;", source);
        Assert.Contains("draft.BasisCompany != info.CompanyId || draft.BasisVatBits != BitConverter.DoubleToInt64Bits(info.VatRate)", source);
        Assert.Contains("var changedVat = value.VatRate != initialVatValue;", source);
        Assert.Contains("var submittedVat = changedCompany || changedVat ? value.VatRate : null;", source);
        Assert.Contains("CompanyId: value.CompanyId, VatRate: submittedVat", source);
    }

    [Fact]
    public void Header_title_double_click_and_edit_button_share_the_same_guarded_action()
    {
        var root = FindApp();
        var xaml = System.Xml.Linq.XDocument.Load(Path.Combine(root, "EstimateView.xaml"));
        var name = System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
        var title = xaml.Descendants().Single(e => (string?)e.Attribute(name) == "TitleText");
        var button = xaml.Descendants().Single(e => (string?)e.Attribute(name) == "EditTitleButton");
        Assert.Equal("EditTitle_Click", (string?)button.Attribute("Click"));
        Assert.Equal("TitleText_MouseLeftButtonDown", (string?)title.Attribute("MouseLeftButtonDown"));
        var handler = File.ReadAllText(Path.Combine(root, "EstimateView.Header.cs"));
        var gesture = handler[handler.IndexOf("private void TitleText_MouseLeftButtonDown", StringComparison.Ordinal)..
            handler.IndexOf("private async void EditTitle_Click", StringComparison.Ordinal)];
        Assert.Contains("e.ClickCount != 2", gesture);
        Assert.Contains("!EditTitleButton.IsEnabled", gesture);
        Assert.Contains("EditTitle_Click(EditTitleButton, e)", gesture);
    }

    [Fact]
    public void Hidden_prewarm_is_not_a_header_editor_but_foreground_reads_and_write_guards_remain()
    {
        var root = FindApp();
        var view = File.ReadAllText(Path.Combine(root, "EstimateView.xaml.cs"));
        var scoped = File.ReadAllText(Path.Combine(root, "EstimateView.ScopedContractHeader.cs"));
        var materials = File.ReadAllText(Path.Combine(root, "EstimateView.Materials.cs"));
        Assert.Contains("_materialsLoadingAsPrewarm = prewarm;", materials);
        Assert.Contains("_materialsLoading && !(allowHiddenMaterialsPrewarm && _materialsLoadingAsPrewarm &&", view);
        Assert.Contains("_visibleEstimateMode == \"estimate\" && EstimateTablePanel.IsVisible && !MaterialsPanel.IsVisible", view);
        Assert.Contains("HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm: false)", view);
        Assert.Contains("IsSettledForRead(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery", scoped);
        Assert.Contains("ownerBeforeAdmission: OwnerBeforeAdmission", scoped);
        Assert.Contains("ContractHeaderCommand.FixtureKind", scoped);
        Assert.DoesNotContain("if (!Current()) return;", scoped[..scoped.IndexOf("private void OpenScopedKpPhase", StringComparison.Ordinal)]);
    }

    private static string FindApp()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "GmcSmeta.App");
            if (File.Exists(Path.Combine(candidate, "EstimateView.xaml"))) return candidate;
        }
        throw new DirectoryNotFoundException("EstimateView.xaml");
    }

    [Fact]
    public void Header_submit_rechecks_original_view_after_synchronous_status_without_refusing_its_own_pending_write()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string path = "src/GmcSmeta.App/EstimateView.ScopedContractHeader.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, path));
        var owner = source.IndexOf("bool OwnerBeforeAdmission()", StringComparison.Ordinal);
        var idle = source.IndexOf("bool Current()", StringComparison.Ordinal);
        Assert.True(owner >= 0 && owner < idle);
        var guard = source[owner..idle];
        Assert.Contains("!cancellation.IsCancellationRequested", guard);
        Assert.Contains("ReferenceEquals(document, _doc)", guard);
        Assert.Contains("ReferenceEquals(snapshot, _estimate)", guard);
        Assert.Contains("ReferenceEquals(main, Window.GetWindow(this))", guard);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", guard);
        Assert.Contains("visit == _scopedEstimateVisit", guard);
        Assert.Contains("ScopedContractHeaderLifecycleCurrent(snapshot)", guard);
        var lifecycle = source[source.IndexOf("private bool ScopedContractHeaderLifecycleCurrent(", StringComparison.Ordinal)
            ..source.IndexOf("private bool ScopedContractHeaderCurrent(", StringComparison.Ordinal)];
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", lifecycle);
        foreach (var notDuringOwnPending in new[] { "ScopedEstimateReady", "CanTransferDocument", "_pendingWrites", "_scopedWritePending" })
            Assert.DoesNotContain(notDuringOwnPending, guard + lifecycle);
        var phase = source[source.IndexOf("private void OpenScopedKpPhase", StringComparison.Ordinal)..];
        Assert.Contains("OwnerBeforeAdmission() && ScopedContractHeaderCurrent(snapshot)", phase);
        var shared = source[source.IndexOf("private bool ScopedContractHeaderCurrent(", StringComparison.Ordinal)
            ..source.IndexOf("private string ScopedHeaderUnavailableReason(", StringComparison.Ordinal)];
        Assert.Contains("ScopedContractHeaderLifecycleCurrent(snapshot) && ScopedEstimateReady(snapshot)", shared);
        Assert.Contains("IsSettledForRead(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery", shared);
        Assert.Contains("ownerBeforeAdmission: OwnerBeforeAdmission", source);

        var submit = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs"));
        submit = submit[submit.IndexOf("private async Task SubmitScopedEstimateAsync(", StringComparison.Ordinal)..];
        // Save status no longer calls SetStatus in this handoff. The actual
        // synchronous WPF availability update can still re-enter the view.
        var pending = submit.IndexOf("Interlocked.Increment(ref _pendingWrites)", StringComparison.Ordinal);
        var availability = submit.IndexOf("SyncTotalsEditAvailability();", StringComparison.Ordinal);
        var dispatch = submit.IndexOf("await DispatchScopedEstimateAsync(prepared, connectionString, nonce, cursor.ProtocolEpoch, ownerBeforeAdmission, displayAccepted,", StringComparison.Ordinal);
        var dispatcher = submit.IndexOf("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(", StringComparison.Ordinal);
        Assert.True(pending >= 0 && pending < availability && availability < dispatch && dispatch < dispatcher);
        var handoff = submit[dispatcher..];
        var lastCheck = handoff.IndexOf("if (ownerBeforeAdmission?.Invoke() == false)", StringComparison.Ordinal);
        var refusal = handoff.IndexOf("OwnerRefused: true", StringComparison.Ordinal);
        var context = handoff.IndexOf("if (!ScopedQueueIntentCurrent(prepared, connectionString, nonce, epoch))", StringComparison.Ordinal);
        var reserve = handoff.IndexOf("_scopedOrder.Reserve()", StringComparison.Ordinal);
        var enqueue = handoff.IndexOf("queue.EnqueueScoped(prepared, reservation)", StringComparison.Ordinal);
        Assert.True(lastCheck >= 0 && lastCheck < refusal && refusal < context && context < reserve && reserve < enqueue);
    }

    [Fact]
    public void LegacyCompanyChangeUsesSharedVatPolicyBeforeComparingNativeVat()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string path = "src/GmcSmeta.Core/Db/SqlServerWorkspace.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, path));
        var edit = source.IndexOf("private static bool ApplyContractProperties", StringComparison.Ordinal);
        var resolve = source.IndexOf("ResolveContractCompanyVat(old.CompanyId, value.CompanyId, old.VatRate, value.VatRate", edit, StringComparison.Ordinal);
        var compare = source.IndexOf("Compare(\"vat_rate\", old.VatRate, vat)", edit, StringComparison.Ordinal);
        Assert.True(edit >= 0 && resolve > edit && compare > resolve, "Contract properties must reuse the exact company VAT policy.");
    }

    [Fact]
    public void CompanyVatPolicyHonorsExplicitRateWithoutQueryingTheDirectory()
    {
        foreach (long? company in new long?[] { null, 1, 2 })
            Assert.Equal(17.347, SqlServerWorkspace.ResolveContractCompanyVat(1, company, 20.000125,
                17.347m, _ => throw new InvalidOperationException("Explicit rate must not query the directory.")));
    }

    [Fact]
    public void CompanyVatPolicyKeepsNativeSelectedRateIncludingZero()
    {
        var native = Math.BitIncrement(20d);
        var read = new List<long>();
        double? Rate(long id) { read.Add(id); return id == 2 ? native : 0d; }
        Assert.Equal(BitConverter.DoubleToInt64Bits(native), BitConverter.DoubleToInt64Bits(
            SqlServerWorkspace.ResolveContractCompanyVat(1, 2, 19.125, null, Rate)));
        Assert.Equal(0d, SqlServerWorkspace.ResolveContractCompanyVat(1, 3, 19.125, null, Rate));
        Assert.Equal(new long[] { 2, 3 }, read);
    }

    [Fact]
    public void CompanyVatPolicyKeepsOldValueOnClearSameCompanyOrMissingRate()
    {
        const double original = 20.000125;
        var calls = 0;
        double? Missing(long id) { Assert.Equal(2L, id); calls++; return null; }
        foreach (long? selection in new long?[] { null, 1, 2 })
            Assert.Equal((double)(decimal)original,
                SqlServerWorkspace.ResolveContractCompanyVat(1, selection, original, null, Missing));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Main_number_change_alone_reprojects_linked_and_unlinked_supplements_and_opening_key()
    {
        SqlServerKsContractScope.Document Doc(long id, string kind, string number, long? owner = null)
            => new(id, 4, kind, number, "", owner, "", 20m, "");
        var main = Doc(10, "main", " 101 ");
        var peerMain = Doc(11, "main", "101");
        var linked = Doc(12, "dop", "7", main.Id);
        var unlinked = Doc(13, "dop", "8");
        var renamed = main with { Number = "202" };
        var before = new[] { main, peerMain, linked, unlinked };
        var after = new[] { renamed, peerMain, linked, unlinked };

        Assert.Equal("101", SqlServerKsContractScope.EffectiveNumber(linked, before));
        Assert.Equal("202", SqlServerKsContractScope.EffectiveNumber(linked, after));
        Assert.Equal("101", SqlServerKsContractScope.EffectiveNumber(unlinked, before));
        Assert.Equal("8", SqlServerKsContractScope.EffectiveNumber(unlinked, after));
        Assert.Equal(new long[] { 10, 11, 12, 13 },
            SqlServerKsContractScope.ResolveDocuments(main.Id, before).Select(x => x.Id));
        Assert.Equal(new long[] { 10, 12 },
            SqlServerKsContractScope.ResolveDocuments(main.Id, after).Select(x => x.Id));
        Assert.NotEqual(
            SqlServerKsContractScope.OpeningKey(main.ObjectId, SqlServerKsContractScope.EffectiveNumber(main, before)),
            SqlServerKsContractScope.OpeningKey(main.ObjectId, SqlServerKsContractScope.EffectiveNumber(renamed, after)));
    }

    [Fact]
    public void Executor_places_single_exact_header_proof_after_provisional_journal_record()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        var executor = Source("SqlWriteExecutor.cs");
        var dispatch = executor.IndexOf("return (SqlWriteJournalResult.Recorded(header.ApplyAndRecord(conn, tx, intent)), false);", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < executor.IndexOf("using (StartupTrace.LiveMeasure(\"s01_sql_adapter_apply\")) receipt = adapter.Apply(conn, tx, intent);", StringComparison.Ordinal));
        var source = Source("SqlServerWorkspace.ContractHeaderCommand.cs");
        var audit = source.IndexOf("Log(conn, tx,", StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var proof = source.IndexOf("var after = Read(conn, tx,", StringComparison.Ordinal);
        var publish = source.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(audit >= 0 && audit < journal && journal < proof && proof < publish);
        Assert.DoesNotContain("Read(conn, tx,", source[audit..journal]);
        Assert.Contains("!after.Identity.SameNative(desired) || !MatchesNativeControls(before.Controls, after.Controls, intent)", source[proof..publish]);
        Assert.Contains("!SameUnchangedDisplay(before.Row.Display with { Number = desired.Number, Date = desired.Date,", source[proof..publish]);
        Assert.Contains("CompanyId = desired.CompanyId, VatRate = desired.VatRate, Form = desired.Form", source[proof..publish]);
        Assert.Contains("!MatchesFormDirectory(conn, tx, write: true)", source[proof..publish]);
        Assert.Contains("!MatchesFormDirectory(conn, tx, write: true)", source[..audit]);
        Assert.Contains("!NumberHasNoIncoming(conn, tx, original.Id, write: true, default)", source[proof..publish]);
        Assert.Contains("!NumberHasNoIncoming(conn, tx, original.Id, write: true, default)", source[..proof]);

        Assert.Contains("RequireUnchangedSignedHeaderMoney(conn, tx, original.Id, intent.Changes.Select(c => c.Target.Field));",
            source[journal..proof]);
        var shared = Source("SqlServerWorkspace.cs");
        var guard = shared[shared.IndexOf("private static void RequireUnchangedSignedHeaderMoney(",StringComparison.Ordinal)..];
        Assert.Contains("if (!fields.Any(field => field is \"vat_rate\" or \"form\")) return;", guard);
        Assert.Contains("FROM dbo.acts WITH (UPDLOCK,HOLDLOCK)",guard);
        Assert.Contains("WHERE contract_id=@id AND (signed IS NULL OR signed<>0)",guard);
        var dml = shared[shared.IndexOf("private static void WriteContractHeaderFields(",StringComparison.Ordinal)..];
        var protection = dml.IndexOf("RequireUnchangedSignedHeaderMoney(conn, tx, id, changes.Keys);",StringComparison.Ordinal);
        Assert.True(protection >= 0 && protection < dml.IndexOf("UPDATE dbo.contracts SET",StringComparison.Ordinal));

        Assert.Contains("ReadField(before, field)", source[proof..publish]);
        Assert.Contains("RequireSelectedCompany(conn, tx, desired);", source[proof..publish]);
        Assert.Contains("SELECT name,vat_rate FROM dbo.companies WITH (HOLDLOCK) WHERE id=@company", source);
        Assert.Contains("discount_percent,declared_material,declared_total,stage_sum,pnr_cost,consumables_cost,other_cost,reserve_cost", source);
        Assert.Contains("SqlWriteValue.From(reader.IsDBNull(i) ? null : reader.GetValue(i))", source);
    }

    [Fact]
    public void Normalized_round_trip_of_name_and_null_note_is_not_a_write() =>
        Assert.Null(Create(Original(" КП "), new(Name: "КП")));

    [Fact]
    public void Note_only_uses_exact_null_as_original_and_has_only_its_own_target()
    {
        var command = Create(Original(" КП "), new(Name: "КП", Note: "новое"))!;
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("note", change.Target.Field);
        Assert.Equal(SqlWriteValue.From((string?)null), change.Expected);
        Assert.Equal(SqlWriteValue.From("новое"), change.Desired);
    }

    [Fact]
    public void Name_case_change_and_note_clear_keep_exact_originals()
    {
        var command = Create(Original("кп ", " заметка "), new(Name: "КП", Note: ""))!;
        Assert.Collection(command.Intent.Changes,
            change => { Assert.Equal("name", change.Target.Field); Assert.Equal("кп ", change.Expected.Value); },
            change => { Assert.Equal("note", change.Target.Field); Assert.Equal(" заметка ", change.Expected.Value); });
    }

    [Fact]
    public void Readback_does_not_attest_a_different_owner_and_own_inverse_restores_null()
    {
        var before = Original();
        var command = Create(before, new(Name: "КП", Note: "свой"))!;
        var change = Assert.Single(command.Intent.Changes);
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        var owner = command.Intent.ClientSessionId;
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        var after = before with { Row = before.Row with { Note = "свой", Name = "чужое имя" } };
        Assert.True(command.MatchesReadback(after, receipt));
        Assert.False(Create(before, new(Name: "КП", Note: "свой"))!.MatchesReadback(after, receipt));
        Assert.False(command.MatchesReadback(after with { Identity = after.Identity with { AnnexNumber = "" } }, receipt));
        Assert.False(command.MatchesReadback(after with { Epoch = Guid.NewGuid() }, receipt));
        Assert.False(command.MatchesReadback(before, receipt));
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), result, Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => command.CreateInverse(owner, result, command.Intent.OperationId));
        var undo = Assert.Single(command.CreateInverse(owner, result, Guid.NewGuid()).Intent.Changes);
        Assert.Equal("свой", undo.Expected.Value);
        Assert.Null(undo.Desired.Value);
    }

    [Fact]
    public void Financial_collateral_compares_native_float_bits_and_nullable_amounts()
    {
        var before = Original().Row.Display with { VatRate = 0d, TransportCost = 0d };
        var negativeZero = BitConverter.Int64BitsToDouble(long.MinValue);
        Assert.True(Command.SameUnchangedDisplay(before, before with { Name = "своё имя", Note = "своё примечание" }));
        foreach (var changed in new[]
        {
            before with { VatRate = negativeZero },
            before with { SmrPercent = negativeZero },
            before with { SmrAmount = negativeZero },
            before with { TransportAmount = negativeZero },
            before with { PnrAmount = negativeZero },
            before with { TransportCost = negativeZero },
            before with { TransportCost = null }
        })
            Assert.False(Command.SameUnchangedDisplay(before, changed));
        var owner = Original().Identity with { VatRate = 0d };
        Assert.False(owner.SameNative(owner with { VatRate = negativeZero }));
        Assert.False(owner.SameNative(owner with { NativeDate = "" }));
    }

    [Fact]
    public void Native_controls_distinguish_null_zero_and_unedited_financial_values()
    {
        var n = SqlWriteValue.From(null);
        var controls = new Command.NativeControls(null, null, null, null,
            n, n, n, n, n, n, n, n, null, null, null, n, n, n, null, n);
        Assert.NotEqual(controls, controls with { DeclaredTotal = SqlWriteValue.From(0d) });
        Assert.NotEqual(controls, controls with { Discount = SqlWriteValue.From(1d) });
        Assert.NotEqual(controls, controls with { ReserveCost = SqlWriteValue.From(1d) });
        Assert.NotEqual(controls, controls with { KpPhase = "" });
        var zero = controls with { StageSum = SqlWriteValue.From(0d) };
        Assert.NotEqual(zero, zero with { StageSum = SqlWriteValue.From(BitConverter.Int64BitsToDouble(long.MinValue)) });
    }

    private static Command.Basis PhaseBasis(string? phase)
    {
        var n = SqlWriteValue.From(null);
        return Original() with
        {
            Controls = new(null, null, null, null, n, n, n, n, n, n, n, n, phase, null, null, n, n, n, null, n)
        };
    }

    [Theory]
    [InlineData(null, "volumes")]
    [InlineData("", "review")]
    [InlineData("prices", "")]
    [InlineData("ready", "sent")]
    public void Kp_phase_is_an_exact_independent_header_field_with_native_inverse(string? before, string after)
    {
        var basis = PhaseBasis(before);
        var command = Command.CreateKpPhase(Guid.NewGuid().ToString("N"), basis, after, Guid.NewGuid(), Guid.NewGuid())!;
        Assert.True(command.IsKpPhaseChange);
        Assert.Equal(Command.FixtureKind, command.Kind);
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal("kp_phase", change.Target.Field);
        Assert.Equal(SqlWriteValue.From(before), change.Expected);
        Assert.Equal(SqlWriteValue.From(after), change.Desired);
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        var current = basis with { Controls = basis.Controls! with { KpPhase = after } };
        Assert.True(command.MatchesReadback(current, receipt));
        Assert.False(command.MatchesReadback(basis, receipt));
        Assert.False(command.MatchesReadback(current with { Identity = current.Identity with { CompanyId = 12 } }, receipt));
        Assert.True(Command.MatchesNativeControls(basis.Controls, current.Controls, command.Intent));
        Assert.False(Command.MatchesNativeControls(basis.Controls,
            current.Controls! with { PnrCost = SqlWriteValue.From(0d) }, command.Intent));

        var undo = command.CreateInverse(command.Intent.ClientSessionId,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        var inverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal(change.Desired, inverse.Expected);
        Assert.Equal(change.Expected, inverse.Desired);
        Assert.True(Command.MatchesNativeControls(current.Controls, basis.Controls, undo.Intent));
    }

    [Fact]
    public void Kp_phase_rejects_noncanonical_values_missing_native_evidence_and_other_owners()
    {
        Command? CreatePhase(Command.Basis basis, string phase) =>
            Command.CreateKpPhase(Guid.NewGuid().ToString("N"), basis, phase, Guid.NewGuid(), Guid.NewGuid());
        var basis = PhaseBasis(null);
        Assert.Null(CreatePhase(basis, "")); // same visible state, no NULL -> empty rewrite
        Assert.Throws<ArgumentException>(() => CreatePhase(basis, " Ready "));
        Assert.Throws<SqlWriteDependencyException>(() => CreatePhase(basis with { Controls = null }, "ready"));
        Assert.Throws<SqlWriteDependencyException>(() => CreatePhase(basis with
        {
            Identity = basis.Identity with { DocumentKind = "dop" },
        }, "ready"));
        foreach (var display in new[]
        {
            basis.Row.Display with { Locked = true },
            basis.Row.Display with { StageOf = 22 },
            basis.Row.Display with { BaseContractId = 22 }
        })
            Assert.Throws<SqlWriteDependencyException>(() => CreatePhase(basis with
                { Row = basis.Row with { Display = display } }, "ready"));
    }

    [Fact]
    public void Kp_phase_menu_mounts_only_a_confirmed_snapshot_and_pins_owner_before_fifo()
    {
        var app = AppResourceSource.AppDirectory();
        var header = File.ReadAllText(Path.Combine(app, "EstimateView.Header.cs"));
        var scoped = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedContractHeader.cs"));
        var admission = header[header.IndexOf("private bool PhasePresentationReady", StringComparison.Ordinal)..
            header.IndexOf("private void Phase_Click", StringComparison.Ordinal)];
        Assert.Contains("_isKp && !_doc.IsStage && !_doc.StageRest && !snapshot.Locked", admission);
        Assert.Contains("_headerLabelPreview?.Phase is null", admission);
        Assert.Contains("_scopedReadNonce is null || ScopedContractHeaderAdmitted", admission);
        Assert.Contains("PhasePresentationReady(snapshot) &&", admission);
        Assert.Contains("CanStartScopedContractHeader(snapshot)", admission);
        Assert.Contains("CanChangeHeader(snapshot, _serverRevision, allowLocked: false)", admission);
        var init = header[header.IndexOf("private void InitializeHeaderMenuActions", StringComparison.Ordinal)..
            header.IndexOf("private void ExportExcelPdf_Click", StringComparison.Ordinal)];
        Assert.Contains("new CommandBinding(KpPhaseMenuCommand, Phase_Click", init);
        Assert.Contains("e.CanExecute = _estimate is { } snapshot && CanOpenKpPhase(snapshot);", init);
        Assert.Contains("PhaseButton.Command = KpPhaseMenuCommand;", init);
        Assert.Contains("InitializeHeaderMenuActions();", File.ReadAllText(Path.Combine(app, "EstimateView.xaml.cs")));
        var phaseXaml = System.Xml.Linq.XDocument.Load(Path.Combine(app, "EstimateView.xaml"));
        System.Xml.Linq.XNamespace names = "http://schemas.microsoft.com/winfx/2006/xaml";
        var button = Assert.Single(phaseXaml.Descendants(), element =>
            element.Name.LocalName == "Button" && (string?)element.Attribute(names + "Name") == "PhaseButton");
        Assert.Null(button.Attribute("Click"));
        var update = header[header.IndexOf("private void UpdatePhaseButton", StringComparison.Ordinal)..
            header.IndexOf("private static (string Title, string Number, int Color) PhaseInfo", StringComparison.Ordinal)];
        Assert.Contains("CommandManager.InvalidateRequerySuggested();", update);
        Assert.Contains("PhaseButton.IsEnabled = PhasePresentationReady(_estimate!);", update);
        var click = header[header.IndexOf("private void Phase_Click", StringComparison.Ordinal)..
            header.IndexOf("private static void OpenKpPhaseMenu", StringComparison.Ordinal)];
        var guarded = click.IndexOf("!CanOpenKpPhase(snapshot)", StringComparison.Ordinal);
        var ownedClick = click.IndexOf("OpenScopedKpPhase(button, snapshot)", StringComparison.Ordinal);
        var legacyClick = click.IndexOf("CanChangeHeader(snapshot", StringComparison.Ordinal);
        Assert.Contains("var button = PhaseButton;", click);
        Assert.True(guarded >= 0 && ownedClick > guarded && legacyClick > ownedClick);
        var owned = scoped[scoped.IndexOf("private void OpenScopedKpPhase", StringComparison.Ordinal)..];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", owned);
        Assert.True(owned.IndexOf("OpenKpPhaseMenu(", StringComparison.Ordinal) < owned.IndexOf("RunScopedPalettePreparationAsync(", StringComparison.Ordinal));
        Assert.Contains("PreviewKpPhaseAsync(snapshot, phase", owned);
        Assert.Contains("HeaderOnly(fresh) != HeaderOnly(document)", owned);
        Assert.Contains("basis.Controls?.KpPhase", owned);
        Assert.Contains("ContractHeaderCommand.CreateKpPhase", owned);
        Assert.Contains("ownerBeforeAdmission: OwnerBeforeAdmission", owned);
        Assert.DoesNotContain("SetKpPhase(", owned);
        Assert.DoesNotContain("meta.rev", owned);
    }

    [Fact]
    public void Header_requires_explicit_fixture_nonce_and_nonowned_installer_target_fails_before_transport()
    {
        var command = Create(Original(), new(Name: "другое"))!;
        Assert.DoesNotContain(Command.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(Command.FixtureKind));
        Assert.Equal(command.FixtureNonce, SqlWriteProtocolAdmission.RequireFixtureNonce(Command.FixtureKind, command));
        using var rejected = new Microsoft.Data.SqlClient.SqlCommand();
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolAdmission.AppendEnter(rejected, command.Intent));
        var error = Assert.Throws<InvalidOperationException>(() =>
            SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32ContractHeaderFixture(
                "Server=(localdb)\\Unowned;Database=GmcSmetaPilot_Cutover_Unowned;Integrated Security=true",
                command.FixtureNonce));
        Assert.Contains("S-1 is not admitted on Cutover or attached databases.", error.Message);
    }

    [Theory]
    [InlineData("main", null, null, null, "", "", "", null)]
    [InlineData("kp", 5L, null, null, "", "", "", null)]
    [InlineData("kp", null, null, 5L, "", "", "", null)]
    [InlineData("kp", null, null, null, "А", "", "", null)]
    [InlineData("kp", null, null, null, "", "001", "", null)]
    [InlineData("kp", null, null, null, "", "", "tenant", null)]
    [InlineData("kp", null, 5L, null, "", "", "", null)]
    [InlineData("kp", null, null, null, "", "", "tenant", 10)]
    public void Compound_change_is_never_reclassified_as_ordinary(string kind, long? agreement, long? company,
        long? parent, string annex, string number, string form, int? vat) =>
        Assert.Throws<SqlWriteDependencyException>(() => Create(Original(), new(Kind: kind, Name: "другое",
            CompanyId: company, BaseContractId: parent, Number: number, Form: form, VatRate: vat)
            { AgreementId = agreement, AnnexNumber = annex }));
}
