using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCompanyDeleteCommandTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid(),operation=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private static SqlCompanyContactCommand.NativeRow Row()=>new(42,"ООО",null," e-mail ",new string('A',64));
    private SqlCompanyDeleteCommand Command(SqlCompanyContactCommand.NativeRow row)=>
        new(new(nonce,floor,row),operation,session);

    [Fact]
    public void IrreversibleDeletionComparesEveryNativeFieldAndOwnsTheCompanyIdentity()
    {
        var row=Row();
        var command=Command(row);
        command.RequireCurrent(row with {});
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(null));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(row with { Phone="" }));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(row with { Email="e-mail" }));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(row with { OwnerDigest=new string('B',64) }));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(row with { Id=43 }));
        Assert.NotEqual(command.Intent.RequestFingerprint,Command(row with { Phone="" }).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint,Command(row with { OwnerDigest=new string('B',64) }).Intent.RequestFingerprint);
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Company,42,"company_delete"),change.Target);
        Assert.Null(change.Desired.Value);
        Assert.Equal(new SqlWriteScopeRequest(new(SqlWriteEntity.Company,42,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
            Assert.Single(command.PrepareScope(command.Intent).Requests));
        var receipt=new SqlWriteReceipt(command.Intent,[new(change.Target,change.Expected,change.Desired)]);
        Assert.Null(receipt.GeneratedIdentity);
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        Assert.Same(receipt,SqlWriteReceipt.RequireConfirmed(session,command.Intent,confirmed));
        Assert.Throws<InvalidOperationException>(()=>SqlWriteReceipt.RequireConfirmed(Guid.NewGuid(),command.Intent,confirmed));
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,command.Intent,schema32FixtureNonce:nonce);
        Assert.Contains("CONVERT(varbinary(128),@manifestCompanyDeleteKind)",entry.CommandText);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)",entry.CommandText);
    }

    [Fact]
    public void SameLegacyDeleteAndFinalReceiptUseExactAddressedAbsenceWithoutUndo()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlCompanyDeleteCommand.cs"));
        Assert.Contains("ReadProof(conn,tx,requireIndexes:true)",source);
        Assert.Contains("RequireCurrent(SqlCompanyContactCommand.ReadNativeLocked(conn,tx,Original.Item.Id))",source);
        Assert.Contains("ApplyCompanyDelete(conn,tx,Original.Item.Id,()=>",source);
        Assert.Contains("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",source);
        Assert.DoesNotContain("CreateInverse",source);
        Assert.DoesNotContain("CheckRevision",source);
        var writer=File.ReadAllText(Path.Combine(db,"SqlServerWorkspaceReferenceWrites.cs"));
        var apply=writer.Split("internal static void ApplyCompanyDelete(")[1].Split("public static long SaveTag(")[0];
        var first=apply.IndexOf("RequireDeletionAbsence(conn,tx,references,id)",StringComparison.Ordinal);
        var delete=apply.IndexOf("DELETE dbo.companies OUTPUT DELETED.id INTO @removed WHERE id=@id",StringComparison.Ordinal);
        var predicate=apply.IndexOf("DeletionPresencePredicate(references)",StringComparison.Ordinal);
        var write=apply.IndexOf("SqlDmlCount.Execute(cmd, postcondition)",StringComparison.Ordinal);
        var journal=apply.IndexOf("afterWrite();",StringComparison.Ordinal);
        var after=apply.IndexOf("SELECT @id WHERE NOT (",StringComparison.Ordinal);
        Assert.True(first>=0 && first<delete && delete<predicate && predicate<write && write<journal && journal<after);
        Assert.Contains("""absenceFailure + ");" """.TrimEnd(),apply);
        Assert.DoesNotContain("UPDATE dbo.contracts",apply);
        Assert.DoesNotContain("UPDATE dbo.agreements",apply);
        var ui=File.ReadAllText(Path.Combine(app,"CompanyWindow.ScopedContacts.cs"));
        Assert.Contains("ConfirmCompanyDeletion(item)",ui);
        Assert.Contains("!ReferenceEquals(current.Item,basis.Item)",ui);
        Assert.Contains("matches=!fresh.Rows.Any(x=>x.Id==deletion.Original.Item.Id)",ui);
        Assert.Contains("var own=matches&&pending.Command is not null?pending:null;",ui);
        Assert.Contains("_contactUndo=pending.Undo?null:own;",ui);
        Assert.Contains("_contactRedo=pending.Undo?own:null;",ui);
        Assert.Contains("if(undo&&redo || delete&&history) return;",ui);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_contactSession,own.Intent,ack) && command.Matches(basis!)",ui);
        var install=File.ReadAllText(Path.Combine(db,"SqlRuntimeInstaller.cs"));
        Assert.Contains("SqlCompanyDeleteCommand.EnsureRequiredRanges(conn,tx,contactShapeProven:true)",install);
        Assert.Contains("kind!=SqlCompanyDeleteCommand.FixtureKind || companyDeleteReady",install);
    }
}
