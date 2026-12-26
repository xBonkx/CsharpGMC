using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMixedSummaryWorkbookTests
{
    [Fact]
    public void TextQuantitySaleAndExistingSupplierHaveOneScopeReceiptAndExactHistory()
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var group=Guid.NewGuid();
        var name=new SqlMixedCellWriteCommand.NoteEdit(Row(epoch,11).WithProjectedIdentityText("name"),"Труба другая");
        var unit=new SqlMixedCellWriteCommand.NoteEdit(Row(epoch,12).WithProjectedIdentityText("unit"),"шт");
        var qty=new SqlMixedCellWriteCommand.SummaryNumberEdit(new(Row(epoch,13),SqlPositionNumericField.Quantity,V(2d),V(null)),"3");
        var price=new SqlMixedCellWriteCommand.SummaryNumberEdit(new(Row(epoch,14),SqlPositionNumericField.SalePrice,V(15d),V(null)),"18");
        var supplier=new SqlSupplierChoice(55,"Новый",epoch);
        SqlProcurementFieldOriginal Purchase(long id)=>new(Row(epoch,id,catalog:4),100+id,SqlProcurementField.Supplier,V(53L),V("buy"),"Прежний",materialSupplier:true);
        SqlMixedCellWriteCommand Make(SqlMixedCellWriteCommand.NoteEdit[] text,SqlMixedCellWriteCommand.SummaryNumberEdit[] numbers,
            SqlProcurementFieldOriginal[] procurements)=>SqlMixedCellWriteCommand.CreateOwnedSummaryWorkbook(nonce,Guid.NewGuid(),session,group,text,numbers,procurements,supplier);
        var command=Make([name,unit],[qty,price],[Purchase(15)]);
        Assert.True(command.IsOwnedSummaryWorkbook);
        Assert.Equal(group,command.Intent.AtomicGroupId);
        Assert.Equal(8,command.Intent.Changes.Count); // two text, two scalars + two formula keys, supplier + source
        Assert.Equal(new[]{SqlSchema32NoteCommand.CommandKind,SqlProcurementFieldCommand.FixtureKind,SqlPurchasePriceKeyCommand.FixtureKind}.Order(),
            command.RequiredKinds.Order());
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.True(prepared.DomainScope.TryGetMode(new(SqlWriteEntity.Contract,1,SqlWriteScopeRole.Membership),out var mode));
        Assert.Equal(SqlWriteLockMode.Exclusive,mode);
        foreach(var change in command.Intent.Changes)
        {
            Assert.True(prepared.DomainScope.TryGetMode(new(change.Target.Entity,change.Target.Id,SqlWriteScopeRole.Field,change.Target.Field),out mode));
            Assert.Equal(SqlWriteLockMode.Exclusive,mode);
        }
        SqlWriteExecutionResult Confirm(SqlMixedCellWriteCommand item)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(item.Intent,item.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var confirmed=Confirm(command);
        var undo=command.CreateInverse(session,confirmed,Guid.NewGuid());
        var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        Assert.True(undo.IsOwnedSummaryWorkbook);
        Assert.True(redo.IsOwnedSummaryWorkbook);
        Assert.Equal(command.Intent.Changes.ToArray(),redo.Intent.Changes.ToArray());
        Assert.Equal(command.Intent.Expectations.ToArray(),redo.Intent.Expectations.ToArray());
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),confirmed,Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>Make([name],[qty],[Purchase(11)]));
        Assert.Throws<SqlWriteDependencyException>(()=>Make([name with {Original=Row(epoch,11,catalog:7).WithProjectedIdentityText("name")}],[qty],[Purchase(15)]));
        Assert.Throws<SqlWriteDependencyException>(()=>Make([name],[qty with {Original=new(Row(epoch,13),SqlPositionNumericField.Quantity,V(2d),V("3+4"))}],[Purchase(15)]));
    }

    [Fact]
    public void MixedWorkbookUsesCommonPostCommitReadbackAndDedicatedUndo()
    {
        var app=AppResourceSource.AppDirectory();
        var source=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedDiscount.cs"));
        Assert.Contains("workbook.ReadOwnedSummaryReceiptValues(conn,tx,_contractId,nonce,cursor.ProtocolEpoch,literalSession,workbookAck.Receipt,ct)",source);
        Assert.Contains("workbook.RequiredKinds.All(enabled.Contains)",source);
        Assert.Contains("pending.Command.Adapter is SqlMixedCellWriteCommand {IsOwnedSummaryWorkbook:true} ||",source);
        Assert.Contains("TryRunScopedSummaryWorkbookHistoryAsync(undo, previous)",source);
        var ui=File.ReadAllText(Path.Combine(app,"EstimateView.SummaryWorkbookExchange.cs"));
        Assert.Contains("command.CreateInverse(session,previous.Result,Guid.NewGuid())",ui);
        Assert.Contains("SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(inverse.Intent,inverse)",ui);
    }

    [Fact]
    public void SameRowWorkCostAndWorkSellUseOnlyDisjointLiteralScopes()
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();var group=Guid.NewGuid();
        var id=31L;
        SqlSummaryWorkbookPart Part(SqlPositionNumericField field,string input)=>SqlServerSummaryExcel.PrepareWorkbookWorkPart(
            nonce,1,operation,session,group,field,[new(Row(epoch,id),field,V(2d),V(null))],
            new Dictionary<long,string>{{id,input}});
        var cost=Part(SqlPositionNumericField.WorkCost,"3");
        var sell=Part(SqlPositionNumericField.WorkSell,"5");
        Assert.False(cost.Scope.ConflictsWith(sell.Scope));
        var forward=SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,[cost,sell]);
        var reverse=SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,[sell,cost]);
        Assert.Equal(forward.Intent.RequestFingerprint,reverse.Intent.RequestFingerprint);
        Assert.Equal(2,forward.Intent.Changes.Count);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,[cost,cost]));
    }

    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlNoteWriteBaseline Row(Guid epoch,long id,long? catalog=null)
    {
        using var table=new DataTable();
        foreach(var (name,type) in new (string,Type)[]{("epoch",typeof(Guid)),("system",typeof(long)),("obj",typeof(long)),
            ("name",typeof(string)),("unit",typeof(string)),("catalog",typeof(long)),("note",typeof(string)),
            ("contract",typeof(string)),("systemname",typeof(string)),("form",typeof(string))})table.Columns.Add(name,type);
        table.Rows.Add(epoch,8L,9L,"Труба "+id,"м",catalog.HasValue?(object)catalog.Value:DBNull.Value,"","КП","Система","kp");
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        return new(reader,1,id,schema32Fixture:true);
    }
}
