using System.Data;
using System.Globalization;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

// Read-only independent correlated reference on the runner-owned fixture.
// The large sheet and procurement fixture exercise untracked and tracked rows.
internal static class PilotActSheetMovementCases
{
    internal static void Run(PilotRunner p)
    {
        using var conn = p.Conn();
        p.RequireOwned(conn);
        var revision = SqlServerDatabase.Revision(conn);
        var act = PilotRunner.Long(conn,
            "SELECT MIN(id) FROM dbo.acts WHERE contract_id=@id", ("@id", p.SmallContract));
        var issueContract = PilotRunner.Long(conn,
            "SELECT id FROM dbo.contracts WHERE object_id=@obj AND number=N'QA-ISSUE'",
            ("@obj", p.ObjectId));
        PilotRunner.Check(act > 0 && issueContract > 0 && issueContract != p.SmallContract,
            "Required act and independent issue fixture missing");
        var small = CheckSheet(conn, p.SmallContract, act);
        PilotRunner.Check(small.Count >= 2500 && small.Any(r => r.LineId is not null),
            "Expected populated sheet with actual act lines");
        // An act ID of 0 intentionally has no matching act lines: ActSheet's
        // read-only row projection must still preserve the contract's ledger.
        var issue = CheckSheet(conn, issueContract, 0);
        PilotRunner.Check(issue.Count >= 2 && issue.All(r => r.LineId is null) &&
            issue.Any(r => r.TrackIssues && r.Issued > 0),
            "Expected non-vacuous issued and tracked rows in procurement fixture");
        var large = CheckSheet(conn, p.LargeContract, 0);
        PilotRunner.Check(large.Count >= 10000 && large.Any(r => !r.TrackIssues && r.Issued == 0),
            "Expected non-vacuous untracked rows in large fixture");
        PilotRunner.Check(SqlServerDatabase.Revision(conn) == revision,
            "Read-only parity test changed the revision");
    }

    private static IReadOnlyList<SqlServerActs.ActSheetRow> CheckSheet(
        SqlConnection conn, long contract, long act)
    {
        var actual = SqlServerActs.ActSheet(conn, act, contract).Positions;
        var expected = new List<(long Id, long System, decimal Issued, bool Tracked)>();
        // Keep separate correlated scalar reads rather than reuse the production
        // aggregate CTE. This preserves historical receipts at zero issued.
        using (var cmd = new SqlCommand(
            "SELECT p.id,p.system_id," +
            "ISNULL((SELECT SUM(CASE WHEN m.kind=N'out' THEN m.qty WHEN m.kind=N'back' THEN -m.qty ELSE 0 END) " +
            "FROM dbo.movements m WHERE m.position_id=p.id),0)," +
            "CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id) " +
            "OR EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id AND ISNULL(pr.stage,N'')<>N'') " +
            "THEN 1 ELSE 0 END AS bit) " +
            "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@id AND p.parent_id IS NULL ORDER BY sy.[order],sy.id,p.[order],p.id", conn))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                expected.Add((SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1),
                    Money.FromDouble(Convert.ToDouble(reader.GetValue(2), CultureInfo.InvariantCulture)),
                    reader.GetBoolean(3)));
        }
        PilotRunner.Check(actual.Count == expected.Count &&
            actual.Select(r => (r.PositionId, r.SystemId, r.Issued, r.TrackIssues)).SequenceEqual(expected),
            "KS sheet row order, identity, issued quantity or tracking differs from correlated reference");
        return actual;
    }
}
