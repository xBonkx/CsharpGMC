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
    private bool _materialsFilterDeferred;
    private readonly GridProjectionSlot _materialsProjection = new();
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
            if (_materialsSearchDirty && !_materialsProjection.IsPending)
            {
                CancelMaterialsSearchProjection();
                _materialsSearchDebounce?.Start();
            }
            return;
        }
        _materialsData = data;
        MaterialsPrepareCache();
        _materialsProjection.Schedule(Dispatcher, () =>
        {
            if (!_detached && _materialsData is not null)
                MaterialsRebuild(preserveRows: true);
        });
    }

    private SupplierMaterialDisplay? _withdrawSupplierRows;
    private void FlushMaterialsCellFilter()
    {
        if(!HasGridEdit(MaterialsGrid))_withdrawSupplierRows?.Withdraw();
        if (_materialsFilterDeferred && !HasGridEdit(MaterialsGrid))
        {
            _materialsFilterDeferred = false;
            MaterialsApplyViewFilter();
        }
    }

    // Only the confirmed, addressed supplier projection contains whole unchanged mounted
    // branches. The worker borrows their references, never reads or mutates a live row.
    private sealed class SupplierAckRows(Func<CostMaterialsPosition,OrdinarySaleEvidence?> sale) : List<MaterialsRow>
    {
        internal Func<CostMaterialsPosition,OrdinarySaleEvidence?>? Sale { get; set; }=sale;
    }

    internal static List<MaterialsRow> ReuseMaterialRows(IReadOnlyList<MaterialsRow> current, List<MaterialsRow> next)
    {
        static (long Position, long System, string Group) Key(MaterialsRow row) =>
            (row.PositionId, row.PositionId > 0 ? 0 : row.SystemId,
                row.IsGroup ? string.Join(",", row.MemberIds.Order()) +
                    (row.IsSystemHeader ? ":supplier" : ":merged") : "");

        static bool SameIdentityInputs(MaterialsRow a, MaterialsRow b) =>
            a.PositionId == b.PositionId && a.SystemId == b.SystemId && a.IsGroup == b.IsGroup &&
            (!a.IsGroup || a.IsSystemHeader == b.IsSystemHeader && b.MemberIds is not null &&
                a.MemberIds.AsSpan().SequenceEqual(b.MemberIds));
        // As in Summary, prove the complete stable order before touching rows.
        // Freeze the matched references because presentation callbacks can reenter.
        MaterialsRow?[] matches = GridRestoreIdentity.HasStableUniqueOrder(current, next, Key,
            sameIdentityInputs: SameIdentityInputs) ? current.ToArray() :
            GridRestoreIdentity.MatchUniqueRows(current, next, Key);
        var replacedParents = new Dictionary<MaterialsRow, MaterialsRow>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < next.Count; i++)
        {
            var candidate = next[i];
            if (candidate.Parent is { } parent && replacedParents.TryGetValue(parent, out var replacement))
                candidate.Parent = replacement;
            var existing = matches[i];
            if(next is SupplierAckRows confirmed && ReferenceEquals(existing,candidate))
            {
                if(existing.Source is {} source)existing.RebindOrdinarySaleDisplay(confirmed.Sale?.Invoke(source));
                continue;
            }
            if (candidate.RegroupMember)
            {
                // A placement request is private to the detached regroup. It is never mounted.
                // All source-derived values are unchanged; only the hierarchy and number move.
                if (existing is not null && existing.ReuseMemberPlacement(candidate))
                {
                    next[i] = existing;
                    continue; // a merged member is a leaf, never a parent
                }
                candidate = next[i] = MaterialsPositionRow(candidate.Source!, candidate.Num, candidate.SystemLabel, candidate.Parent);
            }
            if (existing is null) continue;
            existing.ApplyPresentation(candidate);
            replacedParents.Add(candidate, existing);
            next[i] = existing;
        }
        if(next is SupplierAckRows ack)ack.Sale=null;
        return next;
    }

    public sealed partial class MaterialsRow
    {
        internal CostMaterialsPosition? Source { get; set; }
        internal bool RegroupMember { get; init; }

        internal bool ReuseMemberPlacement(MaterialsRow placement)
        {
            if (RegroupMember || IsGroup || IsSystemHeader || Source is null ||
                !ReferenceEquals(Source, placement.Source) || PositionId != Source.Id ||
                SystemId != Source.SystemId || SystemLabel != placement.SystemLabel) return false;
            var moved = !ReferenceEquals(Parent, placement.Parent);
            var renumbered = Num != placement.Num;
            Parent = placement.Parent;
            Num = placement.Num;
            RebindOrdinarySaleDisplay(placement.OrdinarySaleDisplay);
            if (moved) PropertyChanged?.Invoke(this, new(nameof(NameIndent)));
            if (renumbered) NotifyOrderNumber();
            return true;
        }

        internal void RebindOrdinarySaleDisplay(OrdinarySaleEvidence? evidence)
        {
            var previous=OrdinarySaleDisplay;
            var wasLoan=OrdinarySaleForecast is not null;
            OrdinarySaleForecast=null;
            OrdinarySaleDisplay=evidence;
            // The exact proof can change even when every public decimal and string is equal.
            if(wasLoan || !ReferenceEquals(previous,evidence)) PropertyChanged?.Invoke(this,new(nameof(PendingAmountText)));
        }

        private static readonly PropertyInfo[] PresentationProperties = typeof(MaterialsRow).GetProperties()
            .Where(p => p.Name != nameof(IsExpanded) && p.Name != nameof(IsDisplayedExpanded)).ToArray();
        private static readonly PropertyInfo CanonicalRowBackgroundProperty =
            PresentationProperties.Single(p => p.Name == nameof(RowBackground));

        internal void ApplyPresentation(MaterialsRow next)
        {
            if (next.Source is not null && Equals(Source, next.Source) &&
                ReferenceEquals(Parent, next.Parent) && Num == next.Num && SystemLabel == next.SystemLabel)
            {
                // Equal values can come from a new authoritative Snapshot.
                // Keep its exact source instance for the inline editor's owner proof.
                Source = next.Source;
                RebindOrdinarySaleDisplay(next.OrdinarySaleDisplay);
                return;
            }
            Source = next.Source;
            RebindOrdinarySaleDisplay(next.OrdinarySaleDisplay);
            // The Color getter can currently return exactly the confirmed
            // swatch from the provisional overlay. The detached presentation
            // owns the canonical color, which must survive overlay retirement.
            var canonicalColorChange = _rowBackground != next._rowBackground && next.RowBackground == next._rowBackground
                ? CanonicalRowBackgroundProperty : null;
            GridPresentationPatch.Apply(this, next, PresentationProperties,
                property => PropertyChanged?.Invoke(this, new(property)),
                beforeSet: () => Parent = next.Parent, changedCanonicalProperty: canonicalColorChange);
        }
    }
}
