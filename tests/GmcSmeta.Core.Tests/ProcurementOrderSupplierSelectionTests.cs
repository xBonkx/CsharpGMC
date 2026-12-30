using GmcSmeta.Core.Db;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementOrderSupplierSelectionTests
{
    private static IReadOnlyDictionary<SqlProcurementField,SqlProcurementFieldOriginal[]> Originals(Guid epoch)
    {
        SqlProcurementFieldOriginal[] For(SqlProcurementField field, object? value, string? companion = null, string? name = null) =>
            new long[] { 31, 32 }.Select(id =>
            {
                var identity = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
                void Set(string property, object boxed) => typeof(SqlNoteWriteBaseline)
                    .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(identity, boxed);
                Set(nameof(identity.Schema32Fixture), true);
                Set(nameof(identity.ProtocolEpoch), epoch);
                Set(nameof(identity.PositionId), id);
                Set(nameof(identity.ContractId), 40L);
                Set(nameof(identity.ObjectId), 41L);
                Set(nameof(identity.SystemId), 42L);
                foreach (var column in new[]{ nameof(identity.Name), nameof(identity.Unit), nameof(identity.Form), nameof(identity.CatalogId) })
                    Set(column, SqlWriteValue.From(null));
                return new SqlProcurementFieldOriginal(identity,id+100,field,SqlWriteValue.From(value),
                    companion is null ? null : SqlWriteValue.From(companion),name);
            }).ToArray();
        return new Dictionary<SqlProcurementField, SqlProcurementFieldOriginal[]>
        {
            [SqlProcurementField.Supplier] = For(SqlProcurementField.Supplier,9L,"shop","Цех"),
            [SqlProcurementField.OrderRef] = For(SqlProcurementField.OrderRef,"","ordered"),
            [SqlProcurementField.InvoiceRef] = For(SqlProcurementField.InvoiceRef,"old"),
            [SqlProcurementField.PaidDate] = For(SqlProcurementField.PaidDate,null)
        };
    }

    [Theory]
    [InlineData("keep",9L)]
    [InlineData("clear",null)]
    [InlineData("select",5101L)]
    public void WholeOrderAndPaymentIntentUsesExplicitSupplierAndRetainsAtomicUndo(string action,long? supplierId)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var originals = Originals(epoch);
        var paid = new DateTime(2026,12,16);
        const string nonce = "abcdef0123456789abcdef0123456789";
        SqlWritePreparedCommand Prepare(SqlSupplierChoice? desired) => SqlMixedCellWriteCommand.CreateOwnedOrder(
            nonce,Guid.NewGuid(),session,Guid.NewGuid(),originals,action != "keep",desired,"ordered","z-8","inv-9",
            paid,false,"buy",paid)!;
        var chosen = action == "select"
            ? Assert.Single(SqlSupplierChoice.MakeDirectoryPage(5100,[(5101,"Поставщик  ")],epoch).Choices)
            : null;
        var prepared = Prepare(chosen);
        var command = Assert.IsType<SqlMixedCellWriteCommand>(prepared.Adapter);
        var intent = prepared.Intent;
        Assert.NotNull(intent.AtomicGroupId);
        foreach (var id in new long[]{131,132})
        {
            SqlWriteChange Find(string field) => Assert.Single(intent.Changes,c=>c.Target.Id==id && c.Target.Field==field);
            Assert.Equal(supplierId,Find("supplier_id").Desired.Value);
            Assert.Equal("buy",Find("source").Desired.Value);
            Assert.Equal("paid",Find("stage").Desired.Value);
            Assert.Equal("z-8",Find("order_ref").Desired.Value);
            Assert.Equal("inv-9",Find("invoice_ref").Desired.Value);
            Assert.Equal(paid,Find("paid_date").Desired.Value);
        }
        if (chosen is not null)
        {
            Assert.Contains(intent.Expectations,e=>e.Target == new SqlWriteTarget(SqlWriteEntity.Supplier,5101,"name") &&
                e.Expected.Equals(SqlWriteValue.From("Поставщик  ")));
            Assert.Throws<ArgumentException>(()=>Prepare(new(5101,"Поставщик  ",Guid.NewGuid())));
            Assert.Throws<ArgumentException>(()=>Prepare(new(9,"Цех переименован",epoch)));
        }
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session,ack,Guid.NewGuid()).Intent;
        foreach (var change in intent.Changes)
        {
            var reverse = Assert.Single(undo.Changes,c=>c.Target==change.Target);
            Assert.Equal(change.Expected,reverse.Desired);
            Assert.Equal(change.Desired,reverse.Expected);
        }
    }

    [Fact]
    public void NestedPickerMayOnlyReturnInputToSameOrderDialogAndNeverWrites()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementOrderDialog.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var dialog = File.ReadAllText(Path.Combine(app,"ProcurementOrderDialog.cs"));
        Assert.Contains("new ProcurementSupplierPickerDialog",dialog);
        Assert.Contains("readSupplierPage, Current, allowCreate: false",dialog);
        var returnGuard = "if (picker.ShowDialog() != true || !Current() || picker.RequestedName is not null) return;";
        Assert.Contains(returnGuard,dialog);
        Assert.True(dialog.IndexOf(returnGuard,StringComparison.Ordinal)<dialog.IndexOf("SelectedOwnedSupplier = picker.Choice",StringComparison.Ordinal));
        var picker = File.ReadAllText(Path.Combine(app,"ProcurementSupplierPickerDialog.cs"));
        Assert.Contains("bool allowCreate = true",picker);
        Assert.Contains("if (!allowCreate || _closed || !_contextCurrent() || string.IsNullOrWhiteSpace(_search.Text)) return;",picker);
        Assert.Contains("if (allowCreate) actions.Children.Add(create);",picker);
        Assert.Contains("RequestedName = _search.Text;",picker);
        Assert.Contains("Choice = null;",picker);
        var scoped = File.ReadAllText(Path.Combine(app,"ProcurementPane.ScopedCells.cs"));
        Assert.Contains("picker.RequestedName",scoped);
        Assert.Contains("SubmitScopedBuySupplierName",scoped);
        Assert.Contains("SelectedOwnedSupplier = picker.Choice",dialog);
        Assert.Contains("ChangesOwnedSupplier = true",dialog);
        Assert.Contains("ChangesOwnedSupplier = false",dialog);
        Assert.Contains("ownedShopNeedsExplicitSupplier && !ChangesOwnedSupplier",dialog);
        Assert.Contains("if (readSupplierPage is null && Source == \"shop\"",dialog);
        Assert.DoesNotContain("ExecutePrepared",dialog);
        var requests = File.ReadAllText(Path.Combine(app,"ProcurementPane.Requests.cs"));
        var start = requests.IndexOf("private void OpenScopedBuyOrder",StringComparison.Ordinal);
        var body = requests[start..requests.IndexOf("private async void ProcurementOrder_Click",start,StringComparison.Ordinal)];
        Assert.Contains("visit == _controlExportVisibilityGeneration",body);
        Assert.Contains("IsScopedOrderCurrent(basis, selected, originals, attachment, generation, selectionVersion)",body);
        Assert.Contains("ReferenceEquals(observed, _scopedBuyHistoryCursor)",body);
        Assert.Contains("basis.Suppliers is null",body);
        Assert.Contains("dialog.ChangesOwnedSupplier, dialog.SelectedOwnedSupplier",body);
        Assert.True(body.IndexOf("if (!Current())",body.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal),StringComparison.Ordinal) >= 0);
        Assert.Single(requests.Split("SqlMixedCellWriteCommand.CreateOwnedOrder(",StringSplitOptions.None).Skip(1));
    }
}
