using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedEstimateTabDraftSourceTests
{
    private static string Read(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App", name));
    }

    [Fact]
    public void OnlyEstimateAndSummaryInterceptInputBeforeFocusCanLeaveTheCell()
    {
        var buttons = XDocument.Parse(Read("EstimateView.xaml")).Descendants()
            .Where(e => e.Name.LocalName == "RadioButton").ToArray();
        foreach (var hook in new[] { "PreviewMouseLeftButtonDown", "PreviewGotKeyboardFocus" })
            Assert.Equal(new[] { "estimate", "summary" }, buttons.Where(e =>
                (string?)e.Attribute(hook) == "KpEditorTab_PreviewInput").Select(e => (string?)e.Attribute("Tag")));
    }

    [Fact]
    public void CheckedRestoresTheSourceWithoutApplyingAnotherModeOrReplayingTheClick()
    {
        var source = Read("EstimateView.xaml.cs");
        var handlers = source.Split("private bool _restoringKpEditorTab;")[1].Split("private void ContractCostMode_Checked")[0];
        Assert.Contains("_scopedReadNonce is null", handlers);
        Assert.Contains("_doc.IsStage || _doc.StageRest", handlers);
        Assert.Contains("\"estimate\" when target == SummaryModeTab", handlers);
        Assert.Contains("\"summary\" when target == EstimateModeTab", handlers);
        Assert.Contains("GridEditInteraction.EditingCellContent(grid) is not null", handlers);
        Assert.Contains("HasScopedCloseBarrier", handlers);
        Assert.Contains("_summarySupplierReadPending", handlers);
        Assert.Contains("e.Handled = true", handlers);
        var check = handlers.Split("private void ViewMode_Checked")[1];
        Assert.Contains("_restoringKpEditorTab ||", check);
        var block = check.Split("if (PinnedKpEditorTab(tab) is { } source)")[1];
        var beforeSwitch = block.Split("ApplyEstimateMode(")[0];
        Assert.Contains("_restoringKpEditorTab = true;", beforeSwitch);
        Assert.Contains("source.IsChecked = true;", beforeSwitch);
        Assert.Contains("finally { _restoringKpEditorTab = false; }", beforeSwitch);
        Assert.Contains("return;", beforeSwitch);
        Assert.DoesNotContain("CommitEdit", handlers);
        Assert.DoesNotContain("BeginInvoke", handlers);
    }
}
