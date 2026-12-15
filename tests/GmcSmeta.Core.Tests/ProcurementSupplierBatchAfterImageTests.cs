using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementSupplierBatchAfterImageTests
{
    [Theory]
    [InlineData("last-assignment", true)]
    [InlineData("last-clear", true)]
    [InlineData("last-source", true)]
    [InlineData("inverse", true)]
    [InlineData("none-changed", false)]
    [InlineData("no-native-supplier", false)]
    [InlineData("legacy", false)]
    [InlineData("invoice", false)]
    public void WholeSupplierReceiptRequiresDirectoryProofOnlyForOwnedChangedBatch(string scenario, bool required)
    {
        const int rows = 48;
        var owner = Guid.NewGuid();
        var field = scenario == "invoice" ? SqlProcurementField.InvoiceRef : SqlProcurementField.Supplier;
        string? nonce = scenario == "legacy" ? null : Guid.NewGuid().ToString("N");
        var changes = Enumerable.Range(1, rows).SelectMany(id =>
        {
            bool last = id == rows && scenario != "none-changed";
            var supplier = SqlWriteValue.From(scenario == "no-native-supplier" || scenario == "last-assignment" && last ? null : 11L);
            var target = new SqlWriteTarget(SqlWriteEntity.Procurement, id, "supplier_id");
            var source = new SqlWriteTarget(SqlWriteEntity.Procurement, id, "source");
            return new SqlWriteChange[]
            {
                new(target,supplier,last && scenario is not ("last-source" or "invoice" or "no-native-supplier")
                    ? SqlWriteValue.From(scenario == "last-clear" ? null : 12L) : supplier),
                new(source,SqlWriteValue.From("buy"),SqlWriteValue.From(last && scenario is ("last-source" or "no-native-supplier") ? "shop" : "buy"))
            };
        });
        if (field == SqlProcurementField.InvoiceRef)
            changes = [new(new(SqlWriteEntity.Procurement, rows, "invoice_ref"), SqlWriteValue.From(""), SqlWriteValue.From("IN-48"))];
        var intent = new SqlWriteIntent(Guid.NewGuid(), owner, SqlProcurementFieldCommand.FixtureKind,
            changes, atomicGroupId: Guid.NewGuid(), protocolEpoch: Guid.NewGuid());
        static SqlWriteReceipt Witness(SqlWriteIntent input) =>
            new(input, input.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var receipt = Witness(intent);
        if (scenario == "inverse")
        {
            var step = SqlWriteUndoStep.FromConfirmed(owner,intent,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
            receipt = Witness(step.CreateInverse(Guid.NewGuid(),SqlProcurementFieldCommand.FixtureKind));
        }
        var capturedChoiceCount = scenario == "no-native-supplier" ? 0 : 2;
        Assert.Equal(required, SqlProcurementFieldCommand.RequiresOwnedSupplierReadback(field,nonce,receipt,capturedChoiceCount));
    }
}
