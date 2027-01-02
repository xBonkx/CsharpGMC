namespace GmcSmeta.Core.Tests;

public sealed class AgreementPdfHistorySourceTests
{
    private static string ReadSource(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName,"GmcSmeta.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName,relative));
    }

    [Fact]
    public void HistoryReadAndSelectedOpenStayWithinSameLegalObjectAndRevision()
    {
        var sql = ReadSource("src/GmcSmeta.Core/Db/SqlServerAgreementFiles.cs");
        Assert.Contains("a.id=@id AND a.object_id=@object AND a.archived=0 AND o.archived=0",sql);
        Assert.Contains("AND f.role=N'signed_contract' AND f.signed=1 AND (@file IS NULL OR f.id=@file)",sql);
        Assert.Contains("AgreementPdfIntegrity.Verify(path,hash);",sql);
        Assert.Contains("before != SqlServerDatabase.Revision(conn)",sql);
        Assert.Contains("CaptureOwnedHistoryAsync",sql);
        Assert.Contains("VerifySelectedOwnedSchema32Async",sql);
        Assert.Contains("ReadVerifiedFile(conn,tx",sql);
        Assert.Contains("if (before.File != selected || after.File != selected)",sql);
        Assert.Contains("SqlFeedSnapshot.CaptureSchema32ReadCursor",sql);
        Assert.Contains("AgreementPdfIntegrity.Verify(selected.Path,Convert.FromHexString(selected.Hash!))",sql);
        var owned = sql[sql.IndexOf("internal static async Task<string> VerifySelectedOwnedSchema32Async",StringComparison.Ordinal)..];
        owned = owned[..owned.IndexOf("internal static string IsolatedSignedFolder",StringComparison.Ordinal)];
        Assert.DoesNotContain("SqlServerDatabase.Revision",owned);
        Assert.DoesNotContain("SqlServerDatabase.Open(",owned);
        Assert.True(owned.IndexOf("var before = await ReadSelected(original.Cursor)",StringComparison.Ordinal) <
            owned.IndexOf("AgreementPdfIntegrity.Verify(selected.Path",StringComparison.Ordinal));
        Assert.True(owned.IndexOf("AgreementPdfIntegrity.Verify(selected.Path",StringComparison.Ordinal) <
            owned.IndexOf("var after = await ReadSelected(before.Cursor)",StringComparison.Ordinal));
        var card = ReadSource("src/GmcSmeta.Core/Db/SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("ReadSigned(conn, objectId, selected.Id)",card);
        Assert.Contains("SignedLegalFiles = signedFiles",card);
        var ui = ReadSource("src/GmcSmeta.App/AgreementCardView.Legal.cs");
        Assert.Contains("AgreementPdfVersionDialog.Choose",ui);
        Assert.Contains("VerifySelected(_connection",ui);
        Assert.Contains("selected is null || !Current()",ui);
        Assert.Contains("SqlServerAgreementFiles.PublishOwnedSchema32",ui);
        Assert.Contains("SqlServerAgreementFiles.VerifySelectedOwnedSchema32Async",ui);
        Assert.Contains("reservation = _pdfOrder.Reserve();",ui);
        Assert.Contains("queue.EnqueueScoped(prepared, reservation)",ui);
        Assert.Contains("reservation?.DiscardIfUnused()",ui);
        Assert.Contains("if (reservation is null || !reservation.HasQueueAdmission)",ui);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32",ui);
        Assert.Contains("ack.RequiresScopedReconciliation(_pdfSession, command.Intent)",ui);
        Assert.Contains("if (!queriedJournal && !ack.Saved && result is null)",ui);
        Assert.Contains("AttachmentFileRecovery.Disposition(result, queriedJournal)",ui);
        Assert.Contains("case AttachmentFileRecovery.Result.BeforeCommitRejected:",ui);
        Assert.Contains("case AttachmentFileRecovery.Result.FencedKeepCopies:",ui);
        Assert.Contains("AttachmentFileRecovery.Disposition(result, queriedJournal: true)",ui);
        Assert.Contains("throw new InvalidOperationException(\"Исход записи PDF не подтверждён.\");",ui);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_pdfSession",ui);
        Assert.Contains("RecoverPdf_Click",ui);
        Assert.Contains("AssessConfirmedReadback",ui);
        Assert.Contains("pending.Published.Path",ui);
        Assert.Contains("catch (Exception error) when (_scopedNonce is not null && _pendingPdf is { } unresolved)",ui);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_pdfSession, unresolved.Intent, result)",ui);
        Assert.Contains("unresolved.Published.Path",ui);
        var host=ReadSource("src/GmcSmeta.App/AgreementCardView.xaml.cs");
        Assert.Contains("SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async",host);
        Assert.Contains("LegacyCardCurrent() => _scopedNonce is null && IsLoaded",host);
        var edit=host[host.IndexOf("private void EditDocument_Click",StringComparison.Ordinal)..
            host.IndexOf("private void Back_Click",StringComparison.Ordinal)];
        Assert.Contains("if (!LegacyCardCurrent() || _saving || _loadingCard",edit);
        Assert.Contains("_pendingPdf is not null",host);
        Assert.Contains("ShowOwnedPdfCard",host);
        Assert.Contains("validateReadback?.Invoke(snapshot)",host);
        Assert.Contains("host.ShowDialog();",host);
        Assert.True(host.IndexOf("validateReadback?.Invoke(snapshot)",StringComparison.Ordinal) <
            host.IndexOf("_snapshot = snapshot",StringComparison.Ordinal));
    }

