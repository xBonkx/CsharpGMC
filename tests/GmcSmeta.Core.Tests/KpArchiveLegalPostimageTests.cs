using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KpArchiveLegalPostimageTests
{
    [Fact]
    public void F5ReloadsTheSameArchivedPreviewWithoutOpeningAnEditor()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/MainWindow.Navigation.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var nav = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var refresh = nav[nav.IndexOf("private async void RefreshWorkspaceNavigation()", StringComparison.Ordinal)..];
        var first = refresh.IndexOf("if (PageHost.Content is ArchivedKpPreview", StringComparison.Ordinal);
        var last = refresh.IndexOf("if (editing is { } estimate", StringComparison.Ordinal);
        Assert.True(first >= 0 && last > first, "F5 must handle the read-only KP preview before falling back to other pages.");
        var route = refresh[first..last];
        Assert.Contains("MatchesArchivedKpPreview(row, preview.Document)", route);
        Assert.Contains("await ShowArchivedKpAsync(current, rebuildTree: changed);", route);
        Assert.Contains("ShowEmptyPage();", route);
        Assert.DoesNotContain("OpenEstimate(", route);
        Assert.DoesNotContain("RunOwnedKpArchive", route);
    }

    [Fact]
    public void HistoricalLinkedRestoreReusesMarkerWriterWithExactNativeLegalWitnessAndReadback()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlKpArchiveCommand.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var core = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var witness = core[core.IndexOf("private static HistoricalLinkProof? ReadHistoricalLinkProof(", StringComparison.Ordinal)..
            core.IndexOf("private static void RequireGroupGraph(", StringComparison.Ordinal)];
        Assert.Contains("MatchesGroupMembership(conn, tx, root, [root], snapshot)", witness);
        Assert.Contains("MatchesGroupMembership(conn, tx, id, [id, root], snapshot)", witness);
        Assert.Contains("ReadKpArchiveState(conn, tx, id, archive: false, legalEnabled: true,", witness);
        Assert.Contains("parent.Locked != false", witness);
        Assert.Contains("RequireGroupGraph(conn, tx, id, 1)", witness);
        Assert.Contains("a.id=@agreement AND a.object_id=@object AND a.archived=0", witness);
        Assert.Contains("a.row_version", witness);
        Assert.Contains("reader.GetValue(1) is not byte[] { Length: 8 } version", witness);
        Assert.Contains("Convert.ToHexString(version)", witness);
        Assert.Contains("IX_s1_subject_member(agreement_id)", witness);
        Assert.Contains("IX_s1_subject_migration(agreement_id)", witness);
        Assert.Contains("IX_s1_agreement_files_history(agreement_id)", witness);
        Assert.Contains("IX_s1_attachments_owner(contract_id)", witness);
        Assert.Contains("SqlServerKsInitialCosts.Key", witness);
        Assert.Contains("SqlServerKsExplicitGroups.Key", witness);
        Assert.Contains("SqlServerKsContractScope.OpeningKey", witness);
        Assert.Contains("HistoricalLinkScopes()", core);
        Assert.Contains("SqlWriteEntity.Agreement, card, role), SqlWriteLockMode.Shared", core);
        Assert.Contains("SameHistoricalLinkProof(originalLinkProof, beforeLinkProof)", core);
        Assert.Contains("SameHistoricalLinkProof(originalLinkProof, linkProof)", core);
        Assert.Contains("SameNativeState(expected.Parent, actual.Parent)", core);
        var journal = core.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        Assert.True(journal >= 0 && core.IndexOf("SameHistoricalLinkProof(beforeLinkProof, afterLinkProof)", StringComparison.Ordinal) > journal);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/MainWindow.KpArchive.cs"));
        Assert.Contains("CanStartDocumentMutation(retainedBase)", ui);
        Assert.Contains("DocumentLocallyCurrent(retainedBase)", ui);
        Assert.Contains("RunOwnedKpArchive(doc, nonce)", ui);
        Assert.DoesNotContain("BumpRevision", core);
    }

    [Fact]
    public void ArchiveVerifiesLegalHeaderInsideItsExistingAfterAuditProbe()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        const string relative="src/GmcSmeta.Core/Db/SqlServerWorkspace.KpArchive.cs";
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.Contains("original is null ? SqlServerAgreements.Enabled(conn, tx) : original.Document.LegalIdentity is not null",source);
        Assert.Contains("legalEnabled ? \",c.agreement_id,c.annex_number\" : \"\"",source);
        var stale=source.IndexOf("RequireOriginalDocumentMetadata(conn, tx, original.Document)",StringComparison.Ordinal);
        var before=source.IndexOf("var before = ReadKpArchiveState(conn, tx, documentId, archived, legalEnabled)",StringComparison.Ordinal);
        var bump=source.IndexOf("BumpRevision(conn, tx)",StringComparison.Ordinal);
        var after=source.IndexOf("var after = ReadKpArchiveState(conn, tx, documentId, archived, legalEnabled)",StringComparison.Ordinal);
        var compare=source.IndexOf("before.Header.SequenceEqual(after.Header)",StringComparison.Ordinal);
        var commit=source.IndexOf("tx.Commit()",StringComparison.Ordinal);
        Assert.True(stale>=0 && stale<before && before<bump && bump<after && after<compare && compare<commit);
    }

    [Fact]
    public void CurrentArchiveOwnerPublishesOnlyTheCommittedMarker()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        const string relative="src/GmcSmeta.App/MainWindow.KpArchive.cs";
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var ui=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.Contains("out var confirmedMarker, original",ui);
        Assert.Contains("KpArchivedOn = confirmedMarker ??",ui);
        Assert.DoesNotContain("DateTime.Today",ui);
        var sql=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlServerWorkspace.KpArchive.cs"));
        Assert.Equal(2,sql.Split("DateTime.Today",StringSplitOptions.None).Length);
        var preimage=sql.IndexOf("var before = ReadKpArchiveState",StringComparison.Ordinal);
        var clock=sql.IndexOf("DateTime.Today",StringComparison.Ordinal);
        var commit=sql.IndexOf("tx.Commit()",StringComparison.Ordinal);
        var receipt=sql.IndexOf("confirmedMarker = after.Marker",StringComparison.Ordinal);
        Assert.True(preimage>=0 && preimage<clock && clock<commit && commit<receipt);
    }

    [Fact]
    public void ArchiveHeaderPreservesNativeLinkAndAnnexIncludingNullAndPadding()
    {
        var before=Header(42L,"Annex ");
        Assert.Equal(32,before.Length);
        Assert.Equal(42L,before[^2].Value);
        Assert.Equal("Annex ",before[^1].Value);
        Assert.True(before.SequenceEqual(Header(42L,"Annex ")));
        Assert.False(before.SequenceEqual(Header(43L,"Annex ")));
        Assert.False(before.SequenceEqual(Header(null,"Annex ")));
        Assert.False(before.SequenceEqual(Header(42L,"Annex")));
        Assert.False(Header(null,null).SequenceEqual(Header(null,"")));
        Assert.Equal(30,Header(null,null,legal:false).Length);
    }

    [Fact]
    public void ArchiveMutationCoreLeavesGlobalRevisionAndCommitToLegacyWrapper()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        const string relative="src/GmcSmeta.Core/Db/SqlServerWorkspace.KpArchive.cs";
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relative));
        var apply=source.IndexOf("ApplyKpArchiveMarker(conn, tx, documentId, archived, marker, before);",StringComparison.Ordinal);
        var bump=source.IndexOf("BumpRevision(conn, tx);",StringComparison.Ordinal);
        var helper=source.IndexOf("private static void ApplyKpArchiveMarker(",StringComparison.Ordinal);
        var end=source.IndexOf("private sealed record KpArchiveState",StringComparison.Ordinal);
        Assert.True(apply>=0 && apply<bump && bump<helper && helper<end);
        var body=source[helper..end];
        Assert.Contains("UPDATE dbo.meta",body);
        Assert.Contains("count = InsertArchiveMarker(conn, tx, documentId, marker)",body);
        var insert = File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlServerWorkspace.MarkerInsert.cs"));
        Assert.Contains("InsertMarker(conn, new(id, true, date, tx))",insert);
        Assert.Contains("INSERT dbo.meta ([key],[value]) VALUES (@key,@date)",insert);
        Assert.Contains("try { return SqlDmlCount.Execute(cmd); }",insert);
        Assert.Contains("DELETE dbo.meta",body);
        Assert.Contains("count = SqlDmlCount.Execute(write)",body);
        Assert.Contains("if (count != 1) throw",body);
        Assert.DoesNotContain("ExecuteNonQuery(",body);
        Assert.Contains("Log(conn, tx,",body);
        Assert.DoesNotContain("BumpRevision",body);
        Assert.DoesNotContain("BeginTransaction",body);
        Assert.DoesNotContain("Commit(",body);
    }

    [Fact]
    public void ArchiveVerifiesRemainingNativeFinancialAndDocumentControls()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerWorkspace.KpArchive.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("c.declared_material,c.declared_total,c.stage_sum,c.pnr_cost,c.consumables_cost,c.other_cost,c.reserve_cost", source);
        Assert.Contains("c.source_file,c.source_sheet,c.created_at,c.locked_by,c.locked_at", source);
        var before = Header(null, null, legal: false, declaredTotal: 0.125d, lockedBy: "old ");
        Assert.Equal(30, before.Length);
        Assert.False(before.SequenceEqual(Header(null, null, false, 0.125000000000001d, "old ")));
        Assert.False(before.SequenceEqual(Header(null, null, false, null, "old ")));
        Assert.False(before.SequenceEqual(Header(null, null, false, 0.125d, "old")));
    }

    [Fact]
    public void OwnedArchiveSharesMarkerWriteAndChecksAfterRecordingReceipt()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerWorkspace.KpArchive.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var db = Path.GetDirectoryName(Path.Combine(root!.FullName, relative))!;
        var file = Path.Combine(db, "SqlKpArchiveCommand.cs");
        Assert.True(File.Exists(file), "The owned archive adapter is not yet present.");
        var body = File.ReadAllText(file);
        var apply = body.IndexOf("ApplyKpArchiveMarker(", StringComparison.Ordinal);
        var journal = body.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        var terminal = body.IndexOf("ReadStates(", journal, StringComparison.Ordinal);
        Assert.True(apply >= 0 && apply < journal && journal < terminal);
        Assert.DoesNotContain("BumpRevision", body);
        Assert.DoesNotContain(".Commit(", body);
        Assert.Contains("before.MarkerExists", body);
        Assert.Contains("before.Marker is not null", body);
    }

    [Fact]
    public void OwnedArchiveRecoveryDoesNotResendAndGuardsOnlyThePendingOwner()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/MainWindow.KpArchive.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src/GmcSmeta.App");
        var body = File.ReadAllText(Path.Combine(root.FullName, relative));
        var recovery = body[body.IndexOf("private async Task FinishOwnedKpArchiveAsync()", StringComparison.Ordinal)..];
        var dispatch = body[..body.IndexOf("private bool ArchiveSharesBusyShell()", StringComparison.Ordinal)];
        var cancel = dispatch.IndexOf("CancelNavigationRefresh();", StringComparison.Ordinal);
        var acquire = dispatch.IndexOf("if (!RootLayout.IsEnabled || !Current() || !command.Cursor.IsCompletedContinuationOf(ScopedShellCursor))",
            cancel, StringComparison.Ordinal);
        var ownLayout = dispatch.IndexOf("layoutDisabled = true;", cancel, StringComparison.Ordinal);
        var disable = dispatch.IndexOf("RootLayout.IsEnabled = false;", cancel, StringComparison.Ordinal);
        var owner = dispatch.IndexOf("if (!Current() || !command.Cursor.IsCompletedContinuationOf(ScopedShellCursor))",
            disable, StringComparison.Ordinal);
        var pending = dispatch.IndexOf("_kpArchivePending = pending;", disable, StringComparison.Ordinal);
        var reserve = dispatch.IndexOf("_shellTrashOrder.Reserve()", disable, StringComparison.Ordinal);
        var enqueue = dispatch.IndexOf("queue.EnqueueScoped(prepared, ticket)", reserve, StringComparison.Ordinal);
        var detach = dispatch.IndexOf("DetachArchiveMembers(command)", enqueue, StringComparison.Ordinal);
        Assert.True(cancel >= 0 && cancel < acquire && acquire < ownLayout && ownLayout < disable &&
            disable < owner && owner < pending && pending < reserve && reserve < enqueue && enqueue < detach);
        var memberAdmission=dispatch[dispatch.IndexOf("private (DocRow[] Stages, DocRow? RetainedBase)? SelectOwnedKpArchiveMembers", StringComparison.Ordinal)..
            dispatch.IndexOf("private const string OwnedKpArchiveUnavailable", StringComparison.Ordinal)];
        Assert.Contains("!OwnedKpArchiveShellCurrent(nonce)", memberAdmission);
        Assert.Contains("!DocumentLocallyCurrent(doc) || !CanStartDocumentMutation(doc)", memberAdmission);
        Assert.Contains("SelectDisplayedStages(doc, _docs)", memberAdmission);
        Assert.Contains("!stages.All(CanStartDocumentMutation)", memberAdmission);
        Assert.Contains("retainedBase is null || !CanStartDocumentMutation(retainedBase)", memberAdmission);
        Assert.DoesNotContain("_kpArchiveBusy", memberAdmission);
        var current=dispatch[dispatch.IndexOf("bool Current() => connection == _sqlConnectionString", StringComparison.Ordinal)..
            dispatch.IndexOf("var command = await SqlServerWorkspace.SqlKpArchiveCommand.CaptureAsync", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(server, _serverConn) && mode == CurrentMode", current);
        Assert.Contains("generation == _estimateOpenGeneration && dataGeneration == _navigationDataGeneration", current);
        Assert.Contains("ReferenceEquals(PageHost.Content, page) && members.All(DocumentLocallyCurrent)", current);
        Assert.Contains("retainedBase is null || DocumentLocallyCurrent(retainedBase)", current);
        Assert.Contains("SelectOwnedKpArchiveMembers(doc, nonce) is { } currentMembers", current);
        Assert.Contains("currentMembers.Stages.Select(d => d.Id).SequenceEqual(stages.Select(d => d.Id))", current);
        Assert.Contains("currentMembers.RetainedBase?.Id == retainedBase?.Id", current);
        Assert.Contains("var layoutDisabled = false;", dispatch);
        Assert.Contains("if (layoutDisabled && !_startupClosed) RootLayout.IsEnabled = true;", dispatch);
        Assert.Contains("if (ticket is null || !ticket.HasQueueAdmission) _kpArchivePending = null;", dispatch);
        Assert.Contains("if (!_kpArchiveBusy && _kpArchivePending is null) return;", body);
        Assert.Contains("args.Cancel = true;", body);
        Assert.Contains("PublishScopedObjectRows(fresh);", recovery);
        Assert.Contains("if (ownerCard) ShowObject(fresh.Object, fresh);", recovery);
        Assert.Contains("cursor.IsCompletedContinuationOf(command.Cursor)", recovery);
        Assert.Contains("pending.Confirmed ?? await Task.Run", recovery);
        Assert.Contains("ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent)", recovery);
        Assert.DoesNotContain("ExecutePrepared", recovery);
        var shell = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        var entry = shell[shell.IndexOf("private async void OpenEstimate(", StringComparison.Ordinal)..];
        Assert.Contains("KpArchiveAffects(contractId)", entry);
        Assert.Contains("pending.Command.DocumentIds.Contains(documentId)", body);
        Assert.Contains("pending.Connection == _sqlConnectionString", body);
        Assert.Contains("pending.Nonce == ScopedShellNonce", body);
        Assert.Contains("!KpArchiveAffects(expected.Id)", File.ReadAllText(Path.Combine(app, "MainWindow.DocumentMutation.cs")));
        Assert.True(entry.IndexOf("await ShowArchivedKpAsync(archivedKp)", StringComparison.Ordinal) <
            entry.IndexOf("OpenScopedEstimate(target", StringComparison.Ordinal));
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce", body);
        Assert.Contains("EstimateReader.LoadSqlAsync(conn, doc.Id, ct, tx", body);
    }

    [Fact]
    public void OwnedArchiveRecoveryUsesOwnerCapturedAfterDetach()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/MainWindow.KpArchive.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var body = File.ReadAllText(Path.Combine(root!.FullName, relative)).ReplaceLineEndings("\n");
        Assert.Contains("long Visit, long DataGeneration, object? Page, NavigationMode Mode", body);
        var detach = body.IndexOf("DetachArchiveMembers(command);", StringComparison.Ordinal);
        var capture = body.IndexOf("if (ticket.HasQueueAdmission)\n                    pending = _kpArchivePending = pending with", detach, StringComparison.Ordinal);
        var awaitCompletion = body.IndexOf("ack = await completion;", capture, StringComparison.Ordinal);
        Assert.True(detach >= 0 && capture > detach && awaitCompletion > capture);
        var finishStart = body.IndexOf("private async Task FinishOwnedKpArchiveAsync()", StringComparison.Ordinal);
        var finishEnd = body.IndexOf("\n    private ", finishStart + 1, StringComparison.Ordinal);
        Assert.True(finishStart >= 0 && finishEnd > finishStart);
        var finish = body[finishStart..finishEnd];
        Assert.Contains("var generation = pending.Visit;", finish);
        Assert.Contains("var dataGeneration = pending.DataGeneration;", finish);
        Assert.Contains("var mode = pending.Mode;", finish);
        Assert.Contains("ReferenceEquals(pending.Page, ObjectPage)", finish);
        Assert.DoesNotContain("var generation = _estimateOpenGeneration;", finish);
        Assert.DoesNotContain("var mode = CurrentMode;", finish);
        var reconcile = finish.IndexOf("ReconcileOwnedSchema32(pending.Connection", StringComparison.Ordinal);
        var shellFence = finish.IndexOf("if (!SameShell()) throw new SqlWriteDependencyException(\"Подключение изменилось после сверки.\")", reconcile, StringComparison.Ordinal);
        var nonApp = finish.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_kpArchiveSession, command.Intent, result, journalOnly: true)", StringComparison.Ordinal);
        Assert.True(reconcile >= 0 && shellFence > reconcile && nonApp > shellFence);
        var compare = finish.IndexOf("generation != _estimateOpenGeneration || dataGeneration != _navigationDataGeneration", reconcile, StringComparison.Ordinal);
        var release = finish.IndexOf("_kpArchivePending = null;", compare, StringComparison.Ordinal);
        var status = finish.IndexOf("Операция с архивом КП подтверждена журналом.", release, StringComparison.Ordinal);
        Assert.True(compare > reconcile && release > compare && status > release);
        Assert.Contains("ReferenceEquals(pending.Page, PageHost.Content)", finish[compare..release]);
    }

    [Fact]
    public void OwnedRestoreKeepsLegacyAdmissionAndProvesAnAbsentMarker()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlKpArchiveCommand.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var adapter = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("var archive = !doc.IsKpArchived;", adapter);
        Assert.DoesNotContain("Equals(doc.KpArchivedOn, before.Marker)", adapter);
        Assert.Contains("""new SqlWriteChange(Target(p.Key, "kp_archive_marker"),""", adapter);
        Assert.Contains("SqlWriteValue.From(p.Value.Marker), SqlWriteValue.From(marker)", adapter);
        Assert.Contains("else if (!before.MarkerExists || before.Marker is null)", adapter);
        Assert.Contains("archive: archive, legalEnabled: true", adapter);
        Assert.Contains("MarkerExists = Archive, Marker = marker", adapter);
        Assert.Contains("observed=ReadStates(conn,tx,DocumentId,DocumentIds,Archive,out _,out var linkProof,snapshot:true", adapter);
        Assert.Contains("var native=observed[id];", adapter);
        Assert.Contains("!MatchesRetainedMarker(originals[id].MarkerExists,native.MarkerExists,native.Marker)",adapter);
        Assert.Contains("if (!reader.Read()) return !reader.NextResult() && !archive;", adapter);
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, tx);", adapter);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/MainWindow.KpArchive.cs"));
        Assert.Contains("if (nonce is null) ToggleKpArchive(doc);", ui);
        Assert.Contains("else RunOwnedKpArchive(doc, nonce);", ui);
        Assert.Contains("КП возвращено в работу", ui);
    }

    [Fact]
    public void PublicationRequiresExactlyOneNativeArchiveMarkerOrPhysicalRestoreAbsence()
    {
        const string key = "gmc_kp_archived:28";
        const string marker = "2026-12-17 historical marker ";
        static DataTable Table(params (string? Key, string? Value)[] rows)
        {
            var t = new DataTable(); t.Columns.Add("key", typeof(string)); t.Columns.Add("value", typeof(string));
            foreach (var (k, v) in rows) t.Rows.Add(k, v);
            return t;
        }
        bool Matches(bool archive, params (string? Key, string? Value)[] rows)
        {
            using var data = Table(rows);
            using var reader = data.CreateDataReader();
            return SqlServerWorkspace.SqlKpArchiveCommand.MatchesPublishedMarker(reader, key, archive,
                SqlWriteValue.From(archive ? marker : null));
        }
        Assert.True(Matches(true, (key, marker)));
        Assert.False(Matches(true));
        Assert.False(Matches(true, (key, marker.TrimEnd())));
        Assert.False(Matches(true, (key, null)));
        Assert.False(Matches(true, (key.ToUpperInvariant(), marker)));
        Assert.False(Matches(true, (key + " ", marker)));
        Assert.False(Matches(true, (key, marker), (key, marker)));
        Assert.True(Matches(false));
        Assert.False(Matches(false, (key, null)));
        Assert.False(Matches(false, (key, "")));
        Assert.False(Matches(false, (key + " ", null)));

        using var archived = Table((key, marker));
        using var empty = Table();
        using var later = Table();
        using var ambiguousArchive = new DataTableReader([archived, later]);
        using var ambiguousRestore = new DataTableReader([empty, later]);
        Assert.False(SqlServerWorkspace.SqlKpArchiveCommand.MatchesPublishedMarker(ambiguousArchive, key, true,
            SqlWriteValue.From(marker)));
        Assert.False(SqlServerWorkspace.SqlKpArchiveCommand.MatchesPublishedMarker(ambiguousRestore, key, false,
            SqlWriteValue.From(null)));
    }

    private static SqlWriteValue[] Header(long? agreementId,string? annex,bool legal=true, double? declaredTotal=null, string? lockedBy=null)
    {
        using var table=new DataTable();
        var values=new object?[legal?43:41];
        values[30]=declaredTotal;
        values[39]=lockedBy;
        if(legal)
        {
            values[^2]=agreementId;
            values[^1]=annex;
        }
        for(var i=0;i<values.Length;i++) table.Columns.Add(new DataColumn("c"+i,typeof(object)));
        table.Rows.Add(values);
        using var reader=table.CreateDataReader();
        Assert.True(reader.Read());
        return SqlServerWorkspace.DecodeKpArchiveHeader(reader,legal);
    }
}
