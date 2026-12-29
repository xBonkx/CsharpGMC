namespace GmcSmeta.Core.Tests;

public sealed class ScopedCompanyReadSourceTests
{
    [Fact]
    public void Company_menu_exposes_owned_snapshot_with_only_proven_contact_editing()
    {
        var app = AppResourceSource.AppDirectory();
        var menu = File.ReadAllText(Path.Combine(app, "MainWindow.Navigation.cs"));
        var start = menu.IndexOf("var companies = Item(\"Наши организации…\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = menu.IndexOf("var tags = Item", start, StringComparison.Ordinal);
        var route = menu[start..end];
        Assert.Contains("nonce == ScopedShellNonce", route);
        Assert.Contains("RequireScopedShellCursor()", route);
        Assert.Contains("Current() ? ScopedShellCursor : null", route);
        Assert.Contains("companies.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null", route);
        Assert.DoesNotContain("writes: true", route);

        var windows = File.ReadAllText(Path.Combine(app, "WorkspaceReferenceWindows.cs"));
        var company = windows[windows.IndexOf("public sealed partial class CompanyWindow", StringComparison.Ordinal)..
            windows.IndexOf("public sealed class TagsWindow", StringComparison.Ordinal)];
        Assert.Contains("IsReadOnly = readOnly", company);
        Assert.Contains("if(readOnly) add.IsEnabled=delete.IsEnabled=false;",company);
        Assert.Contains("var leftButtons=WorkspaceWindowUi.Buttons(add,delete)",company);
        Assert.Contains("_ownedCompanies is null && !_closed", company);
        Assert.Contains("await LoadOwnedCompaniesAsync(owned", company);
        Assert.Contains("!result.Cursor.IsCompletedContinuationOf(RequireOwnedCompaniesFloor(owned,floor))", company);
        var delete=company[company.IndexOf("private async Task DeleteAsync()",StringComparison.Ordinal)..];
        Assert.Contains("if(_ownedCompanies is not null) { await SaveOwnedContactsAsync(false,delete:true); return; }",delete);
        Assert.Contains("if(_ownedCompanies is not null) { await SaveOwnedContactsAsync(false); return; }",company);
        var contacts=File.ReadAllText(Path.Combine(app,"CompanyWindow.ScopedContacts.cs"));
        Assert.Contains("NativeContacts: { } native",contacts);
        Assert.Contains("phone.IsReadOnly=email.IsReadOnly=!(editable||creating||metadata)",contacts);
        Assert.Contains("!_contactCapability?null:SelectedCompanyBasis()",contacts);
        Assert.Contains("!_deleteCapability || _dirty",contacts);
        Assert.Contains("CompanyEntry { Uses:0,AgreementUses:0 }",contacts);
        Assert.Contains("_deleteCompanyButton.IsEnabled=SelectedDeletionBasis() is not null",contacts);
        Assert.Contains("!ConfirmCompanyDeletion(item)",contacts);
        Assert.Contains("!ReferenceEquals(current.Item,basis.Item)",contacts);
        Assert.Contains("_createCapability && _pendingContact is null",contacts);
        Assert.Contains("_ownedCompanies is { } owned && OwnedCompanyOwnerCurrent(owned)",contacts);
        Assert.Contains("_newCompanyButton.IsEnabled=CanStartCompanyCreation()&&!_dirty",contacts);
        Assert.Contains("if(_ownedCompanies is not null && !CanStartCompanyCreation()) return;",company);
        Assert.Contains("_editingId==0 && _list.SelectedItem is null",contacts);
        Assert.Contains("if(_ownedCompanies is not null && !CanEditCompanyLogo()) return;",company);
        Assert.Contains("foreach(var field in _fields.Values) field.IsReadOnly=!(creating||metadata)",contacts);
        Assert.Contains("SqlCompanyContactCommand.FromEditor",contacts);
        Assert.Contains("!_metadataCapability",contacts);
        Assert.Contains("NativeContacts: { Form: not null }",contacts);
        Assert.Contains("metadata.Desired.OwnerDigest==metadataBasis.Item.OwnerDigest",contacts);
        Assert.Contains("CanEditNewCompany() || SelectedMetadataBasis() is not null",contacts);
        Assert.DoesNotContain("SaveCompany(",contacts);
        Assert.DoesNotContain("CheckRevision",contacts);
        Assert.Contains("ReconcileOwnedSchema32",contacts);
        Assert.Contains("verifyReceipt:true",contacts);
        Assert.Contains("ReferenceEquals(entry.NativeContacts,basis.Item)",contacts);
    }
    [Fact]
    public void Company_reader_uses_one_owned_snapshot_and_keeps_legacy_revision_separate()
    {
        var app = AppResourceSource.AppDirectory();
        var core = Path.GetFullPath(Path.Combine(app, "..", "GmcSmeta.Core", "Db", "SqlServerWorkspaceNavigation.cs"));
        var source = File.ReadAllText(core);
        var start = source.IndexOf("ReadOwnedCompaniesAsync(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var next = source.IndexOf("public static IReadOnlyList<CompanyEntry> ReadCompanies", start, StringComparison.Ordinal);
        var owned = source[start..next];
        Assert.Contains("RunOwnedSchema32Async(connectionString, nonce", owned);
        Assert.Contains("CaptureSchema32ReadCursorAndKinds(conn, tx, ct, floor)", owned);
        Assert.DoesNotContain("CaptureSchema32ReadCursor(conn, tx, ct, floor)", owned);
        Assert.DoesNotContain("ReadEnabledSchema32Kinds(conn,tx,ct)", owned);
        Assert.Contains("ReadCompanies(conn, ct, tx,captureContacts:native)", owned);
        Assert.Contains("SqlCompanyContactCommand.ReviewedShape(conn,tx)",owned);
        Assert.Contains("kinds.Contains(SqlCompanyCreateCommand.FixtureKind)",owned);
        Assert.Contains("create && native && SqlCompanyCreateCommand.ReviewedShape(conn,tx,contactShapeProven:true,",owned);
        Assert.Contains("inboundIndexesProven:indexed,formColumnsProven:metadataReady",owned);
        Assert.Contains("kinds.Contains(SqlCompanyDeleteCommand.FixtureKind)",owned);
        Assert.Contains("var indexed=(delete||metadata) && native",owned);
        Assert.Contains("SqlCompanyReferenceRanges.Indexed(SqlCompanyReferenceRanges.ReadProof(conn,tx,requireIndexes:true))",owned);
        Assert.Contains("var deleteReady=delete && indexed;",owned);
        Assert.Contains("kinds.Contains(SqlCompanyMetadataCommand.FixtureKind)",owned);
        Assert.Contains("var metadataReady=metadata && indexed",owned);
        Assert.DoesNotContain("Revision", owned);
        Assert.DoesNotContain("ExecuteNonQuery", owned);
        var reader = source[next..source.IndexOf("internal static CompanyEntry ReadCompany", next, StringComparison.Ordinal)];
        Assert.Contains("SqlServerAgreements.Enabled(conn, transaction, token)", reader);
        Assert.Contains("FROM dbo.companies c ORDER BY c.[order],c.id\", conn, transaction", reader);
    }
}
