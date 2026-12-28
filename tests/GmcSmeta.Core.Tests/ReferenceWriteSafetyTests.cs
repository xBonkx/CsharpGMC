using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ReferenceWriteSafetyTests
{
    private static string Source(string relative)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", relative));
    }

    [Theory]
    [InlineData("CompanyWindow", "SaveCompany", "DeleteCompany", "ReadCompanies")]
    [InlineData("TagsWindow", "SaveTag", "DeleteTag", "ReadTags")]
    public void ReferenceWritesHoldExclusiveOperationAndDisplayedRevision(string window, string save, string delete, string read)
    {
        var all = Source("GmcSmeta.App/WorkspaceReferenceWindows.cs");
        var start = all.IndexOf(window=="CompanyWindow"?"public sealed partial class CompanyWindow":"public sealed class "+window,StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = all.IndexOf("public sealed class ", start + 1, StringComparison.Ordinal);
        var source = end < 0 ? all[start..] : all[start..end];
        Assert.Equal(4, source.Split("_operation.TryEnter(this)").Length - 1);
        Assert.Contains("if (_operation.IsBusy && _readCancellation is null) { e.Cancel = true; return; }", source);
        Assert.Contains("_readCancellation?.Cancel();", source);
        Assert.Contains("await LoadCoreAsync(selectId, cancellation.Token)", source);
        Assert.Contains("if (_closed || token.IsCancellationRequested) return;", source);
        Assert.Contains("if (!_closed && !token.IsCancellationRequested) WorkspaceWindowUi.Error", source);
        Assert.Contains("var revision = _revision;", source);
        Assert.Contains(save + "(_connectionString,", source);
        Assert.Contains(delete + "(", source);
        Assert.Contains("await LoadCoreAsync(saved);", source);
        Assert.Contains("SqlServerWorkspaceNavigation." + read + "(conn, token)", source);
        Assert.Contains("string.IsNullOrWhiteSpace(before)", source);
        Assert.DoesNotContain("MessageBoxButton.YesNo, MessageBoxImage.Warning)", source);
        Assert.Contains("Запись не подтверждена.", source);
        var nav = Source("GmcSmeta.App/MainWindow.Navigation.cs");
        Assert.Contains("!_startupClosed && ScopedShellNonce is null && SqlWritesEnabled", nav);
        Assert.Contains("connection == _sqlConnectionString", nav);
        Assert.Contains(window == "CompanyWindow"
            ? "new CompanyWindow(connection, () => LegacyReferenceCurrent(connection))"
            : "new TagsWindow(connection, nonce, () => LegacyReferenceCurrent(connection),", nav);
        Assert.Contains("_legacyAdmission = legacyAdmission;", source);
        Assert.Contains("if (LegacyAdmissionCurrent && !string.IsNullOrWhiteSpace(_revision)) return true;", source);
        Assert.Contains("if (!LegacyAdmissionCurrent || revision != _revision || _editingId != item.Id) return;", source);
        Assert.Contains("if (!LegacyAdmissionCurrent) return;", source);
        Assert.Contains("_legacyAdmission?.Invoke() ?? MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString)", source);
        var write = source.IndexOf("SqlServerWorkspaceReferenceWrites." + save, StringComparison.Ordinal);
        Assert.True(write >= 0);
        var saveGuard = source.LastIndexOf("if (!LegacyAdmissionCurrent) return;", write, StringComparison.Ordinal);
        Assert.True(saveGuard >= 0 && saveGuard < write);
        var deleteWrite = source.IndexOf("SqlServerWorkspaceReferenceWrites." + delete, StringComparison.Ordinal);
        Assert.True(deleteWrite >= 0);
        var deleteGuard = source.LastIndexOf("if (!LegacyAdmissionCurrent || revision != _revision || _editingId != item.Id) return;", deleteWrite, StringComparison.Ordinal);
        Assert.True(deleteGuard >= 0 && deleteGuard < deleteWrite);

        // A dispatched legacy write consumes its displayed basis before awaiting SQL.
        // LoadCoreAsync may return immediately if the shell loses admission.
        foreach (var (guard, call) in new[] { (saveGuard, write), (deleteGuard, deleteWrite) })
        {
            var worker = source.LastIndexOf("await Task.Run", call, StringComparison.Ordinal);
            var invalidate = source.LastIndexOf("_revision = \"\";", call, StringComparison.Ordinal);
            Assert.True(guard < invalidate && invalidate < worker && worker < call);
        }
        var load = source.IndexOf("private async Task LoadCoreAsync", StringComparison.Ordinal);
        var readWorker = source.IndexOf("var tuple = await Task.Run", load, StringComparison.Ordinal);
        var denied = window == "CompanyWindow"
            ? "if (!LegacyAdmissionCurrent) { _revision = \"\"; return; }"
            : "if (_scopedNonce is null && !LegacyAdmissionCurrent) { _revision = \"\"; return; }";
        Assert.Equal(2, source[load..readWorker].Split(denied).Length - 1);
        var afterRead = source.IndexOf("if (_closed || token.IsCancellationRequested) return;", readWorker, StringComparison.Ordinal);
        var publishGuard = source.IndexOf("if (!LegacyAdmissionCurrent) return;", afterRead, StringComparison.Ordinal);
        var publish = source.IndexOf(window == "CompanyWindow" ? "_revision = tuple.Revision;" :
            "PublishTagRows(tuple.Rows, tuple.Revision, selectId);", publishGuard, StringComparison.Ordinal);
        Assert.True(readWorker < afterRead && afterRead < publishGuard && publishGuard < publish);
        Assert.Contains("if (LegacyAdmissionCurrent && !string.IsNullOrWhiteSpace(_revision)) return true;\n        _revision = \"\";", source.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData(null, "{}", false)]
    [InlineData("{\"round_rows\":true}", "{\"round_rows\":true}", false)]
    [InlineData("{\"round_rows\":true}", "{\"round_rows\":false}", true)]
    [InlineData("{\"round_rows\":true,\"round_rows\":false}", "{\"round_rows\":false}", true)]
    [InlineData("{\"vat_top\":true,\"vat_top\":false}", "{\"vat_top\":false}", true)]
    [InlineData("{\"vat_top\":false,\"vat_top\":true}", "{\"vat_top\":true}", false)]
    public void NormalizingTagRulesCannotSilentlyChangeHistoricalMoney(string? before, string after, bool changes)
    {
        Assert.Equal(changes, SqlServerWorkspaceReferenceWrites.ChangesTagRuleSemantics(
            before, SqlServerWorkspaceReferenceWrites.NormalizeRules(after)));
    }

    [Fact]
    public void FinancialTagRulesProtectSignedActsIndependentlyOfContractSignature()
    {
        var source = Source("GmcSmeta.Core/Db/SqlServerWorkspaceReferenceWrites.cs");
        var update = source[source.IndexOf("internal static TagValues ApplyTagUpdate",StringComparison.Ordinal)..];
        var protection = update.IndexOf("RequireUnchangedSignedTagRules(conn, tx, before, desired)",StringComparison.Ordinal);
        Assert.True(protection >= 0 && protection < update.IndexOf("UPDATE dbo.tags SET ",StringComparison.Ordinal));
        var guard = source[source.IndexOf("internal static void RequireUnchangedSignedTagRules(",StringComparison.Ordinal)..];
        Assert.Contains("FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)", guard);
        Assert.Contains("c.form=@key AND (c.locked=1 OR EXISTS", guard);
        Assert.Contains("FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK)", guard);
        Assert.Contains("a.contract_id=c.id AND (a.signed IS NULL OR a.signed<>0)", guard);
        Assert.Contains("if (!ChangesTagRuleSemantics(before.Rules, desired.Rules)) return;",guard);
        var scoped = Source("GmcSmeta.Core/Db/SqlTagUpdateCommand.cs");
        var journal = scoped.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, updatedReceipt)", StringComparison.Ordinal);
        var terminal = scoped.IndexOf("RequireUnchangedSignedTagRules(conn, tx, original, desired)", StringComparison.Ordinal);
        Assert.True(journal >= 0 && terminal > journal && terminal < scoped.IndexOf("return updatedReceipt;", StringComparison.Ordinal));
    }

    [Fact]
    public void SavedLogoPreviewRunsOnWorkerAndIgnoresSupersededSelection()
    {
        var source = Source("GmcSmeta.App/WorkspaceReferenceWindows.cs");
        var preview = source[source.IndexOf("private async Task RenderLogoAsync()", StringComparison.Ordinal)..
            source.IndexOf("private async Task PickLogoAsync()", StringComparison.Ordinal)];
        Assert.Contains("await Task.Run", preview);
        Assert.Contains("bitmap.DecodePixelWidth = 500", preview);
        Assert.Contains("bitmap.Freeze()", preview);
        Assert.Contains("if (!_closed && ReferenceEquals(_logo, bytes))", preview);
        Assert.Contains("_logoView.Source = preview;", preview);
        Assert.DoesNotContain("_logo = null", preview);
    }

    [Fact]
    public void LogoImportUsesExclusiveWorkerAndPublishesOnlyValidatedFrozenBitmap()
    {
        var source = Source("GmcSmeta.App/WorkspaceReferenceWindows.cs");
        var start = source.IndexOf("private async Task PickLogoAsync()", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("internal static OpenFileDialog CreateLogoPicker()", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var import = source[start..end];
        const string ownerGuard = "if(_ownedCompanies is not null && !CanEditCompanyLogo()) return;";
        var initialOwner = import.IndexOf(ownerGuard, StringComparison.Ordinal);
        var lease = import.IndexOf("_operation.TryEnter(this)", StringComparison.Ordinal);
        var picker = import.IndexOf("var dialog = CreateLogoPicker();", StringComparison.Ordinal);
        var choice = import.IndexOf("if (dialog.ShowDialog(this) != true) return;", StringComparison.Ordinal);
        var worker = import.IndexOf("await Task.Run(() => ReadLogoImage(path))", StringComparison.Ordinal);
        var currentOwner = import.IndexOf(ownerGuard, worker, StringComparison.Ordinal);
        var publish = import.IndexOf("_logo = imported.Bytes", StringComparison.Ordinal);
        Assert.True(initialOwner >= 0 && lease > initialOwner && picker > lease && choice > picker &&
            worker > choice && currentOwner > worker && publish > currentOwner);
        Assert.Contains("if (operation is null) return;", import);
        Assert.Contains("_logoView.Source = imported.Bitmap;", import);
        var reader = source[source.IndexOf("internal static (byte[] Bytes, BitmapFrame Bitmap) ReadLogoImage(string path)", end, StringComparison.Ordinal)..
            source.IndexOf("private SqlServerWorkspaceNavigation.CompanyEntry? CaptureCompanyEditor(", end, StringComparison.Ordinal)];
        var open = reader.IndexOf("new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)", StringComparison.Ordinal);
        var size = reader.IndexOf("file.Length > 5_000_000", StringComparison.Ordinal);
        var allocation = reader.IndexOf("new byte[checked", StringComparison.Ordinal);
        var read = reader.IndexOf("file.ReadExactly(bytes)", StringComparison.Ordinal);
        var decode = reader.IndexOf("BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)", StringComparison.Ordinal);
        var dimensions = reader.IndexOf("bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0", StringComparison.Ordinal);
        var freeze = reader.IndexOf("bitmap.Freeze()", StringComparison.Ordinal);
        var result = reader.IndexOf("return (Bytes: bytes, Bitmap: bitmap);", StringComparison.Ordinal);
        Assert.True(open >= 0 && size > open && allocation > size && read > allocation && decode > read &&
            dimensions > decode && freeze > dimensions && result > freeze);
        Assert.Contains("new MemoryStream(bytes, writable: false)", reader);
        Assert.DoesNotContain("File.ReadAllBytes", import + reader);
    }

    [Fact]
    public void LegalCompanyReferenceIsIncludedAndDeletionChecksItBeforeDelete()
    {
        var read = Source("GmcSmeta.Core/Db/SqlServerWorkspaceNavigation.cs");
        var write = Source("GmcSmeta.Core/Db/SqlServerWorkspaceReferenceWrites.cs");
        Assert.Contains("FROM dbo.agreements WHERE company_id=c.id", read);
        Assert.Contains("SqlServerAgreements.Enabled(conn, tx)", write);
        var check = write.IndexOf("FROM dbo.agreements WITH (UPDLOCK,HOLDLOCK) WHERE company_id=@id", StringComparison.Ordinal);
        var delete = write.IndexOf("DELETE dbo.companies OUTPUT DELETED.id INTO @removed WHERE id=@id", StringComparison.Ordinal);
        Assert.True(check >= 0 && delete > check);
        Assert.Contains("ApplyCompanyDelete(conn,tx,id, () =>", write);
        var companyDelete = write[delete..write.IndexOf("public static long SaveTag", delete, StringComparison.Ordinal)];
        Assert.Contains("SELECT COUNT_BIG(*) FROM @removed WHERE id=@id", companyDelete);
        Assert.Contains("EXISTS(SELECT 1 FROM dbo.companies WHERE id=@id)", companyDelete);
        Assert.Contains("OR EXISTS(SELECT 1 FROM dbo.contracts WHERE company_id=@id)", companyDelete);
        Assert.Contains("agreementsEnabled ? \" OR EXISTS(SELECT 1 FROM dbo.agreements WHERE company_id=@id)\"", companyDelete);
        Assert.Contains("SqlDmlCount.Execute(cmd, postcondition) != 1", companyDelete);
        Assert.DoesNotContain("cmd.ExecuteScalar()", companyDelete);
        var saveStart=write.IndexOf("internal static long ApplyCompanySave",StringComparison.Ordinal);
        var saveEnd=write.IndexOf("public static void DeleteCompany",saveStart,StringComparison.Ordinal);
        Assert.True(saveStart>=0 && saveEnd>saveStart);
        var save=write[saveStart..saveEnd];
        Assert.Contains("OUTPUT INSERTED.id INTO @changed",save);
        Assert.Contains("DATALENGTH(c.",save);
        Assert.Contains("CONVERT(varbinary(max),c.",save);
        Assert.Contains("FROM dbo.companies c JOIN @changed a ON a.id=c.id",save);
        Assert.Contains("exact + \" AND \" + exactVat + \" AND \" + exactOrder + \";",save);
        Assert.Contains("form is null?\"c.[order]=@order\":\"((c.[order] IS NULL AND @order IS NULL) OR c.[order]=@order)\"",save);
        Assert.Contains("reader.Read() || reader.NextResult()",save);
        Assert.DoesNotContain("CheckRevision",save);
        Assert.DoesNotContain("BumpRevision",save);
        Assert.Contains("ApplyCompanySave(conn, tx, company, savedId =>",write);
        var saveEntry = write[write.IndexOf("public static long SaveCompany", StringComparison.Ordinal)..saveStart];
        var deleteEntry = write[saveEnd..write.IndexOf("internal static void ApplyCompanyDelete", saveEnd, StringComparison.Ordinal)];
        foreach (var entry in new[] { saveEntry, deleteEntry })
        {
            var audit = entry.IndexOf("Log(conn, tx,", StringComparison.Ordinal);
            var revision = entry.IndexOf("BumpRevision(conn, tx)", StringComparison.Ordinal);
            var commit = entry.IndexOf("tx.Commit()", StringComparison.Ordinal);
            Assert.True(audit >= 0 && revision > audit && commit > revision);
        }
        var afterSave = save.IndexOf("afterWrite(id);", StringComparison.Ordinal);
        Assert.True(afterSave > save.IndexOf("ReadConfirmedCompanyId(cmd, company.Id)", StringComparison.Ordinal));
        Assert.True(save.IndexOf("ReadConfirmedCompanyId(cmd, id)", StringComparison.Ordinal) > afterSave);
        var afterDelete = companyDelete.IndexOf("afterWrite();", StringComparison.Ordinal);
        Assert.True(afterDelete > companyDelete.IndexOf("SqlDmlCount.Execute(cmd, postcondition)", StringComparison.Ordinal));
        Assert.True(companyDelete.IndexOf("ReadConfirmedCompanyId(cmd, id)", StringComparison.Ordinal) > afterDelete);
        Assert.Contains("SELECT @id WHERE NOT (", companyDelete);
        Assert.Contains("expectedId != 0 && id != expectedId", save);
    }

    [Fact]
    public void ScopedTagUpdateUsesExactDisplayedValuesAndSharedDml()
    {
        var source = Source("GmcSmeta.Core/Db/SqlServerWorkspaceReferenceWrites.cs");
        Assert.Contains("internal static TagValues ReadTagForWrite",source);
        Assert.Contains("internal static TagValues ApplyTagUpdate",source);
        Assert.Contains("OUTPUT INSERTED.id INTO @changed",source);
        Assert.Contains("actual != desired",source);
        Assert.Contains("ApplyTagUpdate(conn, tx, before, desired)",source);
        var scoped = Source("GmcSmeta.Core/Db/SqlTagUpdateCommand.cs");
        Assert.Contains("SqlServerWorkspaceReferenceWrites.ApplyTagUpdate",scoped);
        Assert.Contains("current != original",scoped);
        Assert.Contains("SqlWriteReceipt Apply",scoped);
        Assert.DoesNotContain("CheckRevision",scoped);
        Assert.DoesNotContain("BumpRevision",scoped);
        var ui = Source("GmcSmeta.App/WorkspaceReferenceWindows.cs");
        ui = ui[ui.IndexOf("public sealed class TagsWindow",StringComparison.Ordinal)..];
        Assert.Contains("SqlTagUpdateCommand.CaptureOwnedSchema32Async",ui);
        var tagLoad=ui[ui.IndexOf("private async Task LoadCoreAsync",StringComparison.Ordinal)..
            ui.IndexOf("private void PublishTagRows",StringComparison.Ordinal)];
        var tagFloor=tagLoad.IndexOf("var floor = RequireTagReadFloor();",StringComparison.Ordinal);
        var tagRead=tagLoad.IndexOf("CaptureOwnedSchema32Async(_connectionString, nonce, token, floor)",StringComparison.Ordinal);
        var tagGuard=tagLoad.IndexOf("!scoped.Cursor.IsCompletedContinuationOf(RequireTagReadFloor())",StringComparison.Ordinal);
        var tagPublish=tagLoad.IndexOf("PublishTagRows(scoped.Rows",StringComparison.Ordinal);
        var tagObserve=tagLoad.IndexOf("_scopedObservedCursor = scoped.Cursor;",StringComparison.Ordinal);
        Assert.True(tagFloor>=0 && tagRead>tagFloor && tagGuard>tagRead && tagPublish>tagGuard && tagObserve>tagPublish);
        Assert.Contains("!scoped.Cursor.IsCompletedContinuationOf(floor)",tagLoad);
        Assert.DoesNotContain("_scopedObservedCursor = null",tagLoad);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(retained, live)",ui);
        Assert.Contains("var live = _liveTagCursor?.Invoke();",ui);
        Assert.Contains("_scopedObservedCursor = displayed;",ui);
        Assert.Contains("_scopedObservedCursor = fresh.Cursor;",ui);
        Assert.Contains("SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed)",scoped);
        Assert.Contains("displayed, () => Current() ? ScopedShellCursor : null)",Source("GmcSmeta.App/MainWindow.Navigation.cs"));
        Assert.Contains("SqlTagUpdateCommand.Create(nonce",ui);
        Assert.Contains("reservation = _tagOrder.Reserve();", ui);
        Assert.Contains("queue.EnqueueScoped(prepared, reservation)", ui);
        Assert.Contains("reservation?.DiscardIfUnused();", ui);
        Assert.Contains("if (reservation is null || !reservation.HasQueueAdmission) _pendingTag = null;", ui);
        Assert.Contains("ack.RequiresScopedReconciliation(_tagSession, command.Intent)", ui);
        Assert.Contains("if (!unknown && !ack.Saved)", ui);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_tagSession, pending.Command.Intent, result, journalOnly: true)", ui);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32",ui);
        Assert.Contains("pending.Command.AssessReadback(fresh, result)",ui);
        Assert.Contains("_pendingTag is not null) { e.Cancel = true; return; }",ui);
        Assert.Contains("ReferenceWindowOperation.ProtectOwnerCloseWhile(this,",ui);
        Assert.Contains("() => _pendingTag is not null || _operation.IsBusy && _readCancellation is null",ui);
        var guard=Source("GmcSmeta.App/ReferenceWindowOperation.cs");
        Assert.Contains("lease.Include(includeWindow ? window : window.Owner);",guard);
        Assert.Contains("for (var owner = window; owner is not null; owner = owner.Owner)",guard);
        Assert.Contains("owners.Add(owner)",guard);
        Assert.Contains("owner.Closing += guard;",guard);
        Assert.Contains("foreach (var owner in owners) owner.Closing -= guard;",guard);
        Assert.Contains("window.Closed += Detach;",guard);
        Assert.Contains("if (pending()) e.Cancel = true;",guard);
        Assert.Contains("if (window.IsLoaded) ancestors = ProtectAncestorClose(window, Guard);",guard);
        Assert.Contains("ancestors ??= ProtectAncestorClose(window, Guard);",guard);
        Assert.Contains("ancestors?.Dispose();",guard);
        Assert.Contains("e.Cancel = true;",guard);
        Assert.Contains("SqlTagUpdateCommand.CreateNew(",ui);
        Assert.Contains("SqlTagUpdateCommand.CreateDelete(",ui);
        Assert.Contains("SqlTagUpdateCommand.CaptureDeleteOwnedSchema32Async",ui);
        Assert.Contains("pending.Command.CaptureReadbackAsync",ui);
        Assert.Contains("ApplyTagCreate",source);
        Assert.Contains("ApplyTagDelete",source);
        Assert.Contains("ReadTagObjects",source);
        Assert.Contains("var boundedRead=!forWrite && expectedCount.HasValue;",source);
        Assert.Contains("TOP (@limit)",source);
        Assert.Contains("rows.Count==expectedCount.Value",source);
        Assert.Contains("rows.Count!=expectedCount.Value",source);
        Assert.Contains("expectedCount:confirmed?.Count",source);
        Assert.Contains("!confirmed.SequenceEqual(expected)",source);
        Assert.Contains("SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts",source);
        Assert.Contains("displayed.Objects >= SqlWriteBinaryCodec.MaxItems",scoped);
        Assert.Contains("checked((int)displayed.Objects)",scoped);
        Assert.Contains("OUTPUT DELETED.id,DELETED.form INTO @affected",source);
        Assert.Contains("actual != expected[index]",source);
        Assert.Contains("ReadCreatedTagId",source);
        Assert.Contains("CreateNew(",scoped);
        Assert.Contains("CreateDelete(",scoped);
        Assert.Contains("CaptureDeleteOwnedSchema32Async",scoped);
        Assert.Contains("CaptureReadbackAsync",scoped);
        Assert.Contains("SqlActLifecycleCommand.CreationMarker",scoped);
        var apply=scoped[scoped.IndexOf("public SqlWriteReceipt Apply",StringComparison.Ordinal)..
            scoped.IndexOf("internal Task<Snapshot> CaptureReadbackAsync",StringComparison.Ordinal)];
        Assert.True(apply.IndexOf("LogTagLifecycle(conn,tx,created",StringComparison.Ordinal) <
            apply.IndexOf("ReadTagForWrite(conn,tx,created.Id)!=created",StringComparison.Ordinal));
        Assert.True(apply.IndexOf("LogTagLifecycle(conn,tx,original",StringComparison.Ordinal) <
            apply.IndexOf("RequireDeletedTagPostimage(conn,tx);",StringComparison.Ordinal));
        Assert.True(apply.IndexOf("LogTagUpdate(conn,tx,actual)",StringComparison.Ordinal) <
            apply.IndexOf("actual=ReadTagForWrite(conn,tx,original.Id)",StringComparison.Ordinal));
        Assert.Contains("if(actual!=desired)",apply);
        Assert.Contains("dbo.tags WHERE id=@id OR [key]=@key",apply);
        Assert.Contains("dbo.contracts WHERE form=@key",apply);
        Assert.Contains("dbo.objects WHERE form=@key",apply);
        Assert.Contains("LEFT JOIN dbo.objects o ON o.id=x.id",apply);
        Assert.Contains("o.id IS NULL OR o.form IS NULL OR DATALENGTH(o.form)<>0",apply);
        Assert.Contains("SqlWriteEntity.Object",scoped);
        Assert.Contains("current != original",scoped);
        Assert.True(ui.IndexOf("pending.Command.AssessReadback(fresh, result)",StringComparison.Ordinal) <
            ui.IndexOf("PublishTagRows(fresh.Rows",StringComparison.Ordinal));
        var settle=ui[ui.IndexOf("private async Task ResolveScopedTagAsync",StringComparison.Ordinal)..];
        var recoveryReconcile=settle.IndexOf("ReconcileOwnedSchema32(",StringComparison.Ordinal);
        var recoveryGuard=settle.IndexOf("RequireTagAttemptCurrent(pending);",recoveryReconcile,StringComparison.Ordinal);
        var recoveryNonApp=settle.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_tagSession, pending.Command.Intent, result, journalOnly: true)",StringComparison.Ordinal);
        Assert.True(recoveryReconcile>=0 && recoveryGuard>recoveryReconcile && recoveryNonApp>recoveryGuard);
        var publish=settle.IndexOf("PublishTagRows(fresh.Rows",StringComparison.Ordinal);
        Assert.True(publish>=0 && settle.IndexOf("_pendingTag = null;",publish,StringComparison.Ordinal)>publish);
        var capture=scoped[scoped.IndexOf("internal Task<Snapshot> CaptureReadbackAsync",StringComparison.Ordinal)..
            scoped.IndexOf("internal (bool Matches,long? SelectedId)",StringComparison.Ordinal)];
        Assert.Contains("operation==Operation.Create && next.IsCompletedContinuationOf(cursor)",capture);
        Assert.Contains("SqlTagCreationIdentity.Read(conn,tx,Intent,ct)",capture);
        Assert.DoesNotContain("ReadCreatedTagId",capture);
        Assert.Contains("GeneratedIdentity=new SqlTagCreationIdentity(created.Id,created.Key)",apply);
        Assert.Contains("if(!snapshot.Cursor.IsCompletedContinuationOf(cursor)) return (false,null);",scoped);
    }

    [Theory]
    [InlineData("create", "LogTagLifecycle(conn,tx,created", "ReadTagForWrite(conn,tx,created.Id)!=created")]
    [InlineData("delete", "LogTagLifecycle(conn,tx,original", "RequireDeletedTagPostimage(conn,tx);")]
    [InlineData("update including no-op", "LogTagUpdate(conn,tx,actual)", "ReadTagForWrite(conn,tx,original.Id)")]
    public void ScopedTagLifecycleVerifiesNativeStateAfterItsProvisionalReceipt(string operation,
        string businessAudit, string readback)
    {
        var scoped = Source("GmcSmeta.Core/Db/SqlTagUpdateCommand.cs");
        var executor = Source("GmcSmeta.Core/Db/SqlWriteExecutor.cs");
        var dispatch = executor.IndexOf("if (adapter is SqlTagUpdateCommand tag)", StringComparison.Ordinal);
        var terminalDispatch = executor.IndexOf("return (SqlWriteJournalResult.Recorded(tag.ApplyAndRecord(conn, tx, intent)), false);", StringComparison.Ordinal);
        var fallback = executor.IndexOf("using (StartupTrace.LiveMeasure(\"s01_sql_adapter_apply\")) receipt = adapter.Apply(conn, tx, intent);", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && terminalDispatch > dispatch && fallback > terminalDispatch && fallback < executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", fallback,
            StringComparison.Ordinal), "The admitted tag adapter must own its terminal proof before the fallback.");
        Assert.Contains("ApplyCore(conn, tx, intent, record: true)", scoped);
        var audit = scoped.IndexOf(businessAudit, StringComparison.Ordinal);
        Assert.True(audit >= 0);
        var journal = scoped.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent,", audit, StringComparison.Ordinal);
        var terminal = scoped.IndexOf(readback, audit, StringComparison.Ordinal);
        Assert.True(journal > audit && terminal > journal, $"{operation} must check SQL after its provisional journal row.");
        Assert.Equal(terminal, scoped.LastIndexOf(readback, StringComparison.Ordinal));
        if (operation.StartsWith("update", StringComparison.Ordinal))
        {
            var update = scoped[audit..terminal];
            Assert.Contains("if (record || actual != original)", update);
            Assert.DoesNotContain("if(actual!=original)\n        {", scoped);
        }
    }

    [Fact]
    public void ScopedTagUpdateKeepsExactOriginalAndSeparateTagScopes()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 5, 2, 1);
        var original = new SqlServerWorkspaceNavigation.TagEntry(1,"tag_a","A","{}","old",2,3);
        var desired = original with { Name="new", Note="after" };
        var first = SqlTagUpdateCommand.Create(nonce,cursor,original,desired,Guid.NewGuid(),Guid.NewGuid());
        var same = SqlTagUpdateCommand.Create(nonce,cursor,original,desired with { Note="different" },Guid.NewGuid(),Guid.NewGuid());
        var other = SqlTagUpdateCommand.Create(nonce,cursor,original with { Id=2,Key="tag_b" },
            desired with { Id=2,Key="tag_b" },Guid.NewGuid(),Guid.NewGuid());
        Assert.True(first.PrepareScope(first.Intent).ConflictsWith(same.PrepareScope(same.Intent)));
        Assert.False(first.PrepareScope(first.Intent).ConflictsWith(other.PrepareScope(other.Intent)));
        Assert.Equal("old",first.Intent.Changes.Single(c=>c.Target.Field=="note").Expected.Value);
        Assert.Equal("after",first.Intent.Changes.Single(c=>c.Target.Field=="note").Desired.Value);
        Assert.Throws<ArgumentException>(()=>SqlTagUpdateCommand.Create(nonce,cursor,original,
            desired with { Key="another" },Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void ScopedTagLifecycleFreezesDeletionObjectsAndCreationIdentity()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 5, 2, 1);
        var row = new SqlServerWorkspaceNavigation.TagEntry(7,"tag_a","A","{}","old",0,2);
        var refs = new[] { new SqlServerWorkspaceReferenceWrites.TagObject(10,"tag_a"),
            new SqlServerWorkspaceReferenceWrites.TagObject(11,"TAG_A") };
        var original = new SqlTagUpdateCommand.DeleteOriginal(cursor,row,refs);
        var delete = SqlTagUpdateCommand.CreateDelete(nonce,original,Guid.NewGuid(),Guid.NewGuid());
        refs[0] = new(99,"tag_a");
        Assert.Equal(2,delete.Intent.Changes.Count(c=>c.Target.Entity==SqlWriteEntity.Object));
        Assert.Contains(delete.Intent.Changes,c=>c.Target.Id==10 && c.Target.Entity==SqlWriteEntity.Object);
        Assert.Equal("TAG_A",delete.Intent.Changes.Single(c=>c.Target.Entity==SqlWriteEntity.Object && c.Target.Id==11).Expected.Value);
        var update=SqlTagUpdateCommand.Create(nonce,cursor,row,row with { Name="B" },Guid.NewGuid(),Guid.NewGuid());
        Assert.True(delete.PrepareScope(delete.Intent).ConflictsWith(update.PrepareScope(update.Intent)));
        var draft=row with { Id=0,Key="",Objects=0 };
        var operation=Guid.NewGuid();var session=Guid.NewGuid();
        var create=SqlTagUpdateCommand.CreateNew(nonce,cursor,draft,operation,session);
        var other=SqlTagUpdateCommand.CreateNew(nonce,cursor,draft with { Note="different" },operation,session);
        Assert.NotEqual(create.Intent.RequestFingerprint,other.Intent.RequestFingerprint);
        Assert.True(create.PrepareScope(create.Intent).ConflictsWith(delete.PrepareScope(delete.Intent)));
        Assert.Throws<ArgumentException>(()=>SqlTagUpdateCommand.CreateDelete(nonce,
            original with { Row=row with { Documents=1 } },Guid.NewGuid(),Guid.NewGuid()));
        Assert.Throws<ArgumentException>(()=>SqlTagUpdateCommand.CreateDelete(nonce,
            original with { Objects=[new(10,"tag_a"),new(10,"tag_a")] },Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void ConfirmedTagReadbackDistinguishesExactCurrentAndSupersededEvidence()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),5,2,1);
        var next=new SqlWriteFeedCursor(cursor.ProtocolEpoch,6,2,1);
        var row=new SqlServerWorkspaceNavigation.TagEntry(7,"tag_a","A","{}","old",0,0);
        var update=SqlTagUpdateCommand.Create(nonce,cursor,row,row with { Note="after" },Guid.NewGuid(),Guid.NewGuid());
        static SqlWriteExecutionResult Confirm(SqlTagUpdateCommand command)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var updated=row with { Note="after", Rules=(string)update.Intent.Changes.Single(c=>c.Target.Field=="rules").Desired.Value! };
        var ack=Confirm(update);
        Assert.Equal((true,(long?)7),update.AssessReadback(new(next,[updated]),ack));
        Assert.Equal((false,(long?)null),update.AssessReadback(new(next,[updated with { Note="peer" }]),ack));
        Assert.Equal((false,(long?)null),update.AssessReadback(new(next,[]),ack));
        Assert.Equal((false,(long?)null),update.AssessReadback(new(new(Guid.NewGuid(),6,2,1),[updated]),ack));
        var delete=SqlTagUpdateCommand.CreateDelete(nonce,new(cursor,row,[]),Guid.NewGuid(),Guid.NewGuid());
        Assert.Equal((true,(long?)null),delete.AssessReadback(new(next,[]),Confirm(delete)));
        Assert.Equal((false,(long?)null),delete.AssessReadback(new(next,[row]),Confirm(delete)));
        Assert.Throws<InvalidOperationException>(()=>update.AssessReadback(new(next,[updated]),Confirm(delete)));
        var create=SqlTagUpdateCommand.CreateNew(nonce,cursor,row with { Id=0,Key="" },Guid.NewGuid(),Guid.NewGuid());
        var created=row with { Id=8,Key="tag_b", Rules=updated.Rules };
        var proof=new SqlTagCreationIdentity(8,created.Key).Encode(create.Intent,nonce);
        var journal=Confirm(create); // Reconciliation returns the v1 receipt without the auxiliary slot.
        var direct=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(create.Intent,journal.Receipt!.Changes) { GeneratedIdentity=proof });
        var snapshot=new SqlTagUpdateCommand.Snapshot(next,[created],proof);
        Assert.Equal((true,(long?)8),create.AssessReadback(snapshot,journal));
        Assert.Equal((true,(long?)8),create.AssessReadback(snapshot,direct));
        Assert.Equal((false,(long?)null),create.AssessReadback(snapshot with { CreationIdentity=null },journal));
        Assert.Equal((false,(long?)null),create.AssessReadback(snapshot with { Rows=[created,created] },journal));
        foreach(var changed in new[] { created with { Note="peer" }, created with { Id=9 },
            created with { Key="TAG_B" }, created with { Key="tag_b " }, created with { Name="a" } })
            Assert.Equal((false,(long?)null),create.AssessReadback(snapshot with { Rows=[changed] },journal));
        var replacement=new SqlTagCreationIdentity(9,created.Key).Encode(create.Intent,nonce);
        Assert.Equal((false,(long?)null),create.AssessReadback(snapshot with
            { CreationIdentity=replacement, Rows=[created with { Id=9 }] },direct));
    }

    [Fact]
    public void TagCreationMandatoryV2IdentityReadDoesNotUseLegacyDynamicFallback()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var reader=File.ReadAllText(Path.Combine(db,"SqlTagCreationIdentity.cs"));
        var writer=File.ReadAllText(Path.Combine(db,"SqlTagUpdateCommand.cs"));
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), PayloadBytes, token)",reader);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(conn",reader);
        Assert.Contains("requireSlot=new SqlCommand(SqlWriteGeneratedIds.RequireFixtureColumnSql",writer);
        Assert.Contains("SqlTagCreationIdentity.Read(conn,tx,Intent,ct)",writer);
        using var required=new Microsoft.Data.SqlClient.SqlCommand(SqlWriteGeneratedIds.ReadRequiredPayloadSql);
        SqlStrictMetaRevGuard.RequireAllowed(required);
        using var optional=new Microsoft.Data.SqlClient.SqlCommand(SqlWriteGeneratedIds.ReadPayloadSql);
        Assert.Throws<InvalidOperationException>(()=>SqlStrictMetaRevGuard.RequireAllowed(optional));
    }

    [Fact]
    public void TagCreationProofIsBoundToExactCommandOwnerAndVersion()
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),5,2,1);
        var operation=Guid.NewGuid();
        var session=Guid.NewGuid();
        var draft=new SqlServerWorkspaceNavigation.TagEntry(0,"","A","{}","old",0,0);
        SqlWriteIntent Intent(SqlWriteFeedCursor c, Guid op, Guid owner, string note) =>
            SqlTagUpdateCommand.CreateNew(nonce,c,draft with { Note=note },op,owner).Intent;
        var intent=Intent(cursor,operation,session,"old");
        var expected=new SqlTagCreationIdentity(8,"Тег😀 ");
        var bytes=expected.Encode(intent,nonce);
        Assert.Equal(expected,SqlTagCreationIdentity.Decode(bytes,intent,nonce));
        Assert.Null(SqlTagCreationIdentity.Decode(bytes,intent,Guid.NewGuid().ToString("N")));
        Assert.Null(SqlTagCreationIdentity.Decode(bytes,Intent(cursor,Guid.NewGuid(),session,"old"),nonce));
        Assert.Null(SqlTagCreationIdentity.Decode(bytes,Intent(cursor,operation,Guid.NewGuid(),"old"),nonce));
        Assert.Null(SqlTagCreationIdentity.Decode(bytes,Intent(cursor,operation,session,"changed"),nonce));
        Assert.Null(SqlTagCreationIdentity.Decode(bytes,Intent(new(Guid.NewGuid(),5,2,1),operation,session,"old"),nonce));
        Assert.Null(SqlTagCreationIdentity.Decode(bytes[..^1],intent,nonce));
        Assert.Null(SqlTagCreationIdentity.Decode(SqlWriteGeneratedIds.Encode(intent,nonce,[8]),intent,nonce));
        bytes[^1]=1;
        Assert.Null(SqlTagCreationIdentity.Decode(bytes,intent,nonce));
        bytes[^1]=0;
        bytes[0]=1;
        Assert.Null(SqlTagCreationIdentity.Decode(bytes,intent,nonce));
        Assert.Throws<InvalidDataException>(()=>new SqlTagCreationIdentity(8,new string('x',33)).Encode(intent,nonce));
        Assert.Throws<InvalidDataException>(()=>new SqlTagCreationIdentity(0,"tag").Encode(intent,nonce));
    }

    [Fact]
    public void CompanyEditCarriesOriginalNativeVatWithoutDisplayRounding()
    {
        var source = Source("GmcSmeta.App/WorkspaceReferenceWindows.cs");
        var companyWindow = source[..source.IndexOf("public sealed class TagsWindow", StringComparison.Ordinal)];
        Assert.DoesNotContain("VatRate.ToString(\"0.##\"", companyWindow);
        Assert.Contains("vat == previous.VatRate ? previous.NativeVatRate : null", companyWindow);
        Assert.Contains("SaveCompany(_connectionString, company, revision, originalVat)", companyWindow);
        var writer = Source("GmcSmeta.Core/Db/SqlServerWorkspaceReferenceWrites.cs");
        Assert.Contains("originalVat is { } nativeVat", writer);
        Assert.Contains("nativeVat.IsNull ? DBNull.Value : nativeVat.Value", writer);
        Assert.Contains("Exact(\"vat_rate\",\"@vat\")", writer);
        Assert.Contains("originalVat.HasValue ? \" AND \" + exactVat", writer);
    }

    [Theory]
    [InlineData(19.125)]
    [InlineData(19.125000000000004)]
    [InlineData(null)]
    public void CompanyMapperKeepsLegalAndDocumentCountsAndNativeVatSeparate(double? vat)
    {
        using var table = new DataTable();
        Type[] types = [typeof(long), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string),
            typeof(double), typeof(string), typeof(string), typeof(string), typeof(int), typeof(long), typeof(byte[]), typeof(long)];
        for (var i = 0; i < types.Length; i++) table.Columns.Add("c" + i, types[i]);
        table.Rows.Add(42L, "Организация", "", "", "", "", (object?)vat ?? DBNull.Value, "", "", "", 3, 0L, DBNull.Value, 2L);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        var company = SqlServerWorkspaceNavigation.ReadCompany(reader);
        Assert.Equal(0L, company.Uses);
        Assert.Equal(2L, company.AgreementUses);
        Assert.True(company.NativeVatRate.HasValue);
        var nativeVat = company.NativeVatRate.GetValueOrDefault();
        Assert.Equal(vat is null, nativeVat.IsNull);
        if (vat is double value)
            Assert.Equal(BitConverter.DoubleToInt64Bits(value), BitConverter.DoubleToInt64Bits(nativeVat.Value));
    }

    [Fact]
    public void ScopedTagFifoKeepsItsOwnOutcomeUntilAnExactCurrentListIsBound()
    {
        var all = Source("GmcSmeta.App/WorkspaceReferenceWindows.cs");
        var ui = all[all.IndexOf("public sealed class TagsWindow", StringComparison.Ordinal)..];
        var submitStart = ui.IndexOf("private async Task SaveScopedTagAsync", StringComparison.Ordinal);
        var resolveStart = ui.IndexOf("private async Task ResolveScopedTagAsync", StringComparison.Ordinal);
        var submit = ui[submitStart..resolveStart];
        var guard = submit.IndexOf("RequireTagAttemptCurrent(submitted);", StringComparison.Ordinal);
        var check = submit.IndexOf("RequireTagGeneration(cursor);", StringComparison.Ordinal);
        var reserve = submit.IndexOf("reservation = _tagOrder.Reserve();", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < check && check < reserve);
        Assert.Contains("ReferenceEquals(_scopedBasis, displayed)", submit[..reserve]);
        Assert.Contains("ReferenceEquals(_list.ItemsSource, displayed.Rows)", submit[..reserve]);
        Assert.Contains("cursor.IsCompletedContinuationOf(displayed.Cursor)", submit[..reserve]);
        Assert.Contains("_pendingTag = submitted with { Confirmed = result };", submit);
        Assert.Contains("!cursor.IsCompletedContinuationOf(floor) && !floor.IsCompletedContinuationOf(cursor)", ui);
        Assert.Contains("_closed || !IsLoaded || !ReferenceEquals(_pendingTag, pending)", ui);

        var resolve = ui[resolveStart..ui.IndexOf("private bool RequireRevision()", resolveStart, StringComparison.Ordinal)];
        var recovery = resolve.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32", StringComparison.Ordinal);
        var rejected = resolve.IndexOf("IsConfirmedNonApplication", recovery, StringComparison.Ordinal);
        var remember = resolve.IndexOf("_pendingTag = accepted;", rejected, StringComparison.Ordinal);
        var readback = resolve.IndexOf("CaptureReadbackAsync", remember, StringComparison.Ordinal);
        var compare = resolve.IndexOf("!fresh.Cursor.IsCompletedContinuationOf(RequireTagReadFloor())", readback, StringComparison.Ordinal);
        var publish = resolve.IndexOf("PublishTagRows(fresh.Rows", compare, StringComparison.Ordinal);
        var checkFinal = resolve.IndexOf("RequireReadbackCurrent();", publish, StringComparison.Ordinal);
        var bound = resolve.IndexOf("ReferenceEquals(_list.ItemsSource, fresh.Rows)", checkFinal, StringComparison.Ordinal);
        var advance = resolve.IndexOf("_scopedObservedCursor = fresh.Cursor;", bound, StringComparison.Ordinal);
        var retire = resolve.IndexOf("_pendingTag = null;", advance, StringComparison.Ordinal);
        Assert.True(recovery > 0 && rejected > recovery && remember > rejected && readback > remember &&
            compare > readback && publish > compare && checkFinal > publish && bound > checkFinal &&
            advance > bound && retire > advance);
        Assert.Contains("!fresh.Cursor.IsCompletedContinuationOf(accepted.Cursor)", resolve);
        Assert.Contains("RequireTagAttemptCurrent(accepted);", resolve);
        Assert.Contains("if (pending.Confirmed is null) RequireTagGeneration(pending.Cursor);", resolve);
        Assert.Contains("readback.SelectedId, RequireReadbackCurrent);", resolve);
        Assert.Contains("_list.ItemsSource = null;", resolve[publish..advance]);
        Assert.DoesNotContain("EnqueueScoped", resolve);
    }
}
