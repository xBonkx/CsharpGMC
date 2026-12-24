using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCompanyCreateCommandTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid operation=Guid.NewGuid(),session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private static SqlServerWorkspaceNavigation.CompanyEntry Input()=>new(0," ООО ","Адрес","ИНН КПП",
        " +7 ","email ",22m,"ООО","Директор","Иванов",5,0) { Logo=[1,2,3] };
    private SqlCompanyCreateCommand Command(SqlServerWorkspaceNavigation.CompanyEntry input)=>
        new(nonce,floor,input,operation,session);

    [Fact]
    public void CreationUsesOneCompanyCollectionMarkerAndExactNativeRequest()
    {
        var input=Input();
        var command=Command(input);
        var only=Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Company,1,"company_creation"),only.Target);
        Assert.Null(only.Expected.Value);
        Assert.Equal(command.Intent.RequestFingerprint,Command(input with { Name="ООО",Order=99 }).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint,Command(input with { Phone=input.Phone.Trim() }).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint,Command(input with { Logo=null }).Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint,Command(input with { VatRate=19.125m }).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(()=>Command(input with { Id=5 }));
        Assert.Throws<ArgumentException>(()=>Command(input with { Name="" }));
        Assert.Throws<ArgumentException>(()=>Command(input with { VatRate=101m }));
        Assert.Throws<ArgumentException>(()=>Command(input with { Email=new string('x',256) }));
        var scope=Assert.Single(command.PrepareScope(command.Intent).Requests);
        Assert.Equal(new SqlWriteScopeKey(SqlWriteEntity.Company,1,SqlWriteScopeRole.Structure,"company_creation"),scope.Key);
        Assert.Equal(SqlWriteLockMode.Exclusive,scope.Mode);
    }

    [Fact]
    public void GeneratedIdRecoveryAcceptsOnlyTheExactOwnReceiptAndEpoch()
    {
        var command=Command(Input());
        var payload=SqlWriteGeneratedIds.Encode(command.Intent,nonce,[42L]);
        Assert.Equal(42L,command.DecodeConfirmedId(payload,null)); // journal-only recovery
        Assert.Equal(42L,command.DecodeConfirmedId(payload,payload));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(payload,
            SqlWriteGeneratedIds.Encode(command.Intent,nonce,[43L])));
        Assert.Throws<InvalidDataException>(()=>Command(Input() with { Email="other" }).DecodeConfirmedId(payload,null));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(
            SqlWriteGeneratedIds.Encode(command.Intent,Guid.NewGuid().ToString("N"),[42L]),null));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(null,payload));
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,command.Intent,schema32FixtureNonce:nonce);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate,entry.CommandText);
        Assert.Contains("CONVERT(varbinary(128),@manifestCompanyCreateKind)",entry.CommandText);
    }

    [Fact]
    public void NewCompanyUsesExistingNativeInsertAndOwnJournalWithoutExistingDocumentDml()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var code=File.ReadAllText(Path.Combine(db,"SqlCompanyCreateCommand.cs"));
        Assert.Contains("is_identity=1",SqlCompanyCreateCommand.NativeCreationShapeSql);
        Assert.Contains("f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0",SqlCompanyCreateCommand.NativeCreationShapeSql);
        Assert.Contains("p.name=N'company_id' AND c.name=N'id'",SqlCompanyCreateCommand.NativeCreationShapeSql);
        Assert.Contains("dbo.contracts",SqlCompanyCreateCommand.NativeCreationShapeSql);
        Assert.Contains("dbo.agreements",SqlCompanyCreateCommand.NativeCreationShapeSql);
        Assert.Contains("SqlServerWorkspaceReferenceWrites.ApplyCompanySave(conn,tx,insert,created=>",code);
        Assert.Contains("RecordCompanyCreation(conn,tx,created,insert.Name)",code);
        Assert.Contains("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",code);
        Assert.Contains("DecodeConfirmedId(stored,generated)!=id",code);
        Assert.DoesNotContain("CheckRevision",code);
        Assert.DoesNotContain("UPDATE dbo.contracts",code);
        Assert.DoesNotContain("UPDATE dbo.agreements",code);
        var writer=File.ReadAllText(Path.Combine(db,"SqlServerWorkspaceReferenceWrites.cs"));
        Assert.Contains("INSERT dbo.companies(",writer);
        Assert.Contains("afterWrite(id);",writer);
        Assert.True(writer.IndexOf("afterWrite(id);",StringComparison.Ordinal)<
            writer.IndexOf("ReadConfirmedCompanyId(cmd, id);",StringComparison.Ordinal));
        var window=File.ReadAllText(Path.Combine(app,"CompanyWindow.ScopedContacts.cs"));
        Assert.Contains("CaptureCompanyEditor(null)",window);
        Assert.Contains("SqlWriteExecutor.Prepare(attempt.Intent,attempt.Adapter)",window);
        Assert.Contains("ReconcileOwnedSchema32(_connectionString,owned.Nonce,pending.Intent)",window);
        Assert.Contains("fresh.CreatedId",window);
        Assert.Contains("matches&&!pending.Undo&&pending.Command is not null",window);
        var read=File.ReadAllText(Path.Combine(db,"SqlServerWorkspaceNavigation.cs"));
        Assert.Contains("creation.ReadConfirmedId(conn,tx,creationReceipt,ct)",read);
        Assert.Contains("createReady,created",read);
        var installer=File.ReadAllText(Path.Combine(db,"SqlRuntimeInstaller.cs"));
        Assert.Contains("kind!=SqlCompanyCreateCommand.FixtureKind || companyCreateReady",installer);
    }
}
