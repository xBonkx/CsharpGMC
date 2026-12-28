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
    public void MandatoryCompanyGeneratedIdentityReadsStaticInTransactionAndReadback()
    {
        var owner=Command(Input());
        var identity=new SqlWriteGeneratedIds.RequestIdentity(owner.Intent);
        var expectedBytes=SqlWriteGeneratedIds.PayloadBytes(1);
        using var required=new SqlCommand(SqlWriteGeneratedIds.ReadRequiredPayloadSql);
        SqlWriteGeneratedIds.BindPayloadRead(required,identity,expectedBytes);
        SqlStrictMetaRevGuard.RequireAllowed(required);
        Assert.Contains("operation_id=@op AND client_session_id=@owner",required.CommandText);
        Assert.Contains("request_hash=@fingerprint AND receipt_version=1 AND outcome=1",required.CommandText);
        Assert.Contains("DATALENGTH(generated_identity)=@length",required.CommandText);
        Assert.Equal(expectedBytes,required.Parameters["@length"].Value);
        using var optional=new SqlCommand(SqlWriteGeneratedIds.ReadPayloadSql);
        SqlWriteGeneratedIds.BindPayloadRead(optional,identity,expectedBytes);
        Assert.Throws<InvalidOperationException>(()=>SqlStrictMetaRevGuard.RequireAllowed(optional));
        var source=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db","SqlCompanyCreateCommand.cs"));
        Assert.Contains("ReadCreatedIdentity(conn,tx,default) is not { } stored",source);
        Assert.Contains("DecodeConfirmedId(ReadCreatedIdentity(conn,tx,token),receipt.GeneratedIdentity)",source);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),token)",source);
        Assert.DoesNotContain("SqlWriteGeneratedIds.Read(conn",source);
    }

    [Fact]
    public void NewCompanyUsesExistingNativeInsertAndOwnJournalWithoutExistingDocumentDml()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var code=File.ReadAllText(Path.Combine(db,"SqlCompanyCreateCommand.cs"));
        Assert.Contains("is_identity=1",SqlCompanyCreateCommand.NativeCreationShapeSql);
        Assert.Contains("f.is_disabled=0 AND f.is_not_trusted=0 AND f.is_not_for_replication=0",SqlCompanyReferenceRanges.TrustedForeignKeyPredicate);
        Assert.Contains("p.name=N'company_id' AND c.name=N'id'",SqlCompanyReferenceRanges.TrustedForeignKeyPredicate);
        Assert.Contains("dbo.contracts",SqlCompanyReferenceRanges.ProofSql);
        Assert.Contains("dbo.agreements",SqlCompanyReferenceRanges.ProofSql);
        Assert.Contains("SqlServerWorkspaceReferenceWrites.ApplyCompanySave(conn,tx,insert,created=>",code);
        Assert.Contains("RecordCompanyCreation(conn,tx,created,insert.Name)",code);
        var apply=code[code.IndexOf("internal SqlWriteReceipt ApplyAndRecord(",StringComparison.Ordinal)..];
        var proof=apply.IndexOf("ReadProof(conn,tx)",StringComparison.Ordinal);
        var insert=apply.IndexOf("ApplyCompanySave(conn,tx,insert,created=>",StringComparison.Ordinal);
        var before=apply.IndexOf("RequireCreationAbsence(conn,tx,references,created)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=apply.IndexOf("RequireCreationAbsence(conn,tx,references,id)",StringComparison.Ordinal);
        Assert.True(proof>=0 && proof<insert && insert<before && before<journal && journal<after);
        Assert.Single(apply.Split("ReadProof(conn,tx)",StringSplitOptions.None).Skip(1));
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
        Assert.Contains("Command=>Adapter as SqlCompanyContactCommand;",window);
        Assert.Contains("var own=matches&&pending.Command is not null?pending:null;",window);
        Assert.Contains("_contactUndo=pending.Undo?null:own;",window);
        Assert.Contains("_contactRedo=pending.Undo?own:null;",window);
        var read=File.ReadAllText(Path.Combine(db,"SqlServerWorkspaceNavigation.cs"));
        Assert.Contains("creation.ReadConfirmedId(conn,tx,creationReceipt,ct)",read);
        Assert.Contains("createReady,deleteReady,metadataReady,created",read);
        var installer=File.ReadAllText(Path.Combine(db,"SqlRuntimeInstaller.cs"));
        Assert.Contains("kind!=SqlCompanyCreateCommand.FixtureKind || companyCreateReady",installer);
        Assert.Contains("SqlCompanyCreateCommand.EnsureRequiredRanges(conn,tx,contactShapeProven:true)",installer);
        var upgrade=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));
        var route=upgrade.Split("internal static bool EnableCompanyCreate(")[1].Split("internal static bool EnableCompanyContact(")[0];
        Assert.Contains("SqlCompanyCreateCommand.ReviewedShape",route);
        Assert.Contains("SqlCompanyCreateCommand.EnsureRequiredRanges(c,t)",route);
        Assert.Contains("prepareWhenEnabled:true",route);
    }
}
