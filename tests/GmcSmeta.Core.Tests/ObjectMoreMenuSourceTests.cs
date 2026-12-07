namespace GmcSmeta.Core.Tests;

public sealed class ObjectMoreMenuSourceTests
{
    [Fact]
    public void ObjectTreeMenuHasOneNewDocumentCommandAndClearFolderTerms()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var code = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        var start = code.IndexOf("private void NavigationTree_ContextMenuOpening(", StringComparison.Ordinal);
        var end = code.IndexOf("private TreeViewItem? NavigationNodeUnderMouse", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var menu = code[start..end];
        Assert.Contains("if (target?.Tag is not (ObjectRow or DocRow))", menu);
        Assert.Contains("Новая папка объекта…", menu);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(menu, "Новое КП…").Count);
        Assert.Contains("obj => NewContractFlow(obj.Id)", menu);
        Assert.Contains("Свойства объекта…", menu);
        Assert.DoesNotContain("Свойства карточки…", menu);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(code, "Архивировать папку…").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(code, "Удалить папку со всеми документами…").Count);
        Assert.Contains("Это не архивирование отдельной сметы.", code);
        var deletion = File.ReadAllText(Path.Combine(app, "MainWindow.Deletion.cs"));
        Assert.Contains("Удалить папку", deletion);
        var confirm = File.ReadAllText(Path.Combine(app, "ConfirmDeleteDialog.xaml.cs"));
        Assert.Contains("Удалить папку со всеми документами?", confirm);
    }

    [Fact]
    public void ObjectMenuChecksContextAndShowsYearOnlyForArchive()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MainWindow.xaml.cs"));
        var start = code.IndexOf("private void ObjectMore_Click(", StringComparison.Ordinal);
        var end = code.IndexOf("private void FinishSqlServerObject(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var menu = code[start..end];
        Assert.Contains("_selectedObject?.Id != obj.Id", menu);
        Assert.Contains("connection != _sqlConnectionString || mode != CurrentMode", menu);
        Assert.Contains("fresh.Archived != obj.Archived || fresh.ArchivedOn != obj.ArchivedOn", menu);
        Assert.Contains("if (obj.Archived)", menu);
        Assert.Contains("year.Click += (_, _) => Run(ChangeSqlServerObjectArchiveYear);", menu);
        Assert.Contains("delete.Click += (_, _) => Run(DeleteSqlServerObjectFlow);", menu);
        Assert.Contains("action(fresh);", menu);
    }
}
