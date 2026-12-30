using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementFirstReceiptAdmissionTests
{
    private const string Kind = "fixture32_procurement_first_receipt";

    [Fact]
    public void FirstReceiptHasAnExactGeneratedIdentityFenceButIsNotInstalledByDefault()
    {
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(Kind));
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(Kind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(Kind.ToUpperInvariant()));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(Kind + " "));
        Assert.DoesNotContain(Kind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(Kind, SqlWriteProtocolAdmission.Fixture32Kinds);
        using var command = new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(command, Kind);
        Assert.Equal(Kind, command.Parameters["@generatedFenceKind"].Value);
        Assert.Equal(Kind, command.Parameters["@manifestFirstReceiptKind"].Value);
        Assert.Contains("enabled=1", command.CommandText);
        Assert.Contains("DATALENGTH(@generatedFenceKind)", command.CommandText);
        Assert.Contains(SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql, command.CommandText);
    }

    [Theory]
    [InlineData(true, "dbo.movements", "IX_gmc_receipt_movements_position")]
    [InlineData(false, "dbo.shipment_lines", "IX_gmc_receipt_shipment_lines_position")]
    public void ExplicitOptInCanCreateOnlyTheTwoReviewedMissingIndexes(bool movements, string table, string index)
    {
        var sql = SqlRuntimeObjectCreateUpgrade.FirstReceiptPositionIndexDdl(movements);
        Assert.Contains("OBJECT_ID(N'" + table + "',N'U')", sql);
        Assert.Contains("name=N'position_id'", sql);
        Assert.Contains("system_type_id=TYPE_ID(N'bigint')", sql);
        Assert.Contains("CREATE INDEX [" + index + "] ON " + table + "(position_id);", sql);
        Assert.DoesNotContain("DROP INDEX", sql);
        Assert.DoesNotContain("UPDATE ", sql);
    }

    [Fact]
    public void FirstReceiptAdminOptInRequiresBackupAndNativeShape()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var program = File.ReadAllText(Path.Combine(root!.FullName, "tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs"));
        Assert.Contains("\"--enable-procurement-first-receipt\"", program);
        Assert.Contains("SqlRuntimeObjectCreateUpgrade.EnableFirstReceipt", program);
        Assert.True(program.IndexOf("var backupPath = Backup(", StringComparison.Ordinal) <
            program.IndexOf("SqlRuntimeObjectCreateUpgrade.EnableFirstReceipt", StringComparison.Ordinal));
        var upgrade = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs"));
        Assert.Contains("OwnedFirstReceipt.ReviewedShape", upgrade);
        Assert.Contains("RequireExactInstallation(conn, tx, deployment, epoch)", upgrade);
        Assert.DoesNotContain("UPDATE dbo.gmc_write_adapters", upgrade);
        Assert.Contains("\"--enable-procurement-next-receipt\"",program);
        Assert.True(program.IndexOf("var backupPath = Backup(",StringComparison.Ordinal)<
            program.IndexOf("SqlRuntimeObjectCreateUpgrade.EnableNextReceipt",StringComparison.Ordinal));
        var next=upgrade[upgrade.IndexOf("internal static bool EnableNextReceipt",StringComparison.Ordinal)..
            upgrade.IndexOf("private static bool HasExactGeneratedIdentitySlot",StringComparison.Ordinal)];
        Assert.Contains("EnableKind(conn,tx,target,deployment,epoch,SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind",next);
        Assert.Contains("HasExactGeneratedIdentitySlot",next);
        Assert.Contains("ReviewedNextPrerequisites",next);
        Assert.DoesNotContain("Ensure",next);
        Assert.DoesNotContain("prepareMissing",next);
        Assert.Contains("\"--enable-procurement-third-receipt\"",program);
        Assert.True(program.IndexOf("var backupPath = Backup(",StringComparison.Ordinal)<
            program.IndexOf("SqlRuntimeObjectCreateUpgrade.EnableThirdReceipt",StringComparison.Ordinal));
        var third=upgrade[upgrade.IndexOf("internal static bool EnableThirdReceipt",StringComparison.Ordinal)..
            upgrade.IndexOf("internal static bool EnableLetterDraftCreation",StringComparison.Ordinal)];
        Assert.Contains("OwnedFirstReceipt.ThirdFixtureKind",third);
        Assert.Contains("HasExactGeneratedIdentitySlot",third);
        Assert.Contains("ReviewedThirdPrerequisites",third);
        Assert.DoesNotContain("Ensure",third);
    }
}
