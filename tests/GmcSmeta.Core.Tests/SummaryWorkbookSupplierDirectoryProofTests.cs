using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryWorkbookSupplierDirectoryProofTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";

    [Fact]
    public void EarlierExactSameNameCreatedDirectoryCanAdvanceOnlyAnotherOwnedAbsentKey()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();
        var name="New supplier";
        var first=SqlMaterialSupplierCreateCommand.CreateSummary(Nonce,Root(11),4,null,name,operation,session);
        var second=SqlMaterialSupplierCreateCommand.CreateSummary(Nonce,Root(27),4,null,name,operation,session);
        var firstPart=Assert.IsAssignableFrom<ISqlSummaryWorkbookDirectoryPart>(first.AsWorkbookPart());
        Assert.Equal(name,firstPart.RequestedDirectoryName);
        var supplier=new SqlServerSuppliers.Identity(55,name);
        var own=Receipt(first,new(100,new DateTime(123456),"operator",supplier));
        var earlier=Assert.IsType<SqlSummaryWorkbookSupplierDirectoryProof>(firstPart.ResolveDirectoryProof(own));
        Assert.Equal(supplier,earlier.Supplier);
        Assert.Equal(first.Intent.RequestFingerprint,earlier.Fingerprint);
        Assert.True(second.MatchesEarlierDirectoryProof(earlier,null));
        Assert.True(second.MatchesEarlierDirectoryProof(earlier,supplier));
        Assert.False(first.MatchesEarlierDirectoryProof(earlier,null));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier,new SqlServerSuppliers.Identity(56,name)));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier with {RequestedName="new supplier"},null));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier with {Supplier=new(55,"Other spelling")},null));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier with {PositionId=27},null));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier with {OperationId=Guid.NewGuid()},null));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier with {Session=Guid.NewGuid()},null));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier with {Epoch=Guid.NewGuid()},null));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier with {Nonce="11111111111111111111111111111111"},null));
        Assert.False(second.MatchesEarlierDirectoryProof(earlier with {Fingerprint=second.Intent.RequestFingerprint},null));
        var unrelated=Receipt(second,new(101,new DateTime(123456),"operator",supplier));
        Assert.Throws<InvalidDataException>(()=>firstPart.ResolveDirectoryProof(unrelated));

        SqlMaterialSupplierAbsence Root(long id) =>
            new(1,id,epoch,8,9,null,$"Pipe {id}","m",false,null,null){OrdinaryRootForm="kp"};
    }

    [Fact]
    public void RetainedNewNameSharesOnlyItsOwnActualDirectoryAndNotHistoricOrKnownKey()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();
        var row=ScopedSummarySupplierSelectionTests.Original(epoch,2,33,"buy");
        var retained=new SqlSummaryWorkbookRetainedProcurement(row.PositionId,row.ProcurementId,new SqlServerSuppliers.Identity(33,row.SupplierName!),
            new DateTime(123456),"before",new string('A',64));
        var name="Supplier to create";
        var command=SqlMaterialSupplierCreateCommand.ReassignSummaryForWorkbook(Nonce,row,retained,null,name,operation,session);
        var part=Assert.IsAssignableFrom<ISqlSummaryWorkbookDirectoryPart>(command.AsWorkbookPart());
        var supplier=new SqlServerSuppliers.Identity(55,name);
        var own=Receipt(command,new(row.ProcurementId,new DateTime(123457),"after",supplier));
        var directory=Assert.IsType<SqlSummaryWorkbookSupplierDirectoryProof>(part.ResolveDirectoryProof(own));
        Assert.Equal(supplier,directory.Supplier);
        var absence=new SqlMaterialSupplierAbsence(1,11,epoch,8,9,null,"Pipe","m",false,null,null){OrdinaryRootForm="kp"};
        var first=SqlMaterialSupplierCreateCommand.CreateSummary(Nonce,absence,4,null,name,operation,session);
        Assert.True(first.MatchesEarlierDirectoryProof(directory,null));
        var known=SqlMaterialSupplierCreateCommand.CreateSummary(Nonce,absence,4,new SqlSupplierChoice(55,name,epoch),
            name,operation,session);
        Assert.Null(Assert.IsAssignableFrom<ISqlSummaryWorkbookDirectoryPart>(known.AsWorkbookPart()).RequestedDirectoryName);
        Assert.False(known.MatchesEarlierDirectoryProof(directory,null));
        var forward=Receipt(first,new(100,new DateTime(123458),"first",supplier));
        var inverse=first.AsWorkbookPart().CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,forward),Guid.NewGuid());
        Assert.Null(Assert.IsAssignableFrom<ISqlSummaryWorkbookDirectoryPart>(inverse).RequestedDirectoryName);
    }

    private static SqlWriteReceipt Receipt(SqlMaterialSupplierCreateCommand command,SqlMaterialSupplierCreateCommand.CreatedProof proof) =>
        new(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
        {GeneratedIdentity=command.EncodeProof(command.Intent,proof)};
}
