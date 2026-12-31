using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Local drafts are isolated from the authoritative snapshot, ID map and SQL.
    // Each draft has its own identity and buffered edits.
    private sealed class PendingEstimateInsert(EditableEstimateRow row, int? afterRootId)
    {
        public EditableEstimateRow Row { get; } = row;
        public int? AfterRootId { get; } = afterRootId;
        public int? ServerId { get; set; }
        public bool Failed { get; set; }
        public Queue<CellEditRecoveryLedger.Attempt> BufferedEdits { get; } = new();
        public Dictionary<string, string> LastCommitted { get; } = new()
        {
            ["name"] = row.Name, ["unit"] = row.Unit, ["qty"] = row.QtyText,
            ["price"] = row.PriceText, ["purchase_price"] = row.PurchaseText,
            ["work_price"] = row.WorkText, ["note"] = row.Note
        };
    }

    private readonly List<PendingEstimateInsert> _pendingEstimateInserts = new();
    private int _nextPendingInsertId = -1;
    private Task _pendingInsertTail = Task.CompletedTask;

    private PendingEstimateInsert? FindPendingInsert(int id) =>
        _pendingEstimateInserts.FirstOrDefault(p => p.Row.Id == id);

    // Pending rows are deliberately virtual, but only the exact, live local
    // draft owned by this editor may anchor another position insertion.
    private bool CanUsePendingInsertAnchor(EditableEstimateRow row) =>
        FindPendingInsert(row.Id) is { Failed: false } pending &&
        IsPendingInsertAnchor(row, pending.Row);

    internal static bool IsPendingInsertAnchor(EditableEstimateRow row, EditableEstimateRow? ownedRow) =>
        row.IsPendingInsert && row.Id < 0 && !row.IsSystem && !row.IsGroup &&
        !row.IsTypeHeader && !row.IsAreaSummary && row.Source.SystemId > 0 &&
        ReferenceEquals(row, ownedRow);

    private static long ResolvePendingAnchor(PendingEstimateInsert pending) =>
        pending is { Failed: false, ServerId: int id } ? id :
            throw new InvalidOperationException("Предыдущая позиция не подтверждена сервером.");

    private bool CanShowPendingInsert =>
        (!_inlineStagesOn || _inlineStagesFilter == StageAllocationPresentation.All) &&
        _temporaryGroupMode == EstimateViewProjection.DocumentOrder &&
        _temporarySort == EstimateViewProjection.DocumentOrder &&
        !_flatTemporaryView && !_noPriceTemporaryView &&
        string.IsNullOrWhiteSpace(EstimateSearch.Text);

    private PendingEstimateInsert? TryShowPendingInsert(EditableEstimateRow anchor, bool component)
    {
        if (!CanShowPendingInsert || (anchor.IsAreaSummary && (component || !IsAreaStructuralAnchor(anchor))) ||
            EstimateGrid.ItemsSource is not ObservableCollection<EditableEstimateRow> visible)
            return null;

        var section = _rows.FirstOrDefault(row => row.IsSystem &&
            row.Source.SystemId == anchor.Source.SystemId);
        if (section is null || section.IsCollapsed) return null;
        var rootId = anchor.IsSystem ? (int?)null : anchor.Source.ParentPositionId ?? anchor.Id;
        var draft = BlankInsertDraft(anchor, section, component, rootId);

        var pending = new PendingEstimateInsert(draft, rootId);
        var index = PendingInsertIndex(visible, pending.Row.Source.SystemId, pending.AfterRootId);
        if (index < 0) return null;
        _pendingEstimateInserts.Add(pending);
        draft.SetEditAmountPreview(true);
        if (_inlineStagesOn) FillInlineStageCells(draft);
        // One collection Add, not ItemsSource reassignment: keep the scroll,
        // realized rows and column layout intact.
        visible.Insert(index, draft);
        EstimateGrid.SelectedItem = draft;
        EstimateGrid.CurrentCell = new DataGridCellInfo(draft, NameColumn);
        EstimateGrid.ScrollIntoView(draft, NameColumn);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_detached || _serverConflict || !_pendingEstimateInserts.Contains(pending) ||
                !ReferenceEquals(EstimateGrid.SelectedItem, draft) ||
                !EstimateGrid.IsVisible || !EstimateGrid.Items.Contains(draft)) return;
            EstimateGrid.Focus();
            EstimateGrid.CurrentCell = new DataGridCellInfo(draft, NameColumn);
            EstimateGrid.BeginEdit();
        }), DispatcherPriority.Loaded);
        return pending;
    }

    private EditableEstimateRow BlankInsertDraft(EditableEstimateRow anchor, EditableEstimateRow section,
        bool component, int? rootId) =>
        new EditableEstimateRow(new EstimateRow(
            RowKind.Position, section.Level + (component ? 2 : 1), anchor.SortKey,
            checked(_nextPendingInsertId--), component, "", "", "шт", 1m, 0m, 0m, null, false, "")
        {
            SystemId = anchor.Source.SystemId,
            ParentSystemId = section.Source.ParentSystemId,
            ParentPositionId = component ? rootId : null
        }) { IsPendingInsert = true, DisplayNum = "…" };

    // S-01 visual only: never register the draft in legacy edit buffers, take focus, or infer its SQL identity.
    private (Action Begin, Action<PendingCellOutcome> Settle) ScopedInsertDisplay(Func<bool> owner,
        Func<ObservableCollection<EditableEstimateRow>, (int Index, EditableEstimateRow Row)?> project) =>
        ScopedInsertBlockDisplay(owner, rows => project(rows) is { } one ? (one.Index, [one.Row]) : null);

    private (Action Begin, Action<PendingCellOutcome> Settle) ScopedInsertBlockDisplay(Func<bool> owner,
        Func<ObservableCollection<EditableEstimateRow>, (int Index, IReadOnlyList<EditableEstimateRow> Rows)?> project)
    {
        IReadOnlyList<EditableEstimateRow>? drafts = null;
        void Begin()
        {
            if (drafts is not null || !owner() || !CanShowPendingInsert ||
                EstimateGrid.ItemsSource is not ObservableCollection<EditableEstimateRow> visible ||
                project(visible) is not { Rows.Count: > 0 } entry || !owner() ||
                !ReferenceEquals(EstimateGrid.ItemsSource, visible)) return;
            drafts = entry.Rows;
            if (drafts.Count == 1) { visible.Insert(entry.Index, drafts[0]); return; }
            var next = visible.ToList();
            next.InsertRange(entry.Index, drafts);
            EstimateGridRowUpdates.PublishFull(EstimateGrid, next, reuseSource: true, preserveViewport: true, preserveAllSelection: true);
        }
        void Settle(PendingCellOutcome outcome)
        {
            // The native receipt/readback replaces confirmed drafts. Unknown is never replayed.
            // Remove by exact local object reference; a later projection may reuse the collection.
            if (outcome != PendingCellOutcome.Confirmed && drafts is not null) RemoveOwnedInsertDrafts(drafts);
        }
        return (Begin, Settle);
    }

    private void RemoveOwnedInsertDrafts(IReadOnlyList<EditableEstimateRow> drafts)
    {
        if (EstimateGrid.ItemsSource is not ObservableCollection<EditableEstimateRow> visible || drafts.Count==0) return;
        if (drafts.Count == 1) { visible.Remove(drafts[0]); return; }
        var owned = drafts.ToHashSet(ReferenceEqualityComparer.Instance);
        var kept = visible.Where(row => !owned.Contains(row)).ToList();
        if (kept.Count == visible.Count || EstimateGridRowUpdates.PublishFull(EstimateGrid, kept,
            reuseSource: true, preserveViewport: true, preserveAllSelection: true)) return;
        // Never reset a newly opened editor; a reentrant projection owns its own rows.
        for (int i=visible.Count-1; i>=0 && ReferenceEquals(EstimateGrid.ItemsSource, visible); i--)
            if (i<visible.Count && owned.Contains(visible[i])) visible.RemoveAt(i);
    }

    internal static int PendingInsertIndex(IEnumerable<EditableEstimateRow> visible,
        int systemId, int? afterRootId)
    {
        var index = 0;
        var last = -1;
        foreach (var row in visible)
        {
            if (row.Source.SystemId == systemId &&
                (!row.IsVirtual || row.IsPendingInsert) &&
                (afterRootId is not int root ||
                    !row.IsSystem && (row.Id == root || row.Source.ParentPositionId == root)))
                last = index;
            index++;
        }
        return last < 0 ? -1 : last + 1;
    }

    private void IncludePendingInsert(List<EditableEstimateRow> visible)
    {
        if (!CanShowPendingInsert) return;
        if (_blankBurst is { PaintDocument: { } painted } b && (b.StartsWithSection || b.Entries.Count>1 || _scopedBlankInsertPreparing) &&
            ReferenceEquals(painted,_estimate) && b.Current()) PaintBlankTail(b,b.FirstVisual,visible);
        foreach (var pending in _pendingEstimateInserts)
        {
            if (!visible.Any(row => row.IsSystem && row.Source.SystemId == pending.Row.Source.SystemId &&
                !row.IsCollapsed)) continue;
            var index = PendingInsertIndex(visible, pending.Row.Source.SystemId, pending.AfterRootId);
            if (index >= 0)
            {
                if (_inlineStagesOn) FillInlineStageCells(pending.Row);
                visible.Insert(index, pending.Row);
            }
        }
    }

    // S-01 holds UI requests, not SQL commands against temporary identities. The
    // normal single-operation FIFO runs each only after the previous full native read.
    private sealed record BlankRequest(Guid Operation,long? After,EditableEstimateRow Draft);
    private sealed class BlankBurst(int? fixedAnchor,int section,Func<bool> current)
    {
        internal bool StartsWithSection => Entries.Count != 0 && Entries[0].Draft.IsSystem;
        internal TaskCompletionSource? Prompt;
        internal readonly Stack<BlankRequest> Cancelled=[];
        internal bool UndoActive;
        internal long? Following;
        internal readonly int? Anchor = fixedAnchor;
        internal readonly int Section = section;
        internal readonly Func<bool> Current = current;
        internal readonly List<BlankRequest> Entries = [];
        internal readonly Dictionary<int,long> Resolved = [];
        internal int Active, FirstVisual;
        internal EstimateDocument? PaintDocument;
        internal (int Draft,long Id)? JustRead; // display only; never used by Native()
        internal long? Native(long? key) => key is < 0 ? Resolved[checked((int)key.Value)] : key;
    }
    private BlankBurst? _blankBurst;

    private bool CanBufferBlank(EditableEstimateRow? target,BlankBurst b) =>
        b.StartsWithSection ? CanExtendSection(b,target,false) :
        target is not null && b.Entries.Count < SqlWriteQueueMode.MaxPendingCommands && b.Current() &&
        !_estimateReadbackPublicationPending && ReferenceEquals(b.PaintDocument,_estimate) && !target.IsCollapsed &&
        EstimateGrid.Items.Contains(b.Entries[^1].Draft) &&
        EstimateGrid.SelectedItems.Count == 1 && ReferenceEquals(EstimateGrid.SelectedItem,target) &&
        ReferenceEquals(EstimateGrid.CurrentItem,target) && EstimateGrid.Items.Contains(target) && target.Source.SystemId == b.Section &&
        (target.IsPendingInsert ? b.Entries.Any(e => ReferenceEquals(e.Draft,target) && !b.Resolved.ContainsKey(target.Id)) :
            IsRealCommandRow(target) && (target.IsSystem || b.Anchor == target.Id ||
                b.Resolved.ContainsValue(target.Id) || b.JustRead?.Id == target.Id || IndependentBlankAnchor(target,b)));

    // A selected section appends; a new independent real anchor must have the
    // same unambiguous slot in the displayed and native section. For a leaf the
    // writer inserts at native order + 1; reuse its tie-aware display rule.
    // Families whose native children interleave with other roots stay on the
    // ordinary (settled) path. This is display evidence, never a SQL identity.
    private bool IndependentBlankAnchor(EditableEstimateRow row, BlankBurst b) =>
        !row.IsSub && row.Source.ParentPositionId is null &&
        b.PaintDocument?.NativePositionOrders is { } orders && orders.TryGetValue(row.Id,out var native) &&
        native.SystemId==b.Section && native.ParentId is null && native.StageSource is null &&
        (native.Outside==true)==row.Source.OutOfKp && native.Order is int order && order<int.MaxValue &&
        _scopedPositionInsertOriginals?.GetValueOrDefault(b.Section) is { RequiresProtectedIdentity:true, Members:{ } members } section &&
        section.Identity==_scopedStructureIdentity && !members.Any(m=>m.ParentId==row.Id) &&
        SqlRootPositionInsertCommand.RootBeforeOrder(section,order+1)==row.Id;
    private bool BlankInsertActionReady(EditableEstimateRow? target,bool component = false) =>
        _blankBurst is { } b ? !component && CanBufferBlank(target,b) : CanStartScopedPositionInsert(target,component);

    private void BufferBlank(EditableEstimateRow target,BlankBurst b)
    {
        if (b.StartsWithSection)
        {
            AppendSectionDraft(b,target,null);
            return;
        }
        if (EstimateGrid.ItemsSource is not ObservableCollection<EditableEstimateRow> visible ||
            visible.FirstOrDefault(r => r.IsSystem && r.Source.SystemId == b.Section) is not { IsCollapsed:false } section) return;
        int? anchor = target.IsSystem ? null : target.Id;
        var index = PendingInsertIndex(visible,b.Section,anchor);
        if (index < 0) return;
        var draft = BlankInsertDraft(target,section,false,anchor);
        b.Entries.Add(new(Guid.NewGuid(),anchor,draft));
        _scopedInsertFocus = null; // intermediate readbacks must not start a name editor
        visible.Insert(index,draft);
    }

    private void FinishBlankBurst(BlankBurst burst)
    {
        if (!ReferenceEquals(burst,_blankBurst)) return;
        _blankBurst=null;
        if (burst.Entries.Count<=1 && !burst.StartsWithSection) return;
        RemoveOwnedInsertDrafts(burst.Entries.Select(e=>e.Draft).ToArray());
        if (!HasUnsettledCacheWrites) DetachSaveCloseGuard();
        UpdateUndoButtons();
    }

    private void PrepareBlankPublication(EstimateLoad? loaded)
    {
        if (_blankBurst is not { Entries.Count: > 1 } b) return;
        b.PaintDocument = null;
        if (loaded?.Estimate is not { } doc || loaded.CreatedPosition is not long id || id is <=0 or >int.MaxValue ||
            !b.Current() || _scopedConfirmedReadback is not { } ack || ack.Command.Intent.OperationId != b.Entries[b.Active].Operation ||
            ack.Receipt.GeneratedIdentity is not { } payload || ack.Command.Adapter is not SqlRootPositionInsertCommand root ||
            doc.NativePositionOrders?.GetValueOrDefault((int)id).SystemId != b.Section) return;
        try { root.VerifyProtectedCreatedId(new(ack.Command.Intent),payload,null,id); }
        catch (InvalidDataException) { return; }
        b.JustRead = (b.Entries[b.Active].Draft.Id,id);
        b.FirstVisual = b.Active + 1;
        b.PaintDocument = doc;
    }

    private async Task DrainBlankInsertsAsync(BlankBurst b,SqlRootPositionInsertCommand previous)
    {
        for (int i=1;i<b.Entries.Count;i++)
        {
            var step=b.Entries[i];
            if (!b.Current() || _estimate is not { } snapshot || !ScopedStructureContextReady(snapshot) ||
                _scopedConfirmedReadback is not null || _scopedUndo.Count==0 ||
                !ReferenceEquals(_scopedUndo[^1].Command.Adapter,previous) || _scopedPositionInsertOriginals is not { } originals ||
                !originals.TryGetValue(b.Section,out var current) || _scopedCursor is not { IsPartial:false } cursor)
                throw new SqlWriteDependencyException($"Не отправлено строк: {b.Entries.Count-i}. {_saveError ?? "Предыдущая вставка не сверена."}");
            var confirmed = _scopedUndo[^1].Result;
            var prior = b.Entries[i-1];
            var next = await Task.Run(() =>
            {
                var id = previous.ConfirmBlankInsertForContinuation(previous.Intent.ClientSessionId,confirmed,current);
                if (!previous.MatchesCreatedPositionProjection(snapshot,id))
                    throw new SqlWriteDependencyException("Предыдущая позиция не найдена в подтверждённой смете.");
                return id;
            });
            b.Resolved.Add(prior.Draft.Id,next);
            var after=b.Native(step.After);
            bool Owner() => b.Current() && ReferenceEquals(snapshot,_estimate) && ReferenceEquals(cursor,_scopedCursor) &&
                ReferenceEquals(originals,_scopedPositionInsertOriginals) && _scopedUndo.Count>0 &&
                ReferenceEquals(_scopedUndo[^1].Result,confirmed) && _publishedEstimateRevision == _serverRevision;
            if (!Owner()) throw new SqlWriteDependencyException("Следующие строки не отправлены: смета изменилась во время сверки.");
            var (command,prepared)=await Task.Run(() =>
            {
                var created=SqlRootPositionInsertCommand.CreateOwnedSchema32(previous.FixtureNonce,current,
                    step.Operation,previous.Intent.ClientSessionId,after);
                return (created,SqlWriteExecutor.Prepare(created.Intent,created));
            });
            b.Active = b.FirstVisual = i;
            b.PaintDocument = snapshot;
            b.JustRead = null;
            if (i+1==b.Entries.Count && EstimateGrid.SelectedItem is EditableEstimateRow selected &&
                selected.Source.SystemId==b.Section && (selected.IsSystem ? after is null :
                    selected.Id==after || ReferenceEquals(selected,step.Draft)))
                CaptureScopedInsertFocus(command.Intent.OperationId,_scopedEstimateVisit);
            // An acknowledged predecessor supplied every negative local anchor. Do not select
            // another row or publish its native ID to the edit buffer on the strength of the draft.
            await SubmitScopedEstimateAsync(prepared,"Добавление позиции",
                "root_position_creation","",ownerBeforeAdmission:Owner,displayAccepted:() =>
                {
                    if (!Owner() || EstimateGrid.ItemsSource is not ObservableCollection<EditableEstimateRow> visible) return;
                    PaintBlankTail(b,i,visible);
                });
            previous=command;
        }
    }

    private static void PaintBlankTail(BlankBurst b,int first,IList<EditableEstimateRow> rows)
    {
        if (b.StartsWithSection)
        {
            foreach (var step in b.Entries.Skip(first).Where(e=>!b.UndoActive || e!=b.Entries[b.Active]))
                if (!rows.Contains(step.Draft)) PaintSectionStep(b,step,rows);
            return;
        }
        if (first >= b.Entries.Count || !rows.Any(r=>r.IsSystem && !r.IsCollapsed && r.Source.SystemId==b.Section)) return;
        foreach (var e in b.Entries.Skip(first).ToArray())
        {
            if (rows.Contains(e.Draft)) continue;
            var anchor=e.After is <0 && b.Resolved.TryGetValue((int)e.After.Value,out var native) ? native :
                e.After is <0 && b.JustRead is { } own && own.Draft==e.After ? own.Id : e.After;
            var index=PendingInsertIndex(rows,b.Section,checked((int?)anchor));
            if(index>=0) rows.Insert(index,e.Draft);
        }
    }

    private bool CanEditPendingInsert(EditableEstimateRow row, string? field) =>
        !_draftDeleteHiddenIds.Contains(row.Id) && !_draftDeleteRunning &&
        ((FindPendingInsert(row.Id) is { Failed: false } pending && ReferenceEquals(pending.Row, row)) ||
            OwnsBulkDraft(row)) && !_detached && ActiveEstimateDeleteWriter() &&
        !_serverConflict && !_cellSaveQueue.Blocked && _saveError is null && _estimate?.Locked == false &&
        (field is "name" or "unit" or "qty" or "note" ||
            !row.IsSub && (field is "price" or "purchase_price" ||
                field == "work_price" && _estimate.SmrMode == "pos"));

    private bool CommitPendingInsertCell(EditableEstimateRow row, string field, string input)
    {
        if (!CanEditPendingInsert(row, field)) return false;
        if (OwnsBulkDraft(row)) return CommitBulkDraftCell(row, field, input);
        if (FindPendingInsert(row.Id) is not { } pending || !ReferenceEquals(pending.Row, row))
            return false;
        if (!ValidateDraftCellInput(field, input)) return false;
        // A fast Add click commits the previous editor, often with no changes.
        // Do not generate a redundant cell write (and another SQL readback).
        if (pending.LastCommitted.TryGetValue(field, out var previous) && previous == input)
            return true;
        pending.LastCommitted[field] = input;
        if (pending.ServerId is null)
        {
            pending.BufferedEdits.Enqueue(_cellRecovery.BeginDraft(row.Id, field, input, row.Name));
            TrackCellMoneyEdit(row.Id, field, input);
        }
        else
            QueueSave(pending.ServerId.Value, field, input, row.Id);
        return true;
    }

    // Only the accepted SQL snapshot may replace the local draft. Transfer
    // focus by the real identity; don't steal focus if the user moved away.
    private static string PendingFieldLabel(string field) => field switch
    {
        "name" => "Наименование", "unit" => "Ед.", "qty" => "Кол-во",
        "price" => "Цена", "purchase_price" => "Закупка", "work_price" => "Работа за ед.",
        "note" => "Примечание", _ => field
    };

    private void ReconcilePendingInsert(EstimateDocument document)
    {
        if (_pendingEstimateInserts.Count == 0) return;
        var ids = document.Rows.Where(r => !r.IsSystem).Select(r => r.Id).ToHashSet();
        foreach (var pending in _pendingEstimateInserts)
        {
            if (ConfirmedDraftWasDeleted(pending.Row.Id, pending.ServerId is int deletedId && ids.Contains(deletedId)))
                continue;
            if (pending.ServerId is int id && ids.Contains(id))
            {
                if (ReferenceEquals(EstimateGrid.SelectedItem, pending.Row))
                {
                    _focusAfterReload = id;
                    _focusSystemAfterReload = null;
                    _editAfterReload = false;
                }
            }
            else
                _saveError ??= "Одна или несколько новых позиций не найдены в подтверждённой смете.";
        }
        foreach (var pending in _pendingEstimateInserts)
            RecordUnsentDraftEdits(pending.BufferedEdits, _ => pending.ServerId,
                _saveError ?? "Правка черновика не отправлена до сверки.");
        _pendingEstimateInserts.Clear();
    }
}
