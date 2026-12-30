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
        Assert.Contains("ReferenceEquals(snapshot.OwnedLegalCreateBasis,basis)",modal);
        Assert.Contains("_ownedLegalCreateBasis = snapshot.OwnedLegalCreateBasis",Source("AgreementCardView.xaml.cs"));
        Assert.Contains("ReadLegal(ReadPrint(snapshot.Print))",modal);
        Assert.DoesNotContain("new Window",modal);
        Assert.Contains("AgreementNumberBox.IsReadOnly=AgreementDateBox.IsReadOnly=LegalSubjectBox.IsReadOnly=false",modal);
        Assert.Contains("snapshot.LegalCards.Count==0 && snapshot.Documents.Count==0 && LegalSelectionCurrent(snapshot)",modal);
        Assert.Contains("if(basis is null || !CanCreateOwnedLegal(snapshot))",modal);
    }

    [Fact]
    public void ContractRequisitesButtonUsesItsDisplayedOwnedCardNotTheKpHeaderEditor()
    {
        var shell = Source("MainWindow.xaml.cs").Split("private void ObjectProperties_Click(")[1]
            .Split("private void EditObjectProperties(")[0];
        Assert.Contains("if (_selectedObject is not { } obj) return;",shell);
        Assert.Contains("ScopedShellNonce is not null && CurrentMode == NavigationMode.Contracts",shell);
        Assert.Contains("_objectHeaderPending is null",shell); // unresolved prior header must still reconcile
        Assert.Contains("!_objectHeaderBusy && _ownedPageRenameDraft is null && CanOpenOwnedObjectLegalCard(obj)",shell);
        Assert.Contains("return;",shell.Split("OpenAgreementCard(obj);")[1].Split("EditObjectProperties(obj.Id)")[0]);
        var cards = Source("MainWindow.ObjectCards.cs");
        Assert.Contains("if (CanOpenOwnedObjectLegalCard(o)) ObjectPropertiesButton.IsEnabled = true;",cards);
        Assert.True(cards.IndexOf("_displayedObjectId = o.Id;",StringComparison.Ordinal) <
            cards.IndexOf("if (CanOpenOwnedObjectLegalCard(o)) ObjectPropertiesButton.IsEnabled = true;",StringComparison.Ordinal));
        var admission=Source("MainWindow.AgreementCard.cs")
            .Split("private bool CanOpenOwnedObjectLegalCard(")[1].Split("private void OpenAgreementCard(")[0];
        foreach(var guard in new[]{"!target.Archived","!_objectCardTransitionPending",
            "ReferenceEquals(PageHost.Content,ObjectPage)","_selectedObject?.Id == target.Id",
            "_displayedObjectId == target.Id"})
            Assert.Contains(guard,admission);
    }

    [Fact]
    public void ContractTreeOpensOnlyTheCurrentOwnedLegalCard()
    {
        var menu = Source("MainWindow.xaml.cs").Split("private void NavigationTree_ContextMenuOpening(")[1];
        var branch = menu.Split("if (menuNonce is not null && menuMode == NavigationMode.Contracts)")[1]
            .Split("AddObjectCommand(menuMode ==")[0];
        Assert.Contains("ScopedShellCursor is { IsPartial: false }", branch);
        Assert.Contains("CanOpenOwnedObjectLegalCard(obj)", branch);
        Assert.Contains("_objectHeaderPending is null", branch);
        Assert.Contains("if (CanOpenLegalCard(obj)) OpenAgreementCard(obj)", branch);
        Assert.Contains("CanOpenLegalCard(selected), ownedHeader: true", branch);
        Assert.DoesNotContain("NewContractFlow", branch);
        Assert.DoesNotContain("RunOwnedEmptyKpAsync", branch);
    }

    [Fact]
    public void ContractTreeFolderTagUsesTheExactCurrentObjectAndExistingNarrowEditor()
    {
        var menu = Source("MainWindow.xaml.cs").Split("private void NavigationTree_ContextMenuOpening(")[1];
        Assert.Contains("AddObjectCommand(\"Изменить папку и тег…\",", menu);
        Assert.Contains("if (CanOpenFolderTag(obj))", menu);
        Assert.Contains("OpenOwnedObjectHeaderAsync(obj.Id, objectNonce, folderAndTagOnly: true, requireUnambiguousLegalCard: true)", menu);
        Assert.Contains("CanOpenFolderTag(selected), ownedHeader: true", menu);
        var header = Source("MainWindow.OwnedObjectHeader.cs");
        Assert.Contains("requireUnambiguousLegalCard: folderAndTagOnly && requireUnambiguousLegalCard", header);
        Assert.Contains("if(dialog.ShowDialog()!=true || dialog.Values is not { } values || !IsCurrent()) return;", header);
        Assert.Contains("basis.Display with { Folder=values.Folder,Form=values.Form }", header);
        var reader = Source("Db/SqlServerWorkspace.ObjectHeaderCommand.cs", "GmcSmeta.Core");
        Assert.Contains("SqlServerAgreements.ReadEnabled(conn, id, tx, ct).Count > 1", reader);
    }

    [Fact]
    public void ApplicationActionHandsTheSelectedLegalDocumentToTheExistingEstimateEditor()
    {
        var card = Source("AgreementCardView.xaml.cs");
        Assert.Contains("SourceGrid.Columns.Remove(EditSourceDocumentColumn);", card);
        var action = card.Split("private void EditOwnedApplication_Click(")[1].Split("private void Back_Click(")[0];
        Assert.Contains("CanEditOwnedApplication: true", action);
        Assert.Contains("HasPendingOwnedCardOutcome", action);
        Assert.Contains("source.Document.LegalIdentity?.AgreementId != legal.Id", action);
        Assert.Contains("shown.IsCompletedContinuationOf(floor)", action);
        Assert.Contains("HasUnsavedOwnedSubject(snapshot)", action);
        var shell = Source("MainWindow.AgreementCard.cs");
        Assert.Contains("DocumentLocallyCurrent(application.Document)", shell);
        Assert.Contains("editor.RequestAgreementHeaderEdit(document, connection, nonce, application.Floor", shell);
        var editor = Source("EstimateView.ScopedContractHeader.cs");
        Assert.Contains("if (_reloadCancellation is not null) _ownedDocumentActionAfterRead = OpenWhenRead;", editor);
        Assert.Contains("visit != _scopedEstimateVisit", editor);
        Assert.Contains("var edit = CaptureTreeHeaderEdit(target, connection, nonce,", editor);
        var reload = Source("EstimateView.xaml.cs");
        Assert.Contains("if (ownedDocumentAction is not null && !token.IsCancellationRequested)", reload);
    }

    [Fact]
    public void FirstCreateSharesExactEmptyOwnerAndDefersNoTicketAfterRevocation()
    {
        var modal=Source("AgreementCardView.OwnedLegalCreate.cs");
        var owner=modal[modal.IndexOf("private bool CanCreateOwnedLegal",StringComparison.Ordinal)..
            modal.IndexOf("private void FreezeUnsubmittedLegalDraft",StringComparison.Ordinal)];
        Assert.Contains("CardSnapshotCurrent(_cardVisit,snapshot)",owner);
        Assert.Contains("_pendingPdf is null && _ownedLegalCreatePending is null",owner);
        Assert.Contains("LegalEnabled:true, RequiresLegalSelection:false, SelectedLegal:null, ScopedCursor: { IsPartial:false } cursor",owner);
        Assert.Contains("ReferenceEquals(snapshot.OwnedLegalCreateBasis,basis)",owner);
        Assert.Contains("basis.ObjectId==_objectId && basis.Epoch==cursor.ProtocolEpoch",owner);
        Assert.Contains("snapshot.LegalCards.Count==0 && snapshot.Documents.Count==0 && LegalSelectionCurrent(snapshot)",owner);
        var begin=modal[modal.IndexOf("private void BeginOwnedLegalCreate",StringComparison.Ordinal)..
            modal.IndexOf("private async void RecoverLegalCreate_Click",StringComparison.Ordinal)];
        Assert.Contains("!CanCreateOwnedLegal(snapshot)",begin);
        Assert.Contains("bool Current() => CardSnapshotCurrent(visit,snapshot) && CanCreateOwnedLegal(snapshot);",begin);
        Assert.Contains("if (!Current()) { Refuse(); return; }",begin);
        var run=modal[modal.IndexOf("private async Task RunOwnedLegalCreateAsync",StringComparison.Ordinal)..
            modal.IndexOf("private async Task ResolveOwnedLegalCreationAsync",StringComparison.Ordinal)];
        var recovery=run.IndexOf("await ResolveOwnedLegalCreationAsync(nonce,pending,visit);",StringComparison.Ordinal);
        var entry=run.IndexOf("if(basis is null || !CanCreateOwnedLegal(snapshot))",StringComparison.Ordinal);
        var prepare=run.IndexOf("SqlWriteExecutor.Prepare(command.Intent,adapter)",StringComparison.Ordinal);
        var late=run.IndexOf("attempt.Command is not null && !CanCreateOwnedLegal(snapshot)",StringComparison.Ordinal);
        var queue=run.IndexOf("var queue=new ContractCellSaveQueue",StringComparison.Ordinal);
        Assert.True(recovery>=0 && entry>recovery && prepare>entry && late>prepare && queue>late);
        Assert.Contains("FreezeUnsubmittedLegalDraft();",run[entry..prepare]);
        Assert.Contains("RestoreUnsubmittedDraft();",run[late..queue]);
        Assert.Contains("var editableDraft=creating && CanCreateOwnedLegal(snapshot);",run[prepare..late]);
        Assert.Contains("SaveButton.IsEnabled=creating ? CanCreateOwnedLegal(snapshot) : CanSaveCard(snapshot);",run[prepare..late]);
        Assert.Contains("NewLegalButton.IsEnabled=!_ownedLegalCreateDraft && _snapshot is { } createCard && CanCreateOwnedLegal(createCard);",run);
        Assert.Contains("!_ownedLegalCreateDraft && _snapshot is { } createCard && CanCreateOwnedLegal(createCard);",Source("AgreementCardView.xaml.cs"));
    }

    [Fact]
    public void SubjectSharesSelectedLegalOwnerAndRechecksAfterPreparingBeforeQueue()
    {
        var card=Source("AgreementCardView.xaml.cs");
        Assert.Contains("CanEditOwnedField(snapshot,snapshot.OwnedSubjectBasis,resolvedPdf) && LegalSelectionCurrent(snapshot);",card);
        Assert.Contains("CanEditOwnedField(snapshot,snapshot.OwnedAddressBasis,resolvedPdf) && LegalSelectionCurrent(snapshot);",card);
        Assert.Contains("Equals(LegalSelector.SelectedValue,snapshot.SelectedLegal?.Id)",card);
        Assert.Contains("snapshot.ScopedCursor?.IsCompletedContinuationOf(_scopedShellFloor?.Invoke())==true",card);
        var modal=Source("AgreementCardView.OwnedLegalCreate.cs");
        var prepare=modal.IndexOf("var prepared=SqlWriteExecutor.Prepare(command.Intent,adapter);",StringComparison.Ordinal);
        var disable=modal.IndexOf("SaveButton.IsEnabled=false;",prepare,StringComparison.Ordinal);
        var recheck=modal.IndexOf("!(subjectAttempt.IsAddress ? CanEditOwnedAddress(snapshot) : CanEditOwnedSubject(snapshot))",disable,StringComparison.Ordinal);
        var queue=modal.IndexOf("var queue=new ContractCellSaveQueue",recheck,StringComparison.Ordinal);
        Assert.True(prepare>=0 && disable>prepare && recheck>disable && queue>recheck);
        Assert.Contains("RestoreUnsubmittedDraft();",modal[recheck..queue]);
        Assert.Contains("SaveButton.IsEnabled=creating ? CanCreateOwnedLegal(snapshot) : CanSaveCard(snapshot);",modal[prepare..disable]);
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
        Assert.Contains("command.ReadConfirmedCardAsync",recovery);
        Assert.DoesNotContain("command.ReadConfirmedIdAsync",recovery);
        Assert.Contains("!ReferenceEquals(_ownedLegalCreatePending,pending)",recovery);
        Assert.Contains("legal.ObjectId!=_objectId",recovery);
        Assert.Contains("cursor.ProtocolEpoch!=command.Intent.ProtocolEpoch",recovery);
        Assert.DoesNotContain("ExecutePrepared",recovery);
        Assert.DoesNotContain("EnqueueScoped",recovery);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_legalCreateSession,command.Intent,result,journalOnly:queriedJournal)",recovery);
        Assert.Contains("!SqlWriteReceipt.IsConfirmedNonApplication(_legalCreateSession,command.Intent,result,journalOnly:false)",recovery);
        Assert.Contains("ack.RequiresScopedReconciliation(_legalCreateSession,command.Intent)",modal);
        Assert.Contains("unknown ? null : ack.ScopedResult",modal);
        Assert.Contains("reservation?.DiscardIfUnused()",modal);
        Assert.Contains("if(reservation is null || !reservation.HasQueueAdmission) RestoreUnsubmittedDraft();",modal);
        Assert.Contains("_ownedLegalCreateDraft=true;",modal);
        Assert.Contains("SaveButton.IsEnabled=true;",modal);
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
    public void CreationRetainsConfirmedReceiptWhenOriginatingVisitChanges()
    {
        var modal=Source("AgreementCardView.OwnedLegalCreate.cs");
        var dispatch=modal.IndexOf("if(!CardSnapshotCurrent(visit,snapshot) || !ReferenceEquals(basis,_ownedLegalCreateBasis)) return;",StringComparison.Ordinal);
        var pending=modal.IndexOf("_ownedLegalCreatePending=pending;",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && pending>dispatch);
        var recover=modal[modal.IndexOf("private async Task ResolveOwnedLegalCreationAsync",StringComparison.Ordinal)..];
        var retain=recover.IndexOf("_ownedLegalCreateResult=result;",StringComparison.Ordinal);
        var guard=recover.IndexOf("if(!CardVisitCurrent(visit)) return;",retain,StringComparison.Ordinal);
        var load=recover.IndexOf("if(await LoadCard(null, fresh =>",StringComparison.Ordinal);
        var publish=recover.IndexOf("CardVisitCurrent(visit) && ReferenceEquals(_ownedLegalCreatePending,pending)",StringComparison.Ordinal);
        var settle=recover.IndexOf("_ownedLegalCreatePending=null;",publish,StringComparison.Ordinal);
        Assert.True(retain>=0 && guard>retain && load>guard && publish>load && settle>publish);
        Assert.DoesNotContain("EnqueueScoped",recover);
    }

    [Fact]
    public void ExactCreationProofAndPublishedLegalCardUseTheSameSnapshot()
    {
        var reader=Source("Db/SqlServerWorkspace.AgreementCard.cs","GmcSmeta.Core");
        var snapshot=reader.IndexOf("SqlFeedSnapshot.RunOwnedSchema32Async(",StringComparison.Ordinal);
        var proof=reader.IndexOf("resolveCreatedId?.Invoke(conn, tx, cursor) ?? requestedLegalId",StringComparison.Ordinal);
        var card=reader.IndexOf("ReadAgreementCardCore(conn, objectId, legalId, \"\", tx, cursor, ct)",StringComparison.Ordinal);
        Assert.True(snapshot>=0 && proof>snapshot && card>proof);
        var command=Source("Db/SqlOwnedEmptyAgreementCreate.cs","GmcSmeta.Core");
        var confirmed=command.IndexOf("ReadConfirmedCardAsync(",StringComparison.Ordinal);
        Assert.True(confirmed>=0);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(owner,Intent,result)",command[confirmed..]);
        Assert.Contains("displayed:displayed,resolveCreatedId:(conn,tx,cursor)=>ReadExactCreatedId(conn,tx,cursor,receipt)",command[confirmed..]);
        Assert.Contains("if(original.RequiresProtectedIdentity || receipt.GeneratedIdentity is not null)",command);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),default)",command);
        Assert.DoesNotContain("SqlWriteGeneratedIds.Read(conn",command);
        Assert.Contains("SqlEmptyObjectAgreementCreate.VerifyCreated(conn,tx,original.ObjectId,id,desired)",command);
        var view=Source("AgreementCardView.xaml.cs");
        Assert.Contains("await readScopedCard()",view);
        Assert.Contains("validateReadback?.Invoke(snapshot);",view);
        Assert.Contains("_snapshot = snapshot;",view);
    }

    [Fact]
    public void EmptyObjectIsRecheckedAfterAuditButNotRequiredToRecoverAConfirmedCommit()
    {
        var command=Source("Db/SqlOwnedEmptyAgreementCreate.cs","GmcSmeta.Core");
        var audit=command.IndexOf("log.ExecuteNonQuery()",StringComparison.Ordinal);
        var proof=command.IndexOf(
            "VerifyCreated(conn,tx,original.ObjectId,createdId,desired,requireEmptyObject:true)",StringComparison.Ordinal);
        var receipt=command.IndexOf("return receipt;",StringComparison.Ordinal);
        Assert.True(audit>=0 && proof>audit && receipt>proof);
        var recovery=command[command.IndexOf("private long ReadExactCreatedId(",StringComparison.Ordinal)..];
        Assert.Contains("VerifyCreated(conn,tx,original.ObjectId,id,desired)",recovery);
        Assert.DoesNotContain("requireEmptyObject:true",recovery);
    }

    [Fact]
    public void FirstLegalCreationChecksNativeRowsAfterTheJournalBeforeReturningSuccess()
    {
        var command=Source("Db/SqlOwnedEmptyAgreementCreate.cs","GmcSmeta.Core");
        var journal=command.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var terminalMarker=command.IndexOf("ReadCreatedId(conn,tx,original.ObjectId,intent.OperationId)",StringComparison.Ordinal);
        var terminalCard=command.IndexOf(
            "VerifyCreated(conn,tx,original.ObjectId,createdId,desired,requireEmptyObject:true)",StringComparison.Ordinal);
        Assert.True(journal>=0 && terminalMarker>journal && terminalCard>journal,
            "The original marker and all native values must be checked after the final journal DML.");
        var executor=Source("Db/SqlWriteExecutor.cs","GmcSmeta.Core");
        var dispatch=executor.IndexOf("legalCreate.ApplyAndRecord(conn, tx, intent)",StringComparison.Ordinal);
        var fallback=executor.IndexOf("receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && dispatch<fallback,"The owned creation must bypass generic journaling.");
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
