using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpTrashReceiptUiSourceTests
{
    [Fact]
    public void OwnEmptyDocumentReceiptIsVisibleBeforeConfirmingRestore()
    {
        var markup = XDocument.Parse(Source("TrashWindow.xaml"));
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var number = Assert.Single(markup.Descendants(wpf + "DataGridTextColumn")
            .Where(column => (string?)column.Attribute("Header") == "№ записи"));
        Assert.Equal("{Binding EmptyDocumentEntryNumber}", (string?)number.Attribute("Binding"));
        Assert.Equal("True", (string?)number.Attribute("IsReadOnly"));
        Assert.Equal("Collapsed", (string?)number.Attribute("Visibility"));

        var window = Source("TrashWindow.xaml.cs");
        Assert.Contains("EmptyDocumentEntryNumberColumn.Visibility = Visibility.Visible;", window);
        Assert.Contains("Entry is { Kind: \"contract\", StageOf: null, Rows: 0 }", window);
        Assert.Contains("Entry.Id.ToString(CultureInfo.InvariantCulture)", window);
        Assert.Contains("!forget && standalone is not null && row.EmptyDocumentEntryNumber.Length > 0", window);
        Assert.Contains("Запись №{row.EmptyDocumentEntryNumber}", window);

        var move = Source("MainWindow.EmptyKpTrash.cs");
        Assert.Contains("Запись №{loaded.Entry}", move);
        Assert.Contains("этот номер в столбце «№ записи»", move);
    }

    private static string Source(string name)
    {
        var path = Path.Combine("src", "GmcSmeta.App", name);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }
}
