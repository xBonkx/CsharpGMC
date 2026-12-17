using GmcSmeta.Core.Db;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementReviewedBulkScalarTests
{
    private static SqlProcurementFieldOriginal Original(Guid epoch, long id, SqlProcurementField field)
    {
        var native = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(native, value);
        Set(nameof(native.Schema32Fixture), true);
        Set(nameof(native.ProtocolEpoch), epoch);
        Set(nameof(native.PositionId), id);
        Set(nameof(native.ContractId), 17L);
        Set(nameof(native.ObjectId), 18L);
        Set(nameof(native.SystemId), 19L);
        foreach (var column in new[] { nameof(native.Name), nameof(native.Unit), nameof(native.Form), nameof(native.CatalogId) })
            Set(column, SqlWriteValue.From(null));
        return field == SqlProcurementField.Stage
            ? new(native, 10000 + id, field, SqlWriteValue.From(id == 1 ? "ordered" : "invoice"), SqlWriteValue.From("buy"))
            : new(native, 10000 + id, field, SqlWriteValue.From(id == 1 ? null : new DateTime(2026, 12, 24)), null);
    }

    [Theory]
    [InlineData(SqlProcurementField.Stage,"paid")]
    [InlineData(SqlProcurementField.DueDate,"25.12.2026")]
    [InlineData(SqlProcurementField.DueDate,"")]
    public void TwoReviewedRowsKeepOneExistingIntentAndRestoreBothNativeValues(SqlProcurementField field,string input)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var originals = new long[]{1,2501}.Select(id => Original(epoch, id, field)).ToArray();
        var scope = SqlServerProcurement.BuyEditScope.For(originals.Select(o =>
            new SqlServerProcurement.BuyRow(o.PositionId,"Раздел","Материал","шт",1,1,"","","","",null,"","","",
                null,null,"","",false,0,0,false,false,[]) { ProcurementId=o.ProcurementId }));
        Assert.NotNull(scope);
        Assert.All(originals,o=>Assert.True(scope!.Includes(o.PositionId,o.ProcurementId)));
        Assert.False(scope!.Includes(2501,12502));

        var operation = Guid.NewGuid();
        var command = SqlProcurementFieldCommand.CreateOwnedSchema32Group("abcdef0123456789abcdef0123456789",
            originals, operation, session, originals.ToDictionary(o=>o.PositionId,_=>input),
            new DateTime(2026,12,17),Guid.NewGuid());
        var prepared = SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.Equal(operation,prepared.Intent.OperationId);
        Assert.NotNull(prepared.Intent.AtomicGroupId);
        var column = field == SqlProcurementField.Stage ? "stage" : "due_date";
        foreach (var original in originals)
        {
            var change = Assert.Single(prepared.Intent.Changes,c=>c.Target.Id==original.ProcurementId && c.Target.Field==column);
            Assert.Equal(original.Value,change.Expected);
            Assert.Equal(field==SqlProcurementField.Stage ? "paid" : input=="" ? null : new DateTime(2026,12,25),change.Desired.Value);
        }
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session,ack,Guid.NewGuid());
        foreach (var original in originals)
            Assert.Equal(original.Value,
                Assert.Single(undo.Intent.Changes,c=>c.Target.Id==original.ProcurementId&&c.Target.Field==column).Desired);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewedSupplierSelectionKeepsOneExactAssignmentAndInverse(bool clear)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        const string nonce = "abcdef0123456789abcdef0123456789";
        var first = Original(epoch, 1, SqlProcurementField.DueDate).Identity;
        var last = Original(epoch, 2501, SqlProcurementField.DueDate).Identity;
        SqlProcurementFieldOriginal[] originals = [
            new(first, 10001, SqlProcurementField.Supplier, SqlWriteValue.From(null), SqlWriteValue.From("buy")),
            new(last, 12501, SqlProcurementField.Supplier, SqlWriteValue.From(41L), SqlWriteValue.From("shop"), "Цех старый  ")
        ];
        SqlServerProcurement.BuyRow ScreenRow(long id) =>
            new(id,"Раздел","Материал","шт",1,1,"","","","",null,"","","",
                null,null,"","",false,0,0,false,false,[]) { ProcurementId=10000+id };
        var screen = Enumerable.Range(1, 2501).Select(i => ScreenRow(i)).ToArray();
        Assert.Null(SqlServerProcurement.BuyEditScope.For(screen));
        var reviewed = SqlServerProcurement.BuyEditScope.For([screen[0], screen[^1]])!;
        Assert.All(originals, o => Assert.True(reviewed.Includes(o.PositionId, o.ProcurementId)));
        Assert.False(reviewed.Includes(2, 10002));
        Assert.False(reviewed.Includes(2501, 12502));
        var choice = clear ? null : new SqlSupplierChoice(42, "Поставщик  ", epoch);
        var command = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce, originals, Guid.NewGuid(),
            session, choice, Guid.NewGuid());
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.NotNull(prepared.Intent.AtomicGroupId);
        Assert.Equal(4, prepared.Intent.Changes.Count);
        foreach (var original in originals)
        {
            var id = original.ProcurementId;
            var supplier = Assert.Single(prepared.Intent.Changes, c => c.Target.Id == id && c.Target.Field == "supplier_id");
            var source = Assert.Single(prepared.Intent.Changes, c => c.Target.Id == id && c.Target.Field == "source");
            Assert.Equal(original.Value, supplier.Expected);
            Assert.Equal(SqlWriteValue.From(choice?.Id), supplier.Desired);
            Assert.Equal(original.Companion, source.Expected);
            Assert.Equal(clear ? original.Companion : SqlWriteValue.From("buy"), source.Desired);
        }
        SqlWriteExecutionResult Confirm(SqlProcurementFieldCommand wrote) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(wrote.Intent, wrote.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.All(undo.AdvanceConfirmed(session, Confirm(undo)), row =>
            Assert.True(row.SameEvidence(originals.Single(o => o.PositionId == row.PositionId))));
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Fact]
    public void ReviewedSupplierButtonAndContextMenuReuseTheGuardedWholeSelection()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.Navigation.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var nav = File.ReadAllText(Path.Combine(app,"ProcurementPane.Navigation.cs"));
        var scoped = File.ReadAllText(Path.Combine(app,"ProcurementPane.ScopedCells.cs"));
        Assert.Contains("TryGetScopedBulkField(selected, SqlProcurementField.Supplier, out originals)", scoped);
        Assert.DoesNotContain("basis.ReviewedRows is not null && selected.Length != 1", scoped);
        Assert.Contains("IsCurrent(SqlProcurementField.Supplier, suppliers)", nav);
        Assert.Contains("reviewed is not null && !reviewed.Includes(original.PositionId, original.ProcurementId)", nav);
        Assert.Contains("selected[i].SnapshotRow?.ProcurementId != original.ProcurementId", nav);
        Assert.Contains("owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this))", nav);
        Assert.Contains("originals.SequenceEqual(current)", scoped);
        Assert.Contains("SubmitScopedBuyCommand(command, basis, reviewedEdit: true)", scoped);
        Assert.Contains("SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce, originals", scoped);
    }

    [Fact]
    public void ReviewedTransportDoesNotGrantExtraDomains()
    {
        var epoch = Guid.NewGuid();
        var fitted = Enumerable.Range(1,250).Select(i=>Original(epoch,i,SqlProcurementField.DueDate)).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.CreateOwnedSchema32Group(
            "abcdef0123456789abcdef0123456789",fitted,Guid.NewGuid(),Guid.NewGuid(),
            fitted.ToDictionary(o=>o.PositionId,_=>"25.12.2026"),new DateTime(2026,12,17),Guid.NewGuid()));
    }

    [Fact]
    public void ReviewedAdmissionRequiresExactMembershipAndOnlyTheScalarMenuUsesIt()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.Navigation.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var nav = File.ReadAllText(Path.Combine(app,"ProcurementPane.Navigation.cs"));
        Assert.Contains("if (reviewed is not null && (!basis.WriteScope || HasUnsubmittedBuyDetails() ||\n" +
            "            field is not (SqlProcurementField.Stage or SqlProcurementField.DueDate or SqlProcurementField.Supplier)))",
            nav.ReplaceLineEndings("\n"));
        Assert.Contains("reviewed.Includes(original.PositionId, original.ProcurementId)",nav);
        Assert.Contains("selected[i].SnapshotRow?.ProcurementId != original.ProcurementId",nav);
        Assert.Contains("visit == _controlExportVisibilityGeneration",nav);
        Assert.Contains("originals.SequenceEqual(current)",nav);
        Assert.Contains("SubmitScopedBuyCommand(command, basis, reviewedEdit: true)",nav);
        Assert.Contains("new PromptDialog(\"Ожидаем поставку\"",nav);
        Assert.DoesNotContain("ExecutePrepared",nav);
        var scoped = File.ReadAllText(Path.Combine(app,"ProcurementPane.ScopedCells.cs"));
        Assert.Contains("basis.ReviewedRows is not null && !reviewedEdit && historySource?.ReviewedRows is null",scoped);
        Assert.Single(scoped.Split("queue.EnqueueScoped(pending.Command, reservation)",StringSplitOptions.None).Skip(1));
    }
}
