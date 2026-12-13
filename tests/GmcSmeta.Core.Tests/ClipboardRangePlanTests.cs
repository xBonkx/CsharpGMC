namespace GmcSmeta.Core.Tests;

public sealed class ClipboardRangePlanTests
{
    [Fact]
    public void ResolvesAbsoluteCoordinatesAndKeepsEmptyValues()
    {
        Assert.True(ClipboardTsv.TryParse("A\t\nB\tC", out var rows));
        Assert.True(ClipboardRangePlan.TryCreate<ClipboardRangePlan.Cell>(rows, 3, 5, 5, 7,
            Keep, out var plan, out var error));
        Assert.Empty(error);
        Assert.Equal(new[]
        {
            new ClipboardRangePlan.Cell(3, 5, "A"), new ClipboardRangePlan.Cell(3, 6, ""),
            new ClipboardRangePlan.Cell(4, 5, "B"), new ClipboardRangePlan.Cell(4, 6, "C")
        }, plan);
    }

    [Fact]
    public void RejectsWholePlanWhenFinalCellIsLocked()
    {
        ClipboardTsv.TryParse("A\tB", out var rows);
        Assert.False(ClipboardRangePlan.TryCreate<ClipboardRangePlan.Cell>(rows, 2, 1, 3, 3,
            RejectB, out var plan, out var error));
        Assert.Empty(plan);
        Assert.Equal("Locked", error);
    }

    [Theory]
    [InlineData(-1, 0, 3, 3)]
    [InlineData(0, -1, 3, 3)]
    [InlineData(2, 0, 3, 3)]
    [InlineData(0, 2, 3, 3)]
    [InlineData(int.MaxValue, 0, int.MaxValue, 3)]
    public void OutOfBoundsDoesNotInvokeResolver(int row, int col, int rows, int cols)
    {
        ClipboardTsv.TryParse("A\tB\nC\tD", out var text);
        Assert.False(ClipboardRangePlan.TryCreate<ClipboardRangePlan.Cell>(text, row, col, rows, cols,
            Unexpected, out var plan, out _));
        Assert.Empty(plan);
    }

    [Fact]
    public void RejectsRaggedRangeBeforeResolvingAnyTarget()
    {
        IReadOnlyList<string>[] rows = [new[] { "A", "B" }, new[] { "C" }];
        Assert.False(ClipboardRangePlan.TryCreate<ClipboardRangePlan.Cell>(rows, 0, 0, 3, 3,
            Unexpected, out var plan, out _));
        Assert.Empty(plan);
    }

    private static bool Keep(ClipboardRangePlan.Cell cell, out ClipboardRangePlan.Cell target, out string error)
    {
        target = cell;
        error = "";
        return true;
    }

    private static bool RejectB(ClipboardRangePlan.Cell cell, out ClipboardRangePlan.Cell target, out string error)
    {
        if (cell.Text != "B") return Keep(cell, out target, out error);
        target = default;
        error = "Locked";
        return false;
    }

    private static bool Unexpected(ClipboardRangePlan.Cell _, out ClipboardRangePlan.Cell target, out string error)
        => throw new InvalidOperationException("The resolver should not run");
}
