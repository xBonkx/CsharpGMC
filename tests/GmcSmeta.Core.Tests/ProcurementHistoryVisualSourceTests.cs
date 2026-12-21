using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementHistoryVisualSourceTests
{
    [Fact]
    public void CompactHistoryKeepsExpanderEventsAndProtectedActions()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var view = XDocument.Load(Path.Combine(app, "ProcurementPane.xaml"));
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => Assert.Single(view.Descendants()
            .Where(e => (string?)e.Attribute(x + "Name") == name));
        var expander = Named("MovementHistoryExpander");
        Assert.Equal(p + "Expander", expander.Name);
        Assert.Equal("False", (string?)expander.Attribute("IsExpanded"));
        Assert.Equal("MovementHistory_Expanded", (string?)expander.Attribute("Expanded"));
        Assert.Equal("MovementHistory_Collapsed", (string?)expander.Attribute("Collapsed"));
        Assert.Equal("Collapsed", (string?)Named("HistoryContent").Attribute("Visibility"));
        Assert.Contains(view.Descendants(p + "ToggleButton"), e =>
            ((string?)e.Attribute("IsChecked") ?? "").Contains("IsExpanded"));
        Assert.Equal("MovementEdit_Click", (string?)Named("MovementEditButton").Attribute("Click"));
        Assert.Equal("MovementDelete_Click", (string?)Named("MovementDeleteButton").Attribute("Click"));
        Assert.Equal("False", (string?)Named("MovementDeleteButton").Attribute("IsEnabled"));
        Assert.Contains(Named("MovementDeleteButton").Descendants(p + "Path"), e =>
            (string?)e.Attribute("Data") == "{StaticResource GlyphTrash}");
        Assert.Equal("ProcurementSaveDetails_Click", (string?)Named("SaveDetailButton").Attribute("Click"));
        Assert.Equal("True", (string?)Named("MovementHistoryGrid").Attribute("IsReadOnly"));
        Assert.NotNull(Named("MovementDetailsText"));
        var source = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        Assert.Contains("Движение и замена: {row.BuyName}", source);
        Assert.Contains("SqlServerProcurement.MovementDeletionError", source);
        Assert.Contains("CancelMovementHistory();", source);
    }
    [Fact]
    public void EmbeddedScopedProcurementToolbarNeverFallsBackToEstimateHistory()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Undo.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string App(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        var host = App("EstimateView.Undo.cs");
        Assert.Contains("""_scopedReadNonce is not null && _isContract && _activeContractWorkspace == "procurement" """.TrimEnd(), host);
        Assert.Contains("Отменить своё действие в закупках", host);
        Assert.Contains("pane?.CanUseOwnHistoryToolbar(true) == true", host);
        Assert.Contains("pane?.CanUseOwnHistoryToolbar(false) == true", host);
        var click = host.IndexOf("private async Task UndoRedoAsync", StringComparison.Ordinal);
        var scopedEstimate = host.IndexOf("await ScopedUndoRedoAsync(undo);", click, StringComparison.Ordinal);
        Assert.Contains("if (OwnsProcurementHistoryToolbar)", host[click..scopedEstimate]);
        Assert.Contains("_contractProcurementPane?.UseOwnHistoryToolbar(undo);", host[click..scopedEstimate]);
        Assert.Contains("UpdateUndoButtons();\n            return;", host[click..scopedEstimate]);

        var buy = App("ProcurementPane.ScopedCells.cs");
        Assert.Contains("CanScopedBuyHistory(undo);", buy);
        Assert.Contains("ComponentDispatcher.IsThreadModal", buy);
        Assert.Contains("Window.GetWindow(this) is not { IsLoaded: true, IsActive: true }", buy);
        Assert.Contains("RunScopedBuyHistory(undo, ScopedBuyHistoryTop(undo));", buy);
        Assert.Contains("OwnHistoryToolbarChanged += UpdateUndoButtons;", App("EstimateView.xaml.cs"));
    }
}
