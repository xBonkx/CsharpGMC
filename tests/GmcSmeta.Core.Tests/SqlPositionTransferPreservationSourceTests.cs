namespace GmcSmeta.Core.Tests;

public sealed class SqlPositionTransferPreservationSourceTests
{
    [Fact]
    public void TransferPickerPinsOwnerAndCursorUntilSharedFifoSubmission()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedPositionTransfer.cs"));
        var route = source[source.IndexOf("private async Task MoveScopedPositionsFromPickerAsync()", StringComparison.Ordinal)..];
        var capture = route.IndexOf("CaptureScopedPositionTransferOwner(selection)", StringComparison.Ordinal);
        var modal = route.IndexOf("picker.ShowDialog()", StringComparison.Ordinal);
        var check = route.IndexOf("!ownerCurrent()", StringComparison.Ordinal);
        var relay = route.IndexOf("MoveScopedPositionBlockAsync(roots, target, last?.Id, selection,", StringComparison.Ordinal);
        Assert.True(capture >= 0 && modal > capture && check > modal && relay > check);
        Assert.Contains("IsVisibleChanged += TrackVisibility", route[..modal]);
        Assert.Contains("Unloaded += TrackUnload", route[..modal]);
        Assert.Contains("Unloaded -= TrackUnload", route[relay..]);
        Assert.Contains("IsVisibleChanged -= TrackVisibility", route[relay..]);
        Assert.Contains("if (!IsVisible) hidden = true;", route);
        var unsubscribe = route.IndexOf("Unloaded -= TrackUnload", StringComparison.Ordinal);
        var wait = route.IndexOf("await submission;", StringComparison.Ordinal);
        Assert.True(unsubscribe > relay && wait > unsubscribe);
        Assert.Contains("() => !hidden && ownerCurrent()", route[relay..unsubscribe]);
        Assert.Contains("if (hidden || !ownerCurrent()", route);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", source);
        Assert.Contains("ReferenceEquals(observed, _scopedFeedCursor)", source);
        Assert.Contains("observed.IsCompletedContinuationOf(cursor)", source);
        Assert.Contains("ReferenceEquals(window, Window.GetWindow(this))", source);
        Assert.Contains("session == _scopedSession && nonce == _scopedReadNonce", source);
        Assert.Contains("connection == _sqlConnectionString && identity == _scopedStructureIdentity", source);
        Assert.Contains("ReferenceEquals(snapshot, _estimate) && CommandSelectionCurrent(selection)", source);
        var prepared = source.IndexOf("var prepared = SqlWriteExecutor.Prepare(command.Intent, command);", StringComparison.Ordinal);
        var finalGuard = source.IndexOf("if (!ownerCurrent() || !CanStartScopedPositionTransfer(selection))", prepared, StringComparison.Ordinal);
        var fifo = source.IndexOf("await SubmitScopedEstimateAsync(prepared,", finalGuard, StringComparison.Ordinal);
        Assert.True(prepared >= 0 && finalGuard > prepared && fifo > finalGuard);
        Assert.Contains("recoveryPositions: roots", source[fifo..]);
        Assert.DoesNotContain("ExecutePrepared", source);
    }

    [Fact]
    public void TransferRechecksExactOwnerAfterHandoffCallbacksAndBeforeReservingSharedFifo()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var transfer = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedPositionTransfer.cs"));
        var shared = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedDiscount.cs"));
        Assert.Contains("ownerBeforeAdmission: ownerCurrent", transfer);
        var submit = shared[shared.IndexOf("private async Task SubmitScopedEstimateAsync(", StringComparison.Ordinal)..];
        var callbacks = submit.IndexOf("SetStatus($\"Сохранение… ({pending})\", false);", StringComparison.Ordinal);
        var dispatch = submit.IndexOf("DispatchScopedEstimateAsync(prepared, connectionString, nonce, cursor.ProtocolEpoch, ownerBeforeAdmission)", StringComparison.Ordinal);
        Assert.True(callbacks >= 0 && dispatch > callbacks);
        var boundary = submit[submit.IndexOf("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(", StringComparison.Ordinal)..];
        var guard = boundary.IndexOf("ownerBeforeAdmission?.Invoke() == false", StringComparison.Ordinal);
        var reserve = boundary.IndexOf("_scopedOrder.Reserve()", StringComparison.Ordinal);
        var enqueue = boundary.IndexOf("queue.EnqueueScoped(prepared, reservation)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && reserve > guard && enqueue > reserve);
        Assert.Contains("return new(null, false,", boundary[guard..reserve]);
        Assert.Contains("OwnerRefused: true", boundary[guard..reserve]);
        Assert.DoesNotContain("ownerBeforeAdmission", boundary[enqueue..]);
        var refused = submit[submit.IndexOf("if (ownerRefused)", StringComparison.Ordinal)..
            submit.IndexOf("else if (remaining == 0)", StringComparison.Ordinal)];
        Assert.Contains("_cellRecovery.RecordFailure(recovery, false, failure)", refused);
        Assert.DoesNotContain("_serverConflict", refused);
        Assert.DoesNotContain("_saveAwaitingReadback", refused);
        Assert.DoesNotContain("_scopedUnresolved", refused);
    }

    [Fact]
    public void TransferPreservesNativeFormulaAndOriginsForTheExactChangedRowsAfterAudit()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlPositionTransferCommand.cs"));
        var preimage=source.IndexOf("DECLARE @preserved TABLE",StringComparison.Ordinal);
        var update=source.IndexOf("UPDATE p SET system_id=v.next_system,[order]=v.next_order",StringComparison.Ordinal);
        var capture=source.IndexOf("OUTPUT DELETED.id,DELETED.source_row,DELETED.catalog_item_id",StringComparison.Ordinal);
        var audit=source.IndexOf("INSERT dbo.change_log",StringComparison.Ordinal);
        var proof=source.IndexOf("FROM @preserved original",StringComparison.Ordinal);
        var execute=source.IndexOf("update.ExecuteNonQuery()",StringComparison.Ordinal);
        Assert.True(preimage>=0 && update>preimage && capture>update && audit>capture && proof>audit && execute>proof,
            "The same UPDATE must capture the native preimage and the same SQL command must prove it after its audit.");
        Assert.DoesNotContain("INSERT @preserved",source[preimage..audit]);
        var write=source[capture..audit];
        Assert.Contains("CONVERT(varbinary(max),DELETED.formulas)",write);
        Assert.Contains("INTO @preserved(id,source_row,catalog_id,formula_bytes,qty,price,purchase_price,work_price,work_sell,work_cost)",write);
        Assert.Contains("v.old_system<>v.next_system OR v.old_order<>v.next_order",write);
        Assert.Contains("p.system_id=v.old_system AND p.[order]=v.old_order",write);
        Assert.Contains("IF @@ROWCOUNT<>@affected",write);
        Assert.DoesNotContain("formulas",source[update..capture]);
        var readback=source[proof..execute];
        Assert.Contains("LEFT JOIN dbo.positions p ON p.id=original.id",readback);
        Assert.Contains("WHERE p.id IS NULL OR EXISTS",readback);
        Assert.Contains("original.source_row,original.catalog_id,DATALENGTH(original.formula_bytes),original.formula_bytes",readback);
        Assert.Contains("EXCEPT",readback);
        Assert.Contains("p.source_row,p.catalog_item_id,DATALENGTH(p.formulas),CONVERT(varbinary(max),p.formulas)",readback);
        // The inverse also uses this same update, so the transaction stores
        // live native operands, not stale values from the original move.
        const string operands = "qty,price,purchase_price,work_price,work_sell,work_cost";
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"DELETED.{x}")),write);
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"original.{x}")),readback);
        Assert.Contains(string.Join(",", operands.Split(',').Select(x => $"p.{x}")),readback);

    }
    [Fact]
    public void TransferAlsoProvesUntouchedPeerFormulasAfterTransferAndAuditTriggers()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlPositionTransferCommand.cs"));
        var capture = source.IndexOf("INSERT @peer_formulas", StringComparison.Ordinal);
        var update = source.IndexOf("UPDATE p SET system_id=", StringComparison.Ordinal);
        var audit = source.IndexOf("INSERT dbo.change_log", StringComparison.Ordinal);
        var proof = source.IndexOf("FROM @peer_formulas original", StringComparison.Ordinal);
        var execute = source.IndexOf("update.ExecuteNonQuery()", StringComparison.Ordinal);
        Assert.True(capture >= 0 && update > capture && audit > update && proof > audit && execute > proof);
        var snapshot = source[capture..update];
        Assert.Contains("JOIN dbo.positions p ON p.id=v.id", snapshot);
        Assert.Contains("v.old_system=v.next_system AND v.old_order=v.next_order", snapshot);
        Assert.Contains("touched.system_id=v.old_system", snapshot);
        Assert.Contains("old_system<>next_system", snapshot);
        Assert.Contains("exclusiveContract: true", source);
        Assert.Contains("CONVERT(varbinary(max),p.formulas)", snapshot);
        var readback = source[proof..execute];
        Assert.Contains("LEFT JOIN dbo.positions p ON p.id=original.id", readback);
        Assert.Contains("WHERE p.id IS NULL OR EXISTS", readback);
        Assert.Contains("SELECT DATALENGTH(original.formula_bytes),original.formula_bytes", readback);
        Assert.Contains("EXCEPT", readback);
        Assert.Contains("SELECT DATALENGTH(p.formulas),CONVERT(varbinary(max),p.formulas)", readback);
    }

    [Fact]
    public void TransferPreservesNativeFinancialInputsOfStationaryRowsOnBothSides()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlPositionTransferCommand.cs"));
        var capture = source.IndexOf("INSERT @peer_formulas", StringComparison.Ordinal);
        var update = source.IndexOf("UPDATE p SET system_id=", StringComparison.Ordinal);
        var proof = source.IndexOf("FROM @peer_formulas original", StringComparison.Ordinal);
        var execute = source.IndexOf("update.ExecuteNonQuery()", StringComparison.Ordinal);
        var snapshot = source[capture..update];
        Assert.Contains("SELECT old_system AS system_id", snapshot);
        Assert.Contains("SELECT next_system FROM", snapshot);
        const string operands = "qty,price,purchase_price,work_price,work_sell,work_cost";
        var fields = operands.Split(',');
        Assert.Contains("INSERT @peer_formulas(id,formula_bytes," + operands + ")", snapshot);
        Assert.Contains(string.Join(",", fields.Select(x => $"p.{x}")), snapshot);
        var readback = source[proof..execute];
        var compare = readback.IndexOf("EXCEPT", StringComparison.Ordinal);
        Assert.True(compare > 0);
        Assert.Contains(string.Join(",", fields.Select(x => $"original.{x}")), readback[..compare]);
        Assert.Contains(string.Join(",", fields.Select(x => $"p.{x}")), readback[compare..]);
    }

}
