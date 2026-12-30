using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
namespace GmcSmeta.App;

/// <summary>Внутренний буфер строк: копировать/вставить/дублировать/заменить из Excel.</summary>
public partial class EstimateView
{
    // ---------------------------------------------------------------- внутренний буфер строк

    // Общий на всё приложение буфер скопированных строк (kp_clipboard._ROWS_CLIP).
    private static readonly List<CopiedRow> ClipboardRows = new();
    private static bool ClipboardIsOurs;
    private static bool ClipboardOrdinaryBundle;
    private sealed record ClipboardFamilyStamp(IReadOnlyList<CopiedRow> Rows,string Token,uint Sequence,bool Complete,bool NeedsNativeProof,bool FormulaFamiliesReady);
    private static ClipboardFamilyStamp? ClipboardFamilyAtCopy;
    private static IReadOnlyDictionary<CopiedRow,SqlRootPositionInsertCommand.FirstFormulaOriginal>? ClipboardFirstFormulas;

    private static bool IsCurrentClipboardFamily(ClipboardFamilyStamp? stamp) =>
        stamp is {Complete:true,Sequence:>0} && ReferenceEquals(stamp,ClipboardFamilyAtCopy) &&
        ClipboardIsOurs && stamp.Rows.SequenceEqual(ClipboardRows,ReferenceEqualityComparer.Instance) &&
        stamp.Token==ClipboardTokenAtCopy && stamp.Sequence==ClipboardSequenceAtCopy &&
        stamp.Sequence==ClipboardMenuMetadata.Sequence;

    private static string? ClipboardTextAtCopy;
    private static string? ClipboardTokenAtCopy;
    private static uint ClipboardSequenceAtCopy;
    private const string ClipboardOwnerFormat = "GmcSmeta.EstimateRows.v1";

    // Read text and our private ownership marker from the same clipboard object.
    // Excel and other applications can copy identical visible text without
    // acquiring the private marker of the original GMC copy.
    private static (string? Text, string? Token) ReadRowsClipboard()
    {
        var data = Clipboard.GetDataObject();
        return (data?.GetData(DataFormats.UnicodeText) as string,
            data?.GetData(ClipboardOwnerFormat, false) as string);
    }

    private static ClipboardMenuAvailability ReadClipboardMenuAvailability() =>
        ClipboardMenuMetadata.Read(ClipboardOwnerFormat, ClipboardIsOurs && ClipboardRows.Count > 0,
            ClipboardSequenceAtCopy);

    private bool MenuClipboardCurrent(ClipboardMenuAvailability? menuClipboard)
    {
        if (menuClipboard is null || menuClipboard.Value.MatchesSequence(ClipboardMenuMetadata.Sequence)) return true;
        SetStatus("Буфер обмена изменился. Откройте меню снова.", true);
        return false;
    }

