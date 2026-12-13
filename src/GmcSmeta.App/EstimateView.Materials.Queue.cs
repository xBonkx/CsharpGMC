using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool MaterialsCellReady => MaterialsRevisionReady && CostTabCanQueue("materials");
    private bool _materialsProjectionScheduled, _materialsFilterDeferred;
    private CellWriteBaseline? _materialsCellBaseline;
    private string _materialsCellBaselineRevision = "";

    private Task MaterialsCommitAsync(string column, MaterialsRow row, List<long> ids, string text)
    {
        if (!MaterialsCellReady || MaterialsGrid?.Items.Contains(row) != true ||
            !MaterialsEditPolicy.CellAllowed(column, row.IsSub, MaterialsLocked, row.IsGroup))
            return Task.CompletedTask;
        return QueueMaterialsCells(column, ids, text);
    }

    private Task QueueMaterialsCells(string column, IReadOnlyList<long> ids, string input)
    {
        var text = input.Trim();
        var number = NumberText.Parse(text);
        var field = column switch
        {
            "Наименование" => "name",
            "Ед." => "unit",
            "Кол-во" => "qty",
            "Цена клиенту" or "Наценка, %" => "price",
            "Закуп за ед." => "purchase_price",
            "Факт по счёту" => "cost_price",
            "Поставщик" => "supplier",
            "Пометки" => "cost_note",
            _ => throw new InvalidOperationException("Неизвестное поле материалов.")
        };
        var edits = column == "Наценка, %"
            ? MaterialsEditPolicy.MarkupEdits(ids, _materialsById, number!.Value)
            : ids.Select(id => (PositionId: id, Input: text)).ToList();
        if (edits.Count == 0)
        {
            SetStatus("Сначала впишите закупочную цену.", true);
            return Task.CompletedTask;
        }
        var values = edits.ToDictionary(edit => edit.PositionId, edit => edit.Input);
        return QueueMaterialsChange(ProjectMaterialsRows(values.Keys, p => field switch
        {
            "name" => p with { Name = text, Work = EstimateStatistics.IsWorkName(text) },
            "unit" => p with { Unit = text },
            "qty" => p with { Qty = number ?? 0m },
            "price" => p with { Price = NumberText.Parse(values[p.Id]) ?? 0m },
            "purchase_price" => p with { Plan = number },
            "cost_price" => p with { Fact = number },
            "supplier" => p with { Supplier = text },
            "cost_note" => p with { CostNote = text },
            _ => p
        }), (connection, contract, revision) => field switch
        {
            "supplier" => SqlServerCostOperations.SetSupplierBatch(connection, contract, ids, text, revision,
                includeComponents: true).Revision,
            "cost_note" => SqlServerCostOperations.SetCostFormatting(connection, contract, ids,
                field, text, revision).Revision,
            "cost_price" => RequireCostTabSaved(SqlServerProcurement.SetProc(connection, contract, ids,
                null, null, null, null, number, null, null, null, null, revision, clearCostPrice: number is null)),
            _ => RequireCostTabSaved(SqlServerCostSummary.SaveSummaryCells(connection, contract, edits, field, revision))
        }, _cellRecovery.Begin(ids, field, input, "Материалы"),
            (connection, contract, revision, baseline) => field switch
            {
                "supplier" => ScopedCostBatch(() => SqlServerCostOperations.SetSupplierBatch(
                    connection, contract, ids, text, revision, includeComponents: true, documentBaseline: baseline), revision),
                "cost_note" => ScopedCostBatch(() => SqlServerCostOperations.SetCostFormatting(
                    connection, contract, ids, field, text, revision, baseline), revision),
                "cost_price" => new CostTabScopedReceipt(SqlServerProcurement.SetProc(
                    connection, contract, ids, null, null, null, null, number, null, null, null, null,
                    revision, clearCostPrice: number is null, documentBaseline: baseline)),
                "purchase_price" => new CostTabScopedReceipt(SqlServerCostSummary.SaveSummaryCells(
                    connection, contract, edits, field, revision, purchaseBaseline: baseline,
                    currentDocument: _knownDocument, currentDocumentRevision: _knownDocumentRevision)),
                _ => new CostTabScopedReceipt(SqlServerCostSummary.SaveSummaryCells(
                    connection, contract, edits, field, revision, documentBaseline: baseline,
                    currentDocument: _knownDocument, currentDocumentRevision: _knownDocumentRevision))
            }, continueAfterConflict: field == "purchase_price"
                ? (connection, contract, revision, baseline) => new CostTabScopedReceipt(
                    SqlServerCostSummary.SaveSummaryCells(connection, contract, edits, field, revision,
                        purchaseBaseline: baseline, afterIsolatedConflict: true,
                        currentDocument: _knownDocument, currentDocumentRevision: _knownDocumentRevision))
                : null);
    }

    private static Func<CostMaterialsData, CostMaterialsData> ProjectMaterialsRows(IEnumerable<long> ids,
        Func<CostMaterialsPosition, CostMaterialsPosition> project)
    {
        var selected = ids.ToHashSet();
        return data => MaterialsProjection.PreviewRows(data, selected, project);
    }

    private Task QueueMaterialsChange(Func<CostMaterialsData, CostMaterialsData> preview,
        Func<string, int, string, string> write, CellEditRecoveryLedger.Attempt recovery,
        CostTabCompareAndSave? compareAndSave = null, CostTabCompareAndSave? continueAfterConflict = null)
    {
        return QueueCostTabEdit("materials", "Материалы", _materialEdits, _materialsData!,
            preview, write, recovery, PublishMaterialsCellProjection, revision => _materialsRevision = revision,
            (conn, contract) => SqlServerCostSummary.MaterialsData(conn, contract), compareAndSave, continueAfterConflict);
    }

    private Task QueueMaterialsChange(Func<CostMaterialsData, CostMaterialsData> preview,
        Func<string, int, string, CostTabReceipt> write, CellEditRecoveryLedger.Attempt recovery,
        CostTabCompareAndSave? compareAndSave = null)
    {
        return QueueCostTabEdit("materials", "Материалы", _materialEdits, _materialsData!,
            preview, write, recovery, PublishMaterialsCellProjection, revision => _materialsRevision = revision,
            (conn, contract) => SqlServerCostSummary.MaterialsData(conn, contract), compareAndSave);
    }

    private void PublishMaterialsCellProjection(CostMaterialsData data)
    {
        // A verified, value-identical readback can share the immutable
        // collections with the displayed preview. Keep the new authoritative
        // record, but avoid rebuilding an already current presentation.
        if (_materialsPreparedProjection is null && _materialsData == data)
        {
            _materialsData = data;
            // A search worker started before the SQL revision advanced may
            // reject its result. Restart only a still-dirty search; a queued
            // projection already takes care of it.
            if (_materialsSearchDirty && !_materialsProjectionScheduled)
            {
                CancelMaterialsSearchProjection();
                _materialsSearchDebounce?.Start();
            }
            return;
        }
        _materialsData = data;
        MaterialsPrepareCache();
        if (_materialsProjectionScheduled) return;
        _materialsProjectionScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            _materialsProjectionScheduled = false;
            if (!_detached && _materialsData is { } current)
                MaterialsRebuild(preserveRows: true);
        }));
    }

    private void FlushMaterialsCellFilter()
    {
        if (_materialsFilterDeferred && !HasGridEdit(MaterialsGrid))
        {
            _materialsFilterDeferred = false;
            MaterialsApplyViewFilter();
        }
    }

    private static List<MaterialsRow> ReuseMaterialRows(IReadOnlyList<MaterialsRow> current, List<MaterialsRow> next)
    {
        static (long Position, long System, string Group) Key(MaterialsRow row) =>
            (row.PositionId, row.PositionId > 0 ? 0 : row.SystemId,
                row.IsGroup ? string.Join(",", row.MemberIds.Order()) +
                    (row.IsSystemHeader ? ":supplier" : ":merged") : "");

        var rowsByKey = current.ToDictionary(Key);
        var replacedParents = new Dictionary<MaterialsRow, MaterialsRow>();
        for (var i = 0; i < next.Count; i++)
        {
            var candidate = next[i];
            if (candidate.Parent is { } parent && replacedParents.TryGetValue(parent, out var replacement))
                candidate.Parent = replacement;
            if (!rowsByKey.TryGetValue(Key(candidate), out var existing)) continue;
            existing.ApplyPresentation(candidate);
            replacedParents.Add(candidate, existing);
            next[i] = existing;
        }
        return next;
    }

    public sealed partial class MaterialsRow
    {
        internal CostMaterialsPosition? Source { get; set; }

        private static readonly PropertyInfo[] PresentationProperties = typeof(MaterialsRow).GetProperties()
            .Where(p => p.Name != nameof(IsExpanded) && p.Name != nameof(IsDisplayedExpanded)).ToArray();

        internal void ApplyPresentation(MaterialsRow next)
        {
            if (next.Source is not null && Equals(Source, next.Source) &&
                ReferenceEquals(Parent, next.Parent) && Num == next.Num && SystemLabel == next.SystemLabel)
                return;
            Source = next.Source;
            var before = PresentationProperties.Select(p => p.GetValue(this)).ToArray();
            Parent = next.Parent;
            for (var i = 0; i < PresentationProperties.Length; i++)
            {
                var property = PresentationProperties[i];
                if (property.SetMethod?.IsPublic != true) continue;
                var value = property.GetValue(next);
                if (value is long[] ids && before[i] is long[] oldIds && oldIds.SequenceEqual(ids)) continue;
                if (!Equals(before[i], value)) property.SetValue(this, value);
            }
            for (var i = 0; i < PresentationProperties.Length; i++)
                if (!Equals(before[i], PresentationProperties[i].GetValue(this)))
                    PropertyChanged?.Invoke(this, new(PresentationProperties[i].Name));
        }
    }
}
