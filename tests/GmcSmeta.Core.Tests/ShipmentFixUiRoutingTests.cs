namespace GmcSmeta.Core.Tests;

public sealed class ShipmentFixUiRoutingTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        var relative=Path.Combine("src","GmcSmeta.App",name);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,relative));
    }

    [Fact]
    public void OrdinaryCheckboxRoutesScopedPairWithoutLegacyRevisionAndRestoresPersistedState()
    {
        var pane=Source("ShipmentsPane.xaml.cs");
        var start=pane.IndexOf("private async void Fixed_Changed",StringComparison.Ordinal);
        var end=pane.IndexOf("        var fix = FixedCheck.IsChecked",start,StringComparison.Ordinal);
        Assert.True(start>=0&&end>start);
        var scoped=pane[start..end];
        Assert.Contains("FixedCheck.IsChecked = current.Fixed",scoped);
        Assert.Contains("await SetScopedFixedAsync(current,requestedFix)",scoped);
        Assert.DoesNotContain("SqlServerShipments.Fix(",scoped);
        Assert.DoesNotContain("SqlServerShipments.Unfix(",scoped);
        Assert.DoesNotContain("ServerRevision()",scoped);
    }

    [Fact]
    public void FixOfferUsesAllPersistedRowsIndependentOfFilterAndBothKinds()
    {
        var source=Source("ShipmentsPane.ScopedFix.cs");
        Assert.Contains("ScopedKindEnabled(obj,SqlShipmentFixAdmission.FixKind)&&ScopedKindEnabled(obj,SqlShipmentFixAdmission.UnfixKind)",source);
        Assert.Contains("var byPosition=lines.Select(row=>row.PositionId).ToHashSet()",source);
        Assert.Contains("ReadOwnedDraftFixOffer(conn,tx,token,objectId,cursor,current,printLines,evidence)",source);
        Assert.DoesNotContain("SelectedCells",source);
        Assert.DoesNotContain("RowSearch",source);
        Assert.Contains("!HeaderDirty()&&!IsEditingFixed&&!HasShipmentGridEdit()",source);
        Assert.Contains("if(!CanStartScopedWrite||!CurrentTarget())return;",source);
        Assert.Contains("new SqlServerShipments.OwnedShipmentFix(offer.Plan,nonce,operation,_scopedShipmentSession",source);
        Assert.Contains("own.Command.CreateUnfixFromAcknowledgement(ack,cursor,operation,_scopedShipmentSession)",source);
        Assert.Contains("RunScopedShipmentPrepareAsync",source);
        Assert.DoesNotContain("ExecutePrepared",source);
        Assert.DoesNotContain("ReconcileOwnedSchema32",source);
    }

    [Fact]
    public void OwnFixHistoryIsOnlyRetainedAfterSamePublishedSnapshotAndConfirmedReceipt()
    {
        var load=Source("ShipmentsPane.Loading.cs");
        var scope=Source("ShipmentsPane.ScopedFix.cs");
        var writes=Source("ShipmentsPane.ScopedWrites.cs");
        Assert.Contains("var fixHistory=new Dictionary<long,OwnScopedFix>(_ownScopedFixes)",load);
        Assert.Contains("ReadScopedFixState(conn,tx,ct,_objectId,obj,current,lines,printLines,fixPending,fixHistory)",load);
        Assert.Contains("fix.ReadAcknowledgement(conn,tx,pending.Result,cursor,token)",scope);
        Assert.Contains("unfix.ReadAcknowledgement(conn,tx,pending.Result,cursor,token)",scope);
        Assert.Contains("ReferenceEquals(ack.Cursor,snapshot.Object.Cursor)",scope);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedShipmentSession,pending.Command.Intent,ack.Result)",scope);
        Assert.Contains("if(inverse is not null)_ownScopedFixes.Remove(pending.TargetShipmentId)",scope);
        Assert.Contains("else if(matched&&fix is not null)_ownScopedFixes[pending.TargetShipmentId]",scope);
        Assert.Contains("return VerifyScopedFixReadback(pending,snapshot)",writes);
        Assert.DoesNotContain("ConfirmAsync(",scope); // no extra post-write snapshot
    }
}
