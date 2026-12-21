using GmcSmeta.Core.Db;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedSystemCopyTests
{
    [Fact]
    public void UndoProvesIncomingLinksWithNativeLeadingIndexesWithoutChangingDatabasePermissions()
    {
        var sql = string.Join(' ', SqlKpCopyUndoSql.SchemaSql(systemOnly: true)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("OR fk.delete_referential_action NOT IN (0,1) OR", sql);
        Assert.Contains("OBJECT_ID(N'dbo.systems'),OBJECT_ID(N'dbo.positions')", sql);
        Assert.DoesNotContain("OBJECT_ID(N'dbo.contracts'),OBJECT_ID(N'dbo.systems')", sql);
        foreach (var column in new[] { "parent_id", "stage_sys_src", "contract_id" })
            Assert.Contains($"(N'systems',N'{column}')", sql);
        foreach (var column in new[] { "parent_id", "stage_src", "system_id" })
            Assert.Contains($"(N'positions',N'{column}')", sql);
        foreach (var table in new[] { "act_lines", "shipment_lines", "procurement", "movements" })
            Assert.Contains($"(N'{table}',N'position_id')", sql);
        Assert.Contains("wanted.tbl<>N'meta' AND c.system_type_id=TYPE_ID(N'bigint')", sql);
        Assert.DoesNotContain("(N'meta',N'key')", sql);
        Assert.Contains("(N'meta',N'key')", SqlKpCopyUndoSql.SchemaSql());
        Assert.DoesNotContain("GRANT ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE ROLE", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OwnCopyRequiresDenseRootAndPreservesTheOrderOfEveryOtherSection()
    {
        Entry[] original = [new(1, null, 0), new(6, null, 1), new(7, 6, 2)];
        SqlSystemCopyCommand.RequireOriginalOrder(original, 1);
        Assert.Equal(new[]
        {
            original[0], new Entry(9, null, 1), original[1] with { Order = 2 }, original[2] with { Order = 3 }
        }, SqlSystemCopyCommand.CopiedOrder(original, 1, 9));
        Assert.Throws<SqlWriteDependencyException>(() => SqlSystemCopyCommand.RequireOriginalOrder(original, 6));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlSystemCopyCommand.RequireOriginalOrder([original[0], original[1] with { Order = 10 }], 1));
    }

    [Fact]
    public void SystemCopyReceiptKeepsSystemAndPositionIdsDistinctAndIsBoundToOwnOperation()
    {
        const string nonce = "11111111111111111111111111111111";
        var basis = new SqlSystemCopyCommand.Basis(new(44, 21, Guid.NewGuid(), "", "kp",
            null, null, null, "", null, null, null, false, true), 1, [new Entry(1, null, 0)], [1L], "digest");
        var session = Guid.NewGuid();
        var copy = SqlSystemCopyCommand.Create(nonce, basis, "Копия", Guid.NewGuid(), session);
        var map = new SqlKpCopyReceiptMap(1, 10, [new(1, 10)], [new(1, 10)], new('A', 64));
        var payload = map.Encode(copy.Intent, nonce);
        var decoded = SqlKpCopyReceiptMap.Decode(payload, copy.Intent, nonce, 1);
        Assert.Equal(map.Sections, decoded.Sections);
        Assert.Equal(map.Positions, decoded.Positions);
        Assert.Equal(new string('A', 64), decoded.DestinationDigest);
        var foreign = SqlSystemCopyCommand.Create(nonce, basis, "Копия", Guid.NewGuid(), Guid.NewGuid());
        Assert.Throws<InvalidDataException>(() => SqlKpCopyReceiptMap.Decode(payload, foreign.Intent, nonce, 1));
        Assert.Contains(SqlSystemCopyCommand.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(copy.Kind));
        Assert.Equal(nonce, SqlWriteExecutor.Prepare(copy.Intent, copy).FixtureNonce);
    }
}
