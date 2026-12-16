using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CarSaveCoreTests
{
    private static PeopleCar Normalize(PeopleCar row)
    {
        var normalize = typeof(SqlServerPeopleAccess).GetMethod("NormalizeCarSave",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(normalize);
        return (PeopleCar)normalize.Invoke(null, new object[] { row })!;
    }

    [Fact]
    public void NormalizationPreservesFieldsOutsideTheEditableIdentity()
    {
        var row = new PeopleCar(42, "  ГАЗ  ", " а123св ", "  как введено  ", false, 17)
        {
            Selected = true
        };

        Assert.Equal(new PeopleCar(42, "ГАЗ", "А123СВ", "  как введено  ", false, 17),
            Normalize(row));
    }

    [Fact]
    public void LegacyCallsSameCarDmlWithinItsOriginalCommitBoundary()
    {
        var path = Path.Combine("src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs");
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, path));
        var legacy = source.Split(" SaveCar(PeopleCar row,")[1].Split("public string SetActive(")[0];
        var coreOffset = legacy.IndexOf("private static long SaveCarCore(", StringComparison.Ordinal);
        Assert.True(coreOffset >= 0);
        var wrapper = legacy[..coreOffset];
        var commands = new[]
        {
            "NormalizeCarSave(row)", "BeginTransaction(IsolationLevel.Serializable)", "AppLock(conn, tx)",
            "CheckRevision(conn, tx, expectedRevision)", "SaveCarCore(conn, tx, row)", "Bump(conn, tx)",
            "VerifySavedCar(conn, tx, row with { Id = id })", "tx.Commit()"
        };
        var cursor = 0;
        foreach (var command in commands)
        {
            var next = wrapper.IndexOf(command, cursor, StringComparison.Ordinal);
            Assert.True(next >= 0, command);
            cursor = next + command.Length;
        }

        var core = legacy[coreOffset..];
        var plateGuard = core.IndexOf("dbo.cars WITH (UPDLOCK,HOLDLOCK)", StringComparison.Ordinal);
        var update = core.IndexOf("UPDATE dbo.cars", StringComparison.Ordinal);
        Assert.True(plateGuard >= 0 && update > plateGuard);
        Assert.Contains("SqlDmlCount.Execute(cmd) != 1", core);
        Assert.DoesNotContain("Bump(", core);
        Assert.DoesNotContain("CheckRevision(", core);
        Assert.DoesNotContain("BeginTransaction(", core);
        Assert.DoesNotContain(".Commit(", core);
    }
}
