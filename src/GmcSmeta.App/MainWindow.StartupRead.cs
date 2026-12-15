using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private sealed record StartupData(SqlConnection Connection, List<ObjectRow> Objects, List<DocRow> Documents);
    private SqlWorkspaceStartupAdmission.OwnedStartupLease? _ownedStartupLease;
    private StartupReadLease<StartupData>? _earlyStartupRead;
    private CancellationTokenSource? _earlyStartupCancellation;
    private Task? _startupReadRetirement;

    private void BeginEarlyStartupRead()
    {
        var cancellation = new CancellationTokenSource();
        try
        {
            _earlyStartupCancellation = cancellation;
            _earlyStartupRead = new StartupReadLease<StartupData>(
                Task.Run(() => ReadStartupData(cancellation.Token), cancellation.Token));
        }
        catch
        {
            _earlyStartupCancellation = null;
            cancellation.Dispose();
            throw;
        }
    }

    private async Task<StartupData> ReadInitialWorkspaceAsync(CancellationToken token)
    {
        // Only the UI thread transfers the lease. Subsequent retries use the original reader.
        Dispatcher.VerifyAccess();
        if (_ownedShellNonce is not null)
        {
            token.ThrowIfCancellationRequested();
            if (_startupClosed) throw new OperationCanceledException(token);
            var lease = _ownedStartupLease
                ?? throw new InvalidOperationException("Owned startup lease already consumed.");
            var objects = lease.Objects.ToList();
            var documents = lease.Documents.ToList();
            var connection = lease.TakeConnection();
            _ownedStartupLease = null;
            return new StartupData(connection, objects, documents);
        }
        if (_earlyStartupRead is not null)
        {
            // A completed early read would otherwise glue navigation publication onto the
            // synchronous shell constructor. Let input/rendering run before taking ownership.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if (_startupClosed || token.IsCancellationRequested)
            {
                RetireEarlyStartupRead();
                throw new OperationCanceledException(token);
            }
        }
        if (_earlyStartupRead is not { } early || _earlyStartupCancellation is not { } cancellation)
            return await Task.Run(() => ReadStartupData(token), token);
        _earlyStartupRead = null;
        _earlyStartupCancellation = null;
        using (cancellation)
        using (token.Register(() => cancellation.Cancel()))
            return await early.Claim();
    }

    private void RetireEarlyStartupRead()
    {
        _ownedStartupLease?.Dispose();
        _ownedStartupLease = null;
        var early = _earlyStartupRead;
        var cancellation = _earlyStartupCancellation;
        _earlyStartupRead = null;
        _earlyStartupCancellation = null;
        if (early is null) { cancellation?.Dispose(); return; }
        _startupReadRetirement = Task.Run(() => RetireStartupReadAsync(early, cancellation));
    }

    private static async Task RetireStartupReadAsync(StartupReadLease<StartupData> early,
        CancellationTokenSource? cancellation)
    {
        try
        {
            try { cancellation?.Cancel(); }
            finally { await early.AbandonAsync(data => data.Connection.Dispose()).ConfigureAwait(false); }
        }
        catch (Exception)
        {
            // Closed/failed shell has no publication target; observe cleanup failure without a dialog.
            StartupTrace.Mark("main_unclaimed_startup_cleanup_failed");
        }
        finally { cancellation?.Dispose(); }
    }
}
