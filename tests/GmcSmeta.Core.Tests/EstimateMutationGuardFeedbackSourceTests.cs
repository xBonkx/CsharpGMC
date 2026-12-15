namespace GmcSmeta.Core.Tests;

// CTX-020.01 (silent-write, приёмка r3): «Снять блокировку сметы» и «Удалить»
// (строка сметы) не должны отказывать молча — каждый guard до confirm-диалога
// обязан показать причину отказа в строке состояния. Сама запись при этом идёт
// с ревизией, зафиксированной на момент открытия команды, и завершается
// обязательной сверкой (readback) — см. E2E-покрытие unlock/delete round-trip.
public sealed class EstimateMutationGuardFeedbackSourceTests
{
    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    private static string Between(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, startMarker + " not found");
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.True(end > start, endMarker + " not found after " + startMarker);
        return source[start..end];
    }

    [Fact]
    public void LockToggleReportsWhyTheCommandDeclines()
    {
        var header = Source("GmcSmeta.App", "EstimateView.Header.cs");
        var toggle = Between(header,
            "private async void LockToggle_Click", "private void SetSmrControls");
        Assert.Contains("CanChangeHeader(snapshot, revision, allowLocked: true)", toggle);
        Assert.Contains(
            "SetStatus(\"Блокировка: документ изменился или занят сохранением. Откройте меню заново.\", true)",
            toggle);
        // подтверждение по умолчанию «Нет»; запись — с зафиксированной ревизией
        Assert.Contains("MessageBoxImage.Question, MessageBoxResult.No", toggle);
        Assert.Contains(
            "SqlServerWorkspace.SetContractLocked(_sqlConnectionString, _contractId, toLock, revision)", toggle);
        // отказ записи шапки не может быть молчаливым: readback стирает transient-статус
        Assert.Contains("MessageBox.Show(Window.GetWindow(this),", header);
        Assert.Contains("Данные перечитаны с SQL Server; неподтверждённая правка не повторялась.", header);
    }

    [Fact]
    public void OwnedContractSignatureUsesOneConfirmedLifecycleRoute()
    {
        var menu = Source("GmcSmeta.App", "EstimateView.DocumentActions.cs");
        var header = Source("GmcSmeta.App", "EstimateView.Header.cs");
        var scoped = Source("GmcSmeta.App", "EstimateView.ScopedContractLock.cs");
        var adapter = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.ContractLockCommand.cs");
        Assert.Contains("CanStartScopedContractLock(snapshot)", menu);
        Assert.Contains("await ToggleScopedContractLockAsync(snapshot)", header);
        Assert.True(scoped.IndexOf("await SqlServerWorkspace.SqlContractLockCommand.CaptureReviewedAsync", StringComparison.Ordinal) <
            scoped.IndexOf("ConfirmContractLock(desired)", StringComparison.Ordinal));
        Assert.Contains("if (!Current())", scoped);
        Assert.Contains("await SubmitScopedEstimateAsync", scoped);
        Assert.DoesNotContain("SetContractLocked(", scoped);
        Assert.DoesNotContain("BumpRevision(", adapter);
        Assert.DoesNotContain("CheckRevision(", adapter);
        Assert.Contains("before != original", adapter);
        Assert.Contains("var expected = before with", adapter);
        Assert.Contains("after != expected", adapter);
        var terminal = Between(adapter, "private SqlWriteReceipt ApplyCore(", "private static SqlWriteValue Value(");
        Assert.True(terminal.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal) >= 0);
        Assert.True(terminal.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal) <
            terminal.IndexOf("var after = Read(", StringComparison.Ordinal));
        var executor = Source("GmcSmeta.Core", "Db/SqlWriteExecutor.cs");
        Assert.Contains("adapter is SqlServerWorkspace.SqlContractLockCommand estimateSignature", executor);
        Assert.Contains("estimateSignature.ApplyAndRecord(conn, tx, intent)", executor);
        Assert.Contains("SqlWriteBinaryCodec.Scalar", adapter);
        Assert.Contains("includeContent: false", adapter);
        Assert.Contains("signature.ReadReceiptValues", Source("GmcSmeta.App", "EstimateView.ScopedStructure.cs"));
    }

    [Fact]
    public void OwnedSignatureFreezesThreeNativeFieldsAndConflictsOnlyWithItsDocument()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var owner = new GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractLockCommand.Owner(10, "main", 20, null, null, null, "", null);
        var original = new GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractLockCommand.Original(
            epoch, 30, owner, false, "", null, new string('A', 64));
        var stamp = new DateTime(2026, 12, 15, 20, 1, 2, DateTimeKind.Local).AddTicks(123);
        var command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractLockCommand.Create(nonce, original, true,
            Guid.NewGuid(), Guid.NewGuid(), "author", stamp);
        Assert.Equal(3, command.Intent.Changes.Count);
        Assert.Equal(DateTime.SpecifyKind(stamp, DateTimeKind.Unspecified),
            command.Intent.Changes.Single(c => c.Target.Field == "locked_at").Desired.Value);
        Assert.Equal("author", command.Intent.Changes.Single(c => c.Target.Field == "locked_by").Desired.Value);
        var plan = GmcSmeta.Core.Db.SqlWriteExecutor.Prepare(command.Intent, command).DomainScope;
        GmcSmeta.Core.Db.SqlWriteScopePlan State(long id) => new([
            new(new(GmcSmeta.Core.Db.SqlWriteEntity.Contract, id, GmcSmeta.Core.Db.SqlWriteScopeRole.State),
                GmcSmeta.Core.Db.SqlWriteLockMode.Shared)]);
        Assert.True(plan.ConflictsWith(State(30)));
        Assert.False(plan.ConflictsWith(State(31)));
        var locked = original with { Locked = true, LockedBy = "peer", LockedAt = stamp, Identity = owner with { Kind = "kp" } };
        var unlock = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractLockCommand.Create(nonce, locked, false,
            Guid.NewGuid(), Guid.NewGuid(), "author", stamp);
        Assert.Null(unlock.Intent.Changes.Single(c => c.Target.Field == "locked_at").Desired.Value);
        Assert.Equal("", unlock.Intent.Changes.Single(c => c.Target.Field == "locked_by").Desired.Value);
        Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() =>
            GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractLockCommand.Create(nonce,
                original with { Identity = owner with { Kind = "kp" } }, true,
                Guid.NewGuid(), Guid.NewGuid(), "author", stamp));
    }

    [Theory]
    [InlineData("", null, false)]
    [InlineData("dns", 40L, false)]
    [InlineData("unknown", null, true)]
    public void SignatureFencesExistingTagByIdentityAndOnlyAbsentNonemptyTagByCatalog(
        string form, long? tagId, bool conflictsWithTagCreation)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var owner = new GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractLockCommand.Owner(
            10, "dop", 20, 29, null, null, form, tagId);
        var original = new GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractLockCommand.Original(
            Guid.NewGuid(), 30, owner, false, "", null, new string('A', 64));
        var command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractLockCommand.Create(
            nonce, original, true, Guid.NewGuid(), Guid.NewGuid(), "author", DateTime.Now);
        var plan = GmcSmeta.Core.Db.SqlWriteExecutor.Prepare(command.Intent, command).DomainScope;

        GmcSmeta.Core.Db.SqlWriteScopePlan Exclusive(GmcSmeta.Core.Db.SqlWriteEntity entity, long id,
            GmcSmeta.Core.Db.SqlWriteScopeRole role, string? partition = null) => new([
                new(new(entity, id, role, partition), GmcSmeta.Core.Db.SqlWriteLockMode.Exclusive)]);

        Assert.Equal(conflictsWithTagCreation, plan.ConflictsWith(Exclusive(
            GmcSmeta.Core.Db.SqlWriteEntity.Tag, 1, GmcSmeta.Core.Db.SqlWriteScopeRole.CatalogKey, "tags")));
        Assert.Equal(tagId.HasValue, plan.ConflictsWith(Exclusive(
            GmcSmeta.Core.Db.SqlWriteEntity.Tag, 40, GmcSmeta.Core.Db.SqlWriteScopeRole.Identity)));
        Assert.False(plan.ConflictsWith(Exclusive(
            GmcSmeta.Core.Db.SqlWriteEntity.Tag, 41, GmcSmeta.Core.Db.SqlWriteScopeRole.Identity)));
        Assert.True(plan.ConflictsWith(Exclusive(
            GmcSmeta.Core.Db.SqlWriteEntity.Contract, 29, GmcSmeta.Core.Db.SqlWriteScopeRole.State)));
        Assert.True(plan.ConflictsWith(Exclusive(
            GmcSmeta.Core.Db.SqlWriteEntity.Agreement, 20, GmcSmeta.Core.Db.SqlWriteScopeRole.State)));
        Assert.True(plan.ConflictsWith(Exclusive(
            GmcSmeta.Core.Db.SqlWriteEntity.Object, 10, GmcSmeta.Core.Db.SqlWriteScopeRole.State)));
        Assert.False(plan.ConflictsWith(Exclusive(
            GmcSmeta.Core.Db.SqlWriteEntity.Contract, 31, GmcSmeta.Core.Db.SqlWriteScopeRole.State)));
    }

    [Fact]
    public void SignaturePinsArchiveAndLegalMappingOnlyInWriteTransaction()
    {
        var adapter = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.ContractLockCommand.cs");
        Assert.Contains("var shared = tx.IsolationLevel == IsolationLevel.Snapshot ? \"\" : \" WITH(HOLDLOCK)\";", adapter);
        Assert.Contains("ON DATALENGTH(c.form)>0 AND t.[key]=c.form", adapter);
        Assert.Contains("DATALENGTH(t.[key])=DATALENGTH(c.form)", adapter);
        Assert.Contains("CONVERT(varbinary(64),t.[key])=CONVERT(varbinary(64),c.form)", adapter);
        Assert.Contains("FROM dbo.meta m\" + shared", adapter);
        Assert.Contains("FROM dbo.agreement_migration_links ml\" + shared", adapter);
    }

    [Fact]
    public void RowDeleteReportsWhyTheCommandDeclines()
    {
        var sections = Source("GmcSmeta.App", "EstimateView.Sections.cs");
        var position = Between(sections,
            "private async void DeletePosition_Click", "/// <summary>Run every structural command");
        var section = Between(sections,
            "private async void DeleteSection_Click", "private async void MoveSection_Click");
        foreach (var delete in new[] { position, section })
        {
            Assert.Contains("SetStatus(\"Удаление: смета заблокирована. Сними блокировку («Действия»).\", true)",
                delete);
            Assert.Contains("Заверши редактирование ячейки перед удалением.", delete);
        }
        // Legacy fallback retains the fixed dialog revision. The normal route
        // accepts a visible selection and chains only confirmed SQL revisions.
        Assert.Contains("SqlServerDatabase.DeletePositions(", position);
        Assert.Contains("positionIds, rev, baseline)", position);
        Assert.Contains("EnqueuePositionDeleteAsync(snapshot, positionIds, selected)", position);
        Assert.Contains("ReferenceEquals(displaySnapshot, _deletePreview ?? _estimate)", position);
        var queue = Source("GmcSmeta.App", "EstimateView.DeleteQueue.cs");
        Assert.Contains("PublishDeletePreview(snapshot, session.Queue.PreviewIds)", queue);
        Assert.Contains("session.Revision != _serverRevision", queue);
        Assert.Contains("session.Revision = _serverRevision = result.Revision", queue);
        Assert.Contains("SqlServerDatabase.DeletePositions(", queue);
        Assert.Contains("session.Queue.Stop(attempted)", queue);
        Assert.Contains("await ReloadDocumentAsync();", queue);
        Assert.True(queue.IndexOf("PublishDeletePreview(snapshot, session.Queue.PreviewIds)", StringComparison.Ordinal) <
            queue.IndexOf("await DrainPositionDeletesAsync(session, selected)", StringComparison.Ordinal));
        var drain = queue[queue.IndexOf("private async Task DrainPositionDeletesAsync", StringComparison.Ordinal)..];
        Assert.Contains("var baseline = MoveWriteBaseline(revision)", drain);
        Assert.Contains("batch, revision, baseline", drain);
        Assert.Contains("AcceptMoveReceipt(result)", drain);
        Assert.True(drain.IndexOf("await _writeLock.WaitWithoutBaselineAsync()", StringComparison.Ordinal) <
            drain.IndexOf("SqlServerDatabase.DeletePositions(", StringComparison.Ordinal));
        Assert.True(drain.IndexOf("if (!result.Saved)", StringComparison.Ordinal) <
            drain.IndexOf("session.Queue.ConfirmActive()", StringComparison.Ordinal));
    }
}
