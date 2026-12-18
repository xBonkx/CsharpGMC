using GmcSmeta.Core.Db;
using GmcSmeta.Core.Demo;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

/// <summary>Process-level admission contract only. Never opens SQL or creates WPF.</summary>
internal static class S01RuntimeAdmissionChecks
{
    internal static int Run()
    {
        var count = 0;
        void Check(bool value) { if (!value) throw new InvalidOperationException("Runtime contract mismatch."); count++; }
        void Reject(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { count++; return; }
            throw new InvalidOperationException("Runtime rejection missing.");
        }
        try
        {
            const string target = "Server=tcp:s01-admission.invalid,1433;Database=GmcSmetaPilot_Cutover_Contract;Integrated Security=true;Encrypt=true;TrustServerCertificate=false";
            const string deployment = "abcdef1234567890abcdef1234567890";
            var epoch = Guid.ParseExact("1234567890abcdef1234567890abcdef", "N");
            Check(!SqlRuntimeAdmission.Active && !DemoMode.OwnedShellActive);
            SqlRuntimeAdmission.BeginLaunch(target, deployment, epoch);
            Check(SqlRuntimeAdmission.Active && DemoMode.OwnedShellActive && !DemoMode.Active);
            Check(DemoMode.OwnedLaunchCursor is null);
            DemoMode.RequireOwnedProcessTarget(new(target)); count++;
            DemoMode.RequireOwnedProcessNonce(deployment); count++;
            DemoMode.RequireOwnedProcessEpoch(epoch); count++;
            SqlWriteClientAdmission.RequireScopedPilot(target); count++;
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(target, deployment); count++;
            SqlServerWorkspace.RequirePilotDatabase(target); count++;
            Reject(() => SqlRuntimeAdmission.BeginLaunch(target, deployment, epoch));
            Reject(SqlWriteClientAdmission.RequireLegacyProcess);
            Reject(() => { using var unused = SqlServerDatabase.Open(target); });
            Reject(() => DemoMode.RequireOwnedProcessEpoch(Guid.NewGuid()));
            Reject(() => DemoMode.RequireOwnedProcessNonce(deployment.ToUpperInvariant()));
            var other = new SqlConnectionStringBuilder(target) { InitialCatalog = "AnotherCatalog" };
            Reject(() => SqlWriteClientAdmission.RequireScopedPilot(other.ConnectionString));
            Reject(() => SqlWriteClientAdmission.RequireOwnedFixtureTarget(other.ConnectionString, deployment));
            Reject(() => SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32Fixture(target, deployment));
            Reject(() => SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(target, deployment, epoch));
            var cursor = new SqlWriteFeedCursor(epoch, 100, 10, 500);
            SqlRuntimeAdmission.RetainCursor(cursor);
            Check(ReferenceEquals(cursor, DemoMode.OwnedLaunchCursor));
            Check(DemoMode.OwnedProcessCursorAllowed(new(epoch, 101, 10, 500)));
            Check(!DemoMode.OwnedProcessCursorAllowed(new(Guid.NewGuid(), 101, 10, 500)));
            Reject(() => SqlRuntimeAdmission.RetainCursor(cursor));
            using var command = new SqlCommand();
            SqlRuntimeAdmission.AppendWriteAdmission(command);
            Check(Equals(command.Parameters["@runtimeDeployment"].Value, deployment));
            Check(command.CommandText.Contains("Runtime principal contract changed", StringComparison.Ordinal));
            Check(SqlWriteClientAdmission.ScopedIdentityPredicate == SqlRuntimeAdmission.IdentityPredicate);
            Console.WriteLine($"S01 runtime process admission: {count}/{count} PASS; no SQL, no WPF.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"S01 runtime process admission: FAIL after {count} checks ({ex.GetType().Name}).");
            return 1;
        }
    }
}
