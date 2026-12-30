namespace GmcSmeta.Core.Tests;

public sealed class AgreementDateEditorSourceTests
{
    private static string Source(string project,string path)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        var relative=Path.Combine("src",project,path);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,relative));
    }

    [Fact]
    public void ExistingDateTextboxPreparesOnlyOnExplicitActionAndSameCurrentCard()
    {
        var card=Source("GmcSmeta.App","AgreementCardView.xaml.cs");
        var editor=Source("GmcSmeta.App","AgreementCardView.OwnedDate.cs");
        var native=Source("GmcSmeta.Core","Db/SqlServerWorkspace.AgreementDateEditor.cs");
        var normal=Source("GmcSmeta.Core","Db/SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("InstallOwnedDateEditor();",card);
        Assert.Contains("AgreementDateBox.PreviewMouseLeftButtonDown",editor);
        Assert.Contains("Key.F2 or System.Windows.Input.Key.Enter",editor);
        Assert.DoesNotContain("GotKeyboardFocus+=",editor);
        Assert.Contains("SqlWriteProtocolAdmission.IsFixture32Kind(DateCommand.FixtureKind)",editor);
        Assert.Contains("LegalSelectionCurrent(snapshot)",editor);
        Assert.Contains("ReferenceEquals(read,_ownedDateRead)",editor);
        Assert.Contains("HasUnsavedOwnedSubject(snapshot)",editor);
        Assert.Contains("CancelOwnedDateRead();",card);

        Assert.DoesNotContain("SqlAgreementDateCommand.CaptureForCard",normal);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async<AgreementDateEditBasis?>",native);
        Assert.Contains("cursor.IsSameCompletedCheckpoint(shown)?displayed:",native);
        Assert.Contains("ReadAgreementCardCore(conn,objectId,selected.Id",native);
        Assert.Contains("fresh.SelectedLegal!=selected",native);
        Assert.Contains("RequireSameAgreementDocuments(displayed.Documents",native);
        Assert.Contains("SqlAgreementDateCommand.CaptureForCard(conn,tx,fresh,cursor,ct)",native);
    }

    [Fact]
    public void DateSaveUsesExistingGuardedQueueReceiptRecoveryAndOwnHistoryButton()
    {
        var modal=Source("GmcSmeta.App","AgreementCardView.OwnedLegalCreate.cs");
        var card=Source("GmcSmeta.App","AgreementCardView.xaml.cs");
        var editor=Source("GmcSmeta.App","AgreementCardView.OwnedDate.cs");
        var legal=Source("GmcSmeta.App","AgreementCardView.Legal.cs");
        Assert.Contains("CanEditOwnedDate(scoped)",card);
        Assert.Contains("HasUnsavedOwnedDate",card);
        Assert.Contains("HasOtherOwnedCardChanges(snapshot) || HasUnsavedOwnedDate(snapshot)",legal);
        Assert.Contains("AgreementDateBox.IsReadOnly = true;",legal);
        Assert.Contains("internal DateCommand? Date",modal);
        Assert.Contains("|| Date is not null",modal);
        Assert.Contains("Date?.Intent",modal);
        Assert.Contains("DateUndoCurrent(snapshot) : HasUnsavedOwnedDate(snapshot)",modal);
        Assert.Contains("HasOtherOwnedCardChanges(snapshot)",modal);
        Assert.Contains("DateWasRedo=undoAddress&&_dateUndo!.Redo",modal);
        var prepare=modal.IndexOf("SqlWriteExecutor.Prepare(command.Intent,adapter)",StringComparison.Ordinal);
        var current=modal.IndexOf("attempt.Date is { } dateAttempt && !DateInputCurrent(dateAttempt)",StringComparison.Ordinal);
        var queue=modal.IndexOf("var queue=new ContractCellSaveQueue",current,StringComparison.Ordinal);
        var pending=modal.IndexOf("_ownedLegalCreatePending=pending;",queue,StringComparison.Ordinal);
        var enqueue=modal.IndexOf("queue.EnqueueScoped(prepared,reservation)",pending,StringComparison.Ordinal);
        Assert.True(prepare>=0&&current>prepare&&queue>current&&pending>queue&&enqueue>pending);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32",modal);
        Assert.Contains("FinishOwnedDateHistoryAsync(nonce,date,result",modal);
        Assert.Contains("command.CanUndo(_legalCreateSession,result,prepared.Basis)",editor);
        Assert.Contains("wasInverse&&!wasRedo",editor);
        Assert.DoesNotContain("UPDATE dbo.agreements",editor);
        Assert.DoesNotContain("ContractCellSaveQueue",editor);
    }
}
