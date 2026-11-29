using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Null on all normal application paths. Only the friend App.Checks
    // assembly installs it, on the dispatcher, with explicit Pilot opt-in.
    private static Func<EstimateView, Task>? DelayedReadCheck;

    internal static IDisposable InstallDelayedReadCheck(string connectionString,
        Func<EstimateView, Task> pause)
    {
        Application.Current.Dispatcher.VerifyAccess();
        if (Environment.GetEnvironmentVariable("GMC_SMETA_RETENTION_ISOLATED_ACCOUNT") != "1")
            throw new InvalidOperationException("Dedicated Pilot test account required.");
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (DelayedReadCheck is not null)
            throw new InvalidOperationException("A delayed read check is already installed.");
        var expected = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
        Func<EstimateView, Task> guarded = view =>
        {
            SqlServerWorkspace.RequirePilotDatabase(view._sqlConnectionString);
            var actual = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(view._sqlConnectionString);
            if (!string.Equals(actual.InitialCatalog, expected.InitialCatalog, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(actual.DataSource, expected.DataSource, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected delayed read fixture.");
            return pause(view);
        };
        DelayedReadCheck = guarded;
        return new DelayedReadCheckScope(guarded);
    }

    private sealed class DelayedReadCheckScope(Func<EstimateView, Task> callback) : IDisposable
    {
        public void Dispose()
        {
            Application.Current.Dispatcher.VerifyAccess();
            if (ReferenceEquals(DelayedReadCheck, callback))
                DelayedReadCheck = null;
        }
    }
}
