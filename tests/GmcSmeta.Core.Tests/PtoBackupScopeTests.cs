using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class PtoBackupScopeTests
{
    [Theory]
    [InlineData(true, 1, "exports/package/file", true, true)]
    [InlineData(false, 1, "exports/package/file", true, false)]
    [InlineData(true, 2, "exports/package/file", true, false)]
    [InlineData(true, 1, "exports/../file", true, false)]
    [InlineData(true, 1, "files/package/file", true, false)]
    [InlineData(true, 1, "exports/package/file", false, false)]
    public void RestoreValidatesReleaseAgainstPackageObjectAndPath(
        bool hasPackage, long objectId, string path, bool goodHash, bool valid)
    {
        var snapshot = new PtoSqlSnapshot();
        var id = Guid.NewGuid();
        if (hasPackage)
            snapshot.Packages.Add(new(id, 1, null, "1", "Черновик", "{}", 1, DateTime.UnixEpoch));
        snapshot.Releases.Add(new(Guid.NewGuid(), id, objectId, path,
            new string(goodHash ? 'a' : 'z', 64), DateTime.UnixEpoch));
        if (valid) SqlServerPtoBackup.ValidateReleaseScope(snapshot);
        else Assert.Throws<InvalidDataException>(() => SqlServerPtoBackup.ValidateReleaseScope(snapshot));
    }

    [Fact]
    public void RestoreValidatesScopeBeforeSchemaOrDataWrites()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPtoBackup.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPtoBackup.cs"));
        var import = source[source.IndexOf("public static void Import(", StringComparison.Ordinal)..];
        Assert.Contains("p.ContractId!=row.ContractId", import);
        Assert.Contains("string.Equals(p.Status,row.Status,StringComparison.Ordinal)", import);
        Assert.True(import.IndexOf("ValidateReleaseScope(snapshot);", StringComparison.Ordinal) >= 0 &&
            import.IndexOf("ValidateReleaseScope(snapshot);", StringComparison.Ordinal) <
            import.IndexOf("_=new SqlServerPto(connection)", StringComparison.Ordinal));
    }

    [Fact]
    public void ExportReadsFiveOrderedResultSetsInOneSerializableCommand()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPtoBackup.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPtoBackup.cs"));
        var export = source[source.IndexOf("public static PtoSqlSnapshot Export", StringComparison.Ordinal)..source.IndexOf("private static void CheckEmpty", StringComparison.Ordinal)];
        Assert.Single(export.Split("new SqlCommand(", StringSplitOptions.None).Skip(1));
        Assert.Equal(4, export.Split("if(!r.NextResult())", StringSplitOptions.None).Length - 1);
        Assert.Contains("IsolationLevel.Serializable", export);
        Assert.Contains("ORDER BY object_id,id;", export);
        Assert.Contains("ORDER BY created_utc,id;", export);
        Assert.Contains("tx.Commit();", export);
    }
}
