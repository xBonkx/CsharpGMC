namespace GmcSmeta.Core.Tests;

public sealed class CatalogPickerPageSelectionSourceTests
{
    private static string Slice(string source,string start,string end)
    {
        var from=source.IndexOf(start,StringComparison.Ordinal);
        Assert.True(from>=0,start);
        var to=source.IndexOf(end,from,StringComparison.Ordinal);
        Assert.True(to>from,end);
        return source[from..to];
    }

    [Fact]
    public void PageMarkAndClearShareAvailabilityAcrossLoadingAndAcceptedPublish()
    {
        var source=AppResourceSource.ReadSource("CatalogPickerWindow.cs");
        Assert.Contains("!_closed && _pageReady && _rows.Count > 0 && OwnerCurrent();",source);
        Assert.Contains("_selectPage.IsEnabled = _clearPage.IsEnabled = CanChangeCurrentPageSelection();",source);

        var controls=Slice(source,"_selectPage = WorkspaceWindowUi.Button(","_add = WorkspaceWindowUi.Button(");
        Assert.Contains("SelectCurrentPage(true)",controls);
        Assert.Contains("SelectCurrentPage(false)",controls);
        Assert.Contains("_clearPage = WorkspaceWindowUi.Button(",controls);
        Assert.True(controls.IndexOf("RefreshPageSelectionActions();",StringComparison.Ordinal)>
            controls.IndexOf("_clearPage = WorkspaceWindowUi.Button(",StringComparison.Ordinal));

        var invalidation=Slice(source,"private void InvalidatePage()","private bool CommitPageEdit()");
        Assert.True(invalidation.IndexOf("_pageReady = false;",StringComparison.Ordinal)>=0 &&
            invalidation.IndexOf("RefreshPageSelectionActions();",StringComparison.Ordinal)>
            invalidation.IndexOf("_pageReady = false;",StringComparison.Ordinal));
        var search=Slice(source,"_filter.TextChanged +=","Loaded += async");
        Assert.Contains("InvalidatePage();",search);
        Assert.True(search.IndexOf("InvalidatePage();",StringComparison.Ordinal)<
            search.IndexOf("_delay.Restart();",StringComparison.Ordinal));
        var reload=Slice(source,"private async Task ReloadAsync()","private void SelectedRowChanged");
        var current=reload.IndexOf("if (_closed || !request.IsCurrent) return;",StringComparison.Ordinal);
        var owner=reload.IndexOf("if (!OwnerCurrent()) return;",StringComparison.Ordinal);
        var ready=reload.IndexOf("_pageReady = true;",StringComparison.Ordinal);
        var refresh=reload.IndexOf("RefreshPageSelectionActions();",StringComparison.Ordinal);
        Assert.True(current>=0&&owner>current&&ready>owner&&refresh>ready);
        Assert.Contains("InvalidatePage();",reload);
        Assert.Contains("_rows = page;",reload);
        // Add is a separate action: already marked items can be on another page.
        Assert.Contains("_add.IsEnabled = true;",reload);
        Assert.DoesNotContain("_add.IsEnabled = CanChangeCurrentPageSelection()",source);
    }

    [Fact]
    public void PageActionCoalescesCounterButRetainsEffectiveSelectionNotifications()
    {
        var source=AppResourceSource.ReadSource("CatalogPickerWindow.cs");
        var selected=Slice(source,"public bool Selected","public string Qty");
        var noChange=selected.IndexOf("if (_selected == value) return;",StringComparison.Ordinal);
        var set=selected.IndexOf("_selected = value;",StringComparison.Ordinal);
        var notify=selected.IndexOf("Changed();",StringComparison.Ordinal);
        Assert.True(noChange>=0&&set>noChange&&notify>set);

        var changed=Slice(source,"private void SelectedRowChanged","private void RefreshSelectionCount()");
        Assert.Contains("if (row.Selected) _chosen[row.Id] = row;",changed);
        Assert.Contains("else _chosen.Remove(row.Id);",changed);
        Assert.Contains("if (_pageReady && !_bulkSelection) RefreshSelectionCount();",changed);

        var handler=Slice(source,"private void SelectCurrentPage(bool selected)","private void SavePageState()");
        var guard=handler.IndexOf("if (_bulkSelection) return;",StringComparison.Ordinal);
        var fence=handler.IndexOf("!ReferenceEquals(_rows, page) || !CanChangeCurrentPageSelection()",StringComparison.Ordinal);
        var begin=handler.IndexOf("_bulkSelection = true;",StringComparison.Ordinal);
        var batch=handler.IndexOf("try { SetSelectedOnPage(_rows, selected); }",StringComparison.Ordinal);
        var end=handler.IndexOf("finally { _bulkSelection = false; }",StringComparison.Ordinal);
        var save=handler.IndexOf("SavePageState();",StringComparison.Ordinal);
        var count=handler.IndexOf("RefreshSelectionCount();",StringComparison.Ordinal);
        Assert.True(guard>=0&&fence>guard&&begin>fence&&batch>begin&&end>batch&&save>end&&count>save);
        Assert.Equal(count,handler.LastIndexOf("RefreshSelectionCount();",StringComparison.Ordinal));
    }

    [Fact]
    public void PageActionRechecksExactPageAfterEditorCommitAndPreservesOffPageSelections()
    {
        var source=AppResourceSource.ReadSource("CatalogPickerWindow.cs");
        var handler=Slice(source,"private void SelectCurrentPage(bool selected)","private void SavePageState()");
        var capture=handler.IndexOf("var page = _rows;",StringComparison.Ordinal);
        var before=handler.IndexOf("!CanChangeCurrentPageSelection() || !CommitPageEdit()",StringComparison.Ordinal);
        var after=handler.IndexOf("!ReferenceEquals(_rows, page) || !CanChangeCurrentPageSelection()",StringComparison.Ordinal);
        var mark=handler.IndexOf("SetSelectedOnPage(_rows, selected);",StringComparison.Ordinal);
        var save=handler.IndexOf("SavePageState();",StringComparison.Ordinal);
        Assert.True(capture>=0&&before>capture&&after>before&&mark>after&&save>mark);
        Assert.DoesNotContain("_chosen.Clear()",handler);
        Assert.DoesNotContain("_chosen.Clear()",Slice(source,"private async Task ReloadAsync()","private void SelectedRowChanged"));
        var saveState=Slice(source,"private void SavePageState()","private void Accept()");
        Assert.Contains("foreach (var row in _rows)",saveState);
        Assert.Contains("if (row.Selected) _chosen[row.Id] = row;",saveState);
        Assert.Contains("else _chosen.Remove(row.Id);",saveState);
        var accept=Slice(source,"private void Accept()","private static bool TryQty");
        Assert.Contains("!OwnerCurrent() || !CommitPageEdit() || !OwnerCurrent()",accept);
        Assert.Contains("foreach (var row in _chosen.Values)",accept);
        Assert.Contains("row.ScopedOffer is not {EstimateOffer:not null}",accept);
        Assert.Contains("if(!OwnerCurrent()) return;",accept);
        Assert.DoesNotContain("CanChangeCurrentPageSelection()",accept);
    }
}
