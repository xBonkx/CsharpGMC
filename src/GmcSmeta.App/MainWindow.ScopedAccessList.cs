using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private bool _scopedAccessOpening;

    // The old object «Допуск» action. Only a proven installed typed writer
    // opens the existing composer; absent capability retains the bounded
    // history viewer, never the legacy meta.rev export.
    private async Task OpenScopedAccessListAsync(ObjectRow obj, Func<bool> sourceCurrent)
    {
        if (_scopedAccessOpening || _sqlConnectionString is not { } connection || ScopedShellNonce is not { } nonce ||
            ScopedShellCursor is not { IsPartial: false } shown || obj.Archived || CurrentMode != NavigationMode.Contracts) return;
        var generation = _navigationDataGeneration;
        bool OwnerCurrent() => !_startupClosed && !_objectCardTransitionPending &&
            _sqlConnectionString == connection && nonce == ScopedShellNonce && CurrentMode == NavigationMode.Contracts &&
            _objects.Contains(obj) && ScopedShellCursor is { IsPartial: false };
        bool OpeningCurrent() => OwnerCurrent() && sourceCurrent() && generation == _navigationDataGeneration;
        if (!OpeningCurrent()) return;
        if (!SqlWriteProtocolAdmission.IsFixture32Kind(SqlAccessListIssueCommand.FixtureKind) ||
            !SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(SqlAccessListIssueCommand.FixtureKind))
        {
            OpenAccessListHistory(obj, sourceCurrent);
            return;
        }
        _scopedAccessOpening = true;
        try
        {
            var basis = await SqlAccessListIssueCommand.CaptureOwnedSchema32Async(connection, nonce, obj.Id, false, shown);
            if (!OpeningCurrent() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            if (!basis.ListIssueReady)
            {
                OpenAccessListHistory(obj, sourceCurrent);
                return;
            }
            // Loan the exact first selection snapshot; the host need not repeat
            // directory SQL while opening. Subsequent reads use its own floor.
            var window = new PeopleWindow(connection, obj.Id, nonce, basis,
                () => OwnerCurrent() ? ScopedShellCursor : null, OwnerCurrent) { Owner = this };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            if (OpeningCurrent()) MessageBox.Show(this, ex.Message, "Списки допуска", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _scopedAccessOpening = false; }
    }
}
