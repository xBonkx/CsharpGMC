namespace GmcSmeta.Core.Db;

/// <summary>
/// Отмена/повтор (Ctrl+Z / Ctrl+Y) для всего, что сделано внутри одного документа —
/// перенос smeta/undo.py. После каждой перезагрузки страницы документа берётся
/// снимок; при первом отличии предыдущий уходит в стек отмены. Отмена пишет
/// сохранённые строки обратно с их исходными id, поэтому ссылки (подпозиции,
/// каталог) остаются верными. Ограничения как в Python: только память работающей
/// программы (последние 30 шагов на документ); удаление документа или объекта
/// не отменяется — оно спрашивает подтверждение.
/// </summary>
public sealed class UndoManager
{
    public const int MaxSteps = 30;

    public enum ApplyStatus { Applied, Nothing, Moved, Failed, Indeterminate }

    /// <summary>Текущий снимок документа; снимает состояние вне транзакции (checkpoint).</summary>
    private readonly Func<int, UndoSnapshot?> _snapshot;

    /// <summary>
    /// Сравнение и восстановление под одной блокировкой записи: возвращает Applied
    /// с новым текущим снимком, Moved (документ ушёл вперёд — стеки сброшены)
    /// или Failed (восстановление не совпало/конфликт — операция откатилась).
    /// </summary>
    private readonly Func<int, UndoSnapshot, UndoSnapshot?, bool, UndoApplyResult> _applyDb;

    private sealed record Step(UndoSnapshot Before, UndoSnapshot After, bool Selective);
    private readonly Func<int, UndoSnapshot, UndoSnapshot?, bool, UndoApplyResult>? _applyLocalDb;
    private readonly Dictionary<int, UndoSnapshot> _current = new();
    private readonly Dictionary<int, List<Step>> _undo = new();
    private readonly Dictionary<int, List<Step>> _redo = new();
    // The manager is shared by all editor tabs. Background SQL operations
    // must not hold the state lock while waiting for the server.
    private readonly object _stateGate = new();
    private sealed class RestoreFlight { public bool Invalidated; }
    private readonly Dictionary<int, RestoreFlight> _restoring = new();

    // Called only under _stateGate. If another publisher changes the same
    // document during restore, ordering is no longer proven.
    private void InvalidateRestore(int contractId)
    {
        if (_restoring.TryGetValue(contractId, out var flight)) flight.Invalidated = true;
    }

    public UndoManager(Func<int, UndoSnapshot?> snapshot,
        Func<int, UndoSnapshot, UndoSnapshot?, bool, UndoApplyResult> applyDb,
        Func<int, UndoSnapshot, UndoSnapshot?, bool, UndoApplyResult>? applyLocalDb = null)
    {
        _snapshot = snapshot;
        _applyDb = applyDb;
        _applyLocalDb = applyLocalDb;
    }

    /// <summary>Вызывается после каждой (пере)загрузки страницы документа.</summary>
    public void Checkpoint(int contractId)
    {
        if (contractId <= 0) return;
        UndoSnapshot? before;
        lock (_stateGate)
        {
            if (_restoring.ContainsKey(contractId)) return;
            _current.TryGetValue(contractId, out before);
        }
        var snapshot = _snapshot(contractId);
        lock (_stateGate)
        {
            if (_restoring.ContainsKey(contractId) ||
                !ReferenceEquals(before, _current.GetValueOrDefault(contractId))) return;
            CheckpointSnapshot(contractId, snapshot);
        }
    }

    /// <summary>
    /// Ленивый базовый снимок: снимается один раз — перед первой локальной
    /// правкой документа, а не при каждом открытии/фоновой перезагрузке.
    /// </summary>
    public bool EnsureCheckpoint(int contractId)
    {
        if (contractId <= 0) return false;
        lock (_stateGate)
            if (_restoring.ContainsKey(contractId) || _current.ContainsKey(contractId)) return false;
        var snapshot = _snapshot(contractId);
        if (snapshot is null) return false;
        lock (_stateGate)
        {
            if (_restoring.ContainsKey(contractId) || _current.ContainsKey(contractId)) return false;
            CheckpointSnapshot(contractId, snapshot);
            return true;
        }
    }

    public bool HasCheckpoint(int contractId)
    {
        lock (_stateGate) return _current.ContainsKey(contractId);
    }

