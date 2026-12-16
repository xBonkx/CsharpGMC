using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlContractHeaderCommandTests
{
    private static Command.Basis Original(string? name = "КП", string? note = null)
    {
        var info = new ContractInfo(10, 4, "kp", "", "", name ?? "", null, null, 20, note ?? "", "",
            false, null, "", 0, 0, 0, "", 0, null, "", "");
        return new(Guid.NewGuid(), 10, new(4, "", "", null, 20, null, null), new(info, name, note, null));
    }
    private static Command? Create(Command.Basis basis, ContractProperties properties) =>
        Command.Create(Guid.NewGuid().ToString("N"), basis, properties, Guid.NewGuid(), Guid.NewGuid());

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
        Assert.Contains("dialog.RestoreScopedCompanyDraft(draft.CompanyId, draft.VatText)", source);
        Assert.Contains("value.Note, value.CompanyId, dialog.VatBox.Text", source);
        Assert.Contains("if (info.CompanyId is null) dialog.CompanyCombo.SelectedIndex = 0;", source);
        Assert.DoesNotContain("dialog.CompanyCombo.IsEnabled = ", source);
        Assert.Contains("CompanyId: value.CompanyId, VatRate: value.CompanyId != info.CompanyId ? value.VatRate : null", source);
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
        var dispatch = executor.IndexOf("header.ApplyAndRecord(conn, tx, intent)", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < executor.IndexOf("var receipt = adapter.Apply(", StringComparison.Ordinal));
        var source = Source("SqlServerWorkspace.ContractHeaderCommand.cs");
        var audit = source.IndexOf("Log(conn, tx,", StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var proof = source.IndexOf("var after = Read(conn, tx,", StringComparison.Ordinal);
        var publish = source.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(audit >= 0 && audit < journal && journal < proof && proof < publish);
        Assert.DoesNotContain("Read(conn, tx,", source[audit..journal]);
        Assert.Contains("!after.Identity.SameNative(desired) || after.Controls != before.Controls", source[proof..publish]);
        Assert.Contains("!SameUnchangedDisplay(before.Row.Display with { CompanyId = desired.CompanyId, VatRate = desired.VatRate }, after.Row.Display)", source[proof..publish]);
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
    [InlineData("kp", null, null, null, "", "", "", 10)]
    public void Compound_change_is_never_reclassified_as_ordinary(string kind, long? agreement, long? company,
        long? parent, string annex, string number, string form, int? vat) =>
        Assert.Throws<SqlWriteDependencyException>(() => Create(Original(), new(Kind: kind, Name: "другое",
            CompanyId: company, BaseContractId: parent, Number: number, Form: form, VatRate: vat)
            { AgreementId = agreement, AnnexNumber = annex }));
}
