using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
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
            Check(!SqlRuntimeAdmission.Active && !IsolatedProfile.OwnedShellActive);
            SqlRuntimeAdmission.BeginLaunch(target, deployment, epoch);
            Check(SqlRuntimeAdmission.Active && IsolatedProfile.OwnedShellActive && !IsolatedProfile.Active);
            Check(IsolatedProfile.OwnedLaunchCursor is null);
            IsolatedProfile.RequireOwnedProcessTarget(new(target)); count++;
            IsolatedProfile.RequireOwnedProcessNonce(deployment); count++;
            IsolatedProfile.RequireOwnedProcessEpoch(epoch); count++;
            SqlWriteClientAdmission.RequireScopedPilot(target); count++;
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(target, deployment); count++;
            SqlServerWorkspace.RequirePilotDatabase(target); count++;
            Reject(() => SqlRuntimeAdmission.BeginLaunch(target, deployment, epoch));
            Reject(SqlWriteClientAdmission.RequireLegacyProcess);
            Reject(() => { using var unused = SqlServerDatabase.Open(target); });
            Reject(() => IsolatedProfile.RequireOwnedProcessEpoch(Guid.NewGuid()));
            Reject(() => IsolatedProfile.RequireOwnedProcessNonce(deployment.ToUpperInvariant()));
            var other = new SqlConnectionStringBuilder(target) { InitialCatalog = "AnotherCatalog" };
            Reject(() => SqlWriteClientAdmission.RequireScopedPilot(other.ConnectionString));
            Reject(() => SqlWriteClientAdmission.RequireOwnedFixtureTarget(other.ConnectionString, deployment));
            Reject(() => SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32Fixture(target, deployment));
            Reject(() => SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(target, deployment, epoch));
            var cursor = new SqlWriteFeedCursor(epoch, 100, 10, 500);
            SqlRuntimeAdmission.RetainCursor(cursor);
            Check(ReferenceEquals(cursor, IsolatedProfile.OwnedLaunchCursor));
            Check(IsolatedProfile.OwnedProcessCursorAllowed(new(epoch, 101, 10, 500)));
            Check(!IsolatedProfile.OwnedProcessCursorAllowed(new(Guid.NewGuid(), 101, 10, 500)));
            Reject(() => SqlRuntimeAdmission.RetainCursor(cursor));
            using var command = new SqlCommand();
            SqlRuntimeAdmission.AppendWriteAdmission(command);
            Check(Equals(command.Parameters["@runtimeDeployment"].Value, deployment));
            Check(command.CommandText.Contains("Runtime deployment changed", StringComparison.Ordinal));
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
