using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class PrimaryMenuIconParitySourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("Insert", "RowPlus")]
    [InlineData("Shift+Insert", "Stage")]
    [InlineData("Ctrl+Shift+Insert", "Layers")]
    [InlineData("Ctrl+Alt+Insert", "Indent")]
    public void EstimateContextUsesPythonAddGlyphs(string shortcut, string glyph)
    {
        var source = Source("EstimateView.TemporaryView.cs");
        var line = Assert.Single(source.Split('\n').Where(line =>
            line.Contains("\"" + shortcut + "\",", StringComparison.Ordinal) &&
            line.Contains("glyph:", StringComparison.Ordinal)));
        Assert.Contains("glyph: \"" + glyph + "\"", line);
        var resources = XDocument.Parse(Source("Theme/ToolbarIcons.xaml"));
        Assert.Contains(resources.Descendants(), element => element.Attributes().Any(attribute =>
            attribute.Name.LocalName == "Key" && attribute.Value == "Glyph" + glyph));
    }

    [Fact]
    public void StageMoneyUsesListAndClearKeepsPythonNeutralX()
    {
        var stages = Source("StagesDialog.xaml.cs");
        Assert.Contains("Add(\"СМР, транспорт и сумма по договору…\", \"List\",", stages);
        Assert.Contains("Add(\"Сумма по договору (для сверки)…\", \"List\",", stages);
        Assert.Contains("ClearStage(stageId), editableStage);", stages);
        var inline = Source("EstimateView.InlineStages.cs");
        Assert.Contains("Add($\"Очистить «{name}»\", \"X\", \"clear\");", inline);
        Assert.Contains("Add($\"Удалить «{name}»…\", \"Trash\", \"delete\", danger: true);", inline);
    }

    [Fact]
    public void KsExtraCommandsRemainIconFreeWithoutChangingEnabledState()
    {
        Assert.Contains("var edit = new MenuItem { Header = \"Изменить позицию вне сметы…\" };",
            Source("ActsEditorView.xaml.cs"));
        var extra = Source("ActsEditorView.ExtraMenu.cs");
        Assert.Contains("new MenuItem { Header = label, IsEnabled = enabled }", extra);
        Assert.Contains("Add(\"Выше\", -1, index > 0);", extra);
        Assert.Contains("Add(\"Ниже\", 1, index < peers.Length - 1);", extra);
        Assert.Contains("Add(\"Переместить после позиции…\", 0);", extra);
    }
}
