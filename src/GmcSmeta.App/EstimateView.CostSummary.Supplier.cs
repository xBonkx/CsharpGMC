using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness>? _scopedSummarySuppliers;
    private bool _summarySupplierReadPending;

    private SqlServerCostSummary.SummarySupplierWitness? ScopedSummarySupplierOriginal(SummaryRow row)
    {
        if (_summaryMode != "kp" || row.Kind != "pos" || row.IsWork || row.HasKids ||
            row.SupplierMixed || row.PositionId <= 0 || row.MemberIds.Length != 1 || row.MemberIds[0] != row.PositionId ||
            _estimate is not { Locked: false } estimate || !ScopedSummaryInputReady(estimate) ||
            _summaryFeedKinds?.Contains(SqlProcurementFieldCommand.FixtureKind) != true ||
            _scopedSummarySuppliers is not { } originals || !originals.TryGetValue(row.PositionId, out var witness) ||
            witness.SystemId != row.SystemId || (witness.PositionName ?? "") != row.Name ||
            (witness.Unit ?? "") != row.Unit || (witness.SupplierName ?? "") != row.SupplierRaw)
            return null;
        return witness;
    }

    private async Task SubmitScopedSummarySupplierAsync(ScopedSummaryInlineEdit edit, string input)
    {
        if (_summarySupplierReadPending || edit.SupplierOriginal is not { } frozen) return;
        var row = edit.Row;
        var position = row.PositionId;
        var session = _scopedSession;
        var window = Window.GetWindow(this);
        bool Current() => session == _scopedSession && window is { IsLoaded: true, IsActive: true } &&
            ReferenceEquals(window, Window.GetWindow(this)) && SummaryPanel.IsVisible &&
            ScopedSummaryInlineCurrent(edit, row, edit.Column) &&
            SummaryGrid.ItemsSource is IEnumerable<SummaryRow> visible && visible.Any(r => ReferenceEquals(r, row));
        if (!Current()) return;

        var proposedName = input.Trim();
        var creationAdmitted = _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) == true;
        _summarySupplierReadPending = true;
        try
        {
            // Only a deliberate commit incurs a bounded directory read. Reuse
            // the authoritative exact read to prove eligibility, never as a
            // replacement for the user's published supplier/source original.
            var result = await SqlFeedSnapshot.RunOwnedSchema32Async(edit.Connection, edit.Nonce, (conn, tx, token) =>
            {
                if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Supplier, token))
                    throw new SqlWriteDependencyException("Изменился допуск поставщика S-01.");
                var original = SqlProcurementFieldOriginal.ReadCurrent(conn, tx, [(edit.Contract, position)],
                    SqlProcurementField.Supplier, schema32Fixture: true, materialSupplier: true).Single();
                if (!frozen.Matches(original, edit.Cursor.ProtocolEpoch, edit.Contract, position))
                    throw new SqlWriteDependencyException("Исходный поставщик или строка закупки изменились. Обновите сводную.");
                var directory = proposedName.Length == 0 ? null :
                    SqlSupplierChoice.ReadDirectory(conn, tx, edit.Cursor.ProtocolEpoch, token);
                var createByName = !SqlSupplierChoice.TryResolveDirectoryName(directory, proposedName, out var choice);
                if (createByName && (!creationAdmitted || directory is null ||
                    directory.Any(s => string.Equals(s.Name.Trim(), proposedName, StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidOperationException("Поставщик отсутствует или имя неоднозначно. Проверьте справочник.");
                return (Original: original, Choice: choice, CreateByName: createByName);
            }, CancellationToken.None);

            if (!Current()) return;
            if (!result.CreateByName && Equals(result.Original.Value.Value, result.Choice?.Id)) return;
            var operation = Guid.NewGuid();
            var prepared = result.CreateByName
                ? PrepareNewSupplier()
                : PrepareKnownSupplier();
            await SubmitScopedCellAsync(prepared, [position], row.Name, "supplier", input,
                ownerBeforeAdmission: () => session == _scopedSession && window is { IsLoaded: true, IsActive: true } &&
                    ReferenceEquals(window, Window.GetWindow(this)) && ScopedSummaryInlineAdmissionCurrent(edit) &&
                    ReferenceEquals(_scopedSummarySuppliers?.GetValueOrDefault(position), frozen) &&
                    (!result.CreateByName || _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) == true));

            SqlWritePreparedCommand PrepareNewSupplier()
            {
                var command = SqlMaterialSupplierCreateCommand.ReassignSummaryByName(edit.Nonce, result.Original,
                    proposedName, operation, session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }

            SqlWritePreparedCommand PrepareKnownSupplier()
            {
                var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(edit.Nonce, [result.Original],
                    operation, session, result.Choice, Guid.NewGuid(), groups: [], summarySingleton: true);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }
        }
        catch (Exception ex)
        {
            if (Current()) SetStatus("Поставщик не сохранён: " + ex.Message, true);
        }
        finally { _summarySupplierReadPending = false; }
    }
}
