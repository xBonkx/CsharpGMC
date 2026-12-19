using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlKpApplicationCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKpApplicationCommandTests
{
    [Fact]
    public void ConversionReusesBusinessWriterAndVerifiesAfterJournal()
    {
        var path = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db",
            "SqlServerWorkspace.KpApplication.cs");
        Assert.True(File.Exists(path), "There is no independent writer for the existing КП.");
        var route = File.ReadAllText(path);
        var apply = route.IndexOf("ApplyContractProperties(conn, tx", StringComparison.Ordinal);
        var record = route.IndexOf("SqlWriteReceiptStore.Record(conn, tx", StringComparison.Ordinal);
        var terminal = route.IndexOf("var terminal = Read", StringComparison.Ordinal);
        Assert.True(apply >= 0 && record > apply && terminal > record);
        Assert.Contains("RequireExactWorkspaceAudit(reader, audit)", route);
        Assert.DoesNotContain("CheckRevision", route);
        Assert.DoesNotContain("BumpRevision", route);
        Assert.DoesNotContain("INSERT dbo.contracts", route);
        Assert.DoesNotContain("INSERT dbo.agreements", route);
    }

    private static Command.Basis Original()
    {
        var card = new Command.Card(9, 7, "Д-1", new DateTime(2026, 12, 19), 13,
            SqlWriteValue.From(22.5d), "0000000000000001");
        return new(Guid.NewGuid(), 41, 7, card, new object?[]
        {
            "kp", "КП-1", "12.12.2026", "Вентиляция", 12L, 20d, null, null, null, ""
        }.Select(SqlWriteValue.From).ToArray());
    }

    private static ContractProperties Form() => new("main", "Д-1", "19.12.2026", "Вентиляция", 13)
        { AgreementId = 9, AnnexNumber = " 2 " };

    [Fact]
    public void InPlaceIntentNamesOnlyTheOriginalDocumentAndExactChangedFields()
    {
        var basis = Original();
        var command = new Command(Guid.NewGuid().ToString("N"), basis, Form(), Guid.NewGuid(), Guid.NewGuid());
        var changes = command.Intent.Changes;
        Assert.All(changes, c =>
        {
            Assert.Equal(SqlWriteEntity.Contract, c.Target.Entity);
            Assert.Equal(41L, c.Target.Id);
        });
        Assert.Equal(new[] { "agreement_id", "annex_number", "company_id", "date", "kind", "number", "vat_rate" },
            changes.Select(c => c.Target.Field));
        Assert.Equal(9L, changes.Single(c => c.Target.Field == "agreement_id").Desired.Value);
        Assert.Equal("2", changes.Single(c => c.Target.Field == "annex_number").Desired.Value);
        Assert.Equal(22.5d, changes.Single(c => c.Target.Field == "vat_rate").Desired.Value);
        Assert.Null(command.Intent.Expectations.Single(c => c.Target.Field == "note").Expected.Value);
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Agreement, 9, SqlWriteScopeRole.Membership) &&
                 r.Mode == SqlWriteLockMode.Exclusive);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
    }

    [Fact]
    public void MissingDifferentForeignOrChangedRequisitesNeverBecomeAnImplicitSelection()
    {
        var basis = Original();
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(basis, Form() with { AgreementId = null }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(basis, Form() with { AgreementId = 10 }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(basis, Form() with { CompanyId = 14 }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(basis, Form() with { Number = "Д-2" }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(basis, Form() with { Date = "20.12.2026" }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(basis, Form() with { Kind = "dop" }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(basis, Form() with { BaseContractId = 42 }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(basis, Form() with { Form = "other" }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(
            basis with { Selected = basis.Selected with { ObjectId = 8 } }, Form()));

        static void Prepare(Command.Basis basis, ContractProperties input) =>
            _ = new Command(Guid.NewGuid().ToString("N"), basis, input, Guid.NewGuid(), Guid.NewGuid());
    }
    [Fact]
    public void ShellCapturesBeforeOpeningExistingDialogAndNeverRetriesWrite()
    {
        var path = Path.Combine(AppResourceSource.AppDirectory(), "MainWindow.KpApplication.cs");
        Assert.True(File.Exists(path), "There is no owner for the scoped form.");
        var route = File.ReadAllText(path);
        var capture = route.IndexOf("CaptureFormInSnapshot", StringComparison.Ordinal);
        var dialog = route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var reserve = route.IndexOf("_shellTrashOrder.Reserve()", StringComparison.Ordinal);
        Assert.True(capture >= 0 && dialog > capture && reserve > dialog);
        Assert.Contains("checkpoint.EnabledKinds.Contains(ApplicationCommand.FixtureKind)", route);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32", route);
        var settle=route.IndexOf("private async Task FinishKpApplicationAsync",StringComparison.Ordinal);
        var reconcile=route.IndexOf("ReconcileOwnedSchema32(",settle,StringComparison.Ordinal);
        var guard=route.IndexOf("if (!SameShell()) throw new SqlWriteDependencyException(\"Подключение изменилось после сверки.\")",reconcile,StringComparison.Ordinal);
        var nonApp=route.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_kpApplicationSession, command.Intent, result, journalOnly: true)",StringComparison.Ordinal);
        Assert.True(settle>=0 && reconcile>settle && guard>reconcile && nonApp>guard);
        Assert.DoesNotContain("EditSqlServerContractProperties(", route);
    }
    [Fact]
    public void InteractiveRefusalIsVisibleWithoutTheShellStatusBar()
    {
        var route = AppResourceSource.ReadSource("MainWindow.KpApplication.cs");
        var report = route.Split("private void ReportKpApplicationFailure")[1].Split("private async Task FinishKpApplicationAsync")[0];
        Assert.Contains("MessageBox.Show(this, message", report);
        Assert.Contains("SqlException { Number: 8622 }", report);
        Assert.Contains("запись не будет повторена", report);
        Assert.Contains("catch (Exception ex) { ReportKpApplicationFailure(ex); }", route);
    }
}
