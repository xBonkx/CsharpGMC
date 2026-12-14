using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsRequisitesAdmissionSourceTests
{
    [Fact]
    public void RetainedRequisitesChecksItsActualDatabaseBeforeLegacyRevision()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerKsRequisites.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var read = source.IndexOf("public static (Values Data, string Revision) ReadSnapshot", StringComparison.Ordinal);
        Assert.True(read >= 0);
        var admission = source.IndexOf("RequireLegacyWorkspace(conn, token)", read, StringComparison.Ordinal);
        var revision = source.IndexOf("SqlReadCancellation.Revision(conn, token)", read, StringComparison.Ordinal);
        Assert.True(admission > read && revision > admission);
        var save = source.IndexOf("public static SqlServerDatabase.SaveResult Save(", StringComparison.Ordinal);
        Assert.True(save >= 0);
        var begin = source.IndexOf("BeginTransaction(IsolationLevel.Serializable)", save, StringComparison.Ordinal);
        var footprint = source.IndexOf("SqlWriteClientAdmission.ProtocolFootprintSql, conn, tx", save, StringComparison.Ordinal);
        var closed = source.IndexOf("RequireLegacyFootprint(admission.ExecuteScalar())", save, StringComparison.Ordinal);
        var legacyLock = source.IndexOf("LockRevision(conn, tx)", save, StringComparison.Ordinal);
        Assert.True(begin > save && footprint > begin && closed > footprint && legacyLock > closed);
    }

    [Fact]
    public void OnlyProvenLegacyMetadataPassesRequisitesAdmissionPolicy()
    {
        SqlWriteClientAdmission.RequireLegacyFootprint(0);
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireLegacyFootprint(1));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireLegacyFootprint(-1));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireLegacyFootprint(DBNull.Value));
    }
}
