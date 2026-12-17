using GmcSmeta.Core.Db;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectArchiveCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlObjectArchiveCommandTests
{
    private static readonly DateTime Today = new(2026, 12, 18);
    private static Command.Basis Basis(bool? archived, DateTime? date) => new(
        new SqlWriteFeedCursor(Guid.NewGuid(), 2, 1, 2), new(44, "QA объект ", archived, date, "Native fields"),
        "Native members", [], Today);
    private static Command Create(Command.Basis basis, Command.Action action, int? year = null) =>
        new(Guid.NewGuid().ToString("N"), basis, action, year, Guid.NewGuid(), Guid.NewGuid());

    [Fact]
    public void ArchiveAndRestorePreserveNativeOriginalAndWholeObjectFences()
    {
        var before = Basis(null, null) with { Today = DateTime.SpecifyKind(Today, DateTimeKind.Local) };
        var archive = Create(before, Command.Action.Archive);
        var bit = archive.Intent.Changes.Single(c => c.Target.Field == "archived");
        var date = archive.Intent.Changes.Single(c => c.Target.Field == "archived_on");
        Assert.Null(bit.Expected.Value);
        Assert.Equal(true, bit.Desired.Value);
        Assert.Null(date.Expected.Value);
        Assert.Equal(Today, date.Desired.Value);
        Assert.Equal(DateTimeKind.Unspecified, Assert.IsType<DateTime>(date.Desired.Value).Kind);
        foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Membership })
            Assert.Contains(archive.PrepareScope(archive.Intent).Requests,
                s => s == new SqlWriteScopeRequest(new(SqlWriteEntity.Object, 44, role), SqlWriteLockMode.Exclusive));
        var padded = new DateTime(2024, 2, 29);
        var restore = Create(Basis(true, padded), Command.Action.Restore);
        Assert.Equal(padded, restore.Intent.Changes.Single(c => c.Target.Field == "archived_on").Expected.Value);
        Assert.Null(restore.Intent.Changes.Single(c => c.Target.Field == "archived_on").Desired.Value);
        Assert.Equal(false, restore.Intent.Changes.Single(c => c.Target.Field == "archived").Desired.Value);
        Assert.Throws<SqlWriteDependencyException>(() => Create(Basis(false, null), Command.Action.Restore));
        Assert.Throws<SqlWriteDependencyException>(() => Create(Basis(true, null), Command.Action.Archive));
    }

    [Fact]
    public void YearIsDateOnlyWithLegacyLeapDayAndNullFallback()
    {
        var leap = new DateTime(2024, 2, 29);
        var year = Create(Basis(true, leap), Command.Action.Year, 2025);
        var change = Assert.Single(year.Intent.Changes);
        Assert.Equal("archived_on", change.Target.Field);
        Assert.Equal(leap, change.Expected.Value);
        Assert.Equal(new DateTime(2025, 2, 28), change.Desired.Value);
        var historicalNull = Assert.Single(Create(Basis(true, null), Command.Action.Year, 2025).Intent.Changes);
        Assert.Null(historicalNull.Expected.Value);
        Assert.Equal(new DateTime(2025, 12, 18), historicalNull.Desired.Value);
        Assert.Throws<SqlWriteDependencyException>(() => Create(Basis(false, null), Command.Action.Year, 2025));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(Basis(true, leap), Command.Action.Year, 0));
    }

    [Fact]
    public void ManifestKeepsObjectArchiveExplicitlyOptionalAndTyped()
    {
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(Command.FixtureKind));
        Assert.DoesNotContain(Command.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        using var command = new Microsoft.Data.SqlClient.SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command);
        Assert.Contains("@manifestObjectArchiveKind", manifest);
        Assert.Equal(Command.FixtureKind, command.Parameters["@manifestObjectArchiveKind"].Value);
    }
}
