namespace GmcSmeta.Core.Tests;

public sealed class SqlEmptyDopCreateSourceTests
{
    private static string Source(string folder,string name)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        var path=Path.Combine(root!.FullName,"src",folder,name);
        Assert.True(File.Exists(path),$"The owned empty-DS route is missing: {name}");
        return File.ReadAllText(path);
    }

    [Fact]
    public void EmptyDsInheritsExactMainAndLegalIdentityAndProvesTheReceiptAfterJournal()
    {
        var source=Source("GmcSmeta.Core/Db","SqlEmptyDopCreateCommand.cs");
        Assert.Contains("fixture32_empty_dop_create",source);
        Assert.Contains("AgreementEditPolicy.ValidateNewDsParent",source);
        var insert=source.IndexOf("SqlServerWorkspace.InsertEmptyContract(",StringComparison.Ordinal);
        var attach=source.IndexOf("SqlServerAgreements.AttachNewDocument(",StringComparison.Ordinal);
        var journal=source.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal);
        var proof=source.IndexOf("SqlServerWorkspace.VerifyCreatedContract(",StringComparison.Ordinal);
        var empty=source.IndexOf("Kp.RequireEmptyAndAudit(",StringComparison.Ordinal);
        var basis=source.IndexOf("RequireExactBasis(conn,tx,created.Id)",StringComparison.Ordinal);
        var generated=source.IndexOf("SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(intent),SqlWriteGeneratedIds.PayloadBytes(1),default)",StringComparison.Ordinal);
        Assert.True(insert>=0 && insert<attach && attach<journal && journal<proof && proof<empty && empty<basis && basis<generated);
        Assert.Contains("DecodeConfirmedId(SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),token),receipt.GeneratedIdentity)",source);
        Assert.Contains("!generated.AsSpan().SequenceEqual(stored)",source);
        Assert.DoesNotContain("SqlWriteGeneratedIds.Read(conn",source);
        Assert.Equal(2,source.Split("SqlWriteGeneratedIds.IsFixtureColumnInstalled(").Length-1);
        Assert.Contains("SqlWriteGeneratedIds.Decode(",source);
        Assert.Contains("RequireExactBasis(conn,tx,created.Id)",source);
        Assert.DoesNotContain("ApplyInTransaction",source);
        Assert.DoesNotContain("BumpRevision(",source);
        Assert.DoesNotContain("SqlServerWorkspace.CreateEmptyContract(",source);
    }

    [Fact]
    public void NormalDsFormPreservesItsBaseAndLostAckNeverOpensASecondForm()
    {
        var source=Source("GmcSmeta.App","MainWindow.EmptyDop.cs");
        Assert.Contains("private readonly Guid _emptyDopSession=Guid.NewGuid();",source);
        Assert.Contains("new SqlEmptyDopCreateCommand(nonce,basis,input,Guid.NewGuid(),_emptyDopSession)",source);
        Assert.Contains("SqlWriteQueueMode(_emptyDopSession,basis.Folder.Cursor.ProtocolEpoch",source);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(_emptyDopSession,intent,result)",source);
        var reconcile=source.IndexOf("await ResolveEmptyDopAsync(previous",StringComparison.Ordinal);
        var form=source.IndexOf("new ContractDialog(",StringComparison.Ordinal);
        var guarded=source.IndexOf("value.BaseContractId != doc.Id",StringComparison.Ordinal);
        var write=source.IndexOf("queue.EnqueueScoped(",StringComparison.Ordinal);
        Assert.True(reconcile>=0 && reconcile<form && form<guarded && guarded<write);
        Assert.Contains("kind: \"dop\", baseId: doc.Id",source);
        Assert.Contains("allowCopy: false, allowExcelImport: false",source);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(",source);
        var settle=source.IndexOf("private async Task ResolveEmptyDopAsync",StringComparison.Ordinal);
        var recoveryReconcile=source.IndexOf("ReconcileOwnedSchema32(route.Connection,route.Nonce!,intent)",settle,StringComparison.Ordinal);
        var guard=source.IndexOf("if(!EmptyDopShellCurrent(pending)) throw new SqlWriteDependencyException",recoveryReconcile,StringComparison.Ordinal);
        var nonApp=source.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_emptyDopSession,intent,result,journalOnly:true)",StringComparison.Ordinal);
        Assert.True(settle>=0 && recoveryReconcile>settle && guard>recoveryReconcile && nonApp>guard);
        Assert.Contains("OpenEstimate(target.Id);",source);
    }
}
