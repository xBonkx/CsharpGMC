namespace GmcSmeta.Core.Tests;

public sealed class EstimateContextSelectionSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void KpColorSubmenuUsesTheSameExactGuardAsPaletteCommands()
    {
        var menu = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("colors.IsEnabled = FillEstimateColorItems(colors.Items, document, revision, selection, colorIds, SelectionCurrent);", menu);
        Assert.DoesNotContain("colors.IsEnabled = canWrite", menu);
        var guardStart = menu.IndexOf("private bool FillEstimateColorItems(", StringComparison.Ordinal);
        Assert.True(guardStart >= 0);
        var guard = menu[guardStart..menu.IndexOf("private void EstimateColor_Click(", guardStart, StringComparison.Ordinal)];
        Assert.Contains("selectionCurrent() &&", guard);
        Assert.Contains("bool Current() => ViewCurrent() && EstimateColorIds(snapshot, selection).SequenceEqual(ids);", guard);
        Assert.Contains("var nonce = _scopedReadNonce;", guard);
        Assert.Contains("nonce == _scopedReadNonce", guard);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(originals, _scopedCells)", guard);
        Assert.Contains("inlineStages == _inlineStagesOn", guard);
        Assert.Contains("ReferenceEquals(stageSnapshot, _inlineStagesOn ? _inlineStagesData : null)", guard);
        Assert.Contains("if (nonce is not null)", guard);
        Assert.DoesNotContain("if (_scopedReadNonce is not null)", guard);
        Assert.Contains("EstimateWriteStateCurrent() && !GridEditInteraction.HasActiveCellEditor(EstimateGrid)", guard);
        Assert.Contains("ScopedColorReady(snapshot, ids)", guard);
        Assert.Contains("selection.Where(row => row.IsGroup).Select(row => row.GroupKey)", guard);
        Assert.Contains("selection.Where(row => row.IsSystem && !row.IsGroup && !row.IsTypeHeader)", guard);
        Assert.Contains("() => TargetsCurrent() && CanWriteColor(), TargetsCurrent", guard);
        Assert.Contains(".IsSupersetOf(selection) && EstimateColorIds(snapshot, selection).SequenceEqual(ids)", guard);
        var owner = Source("EstimateView.ScopedCells.cs");
        Assert.Contains("SqlNoteWriteBatchAdapter.MaxEstimateColorPositions", owner);
        Assert.Contains("SqlSchema32NoteCommand.CreateEstimateColor(nonce, rows, operation, session,", owner);
        var preparation = owner[owner.IndexOf("private async Task RunScopedPalettePreparationAsync", StringComparison.Ordinal)..];
        var worker = preparation.IndexOf("prepared = await Task.Run(prepare)", StringComparison.Ordinal);
        var release = preparation.IndexOf("Interlocked.Decrement(ref _pendingWrites)", worker, StringComparison.Ordinal);
        var recheck = preparation.IndexOf("if (!current())", release, StringComparison.Ordinal);
        var dispatch = preparation.IndexOf("await submit(prepared)", recheck, StringComparison.Ordinal);
        Assert.True(worker > 0 && release > worker && recheck > release && dispatch > recheck);
        Assert.Contains("_scopedWritePending = true;", preparation);
        Assert.Contains("AttachSaveCloseGuard();", preparation);
        Assert.Contains(": CanAppendImport(revision) && !HasUnsettledCacheWrites", guard);
        Assert.Contains("if (!CanApply())", guard);
        Assert.Contains("nonce == _scopedReadNonce", guard);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(originals, _scopedCells)", guard);
        Assert.Contains("GroupKeys().SequenceEqual(groupKeys) && SystemIds().SequenceEqual(systemIds)", guard);
        Assert.Contains("await SaveScopedColorAsync(snapshot, ids, color, groupKeys, systemIds,", guard);
        Assert.Contains("ownerBeforeAdmission: targetsCurrent, cellOutcome: settle", owner);
        Assert.Contains("}, CanApply);", guard);
        Assert.Contains("return ViewCurrent() && CanWriteColor();", guard);
    }

    [Fact]
    public void ColorMenuResolvesTargetsOnceOnOpenButAgainBeforeWriting()
    {
        var source = Source("EstimateView.TemporaryView.cs");
        var fillStart = source.IndexOf("private bool FillEstimateColorItems(", StringComparison.Ordinal);
        var toolbarStart = source.IndexOf("private void EstimateColor_Click(", fillStart, StringComparison.Ordinal);
        var fill = source[fillStart..toolbarStart];
        Assert.Contains("EstimateColorIds(document, selection) is { Length: > 0 } colorIds", source[..fillStart]);
        Assert.Contains("var selectedIds = EstimateColorIds(snapshot, selection);", source[toolbarStart..]);
        Assert.Contains("FillEstimateColorItems(menu.Items, snapshot, revision, selection, selectedIds, SelectionCurrent);",
            source[toolbarStart..]);
        Assert.DoesNotContain("var ids = EstimateColorIds", fill);
        Assert.Contains("bool CanApply() => Current() && CanWriteColor();", fill);
        Assert.Contains("return ViewCurrent() && CanWriteColor();", fill);
    }

    [Fact]
    public void EmptyFilteredGridCannotUseHiddenAnchor()
    {
        var menu = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("hit is null && (EstimateGrid.Items.Count > 0 || _rows.Count > 0", menu);
        Assert.Contains("emptyDocument = hit is null && _rows.Count == 0 && selection.Length == 0", menu);
        Assert.Contains("canWrite && (ordinaryAnchor || emptyDocument)", menu);
        Assert.Contains("CanWrite() && ordinaryAnchor && targetCell.IsValid", menu);
    }

    [Fact]
    public void MixedAndVirtualSelectionsCannotSilentlyRunPartialStructuralCommands()
    {
        var menu = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("bool RealRowsPresent() => selection.Length <= 32", menu);
        Assert.Contains("selection.All(row => row.IsVirtual || _rows.Contains(row))", menu);
        Assert.Contains("GridRowSequence.MissingReferences(_rows, selection.Where(row => !row.IsVirtual).ToArray()) is null", menu);
        Assert.Contains("var allReal = selection.Length > 0 && selection.All(row => !row.IsVirtual) && RealRowsPresent();", menu);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(EstimateGrid, selection, selected) &&", menu);
        Assert.Contains("RealRowsPresent();", menu);
        Assert.Contains("!row.IsSystem && !row.IsAreaSummary && row.Id > 0", menu);
        Assert.Contains("canWrite && positionsOnly", menu);
        Assert.Contains("canWrite && rootsOnly && selection.All", menu);
        Assert.Contains("var bulkPositions = nSel > 1 && positionsOnly;", menu);
        Assert.Contains("if (!item.IsEnabled || !SelectionCurrent()", menu);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(EstimateGrid, selection, selected)", menu);
        Assert.Contains("ReferenceEquals(document, _estimate)", menu);
    }

    [Theory]
    [InlineData("EstimateView.TemporaryView.cs", "EstimateGrid")]
    [InlineData("EstimateView.Materials.cs", "MaterialsGrid")]
    [InlineData("EstimateView.CostSummary.cs", "SummaryGrid")]
    public void RowMenusSharePlacementAndExactLiveSelection(string file, string grid)
    {
        var source = Source(file);
        Assert.Contains("ContextMenuTarget.OpenRowMenu(" + grid + ", e, menu)", source);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(" + grid + ", selection,", source);
        var target = Source("ContextMenuTarget.cs");
        Assert.Contains("grid.IsLoaded && grid.IsVisible && grid.IsEnabled", target);
        Assert.Contains("GridSelectionScope.MatchesRows(grid, selection)", target);
        Assert.Contains("IsKeyboardInvocation(e)", target);
    }

    [Fact]
    public void AreaSummaryIsAnAnchorOnlyForNormalInsertAndMove()
    {
        var guard = Source("EstimateView.CommandSelection.cs");
        Assert.Contains("bool allowAreaSummary = false", guard);
        Assert.Contains("row.Source.ParentPositionId is null && row.Id > 0", guard);
        Assert.Contains("(component || !IsAreaStructuralAnchor(selected))", Source("EstimateView.Sections.cs"));
        Assert.Contains("(component || !IsAreaStructuralAnchor(anchor))", Source("EstimateView.PendingInsert.cs"));
        var menu = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("singleReal && IsAreaStructuralAnchor(selected!)", menu);
        Assert.Contains("canWrite && ordinaryAnchor && selected is { IsSystem: false }", menu);
        Assert.Contains("positionInsert && allowEmptyRoot && IsAreaStructuralAnchor(anchor)", Source("EstimateView.Undo.cs"));
        Assert.Contains("CommandSelectionCurrent(picked, allowAreaSummary: true)", Source("EstimateView.DragDrop.cs"));
        Assert.Contains("CommandSelectionCurrent(selected, allowAreaSummary: true)", Source("EstimateView.BatchMove.cs"));
    }

    [Fact]
    public void SectionDialogsRetainRevisionAndSelectionUntilWrite()
    {
        var code = Source("EstimateView.Sections.cs");
        Assert.Contains("name, subsection, anchorId, revision, baseline));", code);
        Assert.Contains("systemId, name, revision, baseline));", code);
        Assert.Contains("SqlServerDatabase.DeleteSection(_sqlConnectionString, _contractId, sectionId, revision, baseline)", code);
        Assert.Contains("await MovePositionBlockAsync(snapshot, revision, picked, to, anchor, selectedRows,", code);
        var move = Source("EstimateView.BatchMove.cs");
        Assert.Contains("SqlServerDatabase.DragPositions(", move);
        Assert.Contains("_sqlConnectionString, _contractId, roots, targetSystem, after, revision", move);
        Assert.Contains("revision != _serverRevision || revision != _publishedEstimateRevision", move);
        Assert.Contains("PublishMovePreview(preview, moneyPending, targetSystem)", move);
        Assert.True(move.IndexOf("PublishMovePreview(preview, moneyPending, targetSystem)", StringComparison.Ordinal) <
            move.IndexOf("await _writeLock.WaitAsync()", StringComparison.Ordinal));
        Assert.Contains("!ReferenceEquals(primary, EstimateGrid.SelectedItem)", code);
        Assert.Contains("!ReferenceEquals(EstimateGrid.SelectedItem, selected)", code);
        Assert.Contains("showDeleteFailure: true", code);
    }

    [Fact]
    public void CopySystemUsesCurrentRealRowAndItsOwningSection()
    {
        var menu = Source("EstimateView.TemporaryView.cs");
        var cells = Source("EstimateView.Cells.cs");
        Assert.Contains("ordinaryAnchor && CopySourceSystem(selected) is not null", menu);
        Assert.Contains("selected is null || selected.IsVirtual || !_rows.Contains(selected)", cells);
        Assert.Contains("SystemCopySource.Resolve(selected.Source", cells);
        // Защита переехала в EstimateView.SystemCopy.cs (Current()) в положительной форме.
        Assert.Contains("source is not null && ReferenceEquals(CopySourceSystem(selected), source)",
            Source("EstimateView.SystemCopy.cs"));
    }

    [Fact]
    public void DisabledEstimateMenuCommandsExplainLockS01AndSelection()
    {
        var menu = Source("EstimateView.TemporaryView.cs").Replace("\r\n", "\n");
        Assert.Contains("ExplainDisabled(duplicate, DuplicateDisabledReason);", menu);
        Assert.Contains("ExplainDisabled(toSections, ToSectionsDisabledReason);", menu);
        Assert.Contains("ExplainDisabled(copySystem, CopySystemDisabledReason);", menu);

        var explain = LocalFunction(menu, "void ExplainDisabled(MenuItem item, Func<string> reason)");
        Assert.Contains("if (item.IsEnabled) return;", explain);
        Assert.Contains("item.ToolTip = reason();", explain);
        Assert.Contains("ToolTipService.SetShowOnDisabled(item, true);", explain);

        var duplicate = LocalFunction(menu, "string DuplicateDisabledReason()");
        Assert.Contains("return ScopedDuplicateDisabledHint;", duplicate);
        Assert.Contains("Выберите обычные позиции КП со всеми их комплектующими.",
            Source("EstimateView.ScopedClipboardRoot.cs"));
        Assert.Contains("Выберите обычные позиции или комплектующие без заголовков и групп.", duplicate);

        var toSections = LocalFunction(menu, "string ToSectionsDisabledReason()");
        Assert.Contains("В S-01 выберите обычные верхние позиции КП из допустимых разделов без чужих и вложенных связей.", toSections);
        Assert.Contains("Превратить в раздел можно только верхние позиции одной системы.", toSections);

        var copySystem = LocalFunction(menu, "string CopySystemDisabledReason()");
        Assert.Contains("Выберите систему или подраздел в обычном КП и дождитесь сохранения. Из этапа можно скопировать систему в другое обычное КП.", copySystem);
        Assert.Contains("Выберите одну систему или её позицию.", copySystem);

        string[] userText =
        [
            "Смета подписана и заблокирована.",
            "Дождитесь сохранения или обновления сметы.",
            "Выберите обычные позиции или комплектующие без заголовков и групп.",
            "В S-01 выберите обычные верхние позиции КП из допустимых разделов без чужих и вложенных связей.",
            "Превратить в раздел можно только верхние позиции одной системы.",
            "Копирование доступно в обычном КП для корневой системы без подразделов и м².",
            "Выберите одну систему или её позицию."
        ];
        foreach (var text in userText)
            Assert.DoesNotContain("_", text);

        foreach (var body in new[] { duplicate, toSections, copySystem })
        {
            Assert.Contains("if (document?.Locked == true)", body);
            Assert.Contains("Смета подписана и заблокирована.", body);
            Assert.Contains("if (_scopedReadNonce is not null)", body);
            Assert.Contains("if (!canWrite)", body);
            Assert.Contains("Дождитесь сохранения или обновления сметы.", body);
            var locked = body.IndexOf("document?.Locked == true", StringComparison.Ordinal);
            var scoped = body.IndexOf("_scopedReadNonce is not null", StringComparison.Ordinal);
            var write = body.IndexOf("!canWrite", StringComparison.Ordinal);
            Assert.True(locked >= 0 && locked < scoped && scoped < write);
        }

        Assert.Contains("canWrite && positionsOnly", menu);
        Assert.Contains("canWrite && rootsOnly && selection.All(row => row.Source.SystemId == selected.Source.SystemId)", menu);
        Assert.Contains("ordinaryAnchor && CopySourceSystem(selected) is not null", menu);
    }

    private static string LocalFunction(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "Missing local function: " + signature);
        var end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
        Assert.True(end > start, "Missing local function end: " + signature);
        return source[start..end];
    }

    [Fact]
    public void DirectClipboardAndStructuralCommandsDoNotDropMixedSelections()
    {
        var guard = Source("EstimateView.CommandSelection.cs");
        Assert.Contains("!row.IsVirtual && !row.IsAreaSummary", guard);
        Assert.Contains("rows.All(current.Contains)", guard);
        Assert.Contains("GridSelectionScope.MatchesRows(EstimateGrid, rows)", guard);
        Assert.Contains("current.SequenceEqual(expected, ReferenceEqualityComparer.Instance)", Source("GridSelectionScope.cs"));
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", guard);
        Assert.Contains("revision == _serverRevision && revision == _publishedEstimateRevision", guard);
        var clipboard = Source("EstimateView.Clipboard.cs");
        Assert.Contains("!CommandSelectionCurrent(selected) || selected.Any(row => row.IsSystem", clipboard);
        Assert.Contains("var last = _rows.LastOrDefault(members.Contains)", clipboard);
        Assert.Contains("!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selected)", clipboard);
        Assert.Contains("row.Source.ParentPositionId is not null || row.Source.OutOfKp", clipboard);
        var sections = Source("EstimateView.Sections.cs");
        Assert.Contains("targetCurrent: () => CommandWriteCurrent(snapshot, revision)", sections);
        Assert.Contains("!ActiveEstimateWriter()", sections);
        Assert.Contains("selected.IsPendingInsert && (anchorDraft is null || !CanUsePendingInsertAnchor(selected))", sections);
        Assert.Contains("_saveError ??= (insertDispatched && !insertReceiptReceived", sections);
        Assert.Contains(": \"Добавление не подтверждено: \") + ex.Message;", sections);
        Assert.Contains("var realAfterId = anchorDraft is null ? afterId : ResolvePendingAnchor(anchorDraft)", sections);
        var import = Source("EstimateView.Import.cs");
        Assert.Contains("!CommandWriteCurrent(snapshot, revision) || !TargetCurrent()", import);
        var numeric = Source("EstimateView.Work.cs");
        Assert.Contains("!EstimateGrid.CurrentCell.Equals(anchor)", numeric);
        Assert.Contains("!CommandWriteCurrent(snapshot, revision) || !TargetsCurrent()", numeric);
        Assert.Contains("connection, contractId, field, edits, revision, baseline", numeric);
    }

    [Fact]
    public void StructuralCommandsRejectProductionBeforeOpeningSqlConnection()
    {
        const string connection = "Server=.;Database=GmcSmetaProduction;Trusted_Connection=True";
        const string revision = "test-revision";
        Assert.Throws<InvalidOperationException>(() =>
            GmcSmeta.Core.Db.SqlServerDatabase.AddPosition(connection, 1, 2, null, null, revision));
        Assert.Throws<InvalidOperationException>(() =>
            GmcSmeta.Core.Db.SqlServerDatabase.MovePosition(connection, 1, 2, 3, 1, revision));
        Assert.Throws<InvalidOperationException>(() =>
            GmcSmeta.Core.Db.SqlServerDatabase.DeletePositions(connection, 1, new long[] { 3 }, revision));
        Assert.Throws<InvalidOperationException>(() =>
            GmcSmeta.Core.Db.SqlServerDatabase.AddSection(connection, 1, "Тест", false, null, revision));
        Assert.Throws<InvalidOperationException>(() =>
            GmcSmeta.Core.Db.SqlServerDatabase.RenameSection(connection, 1, 2, "Тест", revision));
        Assert.Throws<InvalidOperationException>(() =>
            GmcSmeta.Core.Db.SqlServerDatabase.DeleteSection(connection, 1, 2, revision));
    }
}