    [Fact]
    public void PdfButtonsUseSameExactContextAsTheExistingHandlers()
    {
        var xaml=ReadSource("src/GmcSmeta.App/AgreementCardView.xaml");
        Assert.Contains("x:Name=\"AddLegalPdfButton\" IsEnabled=\"False\"",xaml);
        Assert.Contains("x:Name=\"OpenLegalPdfButton\" IsEnabled=\"False\"",xaml);
        var ui=ReadSource("src/GmcSmeta.App/AgreementCardView.Legal.cs");
        Assert.Contains("snapshot is { LegalEnabled: true, RequiresLegalSelection: false, SelectedLegal: not null }",ui);
        var context = ui[ui.IndexOf("private bool HasLegalPdfContext(", StringComparison.Ordinal)..
            ui.IndexOf("private bool CanOpenLegalPdf(", StringComparison.Ordinal)].ReplaceLineEndings("\n");
        Assert.Contains("(_scopedNonce is null\n" +
            "            ? Equals(LegalSelector.SelectedValue, snapshot.SelectedLegal?.Id)\n" +
            "            : snapshot.ScopedPdfHistory is not null && LegalSelectionCurrent(snapshot));", context);
        Assert.Contains("HasLegalPdfContext(snapshot) && snapshot.SignedLegalFiles.Count != 0",ui);
        Assert.Contains("AddLegalPdfButton.IsEnabled = HasLegalPdfContext(snapshot);",ui);
        Assert.Contains("OpenLegalPdfButton.IsEnabled = CanOpenLegalPdf(snapshot);",ui);
        var selector = ui.IndexOf("LegalSelector.SelectedValue = snapshot.SelectedLegal?.Id;",StringComparison.Ordinal);
        Assert.True(selector < ui.IndexOf("AddLegalPdfButton.IsEnabled = HasLegalPdfContext(snapshot);",StringComparison.Ordinal));
        Assert.True(selector < ui.IndexOf("OpenLegalPdfButton.IsEnabled = CanOpenLegalPdf(snapshot);",StringComparison.Ordinal));
        Assert.Contains("if (!HasLegalPdfContext(snapshot)) return;",ui);
        Assert.Contains("!CanOpenLegalPdf(snapshot)) return;",ui);
    }

    [Fact]
    public void MultipleFileSelectionHasNoImplicitOpenOrWrites()
    {
        var dialog = ReadSource("src/GmcSmeta.App/AgreementPdfVersionDialog.cs");
        Assert.Contains("IsCancel = true",dialog);
        Assert.Contains("IsEnabled = false",dialog);
        Assert.DoesNotContain("SelectedIndex = 0",dialog);
        Assert.DoesNotContain("IsDefault = true",dialog);
        Assert.Contains("if (list.SelectedItem is not SqlServerAgreementFiles.SignedFile selected) return;",dialog);
        Assert.True(dialog.IndexOf("chosen = selected;",StringComparison.Ordinal) <
            dialog.IndexOf("dialog.DialogResult = true;",StringComparison.Ordinal));
        Assert.Contains("return dialog.ShowDialog() == true ? chosen : null;",dialog);
        Assert.DoesNotContain("SqlServerDatabase.Open",dialog);
        Assert.DoesNotContain("Process.Start",dialog);
    }

