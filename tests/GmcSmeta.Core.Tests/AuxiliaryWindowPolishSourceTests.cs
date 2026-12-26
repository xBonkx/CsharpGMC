namespace GmcSmeta.Core.Tests;

public sealed class AuxiliaryWindowPolishSourceTests
{
    [Fact]
    public void EmbeddedKsProgressTileCaptionWraps()
    {
        var path=Path.Combine(AppResourceSource.AppDirectory(),"ContractActsWorkspace.xaml");
        System.Xml.Linq.XNamespace p="http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        System.Xml.Linq.XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var caption=Assert.Single(System.Xml.Linq.XDocument.Load(path).Descendants(p+"TextBlock")
            .Where(e=>(string?)e.Attribute(x+"Name")=="SumTotalCaption"));
        Assert.Equal("{StaticResource PythonTileLabel}",(string?)caption.Attribute("Style"));
        Assert.Equal("Wrap",(string?)caption.Attribute("TextWrapping"));
    }

    [Theory]
    [InlineData("KsGroupReportWindow.xaml", "Binding=\"{Binding SourceName}\" Width=\"*\" MinWidth=\"140\"")]
    [InlineData("KsRequisitesWindow.xaml", "Text=\"Подписывает со стороны заказчика\" TextWrapping=\"Wrap\"")]
    [InlineData("HistoryWindow.xaml", "Binding=\"{Binding Details}\" Width=\"*\" MinWidth=\"180\"")]
    [InlineData("TrashWindow.xaml", "Header=\"Строк\" Binding=\"{Binding RowsText}\" Width=\"60\" ElementStyle=\"{StaticResource CompactCostCenter}\"")]
    [InlineData("LettersWindow.xaml", "Header=\"Тема\" Width=\"2*\" MinWidth=\"150\"")]
    [InlineData("LetterEditorWindow.xaml", "Content=\"Сохранить\" ContentTemplate=\"{StaticResource IconLabelCheck}\"")]
    [InlineData("PassportsWindow.xaml", "Content=\"PDF выбранных\" Padding=\"14,8\" Margin=\"0,0,8,0\" ContentTemplate=\"{StaticResource IconLabelDownload}\"")]
    [InlineData("OrdersWindow.xaml", "x:Name=\"NumberBox\" MinHeight=\"{StaticResource LayoutFieldMinHeight}\"")]
    [InlineData("PtoWindow.xaml", "Content=\"Создать комплект\" ContentTemplate=\"{StaticResource IconLabelPlus}\"")]
    [InlineData("PtoEditorWindow.xaml", "Content=\"Выше\" ContentTemplate=\"{StaticResource IconLabelArrowUp}\"")]
    [InlineData("MetalWarehouseWindow.xaml", "Content=\"Отчёт Excel…\" ContentTemplate=\"{StaticResource IconLabelDownload}\"")]
    public void VisualChangesArePresentAndXamlIsWellFormed(string file, string expected)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root!.FullName, "src", "GmcSmeta.App", file);
        _ = System.Xml.Linq.XDocument.Load(path);
        Assert.Contains(expected, File.ReadAllText(path));
    }
}
