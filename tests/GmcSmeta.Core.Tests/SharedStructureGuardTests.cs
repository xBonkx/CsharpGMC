using GmcSmeta.Core.Db;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

public sealed class SharedStructureGuardTests
{
    // Execute the actual shared relational predicate, not a C# model of the policy.
    // Header/schema admission and transaction locks are tested separately on SQL Server.
    [Theory]
    [InlineData("", true, true)]
    [InlineData("UPDATE systems SET parent_id=100 WHERE id=200", false, false)]
    [InlineData("UPDATE systems SET stage_sys_src=100 WHERE id=200", false, false)]
    [InlineData("UPDATE systems SET stage_sys_src=100 WHERE id=300", true, true)]
    [InlineData("UPDATE positions SET stage_src=1000 WHERE id=2000", false, false)]
    [InlineData("UPDATE positions SET stage_src=2000 WHERE id=1000", false, false)]
    [InlineData("UPDATE positions SET stage_src=1000 WHERE id=3000", false, false)]
    [InlineData("UPDATE systems SET stage_sys_src=100 WHERE id=300; UPDATE positions SET stage_src=1000 WHERE id=3000", true, true)]
    [InlineData("INSERT INTO act_lines VALUES (1,1000,11)", true, false)] // local signed act
    [InlineData("INSERT INTO act_lines VALUES (1,1000,12)", false, false)] // unrelated owner
    [InlineData("INSERT INTO act_lines VALUES (1,1000,13)", true, false)] // exact parent/stage pair
    [InlineData("DELETE FROM contracts WHERE id=30; INSERT INTO act_lines VALUES (1,1000,13)", false, false)] // missing act owner
    [InlineData("UPDATE contracts SET stage_of=NULL WHERE id=30; INSERT INTO act_lines VALUES (1,1000,13)", false, false)]
    [InlineData("UPDATE contracts SET stage_of=20 WHERE id=30; INSERT INTO act_lines VALUES (1,1000,13)", false, false)]
    [InlineData("INSERT INTO act_lines VALUES (1,3000,11)", true, false)] // exact pair in the opposite direction
    [InlineData("UPDATE positions SET parent_id=3001 WHERE id=3000; INSERT INTO act_lines VALUES (1,3000,11)", false, false)]
    [InlineData("UPDATE positions SET parent_id=1001 WHERE id=1000; INSERT INTO act_lines VALUES (1,1000,13)", false, false)]
    public void ActualSharedPredicateRetainsForeignLinkAndActBoundaries(string mutation, bool estimate, bool structural)
    {
        using var cn = new SqliteConnection("Data Source=:memory:");
        cn.Open();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE contracts(id INTEGER PRIMARY KEY, stage_of INTEGER);
            CREATE TABLE systems(id INTEGER PRIMARY KEY, contract_id INTEGER, parent_id INTEGER, stage_sys_src INTEGER);
            CREATE TABLE positions(id INTEGER PRIMARY KEY, system_id INTEGER, parent_id INTEGER, stage_src INTEGER);
            CREATE TABLE acts(id INTEGER PRIMARY KEY, contract_id INTEGER, signed INTEGER);
            CREATE TABLE act_lines(id INTEGER PRIMARY KEY, position_id INTEGER, act_id INTEGER);
            INSERT INTO contracts VALUES(10,NULL),(20,NULL),(30,10);
            INSERT INTO systems VALUES(100,10,NULL,NULL),(200,20,NULL,NULL),(300,30,NULL,NULL);
            INSERT INTO positions VALUES(1000,100,NULL,NULL),(1001,100,NULL,NULL),(2000,200,NULL,NULL),(3000,300,NULL,NULL);
            INSERT INTO acts VALUES(11,10,1),(12,20,0),(13,30,0);
            """ + mutation;
        cmd.ExecuteNonQuery();
        Assert.Equal(estimate, Allowed(SqlSectionOrderOriginal.EstimateCellIdentitySql));
        Assert.Equal(structural, Allowed(SqlSectionOrderOriginal.OwnedIdentitySql));

        bool Allowed(string identity)
        {
            const string first = "AND NOT EXISTS(SELECT 1 FROM dbo.systems sy";
            var start = identity.IndexOf(first, StringComparison.Ordinal);
            var end = identity.IndexOf(SqlWriteProtocolAdmission.Fixture32SchemaPredicate, start, StringComparison.Ordinal);
            cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM contracts c JOIN contracts r ON r.id=COALESCE(c.stage_of,c.id) " +
                "WHERE c.id=10 " + identity[start..end].Replace("dbo.", "", StringComparison.Ordinal) + "1=1));";
            return Convert.ToInt64(cmd.ExecuteScalar()) == 1;
        }
    }
}