    [Fact]
    public void DemoSignedPdfUsesPrivateAgreementFolder()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var first=GmcSmeta.Core.Db.SqlServerAgreementFiles.IsolatedSignedFolder(root,12);
        Assert.Equal(Path.Combine(root,"workspace","signed-agreements","12"),first);
        Assert.NotEqual(first,GmcSmeta.Core.Db.SqlServerAgreementFiles.IsolatedSignedFolder(root,13));
        Assert.Throws<ArgumentOutOfRangeException>(()=>
            GmcSmeta.Core.Db.SqlServerAgreementFiles.IsolatedSignedFolder(root,0));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void DemoAuxiliaryWritersUseProfileGuardAtPublication()
    {
        var agreement=ReadSource("src/GmcSmeta.Core/Db/SqlServerAgreementFiles.cs");
        Assert.Contains("IsolatedProfile.ProfilePath(path);",agreement);
        Assert.Contains("IsolatedProfile.ProfilePath(destination)",agreement);
        Assert.Contains("IsolatedSignedFolder(",agreement);
        Assert.Contains("using(var conn=SqlServerDatabase.Open(connection))",agreement);
        Assert.Contains("objectFolder=SqlServerWorkspace.ReadObject(conn,objectId).Folder;",agreement);
        Assert.Contains("PublishPdf(agreementId,sourceFile,folder,pdf=>",agreement);
        Assert.Contains("SqlServerWorkspace.CheckRevision(conn,tx,expectedRevision);",agreement);
        Assert.Contains("CheckOwner(conn,tx,agreementId,objectId,objectFolder);",agreement);
        Assert.Contains("commitAttempted=true;",agreement);
        Assert.Contains("catch(Exception error) when(commitAttempted)",agreement);
        var publication=agreement[agreement.IndexOf("internal static void PublishPdf",StringComparison.Ordinal)..];
        publication=publication[..publication.IndexOf("private static string ReadActiveFolder",StringComparison.Ordinal)];
        var handle=publication.IndexOf("output=new FileStream",StringComparison.Ordinal);
        var hash=publication.IndexOf("AgreementPdfIntegrity.ReadHash(output)",StringComparison.Ordinal);
        var submit=publication.IndexOf("register(new PublishedPdf",StringComparison.Ordinal);
        var retain=publication.IndexOf("retainFile=true;",StringComparison.Ordinal);
        var cleanup=publication.IndexOf("AttachmentFileRecovery.FinishCopies(",StringComparison.Ordinal);
        Assert.True(handle>=0 && hash>handle && submit>hash && retain>submit && cleanup>retain);
        Assert.Contains("FileAccess.ReadWrite,FileShare.None",publication);
        Assert.Contains("retainFile=error is RegistrationUnconfirmedException or RegistrationFencedException",publication);
        Assert.Contains("failure=createAttempted && output is null ? new IOException(",publication);
        Assert.Contains("output is null ? [] : [destination],retainFile,failure",publication);
        Assert.Contains("ExceptionDispatchInfo.Capture(failure).Throw()",publication);
        Assert.Contains("throw new RegistrationFencedException(pdf.Path)",agreement);
        Assert.Contains("FileMode.CreateNew",agreement);
        Assert.Contains("input.CopyTo(output);",agreement);
        Assert.Contains("output.Flush(flushToDisk:true)",agreement);
        Assert.Contains("OUTPUT INSERTED.id INTO @made",agreement);
        Assert.Contains("PublishOwnedSchema32",agreement);
        Assert.Contains("SqlWriteReceipt.IsConfirmed",agreement);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(session,command.Intent,result,journalOnly:false)",agreement);
        Assert.Contains("AttachmentFileRecovery.Disposition(result, queriedJournal:false)",agreement);
        var scoped=ReadSource("src/GmcSmeta.Core/Db/SqlAgreementPdfRegisterCommand.cs");
        Assert.Contains("SqlServerAgreementFiles.ApplyRegistration",scoped);
        Assert.DoesNotContain("BumpPositionRevision",scoped);
        Assert.DoesNotContain("LockRevision",scoped);
        var docx=ReadSource("src/GmcSmeta.App/DocxTemplateParity.cs");
        Assert.Contains("IsolatedProfile.ProfilePath(candidate)",docx);
        var backup=ReadSource("src/GmcSmeta.Core/Db/BackupPilotPackage.cs");
        Assert.Contains("IsolatedArchivePaths.EnumerateProfileFiles(source)",backup);
        Assert.Contains("IsolatedProfile.ProfilePath(target)",backup);
        Assert.Contains("IsolatedArchivePaths.DeleteProfileTree(staging)",backup);
    }


