using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedObjectLetterHeadersTests
{
    private static string Source(string project, string path)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "src", project))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    [Fact]
    public void ObjectButtonUsesAdmittedSnapshotAndNeverOpensLegacyArchiveInScopedMode()
    {
        var owner = Source("GmcSmeta.App", "MainWindow.Passports.cs");
        var handler = owner[owner.IndexOf("private void ObjectLetters_Click", StringComparison.Ordinal)..];
        Assert.Contains("OpenScopedObjectLetterHeaders", handler[..handler.IndexOf("private void ObjectAccess_Click", StringComparison.Ordinal)]);
        var read = Source("GmcSmeta.Core", "Db/SqlServerLetters.ObjectHeaders.cs");
        Assert.Contains("CaptureSchema32ReadCursor", read);
        Assert.DoesNotContain("EnsureSchema", read);
        Assert.DoesNotContain("new LettersArchive", read);
        var ui = Source("GmcSmeta.App", "MainWindow.ObjectLetterHeaders.cs");
        Assert.Contains("IsCompletedContinuationOf(ScopedShellCursor)", ui);
        Assert.Contains("cancellation.Cancel()", ui);
        Assert.DoesNotContain("LetterEditorWindow", ui);
    }

    [Fact]
    public void MainMenuDoesNotRouteScopedSessionsToTheLegacyUnfilteredArchive()
    {
        var menu = Source("GmcSmeta.App", "MainWindow.Navigation.cs");
        Assert.Contains("LettersMenuItem.IsEnabled = SqlWritesEnabled || ScopedShellCursor is not null", menu);
        Assert.DoesNotContain("PtoMenuItem, LettersMenuItem, MetalWarehouseMenuItem", menu);
        var handler = Source("GmcSmeta.App", "MainWindow.Letters.cs");
        var scoped = handler[handler.IndexOf("if (ScopedShellNonce is not null)", StringComparison.Ordinal)..];
        Assert.Contains("OpenScopedMenuLetterHeaders();\n                return;", scoped[..scoped.IndexOf("!SqlWritesEnabled", StringComparison.Ordinal)]);
        Assert.Contains("CommandObject()", handler);
        Assert.Contains("DocumentFileRouteCurrent(route)", handler);
        Assert.Contains("navigationData == _navigationDataGeneration", handler);
        Assert.Contains("ShowScopedObjectLetterHeaders(obj, route.Connection, nonce, displayed, Current)", handler);
        Assert.Contains("Выберите открытый объект или его документ", handler);
    }

    [Fact]
    public void ListConsumesOnlyTheFiveDisplayedColumns()
    {
        var table = new DataTable();
        foreach (var (name,type) in new[] { ("Number",typeof(string)),("Date",typeof(DateTime)),("Subject",typeof(string)),
                    ("Recipient",typeof(string)),("Status",typeof(string)) })
            table.Columns.Add(name,type);
        table.Rows.Add("A-01",new DateTime(2026,1,7),"Тема","Адресат","Черновик");
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        Assert.Equal(new SqlServerLetters.ObjectLetterHeader("A-01","07.01.2026","Тема","Адресат","Черновик"),
            SqlServerLetters.ReadHeader(reader));
        var sql = SqlServerLetters.ObjectHeaderSql;
        Assert.Equal("SELECT TOP (201) l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status", sql.Split('\n')[0].TrimEnd());
        Assert.Contains("owner.objects<=1 AND owner.contracts<=1", sql);
        Assert.Contains("ISNULL(owner.objectType,0)=0", sql);
        Assert.Contains("ISNULL(owner.contractType,0)=0 OR EXISTS", sql);
        Assert.Contains("CASE WHEN ISJSON(l.payload_json)=1", sql);
        Assert.Contains("c.id=owner.contractId AND c.object_id=@object", sql);
        Assert.DoesNotContain("object_name", sql);
    }

    [Fact]
    public void InvalidOwnerNeverAttemptsAConnection() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = SqlServerLetters.ObjectHeadersAsync("", "", null!, 0, default); });
}
