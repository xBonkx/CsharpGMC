namespace GmcSmeta.Core.Tests;

public sealed class ScopedCompanyReadSourceTests
{
    [Fact]
    public void Company_menu_exposes_the_owned_snapshot_without_enabling_editing()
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
        var company = windows[windows.IndexOf("public sealed class CompanyWindow", StringComparison.Ordinal)..
            windows.IndexOf("public sealed class TagsWindow", StringComparison.Ordinal)];
        Assert.Contains("IsReadOnly = readOnly", company);
        Assert.Contains("!readOnly", company);
        Assert.Contains("_ownedCompanies is null && !_closed", company);
        Assert.Contains("await LoadOwnedCompaniesAsync(owned", company);
        Assert.Contains("!result.Cursor.IsCompletedContinuationOf(RequireOwnedCompaniesFloor(owned, floor))", company);
        Assert.Contains("if (_ownedCompanies is not null) return;", company);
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
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, floor)", owned);
        Assert.Contains("ReadCompanies(conn, ct, tx)", owned);
        Assert.DoesNotContain("Revision", owned);
        Assert.DoesNotContain("ExecuteNonQuery", owned);
        var reader = source[next..source.IndexOf("internal static CompanyEntry ReadCompany", next, StringComparison.Ordinal)];
        Assert.Contains("SqlServerAgreements.Enabled(conn, transaction, token)", reader);
        Assert.Contains("FROM dbo.companies c ORDER BY c.[order],c.id\", conn, transaction", reader);
    }
}