    /// <summary>
    /// Record a snapshot already captured by the background document loader.
    /// The UI thread never has to call Snapshot() again after rendering.
    /// </summary>
    public void CheckpointSnapshot(int contractId, UndoSnapshot? snapshot)
    {
        if (contractId <= 0 || snapshot is null) return;
        if (snapshot.ContractId != contractId)
            throw new ArgumentException("Undo snapshot belongs to a different contract.", nameof(snapshot));
        lock (_stateGate)
        {
            if (_restoring.ContainsKey(contractId))
            {
                if (!_current.TryGetValue(contractId, out var current) || !current.Equals(snapshot))
                    InvalidateRestore(contractId);
                return;
            }
            Remember(contractId, snapshot);
        }
    }

    /// <summary>Снимки до/после подтверждённой правки, снятые в одной транзакции с ней.</summary>
    public void RecordChange(int contractId, UndoSnapshot before, UndoSnapshot after)
    {
        if (contractId <= 0 || before.ContractId != contractId || after.ContractId != contractId)
            throw new ArgumentException("Undo receipt belongs to a different contract.");
        lock (_stateGate)
        {
            InvalidateRestore(contractId);
            // A global revision change is not a history discontinuity. Only the
            // actual transaction's before snapshot may break the chain.
            if (!_current.TryGetValue(contractId, out var cur) || !cur.Equals(before))
                ReconcileSnapshot(contractId, before);
            _current[contractId] = before;
            if (before.Equals(after)) return;
            var selective = _applyLocalDb is not null && UndoCellPatch.TryCreate(after, before) is not null &&
                UndoCellPatch.TryCreate(before, after) is not null;
            Push(_undo, contractId, new Step(before, after, selective));
            _redo.Remove(contractId);
            _current[contractId] = after;
        }
    }

    /// <summary>Establish a verified pre-write checkpoint without recording a foreign change.</summary>
    public bool PrepareLocalCheckpoint(int contractId, UndoSnapshot snapshot)
    {
        if (contractId <= 0 || snapshot.ContractId != contractId) return false;
        lock (_stateGate)
        {
            if (_restoring.ContainsKey(contractId)) return false;
            ReconcileSnapshot(contractId, snapshot);
            _current[contractId] = snapshot;
            return true;
        }
    }

    /// <summary>Validate a read-only refresh without turning a colleague's write into our own Undo step.</summary>
    public bool ReconcilePublishedDocument(int contractId, CellWriteBaseline? observed) =>
        ReconcileSnapshot(contractId, observed?.Snapshot);

    internal bool ReconcileSnapshot(int contractId, UndoSnapshot? observed)
    {
        lock (_stateGate)
        {
            if (observed is not null && observed.ContractId == contractId &&
                _current.TryGetValue(contractId, out var current) && current.Equals(observed))
                return true;
            InvalidateRestore(contractId);
            if (_applyLocalDb is null || observed is null || observed.ContractId != contractId)
                Forget(contractId);
            else
            {
                // A foreign document change cannot become an Undo step. Retain
                // confirmed independent deltas with their original expected values.
                PruneSnapshotSteps(contractId);
                _current[contractId] = observed;
            }
            return false;
        }
    }

    private void PruneSnapshotSteps(int contractId)
    {
        if (_undo.TryGetValue(contractId, out var undo)) undo.RemoveAll(step => !step.Selective);
        if (_redo.TryGetValue(contractId, out var redo)) redo.RemoveAll(step => !step.Selective);
    }

    /// <summary>Кто-то другой изменил документ: наши шаги перезаписали бы его правки.</summary>
    public void Forget(int contractId)
    {
        lock (_stateGate)
        {
            InvalidateRestore(contractId);
            ClearHistory(contractId);
        }
    }

    private void ClearHistory(int contractId)
    {
        _undo.Remove(contractId);
        _redo.Remove(contractId);
        _current.Remove(contractId);
    }

    public bool CanUndo(int contractId)
    {
        lock (_stateGate) return !_restoring.ContainsKey(contractId) &&
            _undo.TryGetValue(contractId, out var stack) && stack.Count > 0;
    }

    public bool CanRedo(int contractId)
    {
        lock (_stateGate) return !_restoring.ContainsKey(contractId) &&
            _redo.TryGetValue(contractId, out var stack) && stack.Count > 0;
    }

