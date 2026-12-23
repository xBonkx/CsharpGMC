using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedPaddedCatalogRenameTests
{
    private static SqlCatalogRenameCommand.Basis Source() => new(Guid.NewGuid().ToString("N"),
        new(Guid.NewGuid(),8,4,9),new(27,"лист|шт","  Лист ","шт",2,new string('A',64)));

    [Theory]
    [InlineData("  Новое имя ","шт","Новое имя")]
    [InlineData("Лист","кг","  Лист ")]
    public void ConfirmedOwnInverseRestoresTheExactNativeName(string input,string unit,string expected)
    {
        var basis=Source();
        var session=Guid.NewGuid();
        var command=new SqlCatalogRenameCommand(basis,input,unit,Guid.NewGuid(),session);
        Assert.Equal(expected,command.Desired.Name);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>
            new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var after=basis with { Item=command.Desired };
        Assert.Equal(basis.Item,command.Inverse(session,ack,after).Desired);
        Assert.Throws<SqlWriteDependencyException>(()=>command.Inverse(session,ack,
            after with { Item=after.Item with { Name=after.Item.Name+" " } }));
        Assert.Throws<SqlWriteDependencyException>(()=>command.Inverse(session,ack,
            after with { Item=after.Item with { Links=new string('B',64) } }));
    }

    [Theory]
    [InlineData("Новое имя","шт","Новое имя"," шт ","новое имя|шт")]
    [InlineData("Лист"," кг ","  Лист ","кг","лист|кг")]
    public void ModalEditsOneFieldPreservingTheOtherNativeFieldAndConfirmedOwnUndo(
        string name,string unit,string desiredName,string desiredUnit,string key)
    {
        var original=Source();
        var basis=original with { Item=original.Item with { Unit=" шт " } };
        var session=Guid.NewGuid();
        Assert.Null(SqlCatalogRenameCommand.FromEditor(basis,"Лист","шт",Guid.NewGuid(),session));
        var command=Assert.IsType<SqlCatalogRenameCommand>(
            SqlCatalogRenameCommand.FromEditor(basis,name,unit,Guid.NewGuid(),session));
        Assert.Equal(basis.Item with { Name=desiredName,Unit=desiredUnit,Key=key },command.Desired);
        var unitChange=Assert.Single(command.Intent.Changes,c=>c.Target.Field=="unit");
        Assert.Equal(" шт ",unitChange.Expected.Value);
        Assert.Equal(desiredUnit,unitChange.Desired.Value);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>
            new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var after=basis with { Item=command.Desired };
        Assert.Equal(basis.Item,command.Inverse(session,ack,after).Desired);
        Assert.Throws<SqlWriteDependencyException>(()=>command.Inverse(session,ack,
            after with { Item=after.Item with { Unit=desiredUnit+" " } }));
        Assert.Throws<InvalidOperationException>(()=>command.Inverse(Guid.NewGuid(),ack,after));
    }

    [Fact]
    public void NativePaddingDoesNotTurnAnUnchangedInputIntoAWriteOrAdmitAmbiguousOrigins()
    {
        var basis=Source();
        var session=Guid.NewGuid();
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogRenameCommand(basis,"Лист","шт",Guid.NewGuid(),session));
        foreach(var invalid in new[]{basis.Item with {Name="   ",Key="|шт"},basis.Item with {Name="\tЛист "},
            basis.Item with {Key="другая|шт"},basis.Item with {Unit="шт\t"},basis.Item with {Unit="   ",Key="лист|"}})
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogRenameCommand(basis with { Item=invalid },
                "Иное","шт",Guid.NewGuid(),session));
    }
}
