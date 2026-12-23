using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // S-01 order issue route. Uses the clamped shell cursor and the object
    // selected in the current contract tree; it never opens the legacy writer.
    private void OpenScopedOrders(ObjectRow obj, Func<bool> sourceCurrent)
    {
        if (_sqlConnectionString is not { } connection || ScopedShellNonce is not { } nonce ||
            ScopedShellCursor is not { IsPartial: false } displayed || obj.Archived ||
            CurrentMode != NavigationMode.Contracts) return;
        bool Current() => !_startupClosed && !_objectCardTransitionPending && sourceCurrent() &&
            _objects.Contains(obj) && CurrentMode == NavigationMode.Contracts &&
            _sqlConnectionString == connection && nonce == ScopedShellNonce &&
            ScopedShellCursor is { IsPartial: false };
        if (!Current()) return;
        var window = new OrdersWindow(connection, obj.Id, null, nonce, displayed,
            () => !_startupClosed && connection == _sqlConnectionString && nonce == ScopedShellNonce &&
                _objects.Contains(obj) && CurrentMode == NavigationMode.Contracts ? ScopedShellCursor : null,
            () => !_startupClosed && connection == _sqlConnectionString && nonce == ScopedShellNonce &&
                _objects.Contains(obj) && CurrentMode == NavigationMode.Contracts &&
                ScopedShellCursor is { IsPartial: false })
        { Owner = this };
        window.ShowDialog();
    }
}
