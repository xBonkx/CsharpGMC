using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCompanyContactCommandTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);

    private static SqlCompanyContactCommand.NativeRow Row(string? phone=null,string? email="before",
        double? vat=19.125000000000004,string legal="Организация ",byte[]? logo=null)
    {
        using var table=new DataTable();
        Type[] types=[typeof(long),typeof(string),typeof(string),typeof(string),typeof(string),typeof(string),
            typeof(double),typeof(string),typeof(string),typeof(string),typeof(int)];
        for(var i=0;i<types.Length;i++) table.Columns.Add("c"+i,types[i]);
        table.Rows.Add(42L,"Организация","Адрес","ИНН",(object?)phone??DBNull.Value,(object?)email??DBNull.Value,
            (object?)vat??DBNull.Value,legal,"Директор","Иванов",3);
        using var reader=table.CreateDataReader();
        Assert.True(reader.Read());
        return Assert.IsType<SqlCompanyContactCommand.NativeRow>(SqlCompanyContactCommand.CaptureNative(reader,logo));
    }
    private SqlCompanyContactCommand.Basis Source(SqlCompanyContactCommand.NativeRow row)=>new(nonce,floor,row);
    private static SqlWriteExecutionResult Confirm(SqlCompanyContactCommand command)=>new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Fact]
    public void ContactReceiptUsesActualCompanyIdentityAndPreservesConcurrentIndependentContact()
    {
        var before=Row();
        var basis=Source(before);
        Assert.Null(SqlCompanyContactCommand.FromEditor(basis,"","before",Guid.NewGuid(),session));
        var command=Assert.IsType<SqlCompanyContactCommand>(
            SqlCompanyContactCommand.FromEditor(basis,"+7 123 ","before",Guid.NewGuid(),session));
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Company,42,"phone"),change.Target);
        Assert.Equal(15,(int)change.Target.Entity);
        Assert.Null(change.Expected.Value);
        Assert.Equal("+7 123 ",change.Desired.Value);
        var scope=command.PrepareScope(command.Intent);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Company,42,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),scope.Requests);
        Assert.Contains(SqlPlainPositionRead.FieldScope(change.Target,SqlWriteLockMode.Exclusive),scope.Requests);
        Assert.Equal(2,scope.Requests.Count);
        var peer=Row(email:"colleague");
        command.RequireCurrent(peer);
        var result=command.ExpectedResult(peer);
        Assert.Equal("colleague",result.Email);
        Assert.Equal("+7 123 ",result.Phone);
        Assert.Equal(before.OwnerDigest,result.OwnerDigest);
        var confirmed=Confirm(command);
        var receipt=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(confirmed.Receipt!),command.Intent);
        var message=SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(receipt,floor.ProtocolEpoch),
            receipt.OperationId,receipt.ClientSessionId,floor.ProtocolEpoch,receipt.RequestFingerprint,14);
        Assert.Equal(change.Target,Assert.Single(message.Targets)); // No fake Object/Agreement address.
        var after=basis with { Item=result };
        Assert.True(command.Matches(after));
        var inverse=command.Inverse(session,confirmed,after);
        Assert.Null(Assert.Single(inverse.Intent.Changes).Desired.Value);
        Assert.Equal(peer,inverse.ExpectedResult(result));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(Row(phone:"peer")));
        Assert.False(command.Matches(after with { Item=result with { Phone="peer" } }));
        Assert.Throws<InvalidOperationException>(()=>command.Inverse(Guid.NewGuid(),confirmed,after));
    }

    [Fact]
    public void RedoIsNewOwnInverseAndKeepsIndependentContactAndExactLegalOwner()
    {
        var before=Row(phone:null,email:"before",logo:[1,2,3]);
        var forward=Assert.IsType<SqlCompanyContactCommand>(
            SqlCompanyContactCommand.FromEditor(Source(before),"new phone","before",Guid.NewGuid(),session));
        var after=forward.ExpectedResult(before with {Email="peer one"});
        var undo=forward.Inverse(session,Confirm(forward),Source(after));
        var restored=undo.ExpectedResult(after with {Email="peer two"});
        Assert.Null(restored.Phone);
        Assert.Equal("peer two",restored.Email);
        var receipt=Confirm(undo);
        var redo=undo.Inverse(session,receipt,Source(restored));
        Assert.Equal(forward.Intent.AtomicGroupId,redo.Intent.AtomicGroupId);
        Assert.NotEqual(forward.Intent.OperationId,redo.Intent.OperationId);
        Assert.NotEqual(undo.Intent.OperationId,redo.Intent.OperationId);
        Assert.Equal(session,redo.Intent.ClientSessionId);
        var changed=Assert.Single(redo.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Company,42,"phone"),changed.Target);
        Assert.Null(changed.Expected.Value);
        Assert.Equal("new phone",changed.Desired.Value);
        var again=redo.ExpectedResult(restored with {Email="peer three"});
        Assert.Equal("peer three",again.Email);
        Assert.Equal("new phone",again.Phone);
        Assert.Equal(before.OwnerDigest,again.OwnerDigest);
        Assert.Throws<InvalidOperationException>(()=>undo.Inverse(Guid.NewGuid(),receipt,Source(restored)));
        Assert.Throws<InvalidOperationException>(()=>undo.Inverse(session,Confirm(forward),Source(restored)));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.Inverse(session,receipt,Source(restored with {Phone="foreign"})));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.Inverse(session,receipt,Source(Row(phone:null,logo:[1,2,4]))));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.Inverse(session,receipt,Source(Row(phone:null,legal:"changed",logo:[1,2,3]))));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.Inverse(session,receipt,Source(restored) with {Nonce=Guid.NewGuid().ToString("N")}));
    }

    [Fact]
    public void ExactNativeVatLegalTextAndLogoAreIndependentOfDisplayOrContactFields()
    {
        var before=Row(phone:null,email:null,logo:[1,2,3]);
        Assert.Equal(before.OwnerDigest,Row(phone:"a",email:"b",logo:[1,2,3]).OwnerDigest);
        Assert.NotEqual(before.OwnerDigest,Row(phone:null,email:null,logo:[1,2,4]).OwnerDigest);
        Assert.NotEqual(before.OwnerDigest,Row(vat:19.125,logo:[1,2,3]).OwnerDigest);
        Assert.NotEqual(before.OwnerDigest,Row(vat:null,logo:[1,2,3]).OwnerDigest);
        Assert.NotEqual(before.OwnerDigest,Row(legal:"Организация",logo:[1,2,3]).OwnerDigest);
        var command=Assert.IsType<SqlCompanyContactCommand>(
            SqlCompanyContactCommand.FromEditor(Source(before),"new","new@example.org",Guid.NewGuid(),session));
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(Row(email:"peer",logo:[1,2,3])));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(Row(vat:19.125,logo:[1,2,3])));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(Row(legal:"другой",logo:[1,2,3])));
        var after=command.ExpectedResult(before);
        Assert.True(command.Matches(Source(after)));
        Assert.False(command.Matches(Source(after with { Id=43 })));
        Assert.False(command.Matches(Source(after) with { Nonce=Guid.NewGuid().ToString("N") }));
        Assert.False(command.Matches(Source(after) with { Cursor=new(Guid.NewGuid(),14,9,47) }));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCompanyContactCommand.FromEditor(Source(before),new string('x',256),"",Guid.NewGuid(),session));
    }

    [Fact]
    public void OnlyExactTypedCompanyContactIsAdmittedAndUsesTheNormalInstaller()
    {
        var kind=SqlCompanyContactCommand.FixtureKind;
        Assert.Contains(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        using var manifest=new SqlCommand();
        var proof=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(manifest);
        Assert.Equal(kind,manifest.Parameters["@manifestCompanyContactKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),@manifestCompanyContactKind)",proof);
        var cmd=Assert.IsType<SqlCompanyContactCommand>(
            SqlCompanyContactCommand.FromEditor(Source(Row()),"phone","before",Guid.NewGuid(),session));
        Assert.Equal(nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(kind,cmd));
        using var enter=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(enter,cmd.Intent,schema32FixtureNonce:nonce);
        Assert.Contains("enabled=1 AND DATALENGTH(kind)=DATALENGTH(@kind)",enter.CommandText);
        var shape=SqlCompanyContactCommand.ReviewedShapeSql;
        Assert.Contains("(N'phone',N'nvarchar',510),(N'email',N'nvarchar',510)",shape);
        Assert.Contains("i.is_unique=1",shape);
        Assert.Contains("c.precision=53",shape);
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        string SourceFile(string path)=>File.ReadAllText(Path.Combine(root!.FullName,path));
        var writer=SourceFile("src/GmcSmeta.Core/Db/SqlServerWorkspaceReferenceWrites.cs");
        var narrow=writer.Split("internal static void ApplyCompanyContacts(")[1].Split("private static long ReadConfirmedCompanyId")[0];
        Assert.Contains("UPDATE dbo.companies SET",narrow);
        Assert.Contains("BindCompanyContact",narrow);
        Assert.DoesNotContain("vat_rate",narrow);
        Assert.DoesNotContain("dbo.contracts",narrow);
        Assert.DoesNotContain("dbo.agreements",narrow);
        Assert.DoesNotContain("BumpRevision",narrow);
        var command=SourceFile("src/GmcSmeta.Core/Db/SqlCompanyContactCommand.cs");
        var journal=command.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        Assert.True(journal>0 && command.IndexOf("ReadNativeLocked(conn,tx,current.Id)!=expected",StringComparison.Ordinal)>journal);
        var installer=SourceFile("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs");
        Assert.Contains("kind!=SqlCompanyContactCommand.FixtureKind || companyContactReady",installer);
    }
}