    [Fact]
    public void ScopedPdfProofBindsContentOwnerAndFolderAndIsolatesAgreements()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        var cursor = new GmcSmeta.Core.Db.SqlWriteFeedCursor(Guid.NewGuid(), 10, 2, 1);
        var root = Path.Combine(Path.GetTempPath(), "s1-agreement-proof-"+Guid.NewGuid().ToString("N"));
        var basis = new GmcSmeta.Core.Db.SqlServerAgreementFiles.ScopedOriginal(7, 1, root, cursor);
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        GmcSmeta.Core.Db.SqlAgreementPdfRegisterCommand Command(GmcSmeta.Core.Db.SqlServerAgreementFiles.ScopedOriginal o, string hash) =>
            GmcSmeta.Core.Db.SqlAgreementPdfRegisterCommand.Create(cs, nonce, o,
                new("scan.pdf", Path.Combine(GmcSmeta.Core.Db.SqlServerAgreementFiles.OwnedSignedFolder(cs, nonce, o), "scan.pdf"), hash),
                operation, session);
        var first = Command(basis, new string('A', 64));
        var different = Command(basis, new string('B', 64));
        var other = Command(basis with { AgreementId = 8 }, new string('A', 64));
        Assert.NotEqual(first.Intent.RequestFingerprint, different.Intent.RequestFingerprint);
        Assert.NotEqual(first.Intent.RequestFingerprint, Command(basis with { ObjectId = 2 }, new string('A', 64)).Intent.RequestFingerprint);
        var scope = GmcSmeta.Core.Db.SqlWriteExecutor.Prepare(first.Intent, first).DomainScope;
        Assert.True(scope.ConflictsWith(GmcSmeta.Core.Db.SqlWriteExecutor.Prepare(different.Intent, different).DomainScope));
        Assert.False(scope.ConflictsWith(GmcSmeta.Core.Db.SqlWriteExecutor.Prepare(other.Intent, other).DomainScope));
        GmcSmeta.Core.Db.SqlWriteScopePlan ObjectEdit(long id) => new([
            new(new(GmcSmeta.Core.Db.SqlWriteEntity.Object,id,GmcSmeta.Core.Db.SqlWriteScopeRole.Identity),
                GmcSmeta.Core.Db.SqlWriteLockMode.Exclusive)]);
        Assert.True(scope.ConflictsWith(ObjectEdit(basis.ObjectId)));
        Assert.False(scope.ConflictsWith(ObjectEdit(basis.ObjectId + 1)));
        Assert.Throws<ArgumentException>(() => Command(basis, "bad"));
        Assert.Throws<ArgumentException>(() => GmcSmeta.Core.Db.SqlAgreementPdfRegisterCommand.Create(cs, nonce, basis,
            new("scan.pdf", Path.Combine(root, "scan.pdf"), new string('A', 64)), operation, session));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void ScopedCardAndPdfReadUseOneSnapshotAndExactRecheckWithoutGlobalRevision()
    {
        var card=ReadSource("src/GmcSmeta.Core/Db/SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("ReadAgreementCardOwnedSchema32Async",card);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async",card);
        Assert.Contains("ReadAgreementCardCore(conn, objectId, legalId, \"\", tx, cursor, ct)",card);
        Assert.Contains("Workspace.ReadObjectDocumentMetadata(conn, objectId, tx, token)",card);
        Assert.Contains("ReadObject(conn, objectId, tx)",card);
        Assert.Contains("SqlServerAgreements.ReadEnabled(conn, objectId, tx, token)",card);
        Assert.Contains("ScopedPdfHistory = pdfHistory",card);
        Assert.Contains("SqlServerAgreementFiles.CaptureHistory(conn, tx, objectId, selected.Id, cursor, token)",card);
        var pdf=ReadSource("src/GmcSmeta.Core/Db/SqlServerAgreementFiles.cs");
        Assert.Contains("CaptureSchema32ReadCursor(conn,tx,ct,displayed)",pdf);
        Assert.Contains("await ReadSelected(original.Cursor)",pdf);
        Assert.Contains("await ReadSelected(before.Cursor)",pdf);
        var command=ReadSource("src/GmcSmeta.Core/Db/SqlAgreementPdfRegisterCommand.cs");
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result)",command);
        Assert.Contains("RequireReadback",command);
        var journal = command.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt);",StringComparison.Ordinal);
        var terminal = command.IndexOf("SqlServerAgreementFiles.RequireRegisteredPdf(conn,tx,agreementId,inserted);",StringComparison.Ordinal);
        var remember = command.IndexOf("RememberTerminalRegistration(inserted);",StringComparison.Ordinal);
        Assert.True(journal >= 0 && terminal > journal && remember > terminal);
        Assert.Contains("Volatile.Read(ref terminalRegistration)",command);
        Assert.Contains("Interlocked.CompareExchange(ref terminalRegistration, inserted, null)",command);
    }

    [Fact]
    public void ReenteringThePdfCardRepaintsTheExistingRecoveryControlWithoutReplayOrReread()
    {
        var host=ReadSource("src/GmcSmeta.App/AgreementCardView.xaml.cs");
        var ui=ReadSource("src/GmcSmeta.App/AgreementCardView.Legal.cs");
        var scopedHost = host[host.IndexOf("if (_scopedNonce is not null)",StringComparison.Ordinal)..
            host.IndexOf("else SourceGrid.Columns.Remove(EditOwnedApplicationColumn)",StringComparison.Ordinal)];
        Assert.Contains("Loaded += (_, _) => UpdatePdfRecovery();",scopedHost);
        var paint=ui[ui.IndexOf("private void UpdatePdfRecovery",StringComparison.Ordinal)..
            ui.IndexOf("private async void RecoverPdf_Click",StringComparison.Ordinal)];
        Assert.Contains("var visit = _cardVisit;",paint);
        Assert.Contains("CardVisitCurrent(visit) && ReferenceEquals(_pendingPdf, pending)",paint);
        Assert.True(paint.Split("if (!Current()) return;",StringSplitOptions.None).Length >= 4);
        Assert.Contains("RecoverPdfButton.IsEnabled = !_saving && _pendingPdf is not null;",paint);
        Assert.DoesNotContain("ReconcileOwnedSchema32",paint);
        Assert.DoesNotContain("LoadCard(",paint);
        Assert.DoesNotContain("EnqueueScoped",paint);
    }

    [Fact]
    public void ConfirmedPdfReadbackRestoresIndependentSubjectAdmissionBeforeReleasingTheCurrentVisit()
    {
        var ui=ReadSource("src/GmcSmeta.App/AgreementCardView.Legal.cs");
        var start=ui.IndexOf("private bool CompletePdfReadback",StringComparison.Ordinal);
        Assert.True(start>=0,"PDF completion needs a common exact visit/readback release for both ACK paths.");
        var settle=ui[start..ui.IndexOf("private static string ConfirmedPdfReadbackStatus",start,StringComparison.Ordinal)];
        var admission=settle.IndexOf("SaveButton.IsEnabled",StringComparison.Ordinal);
        var release=settle.IndexOf("ClearPendingPdf();",StringComparison.Ordinal);
        Assert.Contains("CanEditOwnedSubject(snapshot, pending)",settle);
        Assert.Contains("SaveButton.IsEnabled = CanSaveCard(snapshot, pending);",settle);
        Assert.Contains("ReferenceEquals(_pendingPdf, pending)",settle);
        Assert.Contains("CardSnapshotCurrent(visit, snapshot)",settle);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_pdfSession, pending.Intent, result)",settle);
        Assert.Contains("ReferenceEquals(cursor, _lastPublishedCardCursor)",settle);
        Assert.Contains("Equals(LegalSelector.SelectedValue, legal.Id)",settle);
        Assert.True(admission>=0 && release>admission);
        Assert.Contains("if (!Current()) return false;",settle[admission..release]);
        Assert.Contains("CompletePdfReadback(visit, ownedPdf)",ui);
        Assert.Contains("CompletePdfReadback(visit, pending)",ui);
    }

    [Fact]
    public void ConfirmedPdfIsRetainedUntilSuccessfulExactCardReadback()
    {
        var host=ReadSource("src/GmcSmeta.App/AgreementCardView.xaml.cs");
        var ui=ReadSource("src/GmcSmeta.App/AgreementCardView.Legal.cs");
        Assert.Contains("_pendingPdfResult is null || validateReadback is null",host);
        Assert.Contains("Dispatcher.InvokeAsync(() => SubmitPdfAsync(command, visit, snapshot))",ui);
        Assert.Contains("await queue.EnqueueScoped(prepared, reservation)",ui);
        Assert.Contains("await queue.SealScopedAndDrainAsync()",ui);
        Assert.Contains("_pendingPdfResult = result; // keep exact receipt until readback",ui);
        Assert.Contains("var result = _pendingPdfResult ?? await Task.Run",ui);
        Assert.Contains("if (await LoadCard(legalId, verify) && CardVisitCurrent(visit))",ui);
        Assert.Contains("if (confirmed && !CompletePdfReadback(visit, pending)) return;",ui);
        Assert.Contains("ConfirmedPdfReadbackStatus(verdict, pending.Published.Path)",ui);
        Assert.Contains("PdfReadback.PhysicalIdentityUnproven",ui);
        Assert.Contains("PDF подтверждён журналом, но исходная строка файла не подтверждена.",ui);
        Assert.Contains("Повторите сверку записи PDF",ui);
        Assert.DoesNotContain("File.Delete",ui);
    }

    [Fact]
    public void PdfModalPinsOriginalVisitAndSnapshotUntilDispatchOrPublication()
    {
        var ui=ReadSource("src/GmcSmeta.App/AgreementCardView.Legal.cs");
        Assert.Contains("CardVisitCurrent(visit) && ReferenceEquals(snapshot, _snapshot)",ui);
        var add=ui[ui.IndexOf("private async void LegalPdf_Add",StringComparison.Ordinal)..
            ui.IndexOf("private async Task<SqlWriteExecutionResult> SubmitPdfAsync",StringComparison.Ordinal)];
        var stages=new[]
        {
            "var visit = _cardVisit;",
            "dialog.ShowDialog(Window.GetWindow(this))",
            "if (!CardSnapshotCurrent(visit, snapshot)",
            "!HasLegalPdfContext(snapshot)",
            "Fields.IsEnabled = SaveButton.IsEnabled = false;",
            "if (!CardSnapshotCurrent(visit, snapshot) || !HasLegalPdfContext(snapshot)) return;",
            "SubmitPdfAsync(command, visit, snapshot)",
            "SqlWriteReceipt.IsConfirmed(_pdfSession, pending.Intent, result)",
            "if (!CardVisitCurrent(visit)) return;",
            "await LoadCard(legal.Id, verify) && CardVisitCurrent(visit)",
            "CompletePdfReadback(visit, ownedPdf)"
        };
        var next=0;
        foreach(var stage in stages)
        {
            var index=add.IndexOf(stage,next,StringComparison.Ordinal);
            Assert.True(index>=0,stage);
            next=index+stage.Length;
        }
        var submit=ui[ui.IndexOf("private async Task<SqlWriteExecutionResult> SubmitPdfAsync",StringComparison.Ordinal)..
            ui.IndexOf("private void UpdatePdfRecovery",StringComparison.Ordinal)];
        const string preSubmit = "!CardSnapshotCurrent(visit, snapshot) || !HasLegalPdfContext(snapshot) || !_saving || _pendingPdf is not null";
        Assert.Contains(preSubmit,submit);
        Assert.True(submit.IndexOf(preSubmit,StringComparison.Ordinal)<
            submit.IndexOf("SqlWriteExecutor.Prepare",StringComparison.Ordinal));
        Assert.Contains("return new(SqlWriteExecutionState.Rejected, errorType: \"OwnerChanged\");",submit);
        var open=ui[ui.IndexOf("private async void LegalPdf_Open",StringComparison.Ordinal)..
            ui.IndexOf("private void LegalCompany_Changed",StringComparison.Ordinal)];
        Assert.Contains("bool Current() => CardSnapshotCurrent(visit, snapshot) && CanOpenLegalPdf(snapshot);",open);
        Assert.True(open.IndexOf("if (selected is null || !Current()) return;",StringComparison.Ordinal) <
            open.IndexOf("await SqlServerAgreementFiles.VerifySelectedOwnedSchema32Async",StringComparison.Ordinal));
        Assert.Contains("if (Current())\n                System.Diagnostics.Process.Start",open.Replace("\r\n","\n"));
        Assert.Contains("Fields.IsEnabled = true;\n                    if (Current())\n                        SaveButton.IsEnabled = CanSaveCard(snapshot);",open.Replace("\r\n","\n"));
        Assert.Contains("if (!Current() && CardSnapshotCurrent(visit, snapshot))\n                        Fields.IsEnabled = SaveButton.IsEnabled = false;",open.Replace("\r\n","\n"));
        Assert.DoesNotContain("SaveButton.IsEnabled = _scopedNonce is null",open);
        var host=ReadSource("src/GmcSmeta.App/AgreementCardView.xaml.cs");
        Assert.Contains("!snapshot.RequiresLegalSelection && (LegacyCardCurrent() || CanEditOwnedSubject(snapshot, resolvedPdf) ||",host);
        Assert.Contains("CanEditOwnedAddress(snapshot, resolvedPdf) || CanEditCompany(snapshot, resolvedPdf) || CanEditOwnedDate(snapshot,resolvedPdf));",host);
        var recovery=ui[ui.IndexOf("private async void RecoverPdf_Click",StringComparison.Ordinal)..
            ui.IndexOf("private static string ConfirmedPdfReadbackStatus",StringComparison.Ordinal)];
        Assert.True(recovery.IndexOf("if (confirmed) _pendingPdfResult = result;",StringComparison.Ordinal)<
            recovery.IndexOf("if (!CardVisitCurrent(visit)) return;",recovery.IndexOf("if (confirmed) _pendingPdfResult = result;",StringComparison.Ordinal),StringComparison.Ordinal));
        Assert.DoesNotContain("EnqueueScoped",recovery);
        var reconcile=recovery.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32",StringComparison.Ordinal);
        var fence=recovery.IndexOf("if (!CardVisitCurrent(visit) || !ReferenceEquals(_pendingPdf, pending)) return;",reconcile,StringComparison.Ordinal);
        var confirmed=recovery.IndexOf("var confirmed = SqlWriteReceipt.IsConfirmed",StringComparison.Ordinal);
        Assert.True(reconcile>=0 && fence>reconcile && confirmed>fence);
    }

    [Fact]
    public void SyntheticPdfStorageDoesNotShareTechnicalAttachmentPartition()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string nonce = "abcdef0123456789abcdef0123456789";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        var cursor = new GmcSmeta.Core.Db.SqlWriteFeedCursor(Guid.NewGuid(),10,2,1);
        var unc = @"\\s1-fixture.invalid\never-open";
        var original = new GmcSmeta.Core.Db.SqlServerAgreementFiles.ScopedOriginal(7,1,unc,cursor);
        var pdf = GmcSmeta.Core.Db.SqlServerAgreementFiles.OwnedSignedFolder(cs,nonce,original);
        var attachment = GmcSmeta.Core.Db.SqlServerAttachments.StorageFolder(cs,7,unc);
        Assert.NotEqual(attachment,pdf);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(attachment)!,"Соглашения","7"),pdf);
        var source=ReadSource("src/GmcSmeta.Core/Db/SqlServerAgreementFiles.cs");
        Assert.Contains("displayed:original.Cursor",source);
        Assert.Contains("CaptureSchema32ReadCursor(conn,tx,ct,displayed)",source);
    }
}