    public ApplyStatus DoUndo(int contractId) => DoUndo(contractId, out _);
    public ApplyStatus DoRedo(int contractId) => DoRedo(contractId, out _);

    public ApplyStatus DoUndo(int contractId, out string? committedRevision) =>
        Apply(contractId, _undo, _redo, true, out committedRevision);

    public ApplyStatus DoRedo(int contractId, out string? committedRevision) =>
        Apply(contractId, _redo, _undo, false, out committedRevision);

    // ---------------------------------------------------------------- внутреннее

    private void Remember(int contractId, UndoSnapshot snap)
    {
        if (_current.TryGetValue(contractId, out var prev))
        {
            if (prev.Equals(snap)) return;         // «вкладка актуальна» — ничего не менялось
            Push(_undo, contractId, new Step(prev, snap, false));
            _redo.Remove(contractId);              // новая правка отменяет историю повтора
        }
        _current[contractId] = snap;
    }

    private static void Push(Dictionary<int, List<Step>> stacks, int contractId, Step step)
    {
        var stack = stacks.TryGetValue(contractId, out var list)
            ? list : stacks[contractId] = new List<Step>();
        stack.Add(step);
        if (stack.Count > MaxSteps) stack.RemoveAt(0);
    }

    private ApplyStatus Apply(int contractId, Dictionary<int, List<Step>> source,
        Dictionary<int, List<Step>> target, bool undo, out string? committedRevision)
    {
        committedRevision = null;
        List<Step> stack;
        Step step;
        var flight = new RestoreFlight();
        lock (_stateGate)
        {
            if (_restoring.ContainsKey(contractId) ||
                !source.TryGetValue(contractId, out var found) || found.Count == 0)
                return ApplyStatus.Nothing;
            stack = found;
            step = stack[^1];
            _restoring.Add(contractId, flight);
        }

        var expected = undo ? step.After : step.Before;
        var desired = undo ? step.Before : step.After;
        try
        {
            var apply = step.Selective ? _applyLocalDb! : _applyDb;
            var result = apply(contractId, desired, expected, undo);
            lock (_stateGate)
            {
                // SQL status still belongs to this transaction, but a racing
                // same-document publication makes local stack order ambiguous.
                // Do not resurrect forgotten steps or overwrite a newer baseline.
                if (flight.Invalidated)
                {
                    ClearHistory(contractId);
                    if (result.Status == UndoApplyStatus.Applied)
                        committedRevision = result.Revision;
                    return result.Status switch
                    {
                        UndoApplyStatus.Applied => ApplyStatus.Applied,
                        UndoApplyStatus.Moved => ApplyStatus.Moved,
                        UndoApplyStatus.Failed => ApplyStatus.Failed,
                        UndoApplyStatus.Indeterminate => ApplyStatus.Indeterminate,
                        _ => ApplyStatus.Nothing
                    };
                }
                switch (result.Status)
                {
                    case UndoApplyStatus.Moved:
                    case UndoApplyStatus.Failed:
                        if (step.Selective && result.Now is not null)
                        {
                            stack.RemoveAt(stack.Count - 1);
                            ReconcileSnapshot(contractId, result.Now);
                        }
                        else
                        {
                            ClearHistory(contractId);
                            if (result.Now is not null) _current[contractId] = result.Now;
                        }
                        return result.Status == UndoApplyStatus.Moved ? ApplyStatus.Moved : ApplyStatus.Failed;
                    case UndoApplyStatus.Indeterminate:
                        // COMMIT may have succeeded; never replay blindly.
                        ClearHistory(contractId);
                        return ApplyStatus.Indeterminate;
                    case UndoApplyStatus.Nothing:
                        return ApplyStatus.Nothing;
                }
                stack.RemoveAt(stack.Count - 1);
                Push(target, contractId, step);
                _current[contractId] = result.Restored!;
                committedRevision = result.Revision;
                return ApplyStatus.Applied;
            }
        }
        catch
        {
            // An exception from the writer can mean an unknown COMMIT outcome.
            lock (_stateGate) ClearHistory(contractId);
            throw;
        }
        finally
        {
            lock (_stateGate) _restoring.Remove(contractId);
        }
    }
}
