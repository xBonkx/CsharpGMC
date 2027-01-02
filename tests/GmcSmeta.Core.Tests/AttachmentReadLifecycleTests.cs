using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AttachmentReadLifecycleTests
{
    [Fact]
    public void CancelledReadDoesNotOpenSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerAttachments.Read("invalid connection", 1, cancellation.Token));
    }

    [Fact]
    public void StaleOrdinaryLegacyReloadRefusesBeforeSqlAndUsesTheNormalFailureCleanup()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs"));
        var reload = source[source.IndexOf("private async Task ReloadAsync(", StringComparison.Ordinal)..
            source.IndexOf("private void RevokeAttachmentOwner()", StringComparison.Ordinal)];
        var unresolved = reload.IndexOf("if (pending is { Result: null })", StringComparison.Ordinal);
        var guard = reload.IndexOf("if (_scopedNonce is null && pending is null && !ReadOwnerCurrent)", StringComparison.Ordinal);
        var worker = reload.IndexOf("await Task.Run", StringComparison.Ordinal);
        var sql = reload.IndexOf("SqlServerAttachments.Read(_connectionString, _contractId, token)", StringComparison.Ordinal);
        var failed = reload.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        Assert.True(unresolved >= 0 && unresolved < guard && guard < worker && worker < sql && sql < failed);
        Assert.Contains("throw new SqlWriteDependencyException", reload[guard..worker]);
        Assert.DoesNotContain("RevokeAttachmentOwner();", reload[guard..worker]);
        Assert.Equal(2, reload.Split("if (RejectStalePublication()) return;").Length - 1);
        Assert.Contains("_grid.ItemsSource = _rows;", reload[failed..]);
        Assert.Contains("_loading = false;", reload[failed..]);
    }

    [Fact]
    public void AttachmentReadPublishesOnceAndKeepsMutationCloseGuard()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs"));
        Assert.Contains("Loaded += async (_, _) => await ReloadAsync(allowClose: true)", source);
        Assert.Contains("if (_loading && !_allowCloseDuringRead) e.Cancel = true;", source);
        Assert.Contains("_readCancellation?.Cancel();", source);
        Assert.Contains("ReloadAsync(bool allowClose = false)", source);
        Assert.Contains("SqlServerAttachments.Read(_connectionString, _contractId, token)", source);
        Assert.Contains("if (_closed || token.IsCancellationRequested) return;", source);
        Assert.Contains("_rows = snapshot.Rows;", source);
        Assert.Contains("_grid.ItemsSource = _rows;", source);
        Assert.Contains("_grid.SelectedItem = _rows.FirstOrDefault(row => row.Id == selected);", source);
        Assert.DoesNotContain("foreach (var row in rows) _rows.Add(row)", source);
        Assert.Contains("finally { await ReloadAsync(); }", source);
        Assert.Contains("private bool MutationOwnerCurrent => !_pinnedReadOnly && ReadOwnerCurrent && !_archived;", source);
        Assert.Contains("private bool CanWrite => MutationOwnerCurrent && (_scopedNonce is null ? CanWriteLegacy", source);
        Assert.Contains("SqlServerAttachments.CaptureOwnedSchema32Async(_connectionString, nonce, _contractId, token, readFloor,", source);
        Assert.Contains("ReferenceEquals(original, _scopedBasis)", source);
        Assert.Contains("SqlAttachmentRegisterCommand.CreateOwnedSchema32", source);
        Assert.Contains("reservation = _writeOrder.Reserve();", source);
        Assert.Contains("queue.EnqueueScoped(prepared, reservation)", source);
        Assert.Contains("await queue.SealScopedAndDrainAsync()", source);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32", source);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_writeSession", source);
        Assert.Contains("_pendingWrite is not null", source);
        Assert.Contains("RegistrationUnconfirmedException(files, error)", source);
        Assert.Contains("LegacyAdmissionCurrent => _scopedNonce is null && !_closed && !_ownerRevoked", source);
        Assert.Contains("private bool CanWriteLegacy => LegacyAdmissionCurrent", source);
        Assert.Contains("if (!await Dispatcher.InvokeAsync(() => MutationOwnerCurrent && LegacyAdmissionCurrent))", source);
        Assert.Contains("await RequireLegacyAdmissionAsync();\n                        SqlServerAttachments.Register", source.Replace("\r\n", "\n"));
        Assert.Contains("await RequireLegacyAdmissionAsync();\n                    SqlServerAttachments.SetSigned", source.Replace("\r\n", "\n"));
        Assert.Contains("await RequireLegacyAdmissionAsync();\n                    SqlServerAttachments.Delete", source.Replace("\r\n", "\n"));
        Assert.Contains("await RequireLegacyAdmissionAsync();\n                    var confirmed = SqlServerAttachments.Read", source.Replace("\r\n", "\n"));
        Assert.Contains("if (_scopedNonce is null) await RequireLegacyAdmissionAsync();\n                GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(folder)", source.Replace("\r\n", "\n"));
        Assert.Contains("floor, () => LegacyAdmissionCurrent, pinnedReadOnly: _pinnedReadOnly", source);
        Assert.Contains("if (!CanOpenExisting(out var floor)) { if (!_closed) UpdateCommands(); return; }", source);
        Assert.Contains("readAdmission: () => ReadOwnerCurrent", source);
        Assert.Contains("private bool ReadOwnerCurrent => !_closed && !_ownerRevoked && (_readAdmission?.Invoke() ?? true);", source);
        Assert.Contains("_commands.Add((existing, () => CanOpenExisting(out _)));", source);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(_scopedLaunchCursor, _scopedObservedCursor)", source);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(floor, _scopedBasis?.Cursor)", source);
        Assert.Contains("legacyAdmission: validTarget", source);
        Assert.Contains("if (!CanWrite || !ReferenceEquals(original, _scopedBasis)", source);
        var submit = source.IndexOf("private async Task SubmitScopedAsync", StringComparison.Ordinal);
        var retained = source.IndexOf("private static string RetainedAttachmentPaths", submit, StringComparison.Ordinal);
        var recovery = source[submit..retained];
        const string preQueue = "if (!MutationOwnerCurrent || !_loading || _pendingWrite is not null || !ReferenceEquals(original, _scopedBasis))";
        Assert.Contains(preQueue, recovery);
        Assert.True(recovery.IndexOf(preQueue, StringComparison.Ordinal) <
            recovery.IndexOf("SqlWriteExecutor.Prepare(intent, adapter)", StringComparison.Ordinal));
        var reserve = recovery.IndexOf("reservation = _writeOrder.Reserve();", StringComparison.Ordinal);
        var enqueue = recovery.IndexOf("queue.EnqueueScoped(prepared, reservation)", StringComparison.Ordinal);
        var discard = recovery.IndexOf("reservation?.DiscardIfUnused();", StringComparison.Ordinal);
        var admission = recovery.IndexOf("if (reservation is null || !reservation.HasQueueAdmission)", StringComparison.Ordinal);
        var clearUnsent = recovery.IndexOf("_pendingWrite = null;", admission, StringComparison.Ordinal);
        var drain = recovery.IndexOf("finally { await queue.SealScopedAndDrainAsync(); }", StringComparison.Ordinal);
        Assert.True(reserve >= 0 && enqueue > reserve && discard > enqueue &&
            admission > discard && clearUnsent > admission && drain > clearUnsent);
        Assert.Contains("throw;", recovery[clearUnsent..drain]);
        Assert.DoesNotContain("reservation.Dispose()", recovery);
        var queried = recovery.IndexOf("var queriedJournal = ack.RequiresScopedReconciliation(_writeSession, intent)", StringComparison.Ordinal);
        var reconcile = recovery.IndexOf("if (queriedJournal)", StringComparison.Ordinal);
        var dispose = recovery.IndexOf("AttachmentFileRecovery.Disposition(result, queriedJournal)", StringComparison.Ordinal);
        Assert.True(queried >= 0 && reconcile > queried && dispose > reconcile);
        Assert.Contains("if (!queriedJournal && !ack.Saved && result is null)", recovery[queried..reconcile]);
        Assert.Contains("throw new AttachmentFencedCopiesRetainedException", recovery[dispose..]);
        Assert.Contains("AttachmentFileRecovery.Disposition(result, queriedJournal: true)", source);
        Assert.Contains("RegistrationUnconfirmedException or AttachmentFencedCopiesRetainedException", source);
        Assert.Contains("if (_pendingWrite is not null) e.Cancel = true;", source);
        Assert.Contains("ReferenceWindowOperation.ProtectOwnerCloseWhile(this,", source);
        Assert.Contains("() => _pendingWrite is not null || _loading && !_allowCloseDuringRead", source);
        Assert.Contains("SqlAttachmentMetadataCommand.CreateRole", source.Replace("\r\n", "\n"));
        Assert.Contains("SqlAttachmentMetadataCommand.CreateDelete", source.Replace("\r\n", "\n"));
        Assert.Contains("await RunScopedAsync(original, command.Intent, command, [])", source.Replace("\r\n", "\n"));
        Assert.Contains("if (_scopedNonce is null)\n                {\n                    await RequireLegacyAdmissionAsync();\n                    SqlServerAttachments.Delete", source.Replace("\r\n", "\n"));
        Assert.Contains("if (_scopedNonce is null)\n                {\n                    await RequireLegacyAdmissionAsync();\n                    SqlServerAttachments.SetSigned", source.Replace("\r\n", "\n"));
        Assert.Contains("!ReferenceEquals(original, _scopedBasis)", source.Replace("\r\n", "\n"));
        // The published bytes and size stay read-shared through SQL dispatch, including
        // role marking; validation owns a separate reader and cannot release the guard.
        var guardHelper = source.IndexOf("private static FileStream OpenAttachmentGuard", StringComparison.Ordinal);
        var role = source.IndexOf("private async Task ChangeRoleAsync", guardHelper, StringComparison.Ordinal);
        Assert.True(guardHelper >= 0 && role > guardHelper);
        Assert.Contains("var guard = File.OpenRead(path);", source[guardHelper..role]);
        Assert.Contains("if (pdf) ValidatePdf(path);", source[guardHelper..role]);
        Assert.Contains("guard.Dispose();", source[guardHelper..role]);
        var add = source.IndexOf("private async void AddFiles()", role, StringComparison.Ordinal);
        Assert.True(add > role);
        var roleBody = source[role..add];
        Assert.Contains("using var fileGuard = signed", roleBody);
        Assert.True(roleBody.IndexOf("OpenAttachmentGuard(", StringComparison.Ordinal) <
            roleBody.IndexOf("await RunScopedAsync(", StringComparison.Ordinal));
        var register = source.IndexOf("private async Task RegisterScopedAsync", add, StringComparison.Ordinal);
        Assert.True(register > add);
        var addBody = source[add..register];
        var copied = addBody.IndexOf("copiedSize = output.Length;", StringComparison.Ordinal);
        var moved = addBody.IndexOf("File.Move(temp, dst);", StringComparison.Ordinal);
        var held = addBody.IndexOf("publishedGuards.Add((dst, guard));", StringComparison.Ordinal);
        var checkedSize = addBody.IndexOf("guard.Length != copiedSize", StringComparison.Ordinal);
        var dispatched = addBody.IndexOf("await RegisterScopedAsync(original!, files);", StringComparison.Ordinal);
        var retainedAfterDispatch = addBody.IndexOf("retainCopies = true;", dispatched, StringComparison.Ordinal);
        var finished = addBody.IndexOf("AttachmentFileRecovery.FinishCopies(", retainedAfterDispatch, StringComparison.Ordinal);
        var cleaned = addBody.IndexOf("File.Delete(", finished, StringComparison.Ordinal);
        Assert.True(copied >= 0 && moved > copied && held > moved && checkedSize > held &&
            dispatched > checkedSize && retainedAfterDispatch > dispatched && finished > retainedAfterDispatch && cleaned > finished);
        var create = addBody.IndexOf("FileMode.CreateNew", StringComparison.Ordinal);
        var temporaryCandidate = addBody.IndexOf("unconfirmedPath = temp;", StringComparison.Ordinal);
        var temporaryOwned = addBody.IndexOf("ownedPaths.Add(temp);", StringComparison.Ordinal);
        var destinationCandidate = addBody.IndexOf("unconfirmedPath = dst;", StringComparison.Ordinal);
        var destinationOwned = addBody.IndexOf("ownedPaths.Add(dst);", StringComparison.Ordinal);
        Assert.True(temporaryCandidate >= 0 && create > temporaryCandidate && temporaryOwned > create &&
            destinationCandidate > temporaryOwned && moved > destinationCandidate && destinationOwned > moved);
        Assert.Contains("retainCopies = error is SqlServerAttachments.RegistrationUnconfirmedException or AttachmentFencedCopiesRetainedException", addBody);
        Assert.Contains("unconfirmedPath + \"\\n\" + error.Message", addBody);
        Assert.Contains("ExceptionDispatchInfo.Capture(failure).Throw()", addBody);
        Assert.Equal(1, source.Split("new ContractCellSaveQueue").Length - 1);
    }
    [Fact]
    public void RoleCommandsShareExactLiveEligibilityInToolbarPopupAndDispatch()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs"));
        var gate = source[source.IndexOf("private bool CanChangeRole", StringComparison.Ordinal)..
            source.IndexOf("private async Task ChangeRoleAsync", StringComparison.Ordinal)];
        Assert.Contains("CanWrite && SingleCurrentAttachment(row)", gate);
        Assert.Contains("_grid.SelectedItems.Count == 1 && ReferenceEquals(_grid.SelectedItem, row) && _rows.Contains(row)", source);
        Assert.Contains("GridSelectionScope.IsCurrentRow(_grid, row);", source);
        Assert.Contains("""Path.GetExtension(row.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)""", gate);
        Assert.Contains("""row.Role != "signed_contract" || primary && !row.IsPrimary""", gate);
        Assert.Contains("""!primary && row.Role == "signed_contract" """.TrimEnd(), gate);
        Assert.Contains("bool Eligible() => _grid.SelectedItem is AttachmentRow row && CanChangeRole(row, signed, primary);", source);
        Assert.Contains("ContextMenuIcons.Create(label, glyph, CanChangeRole(row, signed, primary))", source);
        Assert.Contains("if (SelectionIsCurrent(selected) && CanChangeRole(row, signed, primary))", source);
        var dispatch = source[source.IndexOf("private async Task ChangeRoleAsync", StringComparison.Ordinal)..
            source.IndexOf("private async void AddFiles()", StringComparison.Ordinal)];
        Assert.Contains("if (!CanChangeRole(row, signed, primary) || _revision != revision) return;",dispatch);
        Assert.True(dispatch.IndexOf("if (!CanChangeRole(row, signed, primary) || _revision != revision) return;",StringComparison.Ordinal) <
            dispatch.IndexOf("using var fileGuard",StringComparison.Ordinal));
        Assert.Contains("await RunScopedAsync(original, command.Intent, command, [])", dispatch);
    }

    [Fact]
    public void FileOpenChecksNetworkOnWorkerAndRevalidatesTargetBeforeShell()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var source = File.ReadAllText(Path.Combine(app, "AttachmentWindow.cs"));
        Assert.Contains("await Task.Run(() => ValidateOpenFile(row, _signedOnly), token)", source);
        Assert.Contains("if (CanPublish()) LaunchFile(row);", source);
        Assert.Contains("ReferenceEquals(_grid.SelectedItem, row) && _rows.Contains(row)", source);
        Assert.Contains("_openCancellation?.Cancel();", source);
        Assert.Contains("_selectionGeneration++;", source);
        Assert.Contains("SelectionIsCurrent(selected)", source);
        var delete = source.IndexOf("private async void DeleteSelected()", StringComparison.Ordinal);
        Assert.True(delete >= 0);
        var confirmation = source.IndexOf("MessageBox.Show", delete, StringComparison.Ordinal);
        var fence = source.IndexOf("!SelectionIsCurrent(selected)", confirmation, StringComparison.Ordinal);
        var dispatch = source.IndexOf("Task.Run", fence, StringComparison.Ordinal);
        Assert.True(confirmation > delete && fence > confirmation && dispatch > fence);
        var selection = source.IndexOf("_grid.SelectionChanged +=", StringComparison.Ordinal);
        Assert.True(selection >= 0);
        Assert.Contains("_openCancellation?.Cancel();", source.Substring(selection, Math.Min(400, source.Length - selection)));
        Assert.Contains("ItemsControl.ContainerFromElement(_grid, source) is DataGridRow row", source);
        Assert.Contains("ReferenceEquals(row.Item, _grid.SelectedItem)", source);
        Assert.Contains("!DirectOpenOwners.Add(owner)", source);
        Assert.Contains("DirectOpenOwners.Remove(owner);", source);
        Assert.Contains("owner.IsLoaded && validTarget()", source);
        Assert.Contains("if (!CanPublish()) return;", source);
        Assert.Contains("SqlServerAttachments.Read(connectionString, contractId, token)", source);
        Assert.Contains("SignedPdfSelection.DirectId(entries.Select", source);
        Assert.Contains("ValidateOpenFile(selected, signedOnly: true);", source);
        Assert.Contains("string? ownedSchema32Nonce = null", source);
        Assert.Contains("CaptureOpenSelectionOwnedSchema32Async(connectionString, nonce", source);
        Assert.Contains("CaptureOpenSelectionOwnedSchema32Async(_connectionString, nonce", source);
        Assert.Contains("RequireSameOpenEntry", source);
        Assert.Contains("signedOnly: true, ownedSchema32Nonce: ownedSchema32Nonce", source);
        Assert.Contains("private bool CanOpenSelected => ReadOwnerCurrent && !_loading && _pendingWrite is null", source);
        Assert.Contains("_commands.Add((open, () => CanOpenSelected));", source);
        Assert.Contains("if (!CanOpenSelected || _grid.SelectedItem is not AttachmentRow row)", source);
        Assert.Contains("bool CanPublish() => ReadOwnerCurrent && !token.IsCancellationRequested && SingleCurrentAttachment(row);", source);
        Assert.Contains("_grid.SelectedItem is AttachmentRow row && SingleCurrentAttachment(row);", source);
        Assert.Contains("SignedPdfSelection.DirectId(fresh.Entries.Select", source);
        Assert.Contains("if (freshId != id)", source);
        Assert.Contains("RequireSameOpenEntry(expected, fresh.Entries)", source);
        var main = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        Assert.Contains("await AttachmentWindow.OpenSignedAsync(this, route.Connection, doc.Id, doc.Title, ValidTarget,", main);
        Assert.Equal(2, main.Split("route.Nonce, route.Cursor, expectedObjectId: doc.ObjectId, scopedReadFloor: () => ScopedShellCursor",
            StringSplitOptions.None).Length - 1);
        Assert.Contains("await AttachmentWindow.OpenSignedAsync(this, route.Connection, doc.Id, doc.Title, () =>", main);
        Assert.Contains("route.Nonce is null && SqlWritesEnabled && DocumentFileRouteCurrent(route)", main);
        Assert.Equal(4, main.Split("legacyAdmission: () => LegacyAttachmentCurrent(route, doc)", StringSplitOptions.None).Length - 1);
        Assert.Equal(4, main.Split("readAdmission: ReadTarget", StringSplitOptions.None).Length - 1);
        Assert.Contains("modalReadAdmission: ReadTarget", main);
        Assert.Contains("DocumentFileRouteCurrent(route) && mode == CurrentMode &&", main);
        Assert.Contains("cardOwner ? CardDocumentCurrent(doc) : _docs.Any", main);
        Assert.Contains("bool ValidTarget() => ReadTarget() && menuTarget?.Invoke() != false;", main);
    }


    [Fact]
    public void SignedPdfChooserKeepsTheOriginalOwnedObjectWhenNoDirectFileIsSelected()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs"));
        var start = source.IndexOf("internal static async Task OpenSignedAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private static void RequireSameOpenEntry", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var open = source[start..end];
        var launchFloor = open.IndexOf("var live = scopedReadFloor?.Invoke();", StringComparison.Ordinal);
        var worker = open.IndexOf("var selection = await Task.Run", StringComparison.Ordinal);
        var actualOwner = open.IndexOf("original.ObjectId != expectedObjectId", StringComparison.Ordinal);
        var choose = open.IndexOf("SignedPdfSelection.DirectId(entries.Select", StringComparison.Ordinal);
        var checkFile = open.IndexOf("ValidateOpenFile(selected, signedOnly: true);", StringComparison.Ordinal);
        var freshCursor = open.IndexOf("acceptedCursor = fresh.Cursor;", StringComparison.Ordinal);
        var reopen = open.IndexOf("new AttachmentWindow(", StringComparison.Ordinal);
        var finalFloor = open.IndexOf("selection.Cursor?.IsCompletedContinuationOf(scopedReadFloor?.Invoke()) == true", StringComparison.Ordinal);
        Assert.True(launchFloor >= 0 && worker > launchFloor && actualOwner > worker &&
            choose > actualOwner && checkFile > choose && freshCursor > checkFile && finalFloor > freshCursor && reopen > finalFloor);
        Assert.Contains("live?.IsCompletedContinuationOf(displayed) != true", open[launchFloor..worker]);
        Assert.Contains("if (!CanPublish()) return;", open[freshCursor..finalFloor]);
        Assert.Contains("if (id is null) return (Row: (AttachmentRow?)null, ObjectId: original?.ObjectId, Cursor: original?.Cursor);", open);
        Assert.Contains("expectedObjectId: selection.ObjectId, displayed: selection.Cursor ?? displayed", open);
        Assert.Contains("contractId, null, null, true, token, readFloor)", open);
        var show = open.IndexOf("chooser.ShowDialog();", reopen, StringComparison.Ordinal);
        Assert.True(show > reopen);
        Assert.Contains("legacyAdmission: validTarget, readAdmission: readCurrent", open[reopen..show]);
        Assert.Contains("if (!CanPublish() || !readCurrent() || !CoversLiveFloor())", open[reopen..show]);
        Assert.Contains("chooser.Close();", open[reopen..show]);
        Assert.Contains("CaptureOwnedSchema32Async(_connectionString, nonce, _contractId, token, readFloor,", source);
        Assert.Contains("_openedObjectId = expectedObjectId;", source);
        Assert.Contains("expected != scopedOwner.ObjectId", source);
    }

    [Fact]
    public void ReadBatchesContextAndEntriesButRetainsRevisionAndWriteLocks()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerAttachments.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerAttachments.cs"));
        Assert.Contains("context = ReadContextRow(reader);", sql);
        Assert.Contains("if (!reader.NextResult())", sql);
        Assert.Contains("WHERE contract_id=@c", sql);
        Assert.Contains(" ORDER BY added_at,id", sql);
        Assert.Contains("revision != Revision()", sql);
        Assert.Contains("ReadContext(conn, tx, contractId)", sql);
        Assert.Contains(" WITH (HOLDLOCK)", sql);
        Assert.Contains("ReadProjectionCore(conn, tx, contractId, ct, inspectAbsentOwner: inspectAbsentOwner)", sql);
        Assert.Contains("""inspectAbsentOwner ? " LEFT JOIN dbo.objects o" : " JOIN dbo.objects o" """.TrimEnd(), sql);
        Assert.Contains("reader.IsDBNull(3) || SqlInteger.ReadInt64(reader, 3) != SqlInteger.ReadInt64(reader, 2)", sql);
        Assert.Contains("CaptureOpenSelectionOwnedSchema32Async", sql);
        Assert.Contains("original?.Cursor", sql);
        Assert.Contains("AND id=@entry", sql);
        Assert.Contains("AND role=N'signed_contract'", sql);
        Assert.Contains("original.ObjectId != context.ObjectId", sql);
        Assert.Contains("OUTPUT INSERTED.id INTO @made", sql);
        Assert.Contains("SELECT id FROM @made", sql);
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.added_by,INSERTED.added_at INTO @made", sql);
        Assert.Contains("captureAudit is null", sql);
        Assert.Contains("added_at datetime2(7) NOT NULL", sql);
        var scoped = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlAttachmentRegisterCommand.cs"));
        Assert.Contains("SqlServerAttachments.ApplyRegistration", scoped);
        Assert.Contains("SqlServerAttachments.ReadContext", scoped);
        Assert.Contains("SqlWriteReceipt Apply", scoped);
        Assert.Contains("stamp => audit[ordinal++] = stamp", scoped);
        var terminal = scoped.IndexOf("ReadRegistrationAudit(reader, 7, 8) != audit[offset]", StringComparison.Ordinal);
        var owner = scoped.IndexOf("var finalContext =", StringComparison.Ordinal);
        var retain = scoped.IndexOf("Interlocked.CompareExchange(ref verifiedAudit, audit, null)", StringComparison.Ordinal);
        Assert.True(terminal >= 0 && owner > terminal && retain > owner);
        Assert.Contains("RowsMatchGeneratedIds(current.Entries, ids, expected, Volatile.Read(ref verifiedAudit))", scoped);
        Assert.DoesNotContain("LockRevision", scoped);
        Assert.DoesNotContain("BumpPositionRevision", scoped);
    }

    [Theory]
    [InlineData("missing", true)]
    [InlineData("orphan-entries", false)]
    [InlineData("no-entry-result", false)]
    [InlineData("extra-result", false)]
    [InlineData("wrong-entry-shape", false)]
    public void OnlyCompleteEmptyOwnerAndEntryResultsProveUnavailableOwner(string shape, bool matches)
    {
        using var owner = new System.Data.DataTable();
        owner.Columns.Add("folder", typeof(string));
        owner.Columns.Add("archived", typeof(bool));
        owner.Columns.Add("object_id", typeof(long));
        owner.Columns.Add("physical_object_id", typeof(long));
        using var entries = new System.Data.DataTable();
        foreach (var column in new[] { "id", "name", "path", "size", "added_by", "added_at", "note", "role", "is_primary" })
            entries.Columns.Add(shape == "wrong-entry-shape" && column == "id" ? "unrelated" : column);
        if (shape == "orphan-entries") entries.Rows.Add("123", "test");
        using var reader = new System.Data.DataTableReader(shape switch
        {
            "no-entry-result" => [owner],
            "extra-result" => [owner, entries, owner],
            _ => [owner, entries]
        });
        Assert.False(reader.Read());
        Assert.Equal(matches, GmcSmeta.Core.Db.SqlServerAttachments.IsCompleteUnavailableOwnerProjection(reader));
    }

    [Fact]
    public void OnlyExactConfirmedReceiptMayReleaseAnUnavailableAttachmentOwner()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs"));
        var start = source.IndexOf("catch (SqlServerAttachments.ConfirmedOwnerUnavailable unavailable)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("catch (Exception ex)", start, StringComparison.Ordinal);
        var retiring = source[start..end];
        Assert.Contains("pending is { Result: not null }", retiring);
        Assert.Contains("unavailable.ContractId == _contractId", retiring);
        Assert.Contains("unavailable.Cursor.IsCompletedContinuationOf(pending.Owner.Cursor)", retiring);
        Assert.Contains("!ReferenceEquals(_pendingWrite, pending)", retiring);
        var receipt = retiring.IndexOf("SqlWriteReceipt.RequireConfirmed", StringComparison.Ordinal);
        var revoke = retiring.IndexOf("RevokeAttachmentOwner();", StringComparison.Ordinal);
        var release = retiring.IndexOf("_pendingWrite = null;", StringComparison.Ordinal);
        Assert.True(receipt >= 0 && revoke > receipt && release > revoke);
        Assert.Contains("RetainedAttachmentPaths(pending)", retiring);
        Assert.DoesNotContain("ReconcileOwnedSchema32", retiring);
        Assert.DoesNotContain("File.Delete", retiring);
        Assert.DoesNotContain("_scopedBasis =", retiring);
        Assert.Contains("if (_pendingWrite is not null) e.Cancel = true;", source);
        Assert.Contains("if (pending is { Result: null })", source);
    }

    [Fact]
    public void ConfirmedAttachmentReceiptSurvivesFailedRefreshAndDoesNotReplay()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "AttachmentWindow.cs"));
        Assert.Contains("Dispatcher.InvokeAsync(() => SubmitScopedAsync", source);
        Assert.Contains("_pendingWrite = pending with { Result = result }", source);
        Assert.Contains("pending.Result ?? await Task.Run", source);
        var recover=source.IndexOf("private async Task RecoverAttachmentWriteAsync",StringComparison.Ordinal);
        var reconcile=source.IndexOf("ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent)",recover,StringComparison.Ordinal);
        var fence=source.IndexOf("if (_closed || !ReferenceEquals(_pendingWrite, pending)) return;",reconcile,StringComparison.Ordinal);
        var confirm=source.IndexOf("if (SqlWriteReceipt.IsConfirmed(_writeSession, pending.Command.Intent, result))",reconcile,StringComparison.Ordinal);
        Assert.True(recover>=0 && reconcile>recover && fence>reconcile && confirm>fence);
        Assert.DoesNotContain("displayed: pending?.Cursor", source);
        Assert.Contains("pending.Owner.Classify(current.ContractId, current.ObjectId, current.Cursor)", source);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(_writeSession, pending.Command.Intent, pending.Result!)", source);
        var ownerFence = source.IndexOf("relation == AttachmentReadbackOwner.Relation.OtherOwner", StringComparison.Ordinal);
        Assert.True(ownerFence >= 0);
        var publication = source.IndexOf("_rows = snapshot.Rows;", ownerFence, StringComparison.Ordinal);
        Assert.True(publication > ownerFence);
        var revoked = source[ownerFence..publication];
        Assert.Contains("RevokeAttachmentOwner();", revoked);
        Assert.Contains("_ownerRevoked = true;", source);
        Assert.Contains("if (_closed || _ownerRevoked || _readCancellation is not null) return;", source);
        Assert.Contains("_openedObjectId ??= scopedOwner.ObjectId;", source);
        Assert.Contains("return;", revoked);
        Assert.DoesNotContain("_scopedBasis = snapshot.Scoped", revoked);
        Assert.Contains("pendingContinuation && RequirePendingReadback(pending, snapshot.Scoped!", source);
        Assert.Contains("if (!pendingContinuation)", source);
        Assert.Contains("Копии не удалялись", source);
        Assert.Contains("snapshot.Scoped?.Cursor.IsCompletedContinuationOf(previousCursor)", source);
        var add = source[source.IndexOf("private async void AddFiles()", StringComparison.Ordinal)..
            source.IndexOf("private async Task RegisterScopedAsync", StringComparison.Ordinal)];
        Assert.Contains("nonce, original, _signedOnly", add);
        Assert.DoesNotContain("CaptureOwnedSchema32Async", add);
        Assert.True(add.IndexOf("await SqlServerAttachments.PreflightRegistrationOwnedSchema32Async", StringComparison.Ordinal)
            < add.IndexOf("FileMode.CreateNew", StringComparison.Ordinal));
        var sql = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerAttachments.cs"));
        var preflight = sql[sql.IndexOf("internal static Task PreflightRegistrationOwnedSchema32Async", StringComparison.Ordinal)..
            sql.IndexOf("    // Narrow, read-only projection", StringComparison.Ordinal)];
        Assert.Contains("ct, original.Cursor", preflight);
        Assert.Contains("ContextSql(\"\", ownedMutation: true) + (signed ?", preflight);
        Assert.Contains("SELECT id FROM dbo.attachments", preflight);
        Assert.DoesNotContain("ReadProjection", preflight);
        Assert.Contains("if (pending?.Result is not null) _pendingWrite = null;", source);
        Assert.Contains("Точное совпадение текущего списка с результатом записи не подтверждено", source);
        var refresh = source[source.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal)..source.IndexOf("private static AttachmentRow ToRow", StringComparison.Ordinal)];
        Assert.True(refresh.IndexOf("_scopedBasis = snapshot.Scoped;", StringComparison.Ordinal) <
            refresh.IndexOf("if (pending?.Result is not null) _pendingWrite = null;", StringComparison.Ordinal));
        var floor = refresh.IndexOf("SqlFeedSnapshot.RequireRecoveryBasis(_scopedLaunchCursor, _scopedObservedCursor)", StringComparison.Ordinal);
        var read = refresh.IndexOf("token, readFloor,", StringComparison.Ordinal);
        var reject = refresh.IndexOf("!currentCursor.IsCompletedContinuationOf(readFloor)", StringComparison.Ordinal);
        var owner = refresh.IndexOf("_openedObjectId ??= scopedOwner.ObjectId;", StringComparison.Ordinal);
        var publish = refresh.IndexOf("_scopedObservedCursor = snapshot.Scoped?.Cursor;", StringComparison.Ordinal);
        var clearPending = refresh.IndexOf("if (pending?.Result is not null) _pendingWrite = null;", StringComparison.Ordinal);
        Assert.True(floor >= 0 && floor < read && read < reject && reject < owner && owner < publish && publish < clearPending);
        Assert.Contains("_scopedNonce is not null && pending is null", refresh);
        Assert.Contains("inspectAbsentOwner: pending is { Result: not null }", refresh);
        Assert.Contains("token, _scopedLaunchCursor, (registration, confirmed)", refresh);
        Assert.Contains("token, _scopedLaunchCursor, deletion: (deletion, deleted)", refresh);
        Assert.DoesNotContain("_scopedObservedCursor = null", source);
    }
    [Theory]
    [InlineData("", true)]
    [InlineData("2,5", true)]
    [InlineData("2", false)]
    [InlineData("2,5,7", false)]
    [InlineData("2,7", false)]
    public void RegistrationPrimaryReadRequiresExactOrderedIds(string rows, bool matches)
    {
        using var table = new System.Data.DataTable();
        table.Columns.Add("id", typeof(long));
        foreach (var row in rows.Split(',', StringSplitOptions.RemoveEmptyEntries))
            table.Rows.Add(long.Parse(row));
        using var reader = table.CreateDataReader();
        var expected = rows.Length == 0 ? Array.Empty<long>() : new long[] { 2, 5 };
        if (matches)
            SqlServerAttachments.RequireSignedPrimaryIds(reader, expected);
        else
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlServerAttachments.RequireSignedPrimaryIds(reader, expected));
    }

}
