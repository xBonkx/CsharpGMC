using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLiteralFinancialReadbackTests
{
    private static SqlWriteValue V(object? value) => SqlWriteValue.From(value);

    // Independent full native postimage vs. the single leaf advanced from the displayed graph.
    [Theory]
    [InlineData(SqlPositionNumericField.SalePrice, "ok", 1, 0)]
    [InlineData(SqlPositionNumericField.Quantity, "ok", 1, 0)]
    [InlineData(SqlPositionNumericField.SalePrice, "terms", 1, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "foreign", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "partial", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "epoch", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "preimage", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "postimage", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "formula", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "linked", 0, 1)]
    [InlineData(SqlPositionNumericField.SalePrice, "signed", 0, 1)]
    public void OnlyVerifiedOrdinaryLiteralSkipsFullGraph(SqlPositionNumericField field, string caseName,
        int expectedTermsReads, int expectedFullReads)
    {
        var epoch = Guid.NewGuid();
        var owner = new SqlSectionIdentity(1, 2, epoch, "", "kp", null, null, null, "", null, null, null, false, true);
        var floor = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var next = new SqlWriteFeedCursor(epoch, 11, 1, 7);
        var root = Leaf(epoch);
        string column = SqlPositionNumericPolicy.Column(field);
        var scalar = new SqlWriteTarget(SqlWriteEntity.Position, 4, column);
        var formula = new SqlWriteTarget(SqlWriteEntity.Position, 4, "formula_" + column);
        var native = new SqlPurchasePriceOriginal(root, V(caseName == "postimage" ? 11d : 12d), V("{}"), field);
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), SqlPurchasePriceKeyCommand.FixtureKind,
            [new(scalar, V(8d), V(12d)), new(formula, V(null), V(null))], protocolEpoch: epoch);
        var own = new SqlWriteReceipt(intent, intent.Changes.Select(d => new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var page = new SqlWriteFeedPage(next, [new(caseName == "foreign" ? Guid.NewGuid() : own.OperationId,
            own.ClientSessionId, epoch, own.RequestFingerprint, 11, [scalar])], more: caseName == "partial");
        Dictionary<SqlWriteTarget,SqlWriteValue> Cells(double amount) => new()
        {
            [new(SqlWriteEntity.Contract, 1, "object_id")] = V(2L),
            [new(SqlWriteEntity.Object, 2, "archived")] = V(false), [new(SqlWriteEntity.System, 3, "contract_id")] = V(1L),
            [new(SqlWriteEntity.Position, 4, "system_id")] = V(3L), [new(SqlWriteEntity.Position, 4, "parent_id")] = V(null),
            [new(SqlWriteEntity.Position, 4, "stage_src")] = V(null), [new(SqlWriteEntity.Position, 4, "out_of_kp")] = V(false),
            [new(SqlWriteEntity.Position, 4, "name")] = V("Кран"), [new(SqlWriteEntity.Position, 4, "unit")] = V("шт"),
            [new(SqlWriteEntity.Position, 4, "formulas")] = V("{}"), [scalar] = V(amount)
        };
        var cells = Cells(caseName == "preimage" ? 7d : 8d);
        if (caseName == "linked") cells[new(SqlWriteEntity.Contract, 5, "stage_of")] = V(1L);
        if (caseName == "signed") cells[new(SqlWriteEntity.Act, 6, "signed")] = V(true);
        if (caseName == "formula") cells[new(SqlWriteEntity.Position, 4, "formulas")] = V(null);
        var before = new SqlLinkedFinancialGraph.Snapshot(1, cells);
        int termsReads = 0, fullReads = 0;
        var full = new SqlLinkedFinancialGraph.Snapshot(1, Cells(12d));
        SqlLinkedFinancialGraph.Snapshot ReadFull() { fullReads++; return full; }
        var result = SqlLinkedFinancialGraph.AfterOwnLiteral(before,
            caseName == "epoch" ? owner with { ProtocolEpoch = Guid.NewGuid() } : owner,
            floor, page, native, own, () => { termsReads++; return caseName != "terms"; }) ?? ReadFull();
        Assert.Equal(expectedTermsReads, termsReads);
        Assert.Equal(expectedFullReads, fullReads);
        Assert.True(SqlLinkedFinancialGraph.Same(full, result));
        Assert.Equal(cells[scalar], before.Cells[scalar]); // no mutation of Undo or other retained bases
        Assert.DoesNotContain("dbo.positions", SqlLinkedFinancialGraph.LiteralTermsSql);
        Assert.Contains("t.rules", SqlLinkedFinancialGraph.LiteralTermsSql);
    }

    private static SqlNoteWriteBaseline Leaf(Guid epoch)
    {
        using var t = new DataTable();
        foreach (var type in new[] { typeof(Guid), typeof(long), typeof(long), typeof(string), typeof(string),
            typeof(long), typeof(string), typeof(string), typeof(string), typeof(string) }) t.Columns.Add("c" + t.Columns.Count, type);
        t.Rows.Add(epoch, 3L, 2L, "Кран", "шт", DBNull.Value, "", "КП", "Раздел", "");
        using var r = t.CreateDataReader(); r.Read();
        return new(r, 1, 4, schema32Fixture: true);
    }
}
