using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSupplierDirectoryCreateTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid operation=Guid.NewGuid(),session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);

    private SqlSupplierDirectoryCreateCommand Command(string name) =>
        new(nonce,floor,name,operation,session);

    [Fact]
    public void DirectoryCreationHasOneNewMarkerAndNoAssignmentTargets()
    {
        var command=Command("  Поставщик  ");
        var only=Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Supplier,1,"supplier_creation"),only.Target);
        Assert.Null(only.Expected.Value);
        Assert.Equal("Поставщик",only.Desired.Value);
        Assert.Equal(new SqlWriteExpectation(only.Target,only.Expected),Assert.Single(command.Intent.Expectations));
        Assert.Equal(command.Intent.RequestFingerprint,Command("Поставщик").Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint,Command("поставщик").Intent.RequestFingerprint);
        Assert.Throws<ArgumentException>(()=>Command(" "));
        Assert.Throws<ArgumentException>(()=>Command(new string('x',256)));
        var scope=Assert.Single(command.PrepareScope(command.Intent).Requests);
        Assert.Equal(new SqlWriteScopeKey(SqlWriteEntity.Supplier,1,SqlWriteScopeRole.Structure,"supplier_creation"),scope.Key);
        Assert.Equal(SqlWriteLockMode.Exclusive,scope.Mode);
        Assert.Throws<InvalidOperationException>(()=>command.PrepareScope(Command("other").Intent));
        Assert.Equal(nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(command.Kind,command));
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.Equal(nonce,prepared.FixtureNonce);
        Assert.Same(command.Intent,prepared.Intent);
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.Prepare(Command("other").Intent,command));
    }

    [Fact]
    public void ReceiptIdIsBoundToExactRequestAndOwner()
    {
        var command=Command("Поставщик");
        var payload=SqlWriteGeneratedIds.Encode(command.Intent,nonce,[42L]);
        Assert.Equal(42L,command.DecodeConfirmedId(payload,null));
        Assert.Equal(42L,command.DecodeConfirmedId(payload,payload));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(payload,
            SqlWriteGeneratedIds.Encode(command.Intent,nonce,[43L])));
        Assert.Throws<InvalidDataException>(()=>Command("Other").DecodeConfirmedId(payload,null));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(
            SqlWriteGeneratedIds.Encode(command.Intent,Guid.NewGuid().ToString("N"),[42L]),null));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(null,payload));
        using var required=new SqlCommand(SqlWriteGeneratedIds.ReadRequiredPayloadSql);
        SqlWriteGeneratedIds.BindPayloadRead(required,new SqlWriteGeneratedIds.RequestIdentity(command.Intent),SqlWriteGeneratedIds.PayloadBytes(1));
        SqlStrictMetaRevGuard.RequireAllowed(required);
    }

    [Fact]
    public void DirectoryWriterUsesSharedInsertWithMandatoryJournalAndHeldAbsenceChecks()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlSupplierDirectoryCreateCommand.cs"));
        var helpers=File.ReadAllText(Path.Combine(db,"SqlServerSuppliers.cs"));
        Assert.Contains("SqlServerSuppliers.ReviewedNameKeyPredicate",source);
        Assert.Contains("AND i.ignore_dup_key=0",helpers);
        Assert.Contains("SqlCatalogFillWorkRanges.BuildLeadingRangeProof",source);
        Assert.Contains("SqlCatalogFillWorkRanges.Seek(index,\"supplier_id\",hold:true)",source);
        var apply=source[source.IndexOf("internal SqlWriteReceipt ApplyAndRecord(",StringComparison.Ordinal)..];
        var insert=apply.IndexOf("SqlServerSuppliers.CreateOnlyScoped",StringComparison.Ordinal);
        var before=apply.IndexOf("RequireUnassigned(conn,tx,index,created.Id)",StringComparison.Ordinal);
        var audit=apply.IndexOf("RecordSupplierCreation",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=apply.LastIndexOf("RequireUnassigned(conn,tx,index,created.Id)",StringComparison.Ordinal);
        Assert.True(insert>=0 && insert<before && before<audit && audit<journal && journal<after);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload",source);
        Assert.DoesNotContain("UPDATE dbo.procurement",source);
        Assert.DoesNotContain("INSERT dbo.procurement",source);
        Assert.DoesNotContain("meta.rev",source);
        var creation=helpers[helpers.IndexOf("internal static Identity CreateOnlyScoped",StringComparison.Ordinal)..];
        Assert.Contains("if (FindScoped(conn,tx,name) is not null)",creation);
        Assert.Contains("throw new SqlWriteDependencyException",creation);
        Assert.Contains("return InsertScoped(conn,tx,name);",creation);
        Assert.Single(helpers.Split("InsertSql(\"inserted.id INTO @created\")",StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void OptionalRegistrationAndPreparationHaveIndependentExplicitMetadataInspection()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var upgrade=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));
        var activation=upgrade[upgrade.IndexOf("internal static bool EnableSupplierDirectoryCreate",StringComparison.Ordinal)..
            upgrade.IndexOf("internal static bool EnableCompanyDelete",StringComparison.Ordinal)];
        Assert.Contains("SqlSupplierDirectoryCreateCommand.FixtureKind",activation);
        Assert.Contains("SqlSupplierDirectoryCreateCommand.ReviewedShape",activation);
        Assert.DoesNotContain("EnsureRequiredRanges",activation);
        Assert.Contains("PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlSupplierDirectoryCreateCommand.EnsureRequiredRanges)",upgrade);
        var setup=File.ReadAllText(Path.Combine(app,"..","..","tools","runtime-setup","GmcSmeta.RuntimeSetup","Program.cs"));
        Assert.Contains("--prepare-supplier-directory-range",setup);
        Assert.Contains("--enable-supplier-directory-create",setup);
        Assert.Contains("Inspect --supplier-directory-range-status; do not retry an uncertain preparation.",setup);
        Assert.Contains("Inspect --supplier-directory-create-status; do not retry an uncertain activation.",setup);
        Assert.Contains("S-01 supplier-directory range preparation before COMMIT",setup);
        var rangeStatus=setup[setup.IndexOf("if (supplierDirectoryRangeStatus)",StringComparison.Ordinal)..
            setup.IndexOf("if (listIssueRangeStatus)",StringComparison.Ordinal)];
        Assert.Contains("IsolationLevel.Snapshot",rangeStatus);
        Assert.Contains("SqlSupplierDirectoryCreateCommand.ReadRangeStatus",rangeStatus);
        Assert.Contains("RuntimeStartupVerified=false",rangeStatus);
        Assert.DoesNotContain("Backup(",rangeStatus);
        Assert.DoesNotContain("EnsureRequiredRanges",rangeStatus);
        Assert.DoesNotContain("EnableKind",rangeStatus);
        var navigation=File.ReadAllText(Path.Combine(app,"MainWindow.Navigation.cs"));
        Assert.Contains("\u0421\u043f\u0440\u0430\u0432\u043e\u0447\u043d\u0438\u043a \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u043e\u0432\u2026",navigation);
        Assert.Contains("OpenScopedSupplierDirectory",navigation);
        Assert.Contains("supplierDirectory.IsEnabled=ScopedShellNonce is not null",navigation);
    }

    [Fact]
    public void DirectoryUiUsesOnlyOwnReceiptRecoveryAndNoAssign()
    {
        var app=AppResourceSource.AppDirectory();
        var source=File.ReadAllText(Path.Combine(app,"SupplierDirectoryWindow.cs"));
        Assert.Single(source.Split("queue.EnqueueScoped(",StringSplitOptions.None).Skip(1));
        Assert.Contains("ReconcileOwnedSchema32(_connection,_nonce,pending.Command.Intent)",source);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(_session,pending.Command.Intent,ack)",source);
        Assert.Contains("ReferenceWindowOperation.ProtectOwnerCloseWhile",source);
        Assert.Contains("result.CreatedMatches",source);
        Assert.DoesNotContain("AssignOwnedSchema32Supplier",source);
        Assert.DoesNotContain("SqlMaterialSupplierCreateCommand",source);
    }
}
