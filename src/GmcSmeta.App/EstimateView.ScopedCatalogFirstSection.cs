using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private SqlRootPositionInsertCommand.Original? _scopedFirstSectionOriginal;

    private static bool IsEmptyScopedDocument(EstimateDocument estimate,
        SqlRootPositionInsertCommand.Original original) =>
        !estimate.Locked && estimate.Systems == 0 && estimate.Positions == 0 && estimate.Rows.Count == 0 &&
        estimate.ContractId == original.Identity.ContractId && estimate.NativePositionOrders is { Count: 0 } &&
        original.SystemId == 0 && original.RequiresProtectedIdentity;

    private async Task OpenScopedCatalogFirstSectionAsync(MainWindow shell, string connection, string nonce,
        long objectId, DocRow document, EstimateDocument estimate, SqlWriteFeedCursor displayed,
        SqlRootPositionInsertCommand.Original firstSection, Func<bool> current)
    {
        var session = _scopedSession;
        bool SameOwner() => current() && ReferenceEquals(estimate, _estimate) &&
            ReferenceEquals(document, _doc) && _objectId == objectId &&
            ReferenceEquals(firstSection, _scopedFirstSectionOriginal) &&
            _scopedSession == session && _scopedStructureIdentity == firstSection.Identity &&
            firstSection.Identity.ObjectId == objectId &&
            IsEmptyScopedDocument(estimate, firstSection);
        bool BeforeAdmission() => SameOwner() && IsEnabled && IsVisible &&
            !_serverConflict && _publishedEstimateRevision == _serverRevision &&
            !_inlineStagesOn && EstimateWriteStateCurrent() && ScopedOrderViewReady &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) == true &&
            EstimateGrid.SelectedItems.Count == 0;
        if (!SameOwner()) return;

        try
        {
            var catalog = new CatalogWindow(connection, nonce, SameOwner, displayed,
                () => SameOwner() ? _scopedCursor : null,
                readOnlyHint: "Отметьте позиции и укажите количество. Цены будут проверены перед вставкой.",
                allowMultipleForEstimate: true)
            {
                Owner = shell,
                Title = "Добавить из справочника"
            };
            if (catalog.ShowDialog() != true || catalog.EstimatePicks is not { Count: > 0 } choices || !SameOwner())
                return;

            var catalogCursor = choices[0].Cursor;
            if (choices.Any(choice => !ReferenceEquals(choice.Cursor, catalogCursor)))
                throw new SqlWriteDependencyException("Справочник изменился. Откройте его снова.");
            var ids = choices.Select(choice => choice.Item.Id).ToArray();
            if (ids.Distinct().Count() != ids.Length)
                throw new SqlWriteDependencyException("Позиции справочника не должны повторяться.");
            var picks = await SqlRootPositionInsertCommand.CaptureCatalogFirstSectionPicksAsync(
                connection, nonce, firstSection, ids, catalogCursor);
            if (!SameOwner()) return;
            if (picks.Count != choices.Count)
                throw new SqlWriteDependencyException("Позиция или цены изменились. Откройте справочник снова.");
            for (var i = 0; i < choices.Count; i++)
                if (!choices[i].Item.MatchesEstimateOffer(picks[i]))
                    throw new SqlWriteDependencyException("Позиция или цены изменились. Откройте справочник снова.");

            var display = ScopedPasteDisplay(BeforeAdmission, systemId: null, projectBatchMoney: true);
            var quantities = choices.Select(choice => choice.Quantity).ToArray();
            var (prepared,message) = await Task.Run(() =>
            {
                var data = picks.Select((pick, i) => (Pick: pick, Quantity: quantities[i])).ToArray();
                var command = SqlRootPositionInsertCommand.CreateOwnedCatalogFirstSection(
                    nonce, firstSection, data, Guid.NewGuid(), session);
                display.Prepare(CatalogDisplayRows(data), null);
                var preview = new List<string>();
                decimal total = 0m;
                for (var i = 0; i < picks.Count; i++)
                {
                    var pick = picks[i];
                    var quantity = quantities[i];
                    var price = Convert.ToDecimal(pick.Price.Value);
                    total += price * quantity;
                    if (i < 5)
                        preview.Add($"• {pick.Name}, {quantity:G} {pick.Unit} — {Money.Format(price)}");
                }
                if (picks.Count > 5) preview.Add($"… и ещё {picks.Count - 5} поз.");
                var confirmation = $"Создать первый раздел «{SqlServerDatabase.FirstSectionName}» и добавить {picks.Count} поз. из справочника?\n" +
                    string.Join("\n", preview) + $"\nСумма: {Money.Format(total)}. Операцию можно отменить.";
                return (SqlWriteExecutor.Prepare(command.Intent, command),confirmation);
            });
            if (!SameOwner()) return;
            if (MessageBox.Show(shell, message, "Из справочника", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (!SameOwner()) return;
            await SubmitScopedEstimateAsync(prepared, "Добавление из справочника", "root_position_creation",
                $"{picks.Count} поз. из справочника", ownerBeforeAdmission: BeforeAdmission,
                displayAccepted: display.Begin, cellOutcome: display.Settle);
        }
        catch (Exception ex) { if (current()) SetStatus(ex.Message, true); }
    }
}
