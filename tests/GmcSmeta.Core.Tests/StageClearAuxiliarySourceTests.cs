using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class StageClearAuxiliarySourceTests
{
    [Fact]
    public void WholeClearProjectsProcurementIdentityWithExistingPositionRead()
    {
        var source = File.ReadAllText(Source());
        var start = source.IndexOf("private static ClearMembership ReadClearMembership", StringComparison.Ordinal);
        var end = source.IndexOf("private void RequireIntent", start, StringComparison.Ordinal);
        var membership = source[start..end];
        Assert.Contains("pr.id AS procurement_id", membership);
        Assert.Contains("LEFT JOIN dbo.procurement pr ON pr.position_id=p.id", membership);
        Assert.Contains("WHERE sy.contract_id=@stage ORDER BY p.id", membership);
        Assert.Contains("OptionalId(5)", membership);
    }

    private static string Source([CallerFilePath] string test = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs"));
}