    private bool TryReadRowsClipboard(ClipboardMenuAvailability? menuClipboard, string operation,
        out (string? Text, string? Token) snapshot)
    {
        snapshot = default;
        if (!MenuClipboardCurrent(menuClipboard)) return false;
        try { snapshot = ReadRowsClipboard(); }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            SetStatus($"Буфер Windows временно занят. Повтори {operation}.", true);
            return false;
        }
        // Delayed clipboard rendering can pump the Dispatcher. Only a
        // still-matching menu sequence may use the payload just acquired.
        return MenuClipboardCurrent(menuClipboard);
    }

    /// <summary>Выделенные строки в порядке экрана: верхняя приносит комплектующие,
    /// отдельно выделенная комплектующая берётся сама, выделенный раздел — все его строки.</summary>
    private List<CopiedRow> BuildClipboardFromSelection(Action<EditableEstimateRow>? copiedSource=null)
    {
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (!CommandSelectionCurrent(selected))
            return new List<CopiedRow>();
        var members = selected.ToHashSet(ReferenceEqualityComparer.Instance);
        return EstimateClipboardProjection.Build(_rows, row => row.Source, members.Contains,copiedSource);
    }

    // A read-only native snapshot, common to Ctrl+C and live Ctrl+D. No Windows clipboard access.
    private Func<EditableEstimateRow,CopiedRow,SqlRootPositionInsertCommand.FirstFormulaOriginal?>? CaptureFormulaSource(
        EstimateDocument document,EstimateClipboardProjection.FamilyShape familyShape,IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>? liveSections=null,bool bindPlainFamily=false)
    {
        if (_scopedReadNonce is { } nonce && familyShape!=EstimateClipboardProjection.FamilyShape.Unproven && _scopedStructureIdentity is { } sourceOwner &&
            _scopedCells is { } cells && ScopedStructureContextReady(document) && ScopedOrderViewReady &&
            _doc is {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false} && !document.MoneyFromStages && sourceOwner.ObjectId==_doc.ObjectId &&
            _scopedFeedCursor?.IsCompletedContinuationOf(_scopedCursor!)==true && _scopedFeedCursor.Version==_scopedCursor!.Version)
            return (root,copy)=>SqlRootPositionInsertCommand.FirstFormulaOriginal.Capture(nonce,sourceOwner,root.Id,root.Source.SystemId,copy,
                cells.Numbers,bindPlainFamily || familyShape==EstimateClipboardProjection.FamilyShape.Complete ? document : null,root.Source,liveSections?.GetValueOrDefault(root.Source.SystemId),bindPlainFamily);
        return null;
    }

    /// <summary>Ctrl+C: запомнить строки и положить таблицу в буфер Windows для Excel.</summary>
    private async void CopySelectedRows()
    {
        if (_estimate?.Locked != false || _detached || !IsLoaded || !IsEnabled) return;
        var emitted=new List<EditableEstimateRow>();
        var picked = BuildClipboardFromSelection(emitted.Add);
        if (picked.Count == 0)
        {
            SetStatus("Выделите строки для копирования", true);
            return;
        }
        var selected=EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var ordinaryBundle=picked.Count>1 && _estimate is { } source && IsOrdinaryClipboardBundle(selected,picked.Count,source);
        var ordinaryRoots=picked.Count==selected.Length && selected.All(root=>
            root is {IsVirtual:false,IsSystem:false,IsAreaSummary:false,IsSub:false,IsGroup:false,IsTypeHeader:false} &&
            root.Source.ParentPositionId is null && !root.Source.OutOfKp) && CommandSelectionCurrent(selected);
        // A selected system copies its own rows through the very same legacy
        // projection. It is not a flat ordinary bundle unless every emitted
        // direct family has the exact selected native section membership.
        var selectedHeaders=selected.Where(row=>row.IsSystem).ToArray();
        bool headerCopy=_scopedReadNonce is not null && selectedHeaders.Length!=0;
        bool RealCopyRow(EditableEstimateRow row)=>!row.IsVirtual && !row.IsAreaSummary &&
            !row.IsGroup && !row.IsTypeHeader && !row.Source.OutOfKp;
        bool provedHeaders=headerCopy && _doc is {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false} &&
            _estimate is {MoneyFromStages:false} headerDocument && emitted.Count==picked.Count &&
            selected.All(RealCopyRow) && emitted.All(RealCopyRow) && CommandSelectionCurrent(selected) &&
            EstimateClipboardProjection.MatchesSelectedSections(headerDocument,selectedHeaders.Select(r=>r.Source).ToArray(),
                emitted.Select(r=>r.Source).ToArray());
        if(provedHeaders && emitted.All(root=>!root.IsSystem && root.Source.ParentPositionId is null)) ordinaryRoots=true;
        // The legacy projection can flatten a header or child into a bare
        // row. It does not by itself prove the source tree is complete.
        var familyShape=EstimateClipboardProjection.FamilyShape.Unproven;
        bool needsNativeProof=headerCopy || SqlRootPositionInsertCommand.NeedsNativeFamilyProof(picked);
        Dictionary<CopiedRow,SqlRootPositionInsertCommand.FirstFormulaOriginal>? formulas=null;
        if(_scopedReadNonce is { } linkedNonce && _estimate is { } linkedDocument && ordinaryRoots && picked.Count>=2 &&
            _doc is {Kind:"kp",IsStage:true,StageRest:false,IsKpArchived:false} &&
            _scopedStructureIdentity is {StageOf:>0} linkedOwner && _scopedCursor is {IsPartial:false} cursor &&
            ScopedStructureContextReady(linkedDocument) && ScopedOrderViewReady)
        {
            var sequence=ClipboardMenuMetadata.Sequence;
            var visit=_scopedEstimateVisit;
            var connection=_sqlConnectionString;
            var session=_scopedSession;
            bool SameSource()=>!_detached && IsLoaded && IsEnabled && ReferenceEquals(linkedDocument,_estimate) &&
                ReferenceEquals(cursor,_scopedCursor) && linkedOwner==_scopedStructureIdentity &&
                _scopedReadNonce==linkedNonce && _scopedEstimateVisit==visit && _sqlConnectionString==connection &&
                _scopedSession==session && CommandSelectionCurrent(selected) && ClipboardMenuMetadata.Sequence==sequence &&
                _scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true && _scopedFeedCursor.Version==cursor.Version;
            var chosen=selected.ToHashSet(ReferenceEqualityComparer.Instance);
            var ordered=_rows.Where(chosen.Contains).ToArray();
            if(!SameSource() || ordered.Length!=picked.Count) return;
            try
            {
                var verified=await SqlRootPositionInsertCommand.FirstFormulaOriginal.CaptureLinkedAsync(connection,
                    linkedNonce,linkedOwner,linkedDocument,ordered.Select((r,i)=>(r.Source,picked[i])).ToArray(),cursor);
                if(!SameSource()) return;
                formulas=new(verified,ReferenceEqualityComparer.Instance);
                familyShape=EstimateClipboardProjection.FamilyShape.Complete;
                needsNativeProof=true;
            }
            catch(Exception ex)
            {
                // A failed native source read must not acquire an internal
                // clipboard capability or replace a newer clipboard.
                if(SameSource()) SetStatus(ex.Message,true);
                return;
            }
        }
        else if(_scopedReadNonce is not null && _estimate is { } document && ordinaryRoots)
        {
            var ordered=emitted.ToArray();
            var roots=ordered.Select(r=>r.Id).ToHashSet();
            // The same document order as BuildClipboardFromSelection; the
            // native proof will refuse a missing/foreign or nested child.
            var displayed=_rows.Where(r=>!r.IsSystem && r.Source.ParentPositionId is int parent && roots.Contains(parent))
                .ToLookup(r=>r.Source.ParentPositionId!.Value,r=>r.Id);
            if(ordered.Length==picked.Count)
                familyShape=EstimateClipboardProjection.ClassifyFamilies(ordered.Select((root,i)=>
                    new EstimateClipboardProjection.FamilySource(root.Id,root.Source.SystemId,picked[i].Children?.Count??0,
                        displayed[root.Id].ToArray())).ToArray(),document.Positions,document.NativePositionOrders);
            if(familyShape==EstimateClipboardProjection.FamilyShape.Complete)
                for(var i=0;i<picked.Count;i++)
                    if(picked[i].Children is { } children)
                        picked[i]=picked[i] with {Children=Array.AsReadOnly(children.ToArray())};
            // Capture the exact native cells at Ctrl+C, not at paste time. Parse/evaluate on
            // the paste worker. A partial selection or child projected as a root cannot opt in.
            if (CaptureFormulaSource(document,familyShape,bindPlainFamily:needsNativeProof ||
                familyShape==EstimateClipboardProjection.FamilyShape.Complete || SqlRootPositionInsertCommand.PlainDisplayRows(picked) ||
                picked.Any(r=>!SqlRootPositionInsertCommand.HasMaterialClipboardRootShape(r))) is { } capture)
                for (int i=0;i<ordered.Length;i++)
                {
                    if (capture(ordered[i],picked[i]) is not { } native) continue;
                    (formulas??=new(ReferenceEqualityComparer.Instance)).Add(picked[i],native);
                }
            // No fallback to a plain target-only paste when a selected source
            // header failed to prove even one emitted root or hidden child.
            if(headerCopy && formulas?.Count!=picked.Count) familyShape=EstimateClipboardProjection.FamilyShape.Unproven;
        }
        else if(_scopedReadNonce is { } nonce && _scopedStructureIdentity is { } sourceOwner &&
            _estimate is { } partialDocument && (provedHeaders || picked.Count==selected.Length && selected.All(r=>!r.IsSystem)) &&
            emitted.Any(r=>r.IsSub) && emitted.All(RealCopyRow) && selected.All(RealCopyRow) && CommandSelectionCurrent(selected))
        {
            // The old clipboard flattens individually selected components.
            // An unselected source parent is not an implicit new parent: retain
            // its exact native proof, then use the existing independent-row paste.
            var ordered=emitted.ToArray();
            if(ordered.Length==picked.Count)
            {
                var roots=ordered.Select((r,i)=>(r,i)).Where(x=>!x.r.IsSub).ToArray();
                var rootIds=roots.Select(x=>x.r.Id).ToHashSet();
                var displayed=_rows.Where(r=>!r.IsSystem && r.Source.ParentPositionId is int parent && rootIds.Contains(parent))
                    .ToLookup(r=>r.Source.ParentPositionId!.Value,r=>r.Id);
                var shape=roots.Length==0?EstimateClipboardProjection.FamilyShape.None:
                    EstimateClipboardProjection.ClassifyFamilies(roots.Select(x=>new EstimateClipboardProjection.FamilySource(
                        x.r.Id,x.r.Source.SystemId,picked[x.i].Children?.Count??0,displayed[x.r.Id].ToArray())).ToArray(),
                        partialDocument.Positions,partialDocument.NativePositionOrders);
                if(CaptureFormulaSource(partialDocument,shape,bindPlainFamily:true) is { } capture &&
                    roots.All(x=>SqlRootPositionInsertCommand.HasMaterialClipboardRootShape(picked[x.i])) &&
                    SqlRootPositionInsertCommand.FirstFormulaOriginal.CapturePartial(nonce,sourceOwner,partialDocument,
                        ordered.Select((r,i)=>(r,i)).Where(x=>x.r.IsSub).Select(x=>(x.r.Source,picked[x.i])).ToArray()) is { } partial)
                {
                    var all=new Dictionary<CopiedRow,SqlRootPositionInsertCommand.FirstFormulaOriginal>(partial,ReferenceEqualityComparer.Instance);
                    foreach(var (root,i) in roots)
                        if(capture(root,picked[i]) is { } original) all.Add(picked[i],original);
                    if(all.Count==picked.Count)
                    {
                        formulas=all; familyShape=EstimateClipboardProjection.FamilyShape.Complete;
                        needsNativeProof=true;
                    }
                }
            }
        }
        // Prepare the Windows payload without disturbing the current token/rows.
        string exported;
        try
        {
            var lines = new List<string>();
            foreach (var d in picked)
            {
                lines.Add(string.Join("\t", d.Name, d.Unit, N2(d.Qty), N2(d.Price),
                    N2(decimal.Round(d.Qty * d.Price, 2))));
                foreach (var ch in d.Children ?? Array.Empty<CopiedChild>())
                    lines.Add(string.Join("\t", "   " + ch.Name, ch.Unit, N2(ch.Qty), "", ""));
            }
            exported = string.Join("\n", lines);
        }
        catch (OverflowException)
        {
            SetStatus("Не удалось скопировать: сумма позиции слишком велика.", true);
            return;
        }
        try
        {
            var token = Guid.NewGuid().ToString("N");
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, exported);
            data.SetData(ClipboardOwnerFormat, token, false);
            Clipboard.SetDataObject(data, true);
            var sequence = ClipboardMenuMetadata.Sequence;
            ClipboardRows.Clear();
            ClipboardRows.AddRange(picked);
            ClipboardOrdinaryBundle=ordinaryBundle;
            ClipboardFirstFormulas=formulas;
            ClipboardTextAtCopy = exported;
            ClipboardTokenAtCopy = token;
            ClipboardSequenceAtCopy = sequence;
            ClipboardFamilyAtCopy=familyShape==EstimateClipboardProjection.FamilyShape.None && !needsNativeProof ? null :
                new ClipboardFamilyStamp(Array.AsReadOnly(picked.ToArray()),token,sequence,familyShape!=EstimateClipboardProjection.FamilyShape.Unproven,
                    needsNativeProof,formulas?.Count==picked.Count &&
                    (picked.All(SqlRootPositionInsertCommand.HasMaterialClipboardRootShape) || !ordinaryRoots && needsNativeProof));
            ClipboardIsOurs = true;
        }
        catch
        {
            // An inaccessible OS clipboard must not be mistaken for a fresh
            // internal copy of an unrelated workbook.
            ClipboardTextAtCopy = null;
            ClipboardTokenAtCopy = null;
            ClipboardSequenceAtCopy = 0;
            ClipboardFamilyAtCopy = null;
            ClipboardFirstFormulas = null;
            ClipboardIsOurs = false;
            ClipboardRows.Clear();
            SetStatus("Буфер Windows временно занят. Повтори копирование.", true);
            return;
        }
        SetStatus($"Скопировано строк: {picked.Count}. Вставить — выделите строку (можно в другом КП) и Ctrl+V", false);
    }

    /// <summary>Ctrl+V: чужой текст — это Excel (PasteExcel), свой буфер — вставка строк под текущей.</summary>
    private async void PasteRows_Click(object sender, RoutedEventArgs e) =>
        await PasteRowsAsync();

    // Same native admission as the cell context menu and Ctrl+V, without
    // requiring keyboard focus to remain in the grid after a toolbar click.
    private bool ScopedClipboardLocationReady(EditableEstimateRow? anchor, DataGridCellInfo cell,
        ClipboardMenuAvailability clipboard) => clipboard.Kind != ClipboardMenuKind.Unavailable &&
        (anchor is null
            ? !cell.IsValid && EstimateGrid.Items.Count == 0 && _rows.Count == 0 && FirstClipboardShortcutReady()
            : GridSelectionScope.IsCurrentVisibleCell(EstimateGrid, cell) && ReferenceEquals(cell.Item, anchor) &&
                ReferenceEquals(EstimateGrid.SelectedItem, anchor) && CommandSelectionCurrent([anchor]) &&
                (clipboard.Kind == ClipboardMenuKind.InternalHint ? CanStartScopedClipboardRoot(anchor) :
                    CanPasteScopedNumber(anchor, Field(cell.Column)) || CanStartScopedExcelTablePaste(anchor)));

    private async Task PasteRowsAsync(ClipboardMenuAvailability? menuClipboard = null, Func<bool>? menuOwnerCurrent = null)
    {
        if (_estimate?.Locked != false || menuOwnerCurrent?.Invoke() == false) return;
        var clipboardDocument = _estimate;
        var clipboardOwner = _scopedReadNonce;
        var expectedClipboardSequence = clipboardOwner is null ? 0u : ClipboardMenuMetadata.Sequence;
        var clipboardAnchor = EstimateGrid.SelectedItem as EditableEstimateRow;
        var anchorSource = clipboardAnchor?.Source;
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || _scopedReadNonce != clipboardOwner || menuOwnerCurrent?.Invoke() == false) return;
        var revision = _serverRevision;
        var scoped = _scopedReadNonce is not null;
        var baseline = scoped ? null : MoveWriteBaseline(revision);
        if (_estimate is not { } snapshot || !(scoped ? ScopedEstimateReady(snapshot) : CanAppendImport(revision)))
        {
            SetStatus("Заверши сохранение и обнови смету перед операцией с буфером.", true);
            return;
        }
        if (!TryReadRowsClipboard(menuClipboard, "вставку", out var snapshotRead) || menuOwnerCurrent?.Invoke() == false) return;
        var (systemText, clipboardToken) = snapshotRead;
        var isInternal = EstimateClipboardPolicy.IsOwned(
            ClipboardIsOurs, ClipboardTextAtCopy, systemText, ClipboardTokenAtCopy, clipboardToken);
        if (menuClipboard is { } menu && !menu.AcceptsActual(isInternal, !string.IsNullOrWhiteSpace(systemText)))
        {
            SetStatus("Буфер обмена изменился. Откройте меню снова.", true);
            return;
        }
        if (!isInternal) ClipboardIsOurs = false;
        if (scoped && clipboardAnchor is null && ReferenceEquals(snapshot,clipboardDocument) && snapshot.Systems==0)
        {
            // A stale GMC marker is not an external TSV table: flattening it would lose the family.
            if (clipboardToken is not null && !isInternal)
            {
                SetStatus("Внутренний буфер строк изменился. Скопируйте позиции заново.",true);
                return;
            }
            await PasteScopedFirstClipboardAsync(snapshot,expectedClipboardSequence,isInternal,systemText,clipboardToken);
            return;
        }
        if (systemText is not null && !isInternal)
        {
            var text = systemText;
            var kind = EstimateClipboardPolicy.ClassifyNumberColumn(text, out var values);
            if (kind == EstimateClipboardPolicy.NumberColumnKind.Numbers)
            {
                PasteNumbers(values);                // столбец чисел — в текущую колонку вниз
                return;
            }
            if (kind == EstimateClipboardPolicy.NumberColumnKind.Gaps)
            {
                SetStatus("В скопированном числовом столбце есть пустые ячейки. " +
                    "Вставка отменена: заполните пропуски и повторите Ctrl+V.", true);
                return;
            }
            if (scoped)
            {
                if (!ReferenceEquals(snapshot, clipboardDocument) || !ReferenceEquals(clipboardAnchor?.Source, anchorSource)) return;
                await PasteScopedExcelTableAsync(text, expectedClipboardSequence, snapshot, clipboardAnchor);
                return;
            }
            await PasteExcelAsync(text);            // parse exactly the text already validated
            return;
        }
        if (scoped)
        {
            // CommitEdit and the OS clipboard can re-enter WPF. A copy never
            // retargets a different row or document because either pumped messages.
            if (!isInternal)
            {
                SetStatus(ScopedClipboardRootRefusalMessage(ScopedClipboardRefusal.ClipboardFormat, ClipboardRows.Count), true);
                return;
            }
            if (expectedClipboardSequence==0 || expectedClipboardSequence!=ClipboardSequenceAtCopy ||
                expectedClipboardSequence!=ClipboardMenuMetadata.Sequence || clipboardAnchor is null ||
                !ReferenceEquals(clipboardDocument,_estimate) || !ReferenceEquals(clipboardAnchor.Source,anchorSource))
            {
                SetStatus("Буфер обмена или выделение изменились. Скопируйте строки заново (Ctrl+C) и повторите вставку.", true);
                return;
            }
            var refusal = ScopedClipboardRootRefusal(clipboardAnchor, isInternal);
            if (refusal != ScopedClipboardRefusal.None)
            {
                SetStatus(ScopedClipboardRootRefusalMessage(refusal, ClipboardRows.Count), true);
                return;
            }
            if (ClipboardFamilyAtCopy is { } family)
            {
                // Refusal above checks the local stamp; compare the marker
                // actually read from the same Windows object as the text too.
                if (family.Token!=clipboardToken || !IsCurrentClipboardFamily(family)) return;
                await InsertScopedClipboardRootAsync(clipboardAnchor,family.Rows[0],
                    family.Rows.Count==1 ? "Вставка строки" : $"Вставка строк: {family.Rows.Count}",
                    sequence:expectedClipboardSequence,pastedFamily:family);
            }
            else if (ClipboardRows.Count==1) await PasteScopedClipboardRootAsync(clipboardAnchor,ClipboardRows[0]);
            else
            {
                var bundle=ClipboardRows.ToArray();
                await InsertScopedClipboardRootAsync(clipboardAnchor,bundle[0],$"Вставка строк: {bundle.Length}",bundle,expectedClipboardSequence);
            }
            return;
        }
        if (!isInternal || ClipboardRows.Count == 0)
        {
            SetStatus("Буфер строк устарел или пуст. Выдели строки и нажми Ctrl+C.", true);
            return;
        }
        var target = EstimateGrid.SelectedItem as EditableEstimateRow;
        if (target is null)
        {
            SetStatus("Выделите строку, под которой вставить", true);
            return;
        }
        if (!IsRealCommandRow(target) || EstimateGrid.SelectedItems.Count != 1)
        {
            SetStatus("Выбери одну реальную строку или раздел для вставки.", true);
            return;
        }
        var sectionId = target.Source.SystemId;
        long? afterId = target.IsSystem ? null : target.Source.ParentPositionId ?? target.Id;
        var copied = ClipboardRows.ToArray();
        var count = copied.Length;

        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Вставка… ({pending})", false);
        var writeLockHeld = false;
        var writeDispatched = false;
        var writeReceiptReceived = false;
        try
        {
            if (!CommandWriteCurrent(snapshot, revision) || !IsRealCommandRow(target) ||
                EstimateGrid.SelectedItems.Count != 1 || !ReferenceEquals(EstimateGrid.SelectedItem, target))
                throw new InvalidOperationException("Смета или выделение изменились до записи.");
            TryPublishBulkInsertPreview(sectionId, afterId, copied);
            RequestInsertMoneyPreview(_bulkInsertPreview is not null);
            await _writeLock.WaitAsync();
            writeLockHeld = true;
            await WaitForDraftDeleteConfirmationAsync();
            if (_bulkInsertPreview is not null
                ? !BulkInsertWriteCurrent(snapshot, revision, sectionId, afterId)
                : (!CommandWriteCurrent(snapshot, revision) || !IsRealCommandRow(target) ||
                    EstimateGrid.SelectedItems.Count != 1 || !ReferenceEquals(EstimateGrid.SelectedItem, target)))
                throw new InvalidOperationException("Смета или цель вставки изменились до записи.");
            if (baseline is null || baseline.ContractId != _contractId)
                throw new InvalidOperationException("Не подтверждён исходный снимок вставки. Обнови смету.");
            writeDispatched = true;
            var result = await Task.Run(() => SqlServerDatabase.InsertCopiedRows(
                _sqlConnectionString, _contractId, sectionId, afterId, copied, revision, baseline));
            writeReceiptReceived = true;
            if (!result.Saved)
            {
                _saveError = result.Error ?? "Не удалось вставить строки";
                _serverConflict = true;
                RestoreRejectedBulkInsert();
            }
            else
            {
                _serverRevision = result.Revision;
                _saveAwaitingReadback = true;
                await AcceptBulkInsertReceiptAsync(result);
                SetStatus($"Вставлено строк: {count}. Вернуть — Ctrl+Z", false);
            }
        }
        catch (Exception ex)
        {
            if (writeDispatched && !writeReceiptReceived)
                ForgetAmbiguousDraftHistory();
            RecordUnsentBulkEdits(ex.Message);
            InvalidateCellMoneyPreview();
            if (!writeDispatched) RestoreRejectedBulkInsert();
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Запись не подтверждена: " + ex.Message;
        }
        finally
        {
            if (writeLockHeld) _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? "Записано в SQL Server, выполняется сверка…" : "Ошибка записи: " + _saveError,
                    _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }

    /// <summary>Ctrl+D: копии выделенных строк сразу под последней из них (kp_clipboard.duplicate).</summary>
    private async void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate?.Locked != false) return;
        if (_scopedReadNonce is not null)
        {
            await DuplicateScopedRootAsync();
            return;
        }
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid)) return;
        var revision = _serverRevision;
        var baseline = MoveWriteBaseline(revision);
        if (_estimate is not { } snapshot || !CanAppendImport(revision))
        {
            SetStatus("Заверши сохранение и обнови смету перед операцией с буфером.", true);
            return;
        }
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (!CommandSelectionCurrent(selected) || selected.Any(row => row.IsSystem))
        {
            SetStatus("Выдели обычные позиции или комплектующие, без заголовков и групп.", true);
            return;
        }
        var picked = BuildClipboardFromSelection();
        var members = selected.ToHashSet(ReferenceEqualityComparer.Instance);
        var last = _rows.LastOrDefault(members.Contains);
        if (picked.Count == 0 || last is null) return;
        var sectionId = last.Source.SystemId;
        var afterId = last.Source.ParentPositionId ?? last.Id;

        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Копирование… ({pending})", false);
        var writeLockHeld = false;
        var writeDispatched = false;
        var writeReceiptReceived = false;
        try
        {
            if (!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selected))
                throw new InvalidOperationException("Смета или выделение изменились до записи.");
            TryPublishBulkInsertPreview(sectionId, afterId, picked);
            RequestInsertMoneyPreview(_bulkInsertPreview is not null);
            await _writeLock.WaitAsync();
            writeLockHeld = true;
            await WaitForDraftDeleteConfirmationAsync();
            if (_bulkInsertPreview is not null
                ? !BulkInsertWriteCurrent(snapshot, revision, sectionId, afterId)
                : (!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selected)))
                throw new InvalidOperationException("Смета или цель копирования изменились до записи.");
            if (baseline is null || baseline.ContractId != _contractId)
                throw new InvalidOperationException("Не подтверждён исходный снимок вставки. Обнови смету.");
            writeDispatched = true;
            var result = await Task.Run(() => SqlServerDatabase.InsertCopiedRows(
                _sqlConnectionString, _contractId, sectionId, afterId, picked, revision, baseline));
            writeReceiptReceived = true;
            if (!result.Saved)
            {
                _saveError = result.Error ?? "Не удалось продублировать строки";
                _serverConflict = true;
                RestoreRejectedBulkInsert();
            }
            else
            {
                _serverRevision = result.Revision;
                _saveAwaitingReadback = true;
                await AcceptBulkInsertReceiptAsync(result);
                SetStatus($"Скопировано строк: {picked.Count}. Вернуть — Ctrl+Z", false);
            }
        }
        catch (Exception ex)
        {
            if (writeDispatched && !writeReceiptReceived)
                ForgetAmbiguousDraftHistory();
            RecordUnsentBulkEdits(ex.Message);
            InvalidateCellMoneyPreview();
            if (!writeDispatched) RestoreRejectedBulkInsert();
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Запись не подтверждена: " + ex.Message;
        }
        finally
        {
            if (writeLockHeld) _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? "Записано в SQL Server, выполняется сверка…" : "Ошибка записи: " + _saveError,
                    _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }

    /// <summary>Ctrl+Shift+V: строки счёта из буфера становятся на место выделенных (kp_clipboard.replace_rows).</summary>
    private async void ReplaceRows_Click(object sender, RoutedEventArgs e) =>
        await ReplaceRowsAsync();

    private async Task ReplaceRowsAsync(ClipboardMenuAvailability? menuClipboard = null)
    {
        if (_scopedReadNonce is not null)
        {
            await ReplaceScopedExcelRowsAsync(menuClipboard);
            return;
        }
        if (_estimate?.Locked != false) return;
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid)) return;
        var revision = _serverRevision;
        var baseline = MoveWriteBaseline(revision);
        if (_estimate is not { } snapshot || !CanAppendImport(revision))
        {
            SetStatus("Заверши сохранение и обнови смету перед операцией с буфером.", true);
            return;
        }
        if (baseline is null || baseline.ContractId != _contractId)
        { SetStatus("Дождись сверки сметы с SQL Server.", true); return; }
        if (!TryReadRowsClipboard(menuClipboard, "замену", out var snapshotRead)) return;
        var (systemText, clipboardToken) = snapshotRead;
        if (!EstimateClipboardPolicy.IsExternalText(ClipboardIsOurs, ClipboardTextAtCopy,
                systemText, ClipboardTokenAtCopy, clipboardToken))
        {
            SetStatus("Сначала скопируйте в Excel строки (например, из счёта), потом выделите строки КП " +
                "и нажмите Ctrl+Shift+V", true);
            return;
        }
        IReadOnlyList<PastedPosition> parsed;
        try { parsed = PastedPositions.Parse(systemText!); }
        catch (Exception ex) { SetStatus("Ошибка разбора буфера: " + ex.Message, true); return; }
        var newRows = parsed.Where(r => !string.IsNullOrWhiteSpace(r.Name)).ToList();
        if (newRows.Count == 0)
        {
            SetStatus("В скопированном нет строк с наименованиями", true);
            return;
        }
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (!CommandSelectionCurrent(selected) || selected.Any(row => row.IsSystem ||
                row.Source.ParentPositionId is not null || row.Source.OutOfKp))
        {
            SetStatus("Для замены выдели только обычные строки КП, без комплектующих, групп и позиций вне сметы.", true);
            return;
        }
        var pickedTops = selected.ToList();
        var extraNames = new List<string>();
        var oldRows = pickedTops.Select(r => new ReplaceDialog.ReplaceRowData(
            r.Source.Name, r.Source.Unit, r.Source.Qty, r.Source.Price, r.Source.PurchasePrice,
            r.Source.Price != 0m)).ToList();
        var bufferRows = newRows.Select(r => new ReplaceDialog.ReplaceRowData(
            r.Name, r.Unit, r.Qty, r.Price, r.PurchasePrice, r.Price != 0m)).ToList();
        var dialog = new ReplaceDialog(oldRows, bufferRows, extraNames) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        var result = dialog.ComputeResult();
        if (!CanAppendImport(revision) || !ReferenceEquals(snapshot, _estimate) ||
            !CommandSelectionCurrent(selected))
        {
            SetStatus("Смета или выделение изменились. Повтори замену.", true);
            return;
        }

        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Замена… ({pending})", false);
        string? successText = null;
        var dispatched = false;
        var receiptReceived = false;
        await _writeLock.WaitAsync();
        try
        {
            if (!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selected))
                throw new InvalidOperationException("Смета или выделение изменились до записи.");
            if (dialog.SameCount)
            {
                var updates = new List<SqlServerDatabase.ReplaceUpdate>();
                for (var i = 0; i < pickedTops.Count && i < result.Count; i++)
                    updates.Add(new SqlServerDatabase.ReplaceUpdate(pickedTops[i].Id,
                        result[i].Name, result[i].Unit, result[i].Qty, result[i].Price, result[i].PurchasePrice));
                dispatched = true;
                var saved = await Task.Run(() => SqlServerDatabase.ReplaceRows(
                    _sqlConnectionString, _contractId, updates,
                    Array.Empty<long>(), Array.Empty<CopiedRow>(), revision, baseline));
                receiptReceived = true;
                if (!saved.Saved) { _saveError = saved.Error ?? "Замена не выполнена"; _serverConflict = true; }
                else
                {
                    AcceptMoveReceipt(saved);
                    _saveAwaitingReadback = true;
                    successText = $"Заменено строк: {updates.Count}. Вернуть — Ctrl+Z";
                }
            }
            else
            {
                var insertRows = result.Select(r => new CopiedRow(
                    r.Name ?? "", r.Unit ?? "шт", r.Qty ?? 0m, r.Price ?? 0m, r.PurchasePrice, "",
                    "", null)).ToList();
                var ids = pickedTops.Select(r => (long)r.Id).ToList();
                dispatched = true;
                var saved = await Task.Run(() => SqlServerDatabase.ReplaceRows(
                    _sqlConnectionString, _contractId, Array.Empty<SqlServerDatabase.ReplaceUpdate>(),
                    ids, insertRows, revision, baseline));
                receiptReceived = true;
                if (!saved.Saved) { _saveError = saved.Error ?? "Замена не выполнена"; _serverConflict = true; }
                else
                {
                    AcceptMoveReceipt(saved);
                    _saveAwaitingReadback = true;
                    successText = $"Заменено строк: {ids.Count} → {insertRows.Count}. Вернуть — Ctrl+Z";
                }
            }
        }
        catch (DBConcurrencyException ex)
        {
            if (dispatched && !receiptReceived) ForgetAmbiguousDraftHistory();
            _serverConflict = true;
            _saveError = ex.Message;
        }
        catch (Exception ex)
        {
            if (dispatched && !receiptReceived) ForgetAmbiguousDraftHistory();
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Запись не подтверждена: " + ex.Message;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? successText ?? "Записано в SQL Server, выполняется сверка…" : "Ошибка записи: " + _saveError,
                    _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }
}
