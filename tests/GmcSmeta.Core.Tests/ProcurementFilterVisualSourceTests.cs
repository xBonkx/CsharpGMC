using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementFilterVisualSourceTests
{
    [Fact]
    public void SearchClearAndSystemPickerPreserveExistingFilters()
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
        var search = Named("ProcurementSearchBox");
        Assert.Equal("ProcurementFilter_Changed", (string?)search.Attribute("TextChanged"));
        var clear = Assert.Single(view.Descendants(p + "Button")
            .Where(e => (string?)e.Attribute("Click") == "ClearProcurementSearch_Click"));
        Assert.Equal("{StaticResource IconOnlyX}", (string?)clear.Attribute("ContentTemplate"));
        var trigger = Assert.Single(clear.Descendants(p + "DataTrigger"));
        Assert.Contains("ElementName=ProcurementSearchBox", (string?)trigger.Attribute("Binding") ?? "");
        Assert.Equal("", (string?)trigger.Attribute("Value"));
        var picker = Named("ProcurementSystemToggle");
        Assert.Equal("150", (string?)picker.Attribute("MinWidth"));
        Assert.Equal("{StaticResource ProcurementSystemPicker}", (string?)picker.Attribute("Style"));
        var style = Assert.Single(view.Descendants(p + "Style")
            .Where(e => (string?)e.Attribute(x + "Key") == "ProcurementSystemPicker"));
        Assert.Contains(style.Descendants(p + "Trigger"), e => (string?)e.Attribute("Property") == "Tag"
            && (string?)e.Attribute("Value") == "filtered");
        Assert.Contains(style.Descendants(p + "Path"), e => (string?)e.Attribute("Data") == "{StaticResource GlyphChevronDown}");
        var nav = File.ReadAllText(Path.Combine(app, "ProcurementPane.Navigation.cs"));
        Assert.Contains("GridSearchDebounce.ClearAndFocus(ProcurementSearchBox);", nav);
        var code = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        Assert.Contains("ProcurementSystemToggle.Tag = selected.Count > 0 ? \"filtered\" : null;", code);
    }

    [Fact]
    public void CategoryClickSurvivesEditAndIsScopedToItsPane()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var doc = XDocument.Load(Path.Combine(app, "ProcurementPane.xaml"));
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var radios = doc.Descendants(p + "RadioButton")
            .Where(e => (string?)e.Attribute("Click") == "ProcurementCategory_Click").ToArray();
        Assert.Equal(8, radios.Length);
        Assert.All(radios, e =>
        {
            Assert.Null(e.Attribute("GroupName"));
            Assert.Null(e.Attribute("Checked"));
            Assert.Same(radios[0].Parent, e.Parent);
        });
        var code = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        Assert.Contains("_categoryRefreshPending = true;", code);
        Assert.Contains("QueueCategoryRefresh(finishEdit: true);", code);
        Assert.Contains("if (_categoryRefreshPending) QueueCategoryRefresh(finishEdit: false);", code);
        Assert.Contains("_owner.QueueCategoryRefresh(finishEdit: false);", code);
        Assert.Contains("if (_batchBusy || GridEditInteraction.EditingCellContent(BuyGrid) is not null) return;", code);
        var filtering = File.ReadAllText(Path.Combine(app, "ProcurementPane.Filtering.cs"));
        Assert.Contains("_categoryRefreshPending = false;", filtering);
    }

    [Fact]
    public void InteractiveFiltersUseDetachedWorkerAndRejectStalePlans()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.Filtering.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var filtering = File.ReadAllText(Path.Combine(app, "ProcurementPane.Filtering.cs"));
        var pane = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        var loading = File.ReadAllText(Path.Combine(app, "ProcurementPane.Loading.cs"));
        var nav = File.ReadAllText(Path.Combine(app, "ProcurementPane.Navigation.cs"));
        Assert.Contains("liveRows.Select(row => row.CopyForFilter()).ToArray()", filtering);
        Assert.Contains("await Task.Run(() => BuildBuyFilterPlan(snapshot, filter, systems, token), token)", filtering);
        Assert.Contains("token.ThrowIfCancellationRequested();", filtering);
        Assert.Contains("if (_categoryRefreshPending) RequestBuyFilter();", loading);
        Assert.Contains("!request.IsCurrent || attachment != _attachmentGeneration", filtering);
        Assert.Contains("using var request = _buyFilterRequest.Begin();", filtering);
        Assert.Contains("_buyFilterPending => _buyFilterRequest.IsPending", filtering);
        Assert.Contains("_buyFilterRequest.Cancel();", filtering);
        Assert.Contains("_buySearchDebounce?.Stop();", filtering);
        Assert.Contains("_buySearchDebounce.Schedule(ProcurementSearchBox.Text);", filtering);
        Assert.Contains("if (ReferenceEquals(sender, ProcurementSearchBox)) QueueBuySearch();", pane);
        Assert.DoesNotContain("Task.Delay(170)", pane);
        Assert.Contains("if (request.IsCurrent && attachment == _attachmentGeneration", filtering);
        Assert.Contains("reload != _reloadGeneration || revision != _revision", filtering);
        Assert.Contains("!ReferenceEquals(liveRows, _allRows) || filter != CurrentBuyFilter()", filtering);
        Assert.Contains("!_batchBusy && !_buyFilterPending", pane);
        Assert.Contains("CancelBuyFilter();", loading);
        Assert.Contains("ApplyProcurementFilters();", loading);
        Assert.Contains("RequestBuyFilter();", nav);
        Assert.Contains("_publishedBuyFilter = filter;", filtering);
        var authoritative = filtering[filtering.IndexOf("private void ApplyProcurementFilters()", StringComparison.Ordinal)..
            filtering.IndexOf("private async void RequestBuyFilter()", StringComparison.Ordinal)];
        var guard = authoritative.IndexOf("GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)", StringComparison.Ordinal);
        var reject = authoritative.IndexOf("throw new InvalidOperationException", StringComparison.Ordinal);
        var publish = authoritative.IndexOf("PublishBuyFilterPlan(", StringComparison.Ordinal);
        Assert.True(guard >= 0 && reject > guard && publish > reject);
        var worker = filtering[filtering.IndexOf("private async void RequestBuyFilter()", StringComparison.Ordinal)..];
        var workerGate = worker.IndexOf("GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return;", StringComparison.Ordinal);
        var draftGate = worker.IndexOf("!plan.Any(entry => entry.PositionId == draftRow.PositionId)", workerGate, StringComparison.Ordinal);
        var workerPublish = worker.IndexOf("PublishBuyFilterPlan(plan, filter);", workerGate, StringComparison.Ordinal);
        Assert.True(workerGate >= 0 && draftGate > workerGate && workerPublish > draftGate);
        Assert.Contains("return;", worker[draftGate..workerPublish]);
    }

    [Fact]
    public void EquivalentScopeChoicesDoNotRebindFilterControls()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml.cs"));
        Assert.Contains("!existing.SequenceEqual(choices)", code);
        Assert.Contains("existing.Select(choice => (choice.Id, choice.Label, choice.IsSelected)).SequenceEqual(", code);
        Assert.Contains("visible.Select(choice => (choice.Id, choice.Label, _selectedSystemIds.Contains(choice.Id)))", code);
    }
}
