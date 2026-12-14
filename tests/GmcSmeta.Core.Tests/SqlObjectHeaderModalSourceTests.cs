namespace GmcSmeta.Core.Tests;

public sealed class SqlObjectHeaderModalSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void OwnedObjectPropertiesNeverFallsThroughAndUsesPreModalBaseline()
    {
        var shell=Source("MainWindow.xaml.cs");
        Assert.Contains("Closing += GuardOwnedObjectHeaderClose;",shell);
        var entry=shell.IndexOf("private void EditObjectProperties(int? id)",StringComparison.Ordinal);
        var branch=shell.IndexOf("OpenOwnedObjectHeaderAsync(objectId,nonce)",entry,StringComparison.Ordinal);
        var legacy=shell.IndexOf("EditSqlServerObjectProperties(id)",entry,StringComparison.Ordinal);
        Assert.True(entry>=0 && branch>entry && legacy>branch);
        Assert.Contains("return;",shell[branch..legacy]);
        var file=Source("MainWindow.OwnedObjectHeader.cs");
        var captured=file.IndexOf("CaptureDialogAsync",StringComparison.Ordinal);
        var shown=file.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal);
        var save=file.IndexOf("basis.SelectForm(values.Form)",StringComparison.Ordinal);
        Assert.True(captured>=0 && shown>captured && save>shown);
        Assert.Contains("!IsCurrent()",file[shown..save]);
    }

    [Fact]
    public void ConfirmedReadbackChecksSelectedFormEvidenceInTheSameSnapshot()
    {
        var file=Source("../GmcSmeta.Core/Db/SqlServerWorkspace.ObjectHeaderCommand.cs");
        var start=file.IndexOf("internal Task<bool> IsConfirmedCurrentAsync",StringComparison.Ordinal);
        var end=file.IndexOf("internal static SqlObjectHeaderCommand Create(",start,StringComparison.Ordinal);
        var readback=file[start..end];
        Assert.Contains("ReadTag(conn,tx,original.NewTag.Key,false)",readback);
        Assert.Contains("==original.NewTag",readback);
    }

    [Fact]
    public void AmbiguousObjectOperationIsRetainedAcrossNavigationAndOnlyReconciled()
    {
        var file=Source("MainWindow.OwnedObjectHeader.cs");
        var retained=file.IndexOf("_objectHeaderPending=pending;",StringComparison.Ordinal);
        var queued=file.IndexOf("queue.EnqueueScoped",StringComparison.Ordinal);
        var recover=file.IndexOf("private async Task ResolveOwnedObjectHeaderAsync",StringComparison.Ordinal);
        Assert.True(retained>=0 && queued>retained && recover>queued);
        var terminal=file[recover..];
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection,pending.Nonce,command.Intent)",terminal);
        Assert.Contains("command.IsConfirmedCurrentAsync",terminal);
        Assert.DoesNotContain("ExecutePrepared",terminal);
        Assert.DoesNotContain("EnqueueScoped",terminal);
        Assert.DoesNotContain("ReloadAndSelect(",terminal);
    }
}
