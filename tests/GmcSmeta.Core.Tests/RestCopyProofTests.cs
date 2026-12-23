using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class RestCopyProofTests
{
    [Theory]
    [InlineData("complete")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("parent")]
    [InlineData("section")]
    [InlineData("allocation")]
    [InlineData("quantity")]
    [InlineData("formula")]
    public void RemainderMatchesFullRootsAndScaledComponents(string scenario)
    {
        using var positions = new DataTable();
        for (var i = 0; i < 14; i++)
            positions.Columns.Add("c" + i, i switch
            {
                7 or 8 => typeof(double), 9 or 10 => typeof(string), 11 => typeof(int), _ => typeof(long)
            });
        positions.Rows.Add(101, 1, null, null, 10, 10, null, 6d, 10d, "{}", null, 1, 20, null);
        if (scenario != "missing")
            positions.Rows.Add(102, 2, 101, scenario == "parent" ? 9 : 1, 10, 10, 1,
                scenario == "quantity" ? double.BitIncrement(1.8d) : 1.8d, 3d,
                scenario == "formula" ? "{\"qty\":\"3\"}" : "{}", null, 1, 20, scenario == "section" ? 21 : 20);
        using var children = new DataTable();
        children.Columns.Add("id", typeof(long));
        children.Columns.Add("parent", typeof(long));
        if (scenario != "extra") children.Rows.Add(2, 1);
        using var systems = new DataTable();
        for (var i = 0; i < 6; i++) systems.Columns.Add("c" + i, i == 5 ? typeof(int) : typeof(long));
        systems.Rows.Add(20, 10, null, null, null, 1);
        using var reader = new DataTableReader([positions, children, systems]);
        var taken = scenario == "allocation" ? 5m : 4m;
        void Verify() => SqlServerStages.VerifyStageGraph(reader, true,
            [new(10, "Система", 1, "Корень", "шт", 10m, 1m, [taken], 10m - taken)], true, default);
        if (scenario == "complete") Verify();
        else Assert.Throws<InvalidDataException>(Verify);
    }
}
