namespace GmcSmeta.Core.Tests;

public sealed class IssuedOrdersHistorySourceTests
{
    [Fact]
    public void ContractOrderButtonsOpenOnlyTheExactObjectHistoryInS01()
    {
        var card = AppResourceSource.ReadSource("MainWindow.Passports.cs");
        var handler = card[card.IndexOf("private void ObjectOrders_Click", StringComparison.Ordinal)..];
        Assert.Contains("_displayedObjectId == selected.Id", handler);
        Assert.Contains("OpenScopedOrders(selected", handler);
        Assert.DoesNotContain("showOrders: true", handler);
        Assert.True(handler.IndexOf("return;", StringComparison.Ordinal) < handler.IndexOf("new OrdersWindow", StringComparison.Ordinal));
        var scoped = AppResourceSource.ReadSource("MainWindow.ScopedOrders.cs");
        Assert.Contains("new OrdersWindow(connection, obj.Id, null, nonce, displayed", scoped);
        Assert.DoesNotContain("SqlServerPeopleAccess(", scoped);
        Assert.DoesNotContain("RegisterExport", scoped);
        var tree = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        Assert.Contains("AddObjectCommand(\"Выданные приказы…\", obj => OpenAccessListHistory(obj, HistoryTargetCurrent, showOrders: true)", tree);
        Assert.Contains("AddObjectCommand(\"Приказы об ответственных…\", obj => OpenScopedOrders(obj, HistoryTargetCurrent)", tree);
        var history = AppResourceSource.ReadSource("MainWindow.AccessListHistory.cs");
        Assert.Contains("visit == _estimateOpenGeneration && ReferenceEquals(page, PageHost.Content)", history);
        Assert.Contains("nonce == ScopedShellNonce", history);
        Assert.Contains("cursor.IsCompletedContinuationOf(ScopedShellCursor)", history);
        Assert.Contains("IssuedOrdersAsync(connection,nonce,displayed,obj.Id,cancellation.Token)", history);
        Assert.Contains("if (showOrders || picker.SelectedItem is not SqlServerPeopleAccess.Issue issue) return;", history);
        Assert.DoesNotContain("new OrdersWindow", history);
    }

    [Fact]
    public void OrdersUseTheSameReadOnlyHeaderProjectionWithASeparateFixedKind()
    {
        var app = AppResourceSource.AppDirectory();
        var source = File.ReadAllText(Path.Combine(app, "..", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.ScopedHistory.cs"));
        var start = source.IndexOf("IssuedOrdersAsync(", StringComparison.Ordinal);
        var end = source.IndexOf("IssuedListRowsAsync(", start, StringComparison.Ordinal);
        var reader = source[start..end];
        Assert.Contains("IssuedHeadersAsync(connection, nonce, floor, owner, \"order\", token);", reader);
        Assert.Contains("a.object_id=@owner AND o.archived=0", source);
        Assert.Contains("AND a.kind=@kind", reader);
        Assert.Contains("SqlInteger.ReadInt64(r,1) != owner || r.GetString(4) != kind", reader);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, floor)", reader);
        Assert.Contains("SELECT TOP (201) a.id,a.object_id,a.created_at,a.[user],a.kind", reader);
        Assert.DoesNotContain("a.[file]", reader);
        Assert.DoesNotContain("a.[data]", reader);
        Assert.DoesNotContain("Revision(", reader);
    }
}
