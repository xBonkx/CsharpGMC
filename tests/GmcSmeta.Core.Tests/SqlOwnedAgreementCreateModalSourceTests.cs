namespace GmcSmeta.Core.Tests;

public sealed class SqlOwnedAgreementCreateModalSourceTests
{
    private static string Source(string file, string project = "GmcSmeta.App")
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src",project,file))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src",project,file));
    }

    [Fact]
    public void OwnedContractEntryNeverFallsThroughAndDialogRequiresPremodalSnapshot()
    {
        var shell=Source("MainWindow.xaml.cs");
        var entry=shell.IndexOf("private void ObjectNewContract_Click(",StringComparison.Ordinal);
        Assert.True(entry>=0);
        var owned=shell.IndexOf("CanOpenOwnedObjectLegalCard(obj)",entry,StringComparison.Ordinal);
        var legacy=shell.IndexOf("NewContractFlow(obj.Id)",entry,StringComparison.Ordinal);
        Assert.True(legacy>owned && owned>entry);
        Assert.Contains("return;",shell[owned..legacy]);
        var modal=Source("AgreementCardView.OwnedLegalCreate.cs");
        var reader=Source("Db/SqlServerWorkspace.AgreementCard.cs","GmcSmeta.Core");
        Assert.Contains("OwnedLegalCreateBasis = SqlOwnedEmptyAgreementCreate.CaptureForCard(conn, tx, objectId, cursor, ct)",reader);
        Assert.Contains("!ReferenceEquals(snapshot.OwnedLegalCreateBasis,basis)",modal);
        Assert.Contains("_ownedLegalCreateBasis = snapshot.OwnedLegalCreateBasis",Source("AgreementCardView.xaml.cs"));
        Assert.Contains("ReadLegal(ReadPrint(snapshot.Print))",modal);
        Assert.DoesNotContain("new Window",modal);
        Assert.Contains("AgreementNumberBox.IsReadOnly=AgreementDateBox.IsReadOnly=LegalSubjectBox.IsReadOnly=false",modal);
        Assert.Contains("snapshot.LegalCards.Count!=0 || snapshot.Documents.Count!=0",modal);
    }

    [Fact]
    public void PendingCreationUsesJournalRecoveryAndExactAuthoritativeCard()
    {
        var modal=Source("AgreementCardView.OwnedLegalCreate.cs");
        var pending=modal.IndexOf("_ownedLegalCreatePending=pending;",StringComparison.Ordinal);
        var queue=modal.IndexOf("queue.EnqueueScoped",StringComparison.Ordinal);
        var recover=modal.IndexOf("private async Task ResolveOwnedLegalCreationAsync",StringComparison.Ordinal);
        Assert.True(pending>=0 && queue>pending && recover>queue);
        var recovery=modal[recover..];
        Assert.Contains("ReconcileOwnedSchema32(_connection,nonce,command.Intent)",recovery);
        Assert.Contains("command.ReadConfirmedIdAsync",recovery);
        Assert.Contains("await LoadCard(id",recovery);
        Assert.Contains("legal.Id!=id || legal.ObjectId!=_objectId",recovery);
        Assert.Contains("cursor.ProtocolEpoch!=command.Intent.ProtocolEpoch",recovery);
        Assert.DoesNotContain("ExecutePrepared",recovery);
        Assert.DoesNotContain("EnqueueScoped",recovery);
        var card=Source("AgreementCardView.xaml.cs");
        Assert.Contains("page.OwnedLegalCreateUnresolved",card);
        Assert.Contains("_saving || _pendingPdf is not null || _ownedLegalCreatePending is not null",card);
        Assert.Contains("if (page.HasPendingOwnedCardOutcome)",card);
        Assert.Contains("ReferenceWindowOperation.ProtectOwnerCloseWhile(host, () => page.HasPendingOwnedCardOutcome",card);
        Assert.Contains("_pendingPdf is not null",modal);
        var markup=Source("AgreementCardView.xaml");
        Assert.True(markup.IndexOf("x:Name=\"RecoverLegalCreateButton\"",StringComparison.Ordinal) >
            markup.IndexOf("</ScrollViewer>",StringComparison.Ordinal));
    }
    [Fact]
    public void OwnedAgreementCreationCapturesIdentityWithoutBareOutputAgainstGuardedTable()
    {
        var helper=Source("Db/SqlEmptyObjectAgreementCreate.cs","GmcSmeta.Core");
        var save=Source("Db/SqlServerAgreements.cs","GmcSmeta.Core");
        Assert.Contains("SqlServerAgreements.Save(conn,tx,v,captureWithTrigger:true)",helper);
        Assert.Contains("OUTPUT INSERTED.id INTO @created ",save);
        Assert.Contains("SELECT id FROM @created;",save);
        Assert.Contains("bool captureWithTrigger = false",save);
    }

}
