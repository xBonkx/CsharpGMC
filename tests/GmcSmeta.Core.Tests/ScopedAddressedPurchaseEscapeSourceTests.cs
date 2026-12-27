namespace GmcSmeta.Core.Tests;

public sealed class ScopedAddressedPurchaseEscapeSourceTests
{
    [Fact]
    public void DistinctUnsubmittedAddressedPurchaseEscapeRestoresOnlyExactExplicitDraft()
    {
        var source=AppResourceSource.ReadSource("EstimateView.Cells.cs");
        var start=source.IndexOf("private bool TryRestoreCancelledAddressedPurchaseDraft",StringComparison.Ordinal);
        var end=source.IndexOf("private object? DisplayedTextOriginal",start,StringComparison.Ordinal);
        Assert.True(start>=0&&end>start);
        var method=source[start..end];
        Assert.Contains("e.EditAction!=DataGridEditAction.Cancel || !ReferenceEquals(e.Column,PurchaseColumn)",method);
        Assert.Contains("UneditedRootMoney:true",method);
        Assert.Contains("_estimateTabDraft is not {Restore:null,Document:{Locked:false} document} draft",method);
        Assert.Contains("_scopedCellBurst is not {AddressedPurchaseLane:true,CompanyRows:{} roots} burst",method);
        Assert.Contains("roots.Contains(row.Id) || burst.Pending.Any(p=>p.Id==row.Id) || burst.Accepted.Any(a=>a.Id==row.Id)",method);
        Assert.Contains("!AddressedPurchaseEditorReady(row,out var basis,out var proof)",method);
        Assert.Contains("UpdateSourceTrigger!=System.Windows.Data.UpdateSourceTrigger.Explicit",method);
        Assert.Contains("Path?.Path!=nameof(EditableEstimateRow.PurchaseText)",method);
        Assert.Contains("ReferenceEquals(draft.Cursor,_scopedCursor) &&",method);
        Assert.Contains("draft.Nonce==_scopedReadNonce && draft.Visit==_scopedEstimateVisit",method);
        Assert.Contains("ReferenceEquals(EstimateGrid.ItemContainerGenerator.ItemFromContainer(e.Row),row)",method);
        Assert.Contains("ReferenceEquals(EstimateGrid.CurrentCell.Item,row) && ReferenceEquals(EstimateGrid.CurrentCell.Column,e.Column)",method);
        Assert.Contains("ReferenceEquals(GridEditInteraction.EditingCellContent(EstimateGrid),e.EditingElement)",method);
        Assert.Contains("ScopedCellBurstCurrent(burst)",method);
        Assert.Contains("ReferenceEquals(currentProof,proof) && row.UneditedRootMoney && row.PurchaseText==original",method);
        var verify=method.IndexOf("if(!Ready())return false;",StringComparison.Ordinal);
        var restore=method.IndexOf("binding.UpdateTarget();",StringComparison.Ordinal);
        var recheck=method.IndexOf("if(!Ready() || editor.Text!=original)return false;",StringComparison.Ordinal);
        Assert.True(verify>=0&&restore>verify&&recheck>restore);
        Assert.DoesNotContain("TryReuseAuthoritative",method);
        Assert.DoesNotContain("UpdateSource()",method);
        Assert.DoesNotContain("RequestRefresh",method);
        Assert.DoesNotContain("_publishedEstimateRevision",method);
        Assert.DoesNotContain("EnqueueScopedBurstInput",method);
        var cancel=source[source.IndexOf("private void EstimateGrid_CellEditEnding",StringComparison.Ordinal)..];
        Assert.True(cancel.IndexOf("if (TryRestoreCancelledAddressedPurchaseDraft(e)) return;",StringComparison.Ordinal)>=0&&
            cancel.IndexOf("if (TryRestoreCancelledAddressedPurchaseDraft(e)) return;",StringComparison.Ordinal)<cancel.IndexOf("RequestRefresh(); // uncertain owner",StringComparison.Ordinal));
        // The rejected purchase literal must still satisfy the original writer's map policy.
        var writer=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("proof!.AllowsLiteral(basis!.Original,input)",writer);
        Assert.Contains("if(_scopedCellBurst?.AddressedPurchaseLane==true)return false;",writer);
    }
}