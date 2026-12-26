namespace GmcSmeta.Core.Tests;

public sealed class PrimaryWorkspacePolishSourceTests
{
    [Theory]
    [InlineData("AgreementCardView.xaml", "Content=\"К карточке договора\"")]
    [InlineData("AllContractActsWindow.xaml", "Padding=\"4\"")]
    [InlineData("ActsEditorView.xaml", "x:Name=\"ActCaption\" TextWrapping=\"NoWrap\" TextTrimming=\"CharacterEllipsis\"")]
    [InlineData("ContractActsWorkspace.xaml", "Text=\"Всего с учётом вне сметы\" TextWrapping=\"Wrap\"")]
    [InlineData("ContractDialog.xaml", "ContentTemplate=\"{StaticResource IconLabelExcel}\" Click=\"ImportExcel_Click\"")]
    [InlineData("EstimateSummaryPanel.xaml", "Content=\"Excel\" ContentTemplate=\"{StaticResource IconLabelDownload}\" Click=\"SummaryExcelMenu_Click\"")]
    [InlineData("EstimateMaterialsPanel.xaml", "Data=\"{StaticResource GlyphAlert}\" Stroke=\"#B5761E\"")]
    [InlineData("PeopleWindow.xaml", "Content=\"Удалить…\" ContentTemplate=\"{StaticResource IconLabelTrash}\" Click=\"PersonDelete_Click\"")]
    [InlineData("ShipmentsPane.xaml", "MaxWidth=\"320\" TextWrapping=\"Wrap\" VerticalAlignment=\"Center\"")]
    [InlineData("EstimateView.xaml", "CanUserAddRows=\"False\" CanUserDeleteRows=\"False\" CanUserResizeRows=\"False\"")]
    [InlineData("Theme/BaseControlStyles.xaml", "<Setter Property=\"MinRowHeight\" Value=\"{StaticResource LayoutDocumentRowMinHeight}\"/>")]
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
