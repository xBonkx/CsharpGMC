using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActConfirmedOverrunTests
{
    private static readonly string Nonce=Guid.NewGuid().ToString("N");
    private static readonly Guid Session=Guid.NewGuid();
    private const long Position=31;
    private static SqlActQuantityCommand.Original Basis(double existing=1d,bool signed=false,string form="",string formula="")
    {
        var day=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v","MAIN",form,"1",
            day,day,day,"sum","main",null,"",null,signed);
        var header=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(
            BindingFlags.Instance|BindingFlags.NonPublic).Single().Invoke(
            [scope,10L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),true,Array.Empty<SqlWriteValue>(),null,null]);
        return new(header,[new(10,Position,3,SqlWriteValue.From(existing),SqlWriteValue.From(4d),
                SqlWriteValue.From(12d),SqlWriteValue.From(3d),formula)],
            [new(71,11,Position,SqlWriteValue.From(1.75d))]);
    }
    private static SqlActQuantityCommand Make(SqlActQuantityCommand.Original basis,decimal amount,bool confirmed=false) =>
        SqlActQuantityCommand.CreateOwnedSchema32(Nonce,basis,Guid.NewGuid(),Session,
            new Dictionary<long,decimal>{{Position,amount}},allowConfirmedOverrun:confirmed);
    private static SqlWriteExecutionResult Confirmed(SqlActQuantityCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
    private static bool HasApproval(SqlActQuantityCommand command) =>
        command.Intent.Expectations.Any(x=>x.Target.Field=="confirmed_quantity_overrun");

    [Fact]
    public void ActualPositiveOverrunNeedsExplicitConfirmationAndExactWriterProof()
    {
        var basis=Basis();
        Assert.True(SqlActQuantityCommand.TryGetConfirmedOverrun(basis,Position,213m,out var remaining));
        Assert.Equal(2.25m,remaining);
        Assert.Throws<ArgumentOutOfRangeException>(()=>Make(basis,213m));
        var approved=Make(basis,213m,confirmed:true);
        Assert.True(HasApproval(approved));
        Assert.True(approved.RequiresTerminalGraph);
        Assert.True(approved.AllowsBatchOverrun(basis,Position,213m));
        Assert.False(approved.AllowsBatchOverrun(basis,Position,214m));
        Assert.False(approved.AllowsBatchOverrun(basis with {OtherLines=[basis.OtherLines[0] with {LineId=72}]},Position,213m));
        Assert.False(approved.AllowsBatchOverrun(basis with {Rows=[basis.Rows[0] with {HistoricalPrice=13d}]},Position,213m));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(basis,2.25m,confirmed:true));
    }

    [Fact]
    public void OwnUndoAndRedoCarryTheExactApprovedValueAndCannotSwitchPeers()
    {
        var basis=Basis();
        var forward=Make(basis,213m,confirmed:true);
        var undo=forward.CreateInverse(Session,Confirmed(forward),Guid.NewGuid());
        Assert.False(HasApproval(undo));
        Assert.Equal(1d,undo.Intent.Changes.Single(c=>c.Target==basis.Rows[0].Target).Desired.Value);
        var redo=undo.CreateInverse(Session,Confirmed(undo),Guid.NewGuid());
        Assert.True(HasApproval(redo));
        Assert.True(redo.AllowsBatchOverrun(basis,Position,213m));
        Assert.False(redo.AllowsBatchOverrun(basis with {OtherLines=[basis.OtherLines[0] with {Quantity=SqlWriteValue.From(1.8d)}]},Position,213m));
        Assert.Throws<InvalidOperationException>(()=>forward.CreateInverse(Guid.NewGuid(),Confirmed(forward),Guid.NewGuid()));
    }

    [Fact]
    public void ExistingOverrunCanBeReducedButNewGrowthStillRequiresConfirmation()
    {
        var basis=Basis(213d);
        Assert.False(SqlActQuantityCommand.TryGetConfirmedOverrun(basis,Position,100m,out _));
        var reduction=Make(basis,100m);
        Assert.False(HasApproval(reduction));
        Assert.Throws<ArgumentOutOfRangeException>(()=>Make(basis,214m));
        var restore=reduction.CreateInverse(Session,Confirmed(reduction),Guid.NewGuid());
        Assert.True(HasApproval(restore));
        Assert.True(restore.AllowsBatchOverrun(basis with {Rows=[basis.Rows[0] with {Quantity=SqlWriteValue.From(100d)}]},Position,213m));
    }

    [Fact]
    public void NoConfirmationForSpecialSignedFormulaLinkedOrGroupEdit()
    {
        var basis=Basis();
        foreach(var unsupported in new[] {Basis(signed:true),Basis(form:"special"),Basis(formula:"@32"),
            basis with {AllowChildStage=true},basis with {FullFormulaScope=true},
            basis with {OtherLines=[basis.OtherLines[0] with {Formula=SqlWriteValue.From("@32")}]} })
            Assert.False(SqlActQuantityCommand.TryGetConfirmedOverrun(unsupported,Position,213m,out _));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActQuantityCommand.CreateOwnedSchema32(Nonce,basis,
            Guid.NewGuid(),Session,new Dictionary<long,decimal>{{Position,213m}},Guid.NewGuid(),allowConfirmedOverrun:true));
    }
}
