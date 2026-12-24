using System.Linq;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private enum ScopedClipboardRefusal
    {
        None,
        ClipboardFormat,
        MultipleRows,
        Components,
        SourceShape,
        MultipleSelection,
        Location
    }

    private ScopedClipboardRefusal ScopedClipboardRootRefusal(EditableEstimateRow? anchor, bool ownedClipboard)
    {
        if (!ownedClipboard || ClipboardRows.Count == 0) return ScopedClipboardRefusal.ClipboardFormat;
        if (ClipboardRows.Count > PastedPositions.MaxRows) return ScopedClipboardRefusal.MultipleRows;
        // The flat-bundle proof excludes every root with children. Families instead
        // carry their own exact source stamp; never accept an unstamped child as flat.
        if (ClipboardFamilyAtCopy is not null || ClipboardRows.Any(r=>r.Children is { Count: > 0 }))
        {
            if (!IsCurrentClipboardFamily(ClipboardFamilyAtCopy)) return ScopedClipboardRefusal.Components;
        }
        else if (ClipboardRows.Count>1 && !ClipboardOrdinaryBundle) return ScopedClipboardRefusal.SourceShape;
        if (EstimateGrid.SelectedItems.Count > 1) return ScopedClipboardRefusal.MultipleSelection;
        return CanStartScopedClipboardRoot(anchor) ? ScopedClipboardRefusal.None : ScopedClipboardRefusal.Location;
    }

    private static string ScopedClipboardRootRefusalMessage(ScopedClipboardRefusal refusal, int copiedCount) => refusal switch
    {
        ScopedClipboardRefusal.ClipboardFormat =>
            "Формат буфера обмена не поддерживается. Скопируйте обычные строки в смете (Ctrl+C).",
        ScopedClipboardRefusal.MultipleRows =>
            $"Скопировано строк: {copiedCount}. За раз можно вставить до {PastedPositions.MaxRows} обычных строк.",
        ScopedClipboardRefusal.Components =>
            "Вставка отменена: скопируйте обычные строки со всеми их комплектующими в загруженной смете.",
        ScopedClipboardRefusal.SourceShape =>
            "Скопируйте отдельные обычные позиции без комплектующих, а не заголовок раздела или группу.",
        ScopedClipboardRefusal.MultipleSelection =>
            "Выделено несколько строк. Для вставки выберите одну обычную строку.",
        _ => "Неподходящее место вставки: выберите одну обычную строку КП в подходящем разделе."
    };

    private string ScopedClipboardPasteRefusal()
    {
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (selected.Length > 1)
            return ScopedClipboardRootRefusalMessage(ScopedClipboardRefusal.MultipleSelection, ClipboardRows.Count);
        var anchor = EstimateGrid.SelectedItem as EditableEstimateRow;
        if (selected.Length != 1 || anchor is null || !ReferenceEquals(selected[0], anchor))
            return "Выберите одну актуальную строку для вставки.";
        if (!CommandSelectionCurrent(selected))
            return "Выбери актуальную строку и заверши сохранение перед командой.";
        var clipboard = ReadClipboardMenuAvailability();
        if (clipboard.Kind == ClipboardMenuKind.InternalHint)
        {
            var refusal = ScopedClipboardRootRefusal(anchor, ClipboardIsOurs);
            return refusal == ScopedClipboardRefusal.None
                ? "Вставка сейчас недоступна: завершите редактирование или дождитесь сверки сметы."
                : ScopedClipboardRootRefusalMessage(refusal, ClipboardRows.Count);
        }
        var cell = ContextMenuTarget.KeyboardCell(EstimateGrid);
        if (!cell.IsValid || cell.Item is not EditableEstimateRow target || !ReferenceEquals(target, anchor))
            return "Неподходящее место вставки: выберите ячейку в обычной строке сметы.";
        if (!CanPasteScopedNumber(anchor, Field(cell.Column)))
            return "Неподходящее место вставки: выберите ячейку количества, цены, закупки или работы " +
                "в доступной строке. В S-01 из Excel вставляется только числовой столбец.";
        return "Вставка сейчас недоступна: завершите редактирование или дождитесь сверки сметы.";
    }

    private string ScopedClipboardPasteHint(ClipboardMenuAvailability clipboard, EditableEstimateRow? selected)
    {
        if (clipboard.Kind != ClipboardMenuKind.InternalHint)
            return "В S-01 из Excel вставляется только числовой столбец — в ячейку количества, цены, закупки " +
                "или работы обычной строки.";
        var refusal = ScopedClipboardRootRefusal(selected, ClipboardIsOurs);
        return refusal == ScopedClipboardRefusal.None
            ? "Для вставки выберите одну обычную строку и ячейку в подходящем разделе."
            : ScopedClipboardRootRefusalMessage(refusal, ClipboardRows.Count);
    }

    private bool CanStartScopedClipboardInsert(EditableEstimateRow? anchor, CopiedRow? row, bool family=false) =>
        anchor is { IsVirtual:false, IsSystem:false, IsSub:false, IsAreaSummary:false } && !anchor.Source.OutOfKp &&
        row is not null && (family || (row.Children is not { Count:>0 })) &&
        ReferenceEquals(EstimateGrid.CurrentItem,anchor) && CanStartScopedPositionInsert(anchor) &&
        _scopedPositionInsertOriginals?.TryGetValue(anchor.Source.SystemId,out var section)==true && section.RequiresProtectedIdentity;

    private bool CanStartScopedClipboardRoot(EditableEstimateRow? anchor) =>
        ClipboardFamilyAtCopy is { } family
            ? anchor is {IsGroup:false,IsTypeHeader:false} && IsCurrentClipboardFamily(family) &&
                (!family.NeedsNativeProof || family.FormulaFamiliesReady) && CanStartScopedClipboardInsert(anchor,family.Rows[0],family:true)
            : ClipboardRows.Count is >0 and <=PastedPositions.MaxRows && (ClipboardRows.Count==1 || ClipboardOrdinaryBundle) &&
                ClipboardRows.All(r=>r.Children is not {Count:>0}) && CanStartScopedClipboardInsert(anchor,ClipboardRows[0]);

    private int[] ClipboardChildIds(EditableEstimateRow root) => _rows.Skip(_rows.IndexOf(root)+1)
        .TakeWhile(r=>!r.IsSystem && r.Source.ParentPositionId==root.Id).Select(r=>r.Id).ToArray();

    private static bool IsOrdinaryClipboardBundle(EditableEstimateRow[] selected,int copiedCount,EstimateDocument source) =>
        selected.All(r=>!r.IsSystem && !r.IsSub && !r.IsAreaSummary && !r.IsVirtual && !r.IsGroup && !r.IsTypeHeader) &&
        EstimateClipboardProjection.IsOrdinaryRootBundle(selected.Select(r=>r.Id).ToArray(),copiedCount,source.Positions,source.NativePositionOrders);

    private (EditableEstimateRow Anchor,CopiedRow[] Rows,int[]? FamilyRoots,SqlRootPositionInsertCommand.ClipboardDuplicateRoot[]? CrossRoots,SqlRootPositionInsertCommand.FirstFormulaOriginal[]? Formula)?
        TryPlanScopedDuplicate(EditableEstimateRow[] selected)
    {
        if (_estimate is not {Locked:false} source || !CommandSelectionCurrent(selected) ||
            selected.Length>PastedPositions.MaxRows || EstimateGrid.CurrentItem is not EditableEstimateRow current ||
            !selected.Contains(current)) return null;
        var picked=BuildClipboardFromSelection().ToArray();
        if (selected.Length==1)
        {
            var root=selected[0];
            if(picked.Length!=1) return null;
            if(picked[0].Children is not {Count:>0})
                return CanStartScopedClipboardInsert(root,picked[0]) &&
                    EstimateClipboardProjection.ClassifyFamily(root.Id,root.Source.SystemId,source.Positions,
                        source.NativePositionOrders,ClipboardChildIds(root),0)==EstimateClipboardProjection.FamilyShape.None
                    ? (root,picked,null,null,null) : null;
            if(root.IsVirtual || root.IsSystem || root.IsSub || root.IsAreaSummary || root.IsGroup || root.IsTypeHeader ||
                root.Source.OutOfKp || !CanStartScopedPositionInsert(root) ||
                _scopedPositionInsertOriginals?.TryGetValue(root.Source.SystemId,out var familySection)!=true) return null;
            // BuildClipboardFromSelection flattens the following visible
            // rows. Prove exactly its input IDs against the complete SQL tree
            // so that no collapsed/unloaded child disappears from the copy.
            var displayedChildren=ClipboardChildIds(root);
            if(picked[0].Children!.Any(c=>c.Formulas.Length!=0))
            {
                if(EstimateStatistics.IsWorkName(root.Source.Name)) return null;
                var shape=EstimateClipboardProjection.ClassifyFamily(root.Id,root.Source.SystemId,source.Positions,
                    source.NativePositionOrders,displayedChildren,picked[0].Children!.Count);
                var proof=shape==EstimateClipboardProjection.FamilyShape.Complete ? CaptureFormulaSource(source,shape)?.Invoke(root,picked[0]) : null;
                return proof is not null && SqlRootPositionInsertCommand.SupportsClipboardRoot(familySection,picked[0] with {Children=null},root.Id)
                    ? (root,picked,null,null,[proof]) : null;
            }
            return SqlRootPositionInsertCommand.SupportsClipboardFamily(familySection,picked[0],root.Id,displayedChildren)
                ? (root,picked,null,null,null) : null;
        }

        if(picked.Length!=selected.Length || selected.Any(r=>r.IsSystem || r.IsSub || r.IsAreaSummary || r.IsVirtual ||
            r.IsGroup || r.IsTypeHeader || r.Source.OutOfKp)) return null;
        var members=selected.ToHashSet(ReferenceEqualityComparer.Instance);
        // Same destination as legacy Ctrl+D: after the last selected row
        // in document order, not after the last click or the menu hit.
        var ordered=_rows.Where(members.Contains).ToArray();
        var last=ordered.LastOrDefault();
        if (last is null || !CanStartScopedPositionInsert(last,selection:selected) ||
            _scopedPositionInsertOriginals is not { } originals || !originals.TryGetValue(last.Source.SystemId,out var section) ||
            !section.RequiresProtectedIdentity) return null;
        bool cross=ordered.Any(r=>r.Source.SystemId!=last.Source.SystemId);
        bool needsNativeProof=SqlRootPositionInsertCommand.NeedsNativeFamilyProof(picked);
        if(!needsNativeProof && !cross && !picked.Any(r=>r.Children is {Count:>0}))
            return IsOrdinaryClipboardBundle(selected,picked.Length,source)?(last,picked,null,null,null):null;
        var roots=ordered.Select(r=>r.Id).ToArray();
        var ids=roots.ToHashSet();
        var displayedChildrenByRoot=_rows.Where(r=>!r.IsSystem && r.Source.ParentPositionId is int parent && ids.Contains(parent))
            .ToLookup(r=>r.Source.ParentPositionId!.Value,r=>r.Id);
        // Duplicate copies only the selected complete families, in document order; any
        // intervening rows remain where they are. Native donor orders are proved separately.
        if(needsNativeProof)
        {
            if(ordered.Length!=picked.Length || !selected.All(r=>r.Source.ParentPositionId is null) ||
                !picked.All(SqlRootPositionInsertCommand.HasMaterialClipboardRootShape) ||
                picked.Sum(r=>1L+(r.Children?.Count??0))>Math.Min(PastedPositions.MaxRows,SqlPositionOrderOriginal.MaxPositions-(section.Members?.Count??0)) ||
                !SqlRootPositionInsertCommand.SupportsClipboardRoot(section,picked[0] with {Children=null},last.Id)) return null;
            var shape=EstimateClipboardProjection.ClassifyFamilies(ordered.Select((r,i)=>
                new EstimateClipboardProjection.FamilySource(r.Id,r.Source.SystemId,picked[i].Children?.Count??0,displayedChildrenByRoot[r.Id].ToArray())).ToArray(),
                source.Positions,source.NativePositionOrders);
            if(shape==EstimateClipboardProjection.FamilyShape.Unproven || CaptureFormulaSource(source,shape,liveSections:cross ? originals : null,bindPlainFamily:true) is not { } capture) return null;
            var proofs=new SqlRootPositionInsertCommand.FirstFormulaOriginal[picked.Length];
            for(int i=0;i<proofs.Length;i++)
            {
                if(i!=0 && ordered[i].Source.SortKey<ordered[i-1].Source.SortKey+1+(picked[i-1].Children?.Count??0) ||
                    capture(ordered[i],picked[i]) is not { } original) return null;
                proofs[i]=original;
            }
            if(cross)
            {
                var donors=ordered.Select(r=>new SqlRootPositionInsertCommand.ClipboardDuplicateRoot(r.Id,r.Source.SystemId)).ToArray();
                return SqlRootPositionInsertCommand.OrderedFormulaSections(section,originals,donors,
                    i=>source.NativeSectionOrders?.GetValueOrDefault(donors[i].SystemId),
                    i=>proofs[i].ParentOrder) ? (last,picked,null,donors,proofs) : null;
            }
            return (last,picked,roots,null,proofs);
        }
        if(cross)
        {
            var crossRoots=ordered.Select(r=>new SqlRootPositionInsertCommand.ClipboardDuplicateRoot(r.Id,r.Source.SystemId)).ToArray();
            return SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(section,originals,picked,crossRoots,last.Id,displayedChildrenByRoot)
                ? (last,picked,null,crossRoots,null):null;
        }
        return SqlRootPositionInsertCommand.SupportsClipboardDuplicateFamilies(section,picked,roots,last.Id,displayedChildrenByRoot)
            ? (last,picked,roots,null,null):null;
    }

    private async Task DuplicateScopedRootAsync()
    {
        if (_estimate is not { Locked:false } snapshot || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial:false } || _scopedPositionInsertOriginals is null) return;
        var visit=_scopedEstimateVisit;
        var selected=EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var primary=EstimateGrid.SelectedItem;
        var current=EstimateGrid.CurrentItem;
        bool SelectionCurrent() => ReferenceEquals(snapshot,_estimate) && nonce==_scopedReadNonce &&
            visit==_scopedEstimateVisit && ReferenceEquals(EstimateGrid.SelectedItem,primary) &&
            ReferenceEquals(EstimateGrid.CurrentItem,current) && CommandSelectionCurrent(selected);
        if (!SelectionCurrent()) return;
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid)) return;
        if (!SelectionCurrent())
        {
            SetStatus("Смета или выделение изменились. Повторите копирование.",true);
            return;
        }
        if (TryPlanScopedDuplicate(selected) is not { } plan)
        {
            SetStatus(ScopedDuplicateDisabledHint,true);
            return;
        }
        var (anchor,picked,familyRoots,crossRoots,formula)=plan;
        // Duplicate uses the same durable writer as paste without reading,
        // writing, or replacing either clipboard.
        await InsertScopedClipboardRootAsync(anchor,picked[0],picked.Length==1 ? "Копия строки" : $"Копия строк: {picked.Length}",
            picked.Length==1 ? null : picked,duplicateSelectionCurrent:SelectionCurrent,duplicateFamilyRoots:familyRoots,duplicateCrossRoots:crossRoots,duplicateFormula:formula);
    }

    private const string ScopedDuplicateDisabledHint =
        "Выберите обычные позиции КП со всеми их комплектующими. Если смета обновляется, дождитесь загрузки.";

    private Task PasteScopedClipboardRootAsync(EditableEstimateRow anchor, CopiedRow row) =>
        InsertScopedClipboardRootAsync(anchor,row,"Вставка строки из буфера",sequence:ClipboardSequenceAtCopy);

    private async Task InsertScopedClipboardRootAsync(EditableEstimateRow anchor, CopiedRow row, string caption, CopiedRow[]? bundle=null,uint? sequence=null,
        Func<bool>? duplicateSelectionCurrent=null,ClipboardFamilyStamp? pastedFamily=null,int[]? duplicateFamilyRoots=null,
        SqlRootPositionInsertCommand.ClipboardDuplicateRoot[]? duplicateCrossRoots=null,SqlRootPositionInsertCommand.FirstFormulaOriginal[]? duplicateFormula=null)
    {
        if (_estimate is not { } snapshot || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial:false } cursor || _scopedPositionInsertOriginals is not { } originals ||
            !originals.TryGetValue(anchor.Source.SystemId,out var section)) return;
        var source=anchor.Source;
        var anchorId=(long)anchor.Id;
        var owner=_scopedSession;
        var visit=_scopedEstimateVisit;
        var cs=_sqlConnectionString;
        var window=Window.GetWindow(this);
        bool SameOwner() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            ReferenceEquals(snapshot,_estimate) && ReferenceEquals(originals,_scopedPositionInsertOriginals) &&
            visit==_scopedEstimateVisit && _scopedReadNonce==nonce && _scopedSession==owner && _sqlConnectionString==cs &&
            ReferenceEquals(window,Window.GetWindow(this)) && _scopedStructureIdentity==section.Identity &&
            _scopedCursor?.IsCompletedContinuationOf(cursor)==true && ReferenceEquals(anchor.Source,source) &&
            (duplicateSelectionCurrent?.Invoke() ?? (ReferenceEquals(EstimateGrid.CurrentItem,anchor) &&
                ReferenceEquals(EstimateGrid.SelectedItem,anchor) && EstimateGrid.SelectedItems.Count==1 &&
                CommandSelectionCurrent([anchor])));
        var originalsAtCopy=pastedFamily is null ? null : ClipboardFirstFormulas;
        bool BeforeAdmission() => (duplicateFormula is null || _scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true && _scopedFeedCursor.Version==cursor.Version) &&
            (pastedFamily is null || ReferenceEquals(originalsAtCopy,ClipboardFirstFormulas)) && SameOwner() && (pastedFamily is null || IsCurrentClipboardFamily(pastedFamily)) &&
            (sequence is null || sequence==ClipboardSequenceAtCopy && sequence==ClipboardMenuMetadata.Sequence) && !snapshot.Locked && !_serverConflict &&
            _publishedEstimateRevision==_serverRevision && _visibleEstimateMode=="estimate" && !_inlineStagesOn &&
            EstimateWriteStateCurrent() && ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind)==true;
        var roots = pastedFamily?.Rows ?? bundle ?? [row];
        var display = ScopedPasteDisplay(BeforeAdmission, source.SystemId, projectBatchMoney: true);
        var result = PendingCellOutcome.Rejected; // preflight/read failures have not taken a FIFO ticket
        try
        {
            if (!BeforeAdmission()) return;
            var family=pastedFamily is not null || (duplicateSelectionCurrent is not null && bundle is null && row.Children is {Count:>0});
            var (admitted,rows) = await Task.Run(() =>
            {
                var proof=duplicateFormula;
                if(pastedFamily is {NeedsNativeProof:true})
                {
                    if(!pastedFamily.FormulaFamiliesReady || originalsAtCopy is null)
                        throw new SqlWriteDependencyException("Для формульной вставки скопируйте полные подтверждённые семьи.");
                    var verified=new CopiedRow[roots.Count];
                    for(int i=0;i<roots.Count;i++)
                        verified[i]=originalsAtCopy.TryGetValue(roots[i],out var sourceProof) ? sourceProof.Verify(nonce,section.Identity,bindPlainFamily:true) :
                            throw new SqlWriteDependencyException("Исходный состав скопированных позиций изменился.");
                    roots=verified;
                }
                else if(proof is not null)
                {
                    var verified=proof.Select(p=>p.Verify(nonce,section.Identity,bindPlainFamily:true)).ToArray();
                    row=verified[0]; roots=verified;
                    if(bundle is not null) bundle=verified;
                }
                if((proof is not null || pastedFamily is {NeedsNativeProof:true}) && !SqlRootPositionInsertCommand.PastedFamilyMoneyBasis(snapshot,roots,liveDuplicate:proof is not null))
                    throw new SqlWriteDependencyException("Не подтверждены исходные семьи или суммы целевой сметы. Обновите КП и выберите позиции заново.");
                var supported = duplicateCrossRoots is not null && bundle is not null
                ? SqlRootPositionInsertCommand.SupportsClipboardCrossSectionDuplicate(section,originals,bundle,duplicateCrossRoots,anchorId)
                : duplicateFamilyRoots is not null && bundle is not null ? SqlRootPositionInsertCommand.SupportsClipboardDuplicateFamilies(section,bundle,duplicateFamilyRoots,anchorId)
                : pastedFamily is not null ? SqlRootPositionInsertCommand.SupportsPastedClipboardFamilies(nonce,section,roots,anchorId) :
                family ? SqlRootPositionInsertCommand.SupportsClipboardFamily(section,row,anchorId) :
                bundle is null ? SqlRootPositionInsertCommand.SupportsClipboardRoot(section,row,anchorId) :
                    SqlRootPositionInsertCommand.SupportsClipboardBatch(section,bundle,anchorId);
                if (!supported) return (false,(CopiedRow[]?)null);
                display.Prepare(roots, anchor.Id);
                var catalogRows=(duplicateFamilyRoots is not null || duplicateCrossRoots is not null) && bundle is not null ? SqlRootPositionInsertCommand.FlattenClipboardGraph(bundle) :
                    pastedFamily is not null ? SqlRootPositionInsertCommand.FlattenClipboardGraph(roots) :
                        family?SqlRootPositionInsertCommand.FlattenClipboardFamily(row):bundle;
                return (true,catalogRows);
            });
            if (!admitted)
                throw new SqlWriteDependencyException("Неподходящее место вставки: эта строка или порядок раздела не поддерживаются в S-01.");
            if (!BeforeAdmission()) return;
            // The existing Supports* proof above requires dense family order at the anchor.
            // Show the exact frozen clipboard before its (potentially slow) catalog read.
            display.Begin();
            if (!BeforeAdmission()) return;
            long[] catalog=rows is null ? [await SqlRootPositionInsertCommand.CaptureClipboardCatalogAsync(cs,nonce,row,cursor)] :
                await SqlRootPositionInsertCommand.CaptureClipboardBatchCatalogAsync(cs,nonce,rows,cursor);
            if (!BeforeAdmission()) return;
            var prepared=await Task.Run(() =>
            {
                var operation=Guid.NewGuid();
                var command=duplicateCrossRoots is not null && bundle is not null
                    ? SqlRootPositionInsertCommand.CreateOwnedClipboardCrossSectionDuplicate(nonce,section,originals,bundle,duplicateCrossRoots,catalog,anchorId,operation,owner)
                    : duplicateFamilyRoots is not null && bundle is not null ? SqlRootPositionInsertCommand.CreateOwnedClipboardDuplicateFamilies(nonce,section,bundle,duplicateFamilyRoots,catalog,anchorId,operation,owner)
                    : pastedFamily is not null ? SqlRootPositionInsertCommand.CreateOwnedPastedClipboardFamilies(nonce,section,roots,catalog,anchorId,operation,owner) :
                    family ? SqlRootPositionInsertCommand.CreateOwnedClipboardFamily(nonce,section,row,catalog,anchorId,operation,owner) :
                    bundle is null ? SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(nonce,section,row,catalog[0],anchorId,operation,owner) :
                        SqlRootPositionInsertCommand.CreateOwnedClipboardBatch(nonce,section,bundle,catalog,anchorId,operation,owner);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            });
            if (!BeforeAdmission()) return;
            await SubmitScopedEstimateAsync(prepared,caption,"root_position_creation",row.Name,
                ownerBeforeAdmission:BeforeAdmission, cellOutcome: outcome => result = outcome);
        }
        catch (Exception ex) { if (SameOwner()) SetStatus(ex.Message,true); }
        finally { display.Settle(result); }
    }
}
