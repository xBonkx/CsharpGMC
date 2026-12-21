using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EstimatePriceDiscountTests
{
    [Theory]
    [InlineData(0.145, 2, 0.14)]
    [InlineData(1.005, 2, 1.0)]
    [InlineData(2.675, 2, 2.67)]
    [InlineData(12.345, 2, 12.35)]
    [InlineData(123.455, 2, 123.45)]
    [InlineData(0.15, 1, 0.1)]
    [InlineData(0.25, 1, 0.3)]
    [InlineData(0.35, 1, 0.3)]
    [InlineData(2.5, 0, 3.0)]
    [InlineData(-2.5, 0, -3.0)]
    [InlineData(1.25, 1, 1.3)]
    [InlineData(999.995, 2, 1000.0)]
    [InlineData(100.005, 2, 100.0)]
    [InlineData(1.335, 2, 1.33)]
    [InlineData(1.345, 2, 1.34)]
    [InlineData(-1.005, 2, -1.0)]
    [InlineData(-0.001, 2, 0.0)]
    [InlineData(0.005, 2, 0.01)]
    [InlineData(0.015, 2, 0.01)]
    [InlineData(1.255, 2, 1.25)]
    public void SqlFloatRoundMatchesServerSemantics(double input, int digits, double expected)
    {
        var actual = SqlEstimatePriceDiscount.RoundSqlFloat(input, digits);
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual));
    }

    [Fact]
    public void PriceDiscountTargetsOnlyLegacyRowsAndClearsFormulas()
    {
        var original = Original((cells, _, _) =>
        {
            AddPosition(cells, 1, 100, null, false, 100d, null, "{\"price\":\"p\",\"qty\":\"q\",\"purchase_price\":\"c\"}");
            AddPosition(cells, 2, 100, null, false, 0d, null, "{\"price\":\"x\"}");
            AddPosition(cells, 3, 100, null, false, null, null, "{\"price\":\"x\"}");
            AddPosition(cells, 4, 100, 1, false, 200d, null, "{\"price\":\"x\"}");
            AddPosition(cells, 5, 100, null, true, 300d, null, "{\"price\":\"x\"}");
            AddPosition(cells, 6, 101, null, false, 400d, null, "{\"price\":\"x\"}");
        });
        var command = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(original, 10m, false, false,
            Guid.NewGuid(), Guid.NewGuid());
        var changes = command.Intent.Changes.ToDictionary(change => change.Target);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position, 1, "price"), changes.Keys.Single(target => target.Field == "price"));
        Assert.Equal(90d, (double)changes[new(SqlWriteEntity.Position, 1, "price")].Desired.Value!);
        Assert.Equal("{\"qty\":\"q\",\"purchase_price\":\"c\"}",
            changes[new(SqlWriteEntity.Position, 1, "formulas")].Desired.Value);
        Assert.Null(changes[new(SqlWriteEntity.Position, 2, "formulas")].Desired.Value);
        Assert.Null(changes[new(SqlWriteEntity.Position, 3, "formulas")].Desired.Value);
        Assert.DoesNotContain(changes.Keys, target => target.Field == "price" && target.Id != 1);
        Assert.DoesNotContain(changes.Keys, target => target.Id is 4 or 5 or 6);
        Assert.DoesNotContain(changes.Keys, target => target.Entity != SqlWriteEntity.Position);
        Assert.Equal(command.ExpectedGraph.Cells.Count, original.Graph.Cells.Count);
    }

    [Fact]
    public void PriceDiscountHandlesMarkupAndNoOpWitness()
    {
        var markup = Original((cells, _, _) => AddPosition(cells, 1, 100, null, false, 100d, null, null));
        var command = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(markup, -10m, false, false,
            Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(110d, (double)command.Intent.Changes.Single(change => change.Target.Field == "price").Desired.Value!);

        var noOp = Original((cells, _, _) => AddPosition(cells, 1, 100, null, false, 100d, null, null));
        var tiny = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(noOp, 0.0000001m, false, false,
            Guid.NewGuid(), Guid.NewGuid());
        var witness = tiny.Intent.Changes.Single();
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Contract, 10, "smr_mode"), witness.Target);
        Assert.Equal(witness.Expected, witness.Desired);
    }

    [Fact]
    public void SmrPosScalesWorkPriceAndClearsWorkFormulaWithWholeRubles()
    {
        var original = Document("pos", 123.45d, 500d, 123.45d, 123.45d, "{\"price\":\"p\",\"work_price\":\"w\"}");
        var command = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(original, 10m, true, true,
            Guid.NewGuid(), Guid.NewGuid());
        var cells = command.ExpectedGraph.Cells;
        Assert.Equal(111d, cells[new(SqlWriteEntity.Position, 1, "price")].Value);
        Assert.Equal(111d, cells[new(SqlWriteEntity.Position, 1, "work_price")].Value);
        Assert.Null(cells[new(SqlWriteEntity.Position, 1, "formulas")].Value);
        Assert.Equal(111.11d, cells[new(SqlWriteEntity.Contract, 10, "smr_amount")].Value);
        Assert.Equal(500d, cells[new(SqlWriteEntity.System, 100, "smr_amount")].Value);
    }

    [Fact]
    public void SmrSystemsAndSumUseLegacyTargetsAndDigits()
    {
        var systems = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(
            Document("systems", 123.45d, 500d, 123.45d, 123.45d, "{\"price\":\"p\",\"work_price\":\"w\"}"),
            10m, true, true, Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(450d, systems.ExpectedGraph.Cells[new(SqlWriteEntity.System, 100, "smr_amount")].Value);
        Assert.Equal(123.45d, systems.ExpectedGraph.Cells[new(SqlWriteEntity.Contract, 10, "smr_amount")].Value);
        Assert.Equal(123.45d, systems.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "work_price")].Value);
        Assert.Equal("{\"work_price\":\"w\"}", systems.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "formulas")].Value);

        var sum = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(
            Document("sum", 123.45d, 500d, 123.45d, 123.45d, null), 10m, true, true,
            Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(111.11d, sum.ExpectedGraph.Cells[new(SqlWriteEntity.Contract, 10, "smr_amount")].Value);
        Assert.Equal(111d, sum.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "price")].Value);
        Assert.Equal(500d, sum.ExpectedGraph.Cells[new(SqlWriteEntity.System, 100, "smr_amount")].Value);

        var percent = SqlFinancialGraphCommand.CreateEstimatePriceDiscount(
            Document("percent", 123.45d, 500d, 123.45d, 123.45d, null), 10m, true, false,
            Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(123.45d, percent.ExpectedGraph.Cells[new(SqlWriteEntity.Contract, 10, "smr_amount")].Value);
        Assert.Equal(500d, percent.ExpectedGraph.Cells[new(SqlWriteEntity.System, 100, "smr_amount")].Value);
        Assert.Equal(123.45d, percent.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "work_price")].Value);
        Assert.Equal(111.11d, percent.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "price")].Value);
    }

    [Fact]
    public void SupportsRequiresUnlockedEstimateCellsOfOwnedDocument()
    {
        var original = Original((cells, _, _) => AddPosition(cells, 1, 100, null, false, 100d, null, null));
        Assert.True(SqlFinancialGraphCommand.SupportsEstimatePriceDiscount(original));
        Assert.False(SqlFinancialGraphCommand.SupportsEstimatePriceDiscount(original with { EstimateCells = false }));
        Assert.False(SqlFinancialGraphCommand.SupportsEstimatePriceDiscount(original with
        {
            Identity = original.Identity with { Locked = true }
        }));
        Assert.Throws<ArgumentException>(() => SqlFinancialGraphCommand.CreateEstimatePriceDiscount(
            original, 0m, false, false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => SqlFinancialGraphCommand.CreateEstimatePriceDiscount(
            original, 100m, false, false, Guid.NewGuid(), Guid.NewGuid()));
    }

    private static SqlFinancialGraphOriginal Document(string mode, double contractSmr, double systemSmr,
        double price, double workPrice, string? formulas) => Original((cells, owner, _) =>
    {
        cells[new(SqlWriteEntity.Contract, owner, "smr_mode")] = SqlWriteValue.From(mode);
        cells[new(SqlWriteEntity.Contract, owner, "smr_amount")] = SqlWriteValue.From(contractSmr);
        cells[new(SqlWriteEntity.System, 100, "smr_amount")] = SqlWriteValue.From(systemSmr);
        AddPosition(cells, 1, 100, null, false, price, workPrice, formulas);
    });

    private static void AddPosition(Dictionary<SqlWriteTarget, SqlWriteValue> cells, long id, long system,
        long? parent, bool outOfKp, double? price, double? workPrice, string? formulas)
    {
        cells[new(SqlWriteEntity.Position, id, "system_id")] = SqlWriteValue.From(system);
        cells[new(SqlWriteEntity.Position, id, "parent_id")] = SqlWriteValue.From(parent);
        cells[new(SqlWriteEntity.Position, id, "out_of_kp")] = SqlWriteValue.From(outOfKp);
        cells[new(SqlWriteEntity.Position, id, "price")] = SqlWriteValue.From(price);
        cells[new(SqlWriteEntity.Position, id, "work_price")] = SqlWriteValue.From(workPrice);
        cells[new(SqlWriteEntity.Position, id, "formulas")] = SqlWriteValue.From(formulas);
    }

    private static SqlFinancialGraphOriginal Original(
        Action<Dictionary<SqlWriteTarget, SqlWriteValue>, long, long> build, bool locked = false)
    {
        const long owner = 10, objectId = 20;
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        cells[new(SqlWriteEntity.Contract, owner, "object_id")] = SqlWriteValue.From(objectId);
        cells[new(SqlWriteEntity.Contract, owner, "smr_mode")] = SqlWriteValue.From("sum");
        cells[new(SqlWriteEntity.Contract, owner, "smr_amount")] = SqlWriteValue.From((double?)null);
        cells[new(SqlWriteEntity.Contract, owner, "name")] = SqlWriteValue.From("Смета");
        cells[new(SqlWriteEntity.System, 100, "contract_id")] = SqlWriteValue.From(owner);
        cells[new(SqlWriteEntity.System, 100, "smr_amount")] = SqlWriteValue.From((double?)null);
        cells[new(SqlWriteEntity.System, 101, "contract_id")] = SqlWriteValue.From(11L);
        cells[new(SqlWriteEntity.System, 101, "smr_amount")] = SqlWriteValue.From((double?)null);
        build(cells, owner, objectId);
        var graph = new SqlLinkedFinancialGraph.Snapshot(owner, cells);
        var identity = new SqlSectionIdentity(owner, objectId, Guid.NewGuid(), "kp", "kp", null, null,
            null, "", null, null, null, locked, true);
        return new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, graph) { EstimateCells = true };
    }
}
