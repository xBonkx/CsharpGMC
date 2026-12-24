using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private const string ScopedExcelTablePasteHint =
        "Для таблицы Excel выберите заголовок раздела или одну обычную строку в открытом КП. Для числового столбца выберите доступную ячейку с числом.";

    private bool CanStartScopedExcelTablePaste(EditableEstimateRow? anchor) =>
        anchor is { IsVirtual: false, IsSub: false, IsAreaSummary: false,
            IsGroup: false, IsTypeHeader: false, Source.OutOfKp: false } &&
        ReferenceEquals(EstimateGrid.CurrentItem, anchor) && CanStartScopedPositionInsert(anchor) &&
        _scopedPositionInsertOriginals?.TryGetValue(anchor.Source.SystemId, out var section) == true &&
        section.RequiresProtectedIdentity;

    private async Task PasteScopedExcelTableAsync(string text, uint expectedSequence,
        EstimateDocument snapshot, EditableEstimateRow? anchor)
    {
        if (anchor is null || _scopedReadNonce is not { } nonce ||
            _scopedPositionInsertOriginals is not { } originals ||
            !originals.TryGetValue(anchor.Source.SystemId, out var section) ||
            _scopedCursor is not { IsPartial: false } cursor)
        {
            SetStatus(ScopedExcelTablePasteHint, true);
            return;
        }
        var anchorRow = anchor.Source;
        var visit = _scopedEstimateVisit;
        var owner = _scopedSession;
        var connection = _sqlConnectionString;
        var window = Window.GetWindow(this);
        long? after = anchor.IsSystem ? null : anchor.Id;
        // Submit itself marks a pending write before it checks the owner.
        // Recheck target and snapshot here, not the initial idle-queue guard.
        bool BeforeAdmission() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            expectedSequence != 0 && expectedSequence == ClipboardMenuMetadata.Sequence &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(originals, _scopedPositionInsertOriginals) && ReferenceEquals(window, Window.GetWindow(this)) &&
            ReferenceEquals(anchorRow, anchor.Source) && _scopedReadNonce == nonce && _sqlConnectionString == connection &&
            _scopedEstimateVisit == visit && _scopedSession == owner && _scopedStructureIdentity == section.Identity &&
            ReferenceEquals(EstimateGrid.CurrentItem, anchor) && ReferenceEquals(EstimateGrid.SelectedItem, anchor) &&
            CommandSelectionCurrent([anchor]) && !snapshot.Locked && !_serverConflict &&
            _publishedEstimateRevision == _serverRevision && _visibleEstimateMode == "estimate" && !_inlineStagesOn &&
            EstimateWriteStateCurrent() && ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) == true;
        bool Current() => BeforeAdmission() && CanStartScopedExcelTablePaste(anchor);
        if (!Current()) { SetStatus(ScopedExcelTablePasteHint, true); return; }

        var display = ScopedPasteDisplay(BeforeAdmission, anchorRow.SystemId, projectBatchMoney: true);
        var outcome = PendingCellOutcome.Rejected;
        try
        {
            // Excel supplies immutable text, never an internal copied-row or
            // family marker. Parse every cell before any writer is prepared.
            var (table, copies) = await Task.Run(() =>
            {
                var parsed = PastedPositions.Parse(text);
                return (parsed, PastedPositions.AsOrdinaryCopyRows(parsed));
            });
            if (!Current())
            {
                SetStatus("КП или буфер изменились. Скопируйте таблицу и повторите вставку.", true);
                return;
            }
            if (!await Task.Run(() => SqlRootPositionInsertCommand.SupportsExcelClipboardTable(section, copies, after)))
            {
                SetStatus("Таблица не помещается в одну операцию или порядок раздела изменился.", true);
                return;
            }
            if (!Current()) return;
            var destination = anchor.IsSystem ? "в конец раздела" : $"после строки «{anchorRow.Name}»";
            if (!ConfirmExcelPaste(table, section.Name, $"Из буфера обмена, {destination}. Отсутствующие наименования будут добавлены в справочник.")) return;
            if (!Current()) return;
            // The dense tree proof places a root after its whole family. A heading appends
            // after the last native root, not after another unconfirmed draft in the grid.
            await Task.Run(() => display.Prepare(copies, after ?? SqlRootPositionInsertCommand.RootBeforeOrder(section,int.MaxValue)));
            if (!Current()) return;
            display.Begin();
            if (!Current()) return;
            var catalog = await SqlRootPositionInsertCommand.CaptureClipboardBatchCatalogAsync(connection, nonce, copies, cursor, allowMissing: true);
            if (!Current()) return;
            var prepared = await Task.Run(() =>
            {
                var command = SqlRootPositionInsertCommand.CreateOwnedExcelClipboardTable(nonce, section, copies,
                    catalog, after, Guid.NewGuid(), owner);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            if (!Current()) return;
            await SubmitScopedEstimateAsync(prepared, $"Вставка строк из Excel: {copies.Length}",
                "root_position_creation", copies[0].Name, ownerBeforeAdmission: BeforeAdmission,
                cellOutcome: result => outcome = result);
        }
        catch (Exception ex) { if (Current()) SetStatus("Вставка Excel: " + ex.Message, true); }
        finally { display.Settle(outcome); }
    }

    private bool CanStartScopedFirstClipboard() =>
        _estimate is { } snapshot && _scopedFirstSectionOriginal is { } empty && IsEmptyScopedDocument(snapshot,empty) &&
        ScopedStructureContextReady(snapshot) && ScopedOrderViewReady && !HasNestedCacheActivity &&
        _scopedStructureIdentity==empty.Identity && empty.Identity.ObjectId==_objectId &&
        _doc is {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false} && !snapshot.MoneyFromStages &&
        _scopedFeedCursor?.IsCompletedContinuationOf(_scopedCursor!)==true &&
        _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind)==true &&
        EstimateGrid.SelectedItems.Count==0 && EstimateGrid.SelectedItem is null;

    private bool FirstClipboardShortcutReady()
    {
        if (!CanStartScopedFirstClipboard()) return false;
        var clipboard=ReadClipboardMenuAvailability();
        return clipboard.Kind!=ClipboardMenuKind.Unavailable && (clipboard.Kind!=ClipboardMenuKind.InternalHint ||
            (ClipboardFamilyAtCopy is { } family ? IsCurrentClipboardFamily(family) :
                ClipboardRows.Count is >0 and <=PastedPositions.MaxRows && (ClipboardRows.Count==1 || ClipboardOrdinaryBundle)));
    }

    private async Task PasteScopedFirstClipboardAsync(EstimateDocument snapshot,uint sequence,bool internalCopy,string? text,string? token)
    {
        if (!CanStartScopedFirstClipboard() || _scopedFirstSectionOriginal is not { } empty ||
            _scopedCursor is not {IsPartial:false} cursor || _scopedReadNonce is not { } nonce ||
            Window.GetWindow(this) is not MainWindow shell || sequence==0) return;
        var owner=_scopedSession;
        var visit=_scopedEstimateVisit;
        var cs=_sqlConnectionString;
        var doc=_doc;
        var family=internalCopy ? ClipboardFamilyAtCopy : null;
        var formulaOriginals=internalCopy ? ClipboardFirstFormulas : null;
        bool ClipboardCurrent() => sequence==ClipboardMenuMetadata.Sequence && (!internalCopy ||
            (ClipboardIsOurs && sequence==ClipboardSequenceAtCopy && token==ClipboardTokenAtCopy &&
                (formulaOriginals is null || ReferenceEquals(formulaOriginals,ClipboardFirstFormulas)) &&
                (family is null ? ClipboardFamilyAtCopy is null : family.Token==token && IsCurrentClipboardFamily(family))));
        bool BeforeAdmission() => ClipboardCurrent() && !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(snapshot,_estimate) && ReferenceEquals(empty,_scopedFirstSectionOriginal) &&
            ReferenceEquals(doc,_doc) && ReferenceEquals(shell,Window.GetWindow(this)) && shell.IsCurrentEstimatePage(_contractId,_objectId,this) &&
            ReferenceEquals(cursor,_scopedCursor) && _scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true &&
            _scopedFeedCursor.Version==cursor.Version && _scopedStructureIdentity==empty.Identity && _scopedSession==owner &&
            _scopedReadNonce==nonce && _sqlConnectionString==cs && _scopedEstimateVisit==visit && IsEmptyScopedDocument(snapshot,empty) &&
            !_serverConflict && _publishedEstimateRevision==_serverRevision && !_inlineStagesOn &&
            _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible && EstimateWriteStateCurrent() &&
            ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity && EstimateGrid.SelectedItems.Count==0 &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind)==true;
        if (internalCopy && (family is null ? ClipboardRows.Count!=1 && !ClipboardOrdinaryBundle : !IsCurrentClipboardFamily(family)))
        {
            SetStatus("Для вставки в первый раздел скопируйте обычные строки целиком, со всеми комплектующими.",true);
            return;
        }
        var display=ScopedPasteDisplay(BeforeAdmission,systemId:null,projectBatchMoney:true,firstClipboard:true);
        var outcome=PendingCellOutcome.Rejected;
        try
        {
            if (!BeforeAdmission()) return;
            var frozen=internalCopy ? (family?.Rows.ToArray() ?? ClipboardRows.ToArray()) : null;
            var (table,rows)=await Task.Run(() =>
            {
                if (frozen is not null)
                {
                    if (formulaOriginals is not null)
                    {
                        bool complete=frozen.All(formulaOriginals.ContainsKey) && frozen.All(SqlRootPositionInsertCommand.HasMaterialClipboardRootShape);
                        for (int i=0;i<frozen.Length;i++)
                            if (formulaOriginals.TryGetValue(frozen[i],out var original))
                                frozen[i]=original.Verify(nonce,empty.Identity,bindPlainFamily:complete);
                    }
                    return ((IReadOnlyList<PastedPosition>?)null,frozen);
                }
                if (string.IsNullOrWhiteSpace(text) || EstimateClipboardPolicy.ClassifyNumberColumn(text,out _)!=EstimateClipboardPolicy.NumberColumnKind.Other)
                    throw new SqlWriteDependencyException("В пустом КП нет числовой ячейки. Скопируйте таблицу с наименованиями.");
                var parsed=PastedPositions.Parse(text);
                return ((IReadOnlyList<PastedPosition>?)parsed,PastedPositions.AsOrdinaryCopyRows(parsed));
            });
            if (!BeforeAdmission()) return;
            bool hasChildren=rows.Any(r=>r.Children is {Count:>0});
            var catalogRows=await Task.Run(() =>
            {
                if (family is not null && hasChildren && SqlRootPositionInsertCommand.SupportsFirstClipboardFamilies(empty,rows))
                    return SqlRootPositionInsertCommand.FlattenClipboardGraph(rows);
                if (!hasChildren && SqlRootPositionInsertCommand.SupportsFirstClipboard(empty,rows)) return rows;
                throw new SqlWriteDependencyException("Для первого раздела скопируйте строки со всеми комплектующими. Формулы должны быть локальными и совпадать с исходными значениями.");
            });
            if (!BeforeAdmission() || !ScopedEstimateReady(snapshot)) return;
            if (table is not null && !ConfirmExcelPaste(table,SqlServerDatabase.FirstSectionName,
                "Будет создан первый раздел КП. Отсутствующие наименования добавятся в общий справочник и останутся там при отмене вставки.")) return;
            if (!BeforeAdmission() || !ScopedEstimateReady(snapshot)) return;
            await Task.Run(()=>display.Prepare(rows,null));
            if (!BeforeAdmission() || !ScopedEstimateReady(snapshot)) return;
            display.Begin();
            if (!BeforeAdmission() || !ScopedEstimateReady(snapshot)) return;
            bool reviewedSource=internalCopy && SqlRootPositionInsertCommand.SupportsFirstReviewedCatalogKeys(nonce,empty,rows);
            var ids=await SqlRootPositionInsertCommand.CaptureClipboardBatchCatalogAsync(cs,nonce,catalogRows,cursor,
                allowMissing:table is not null || reviewedSource);
            if (!BeforeAdmission() || !ScopedEstimateReady(snapshot)) return;
            bool registerInternal=reviewedSource && ids.Contains(0);
            if(registerInternal)
            {
                var missing=catalogRows.Where((r,i)=>ids[i]==0).DistinctBy(r=>Catalog.Key(r.Name,r.Unit)).ToArray();
                var names=string.Join("\n",missing.Take(5).Select(r=>$"• {r.Name} ({r.Unit})"));
                if(missing.Length>5)names+=$"\n… и ещё {missing.Length-5}";
                if(MessageBox.Show(shell,$"Добавить в общий справочник новые наименования: {missing.Length}?\n{names}\n\n"+
                    "При отмене вставки в КП эти записи останутся в справочнике.","Вставка в первый раздел",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                if(!BeforeAdmission() || !ScopedEstimateReady(snapshot)) return;
            }
            var prepared=await Task.Run(() =>
            {
                var command=registerInternal
                    ? SqlRootPositionInsertCommand.CreateOwnedFirstReviewedClipboard(nonce,empty,rows,ids,Guid.NewGuid(),owner)
                    : hasChildren ? SqlRootPositionInsertCommand.CreateOwnedFirstClipboardFamilies(nonce,empty,rows,ids,Guid.NewGuid(),owner)
                    : table is not null ? SqlRootPositionInsertCommand.CreateOwnedFirstExcelClipboardTable(nonce,empty,rows,ids,Guid.NewGuid(),owner)
                    : SqlRootPositionInsertCommand.CreateOwnedFirstClipboard(nonce,empty,rows,ids,Guid.NewGuid(),owner);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            });
            if (!BeforeAdmission() || !ScopedEstimateReady(snapshot)) return;
            await SubmitScopedEstimateAsync(prepared,$"Первый раздел из буфера: {catalogRows.Length} поз.","root_position_creation",
                rows[0].Name,ownerBeforeAdmission:BeforeAdmission,cellOutcome:result=>outcome=result);
        }
        catch (Exception ex) { if (BeforeAdmission()) SetStatus("Вставка в первый раздел: "+ex.Message,true); }
        finally { display.Settle(outcome); }
    }
}
