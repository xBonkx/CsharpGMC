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
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path)).Replace("\r\n","\n");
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
        Assert.Contains("LetterEditorWindow.ViewSnapshot", ui);
        Assert.DoesNotContain("new LettersArchive", ui);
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
        Assert.DoesNotContain("CommandObject()", handler);
        Assert.Contains("DocumentFileRouteCurrent(route)", handler);
        Assert.Contains("navigationData == _navigationDataGeneration", handler);
        Assert.Contains("_objects.Where(o => !o.Archived).Select(o => o.Id).ToArray()", handler);
        Assert.Contains("AccessibleObjectHeadersAsync(route.Connection, nonce, displayed, objectIds, token)", handler);
        Assert.Contains("""ShowScopedLetterHeaders("Письма · все доступные объекты", showObject: true""", handler);
        var ui = Source("GmcSmeta.App", "MainWindow.ObjectLetterHeaders.cs");
        Assert.Contains("""showObject) grid.Columns.Add(WorkspaceWindowUi.Column("Объект", "ObjectName", """, ui);
        Assert.Contains("ObjectHeadersAsync(connection, nonce, displayed, obj.Id, token)", ui);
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
    public void DocumentReadsOnlyItsOwnHeadersBeforeTopAndNeverEditsLetters()
    {
        var sql = SqlServerLetters.ObjectHeaderSql;
        Assert.Contains("(@document IS NULL OR owner.contractId=@document)", sql);
        Assert.Contains("c.id=owner.contractId AND c.object_id=@object", sql);
        Assert.Contains("c.kind IN (N'main',N'dop') AND c.stage_of IS NULL AND c.stage_rest=0", sql);
        Assert.Throws<ArgumentOutOfRangeException>(() => {
            _ = SqlServerLetters.ObjectHeadersAsync("", "", null!, 1, default, 0);
        });
    }

    [Fact]
    public void GlobalScopeProjectsOnlyHeadersForAdmittedActiveOwnersAndKeepsFullList()
    {
        var sql = SqlServerLetters.AccessibleObjectHeaderSql;
        Assert.Equal("SELECT l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status,o.name", sql.Split('\n')[0].TrimEnd('\r'));
        Assert.Contains("COALESCE(owner.objectId,c.object_id) AND o.archived=0", sql);
        Assert.Contains("owner.objects<=1 AND owner.contracts<=1", sql);
        Assert.Contains("owner.objectId=o.id OR ISNULL(owner.objectType,0)=0", sql);
        Assert.Contains("owner.objectId=o.id OR owner.contractId IS NOT NULL", sql);
        Assert.Contains("ISNULL(owner.contractType,0)=0 OR c.object_id=o.id", sql);
        Assert.Contains("OPENJSON(@accessible)", sql);
        Assert.Contains("TRY_CONVERT(int,allowed.[value])=o.id", sql);
        Assert.Contains("ORDER BY l.updated_utc DESC,l.id DESC", sql);
        Assert.DoesNotContain("TOP", sql);
        Assert.DoesNotContain("object_name", sql);
        var read = Source("GmcSmeta.Core", "Db/SqlServerLetters.ObjectHeaders.cs");
        Assert.Contains("if (accessible is { Length: 0 }) return (rows, false, cursor)", read);
        Assert.Contains("var more = objectId.HasValue && rows.Count > 200", read);
        Assert.Contains("SqlDbType.NVarChar, -1).Value = System.Text.Json.JsonSerializer.Serialize(accessible)", read);
    }

    [Fact]
    public void InvalidGlobalScopeIsRefusedBeforeOpeningAConnection()
    {
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 2, 1, 123);
        Assert.Throws<SqlWriteDependencyException>(() => {
            _ = SqlServerLetters.AccessibleObjectHeadersAsync("", "", cursor, [32, 0], default);
        });
    }

    [Fact]
    public void InvalidOwnerNeverAttemptsAConnection() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = SqlServerLetters.ObjectHeadersAsync("", "", null!, 0, default); });
}
