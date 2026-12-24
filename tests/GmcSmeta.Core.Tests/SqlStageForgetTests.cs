using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageForgetTests
{
    private const string Snapshot="""
        {"contracts":[{"id":31,"object_id":15,"kind":"kp","locked":false,"stage_of":20,"stage_no":1,
        "stage_rest":false,"company_id":null,"agreement_id":null,"base_contract_id":null,"stage_sum":null,
        "annex_number":"","form":"kp","smr_mode":"sum","smr_amount":0,"transport_amount":0,"pnr_amount":0,
        "discount_percent":0,"transport_cost":null,"pnr_cost":null,"consumables_cost":null,"other_cost":null,
        "reserve_cost":null,"declared_material":null,"declared_total":null}],"systems":[],"positions":[],"acts":[]}
        """;
    private readonly Guid operation=Guid.NewGuid(),session=Guid.NewGuid(),epoch=Guid.NewGuid();
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static string NativeDigest(string payload)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(payload)));

    [Theory]
    [InlineData("", "", true)]
    [InlineData("\"stage_rest\":false","\"stage_rest\":true",false)]
    [InlineData("\"locked\":false","\"locked\":true",false)]
    [InlineData("\"agreement_id\":null","\"agreement_id\":52",false)]
    [InlineData("\"company_id\":null","\"company_id\":9",false)]
    [InlineData("\"stage_sum\":null","\"stage_sum\":0",false)]
    [InlineData("\"form\":\"kp\"","\"form\":\"r4\"",false)]
    [InlineData("\"pnr_amount\":0","\"pnr_amount\":0.01",false)]
    [InlineData("\"declared_total\":null","\"declared_total\":0",false)]
    [InlineData("\"acts\":[]","\"acts\":[{\"id\":99}]",false)]
    public void OnlyEmptyOrdinaryUnsignedStageSnapshotCanUseExplicitForget(string from,string to,bool accepted)
    {
        var payload=from.Length==0?Snapshot:Snapshot.Replace(from,to,StringComparison.Ordinal);
        using var root=JsonDocument.Parse(payload);
        if(accepted)
        {
            Assert.Equal((31L,20L,15L),SqlServerTrash.RequireEmptyStageForgetEnvelope(root.RootElement));
            Assert.Throws<InvalidOperationException>(()=>TrashRestoreSafety.ValidateForget(root.RootElement,"contract"));
        }
        else Assert.ThrowsAny<InvalidOperationException>(()=>SqlServerTrash.RequireEmptyStageForgetEnvelope(root.RootElement));
    }

    [Fact]
    public void SameExactOldStageDeletionReceiptAndEpochAreRequiredWithoutReconstructingTheOldIntent()
    {
        using var root=JsonDocument.Parse(Snapshot);
        var native=NativeDigest(Snapshot);
        var digest=SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,native);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Snapshot))),digest);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetSourceDigest(root.RootElement,NativeDigest(Snapshot+" ")));
        const string prefix="Объект: КП — Этап";
        var marker=$"{prefix} | S1:{operation:N}:trash:17";
        Assert.Equal(operation,SqlServerTrash.StageForgetOperation(marker,17,prefix));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.StageForgetOperation(marker+" ",17,prefix));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.StageForgetOperation(marker,18,prefix));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.StageForgetOperation(marker,17,"Другой объект: КП — Этап"));
        var old=new SqlWriteIntent(operation,session,SqlStageDeleteCommand.FixtureKind,[
            new(new(SqlWriteEntity.Contract,31,"stage_exists"),V(true),V(false)),
            new(new(SqlWriteEntity.Contract,31,"stage_trash_snapshot"),V(null),V(digest)),
            new(new(SqlWriteEntity.Contract,20,"stage_membership"),V(new string('A',64)),V(new string('B',64)))
        ],[new(new(SqlWriteEntity.Contract,20,"stage_delete_snapshot"),V("unavailable previous full graph"))],protocolEpoch:epoch);
        var ack=new SqlWriteReceipt(old,old.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var receipt=SqlWriteReceiptCodec.Encode(ack); var notification=SqlWriteNotificationCodec.Encode(ack,epoch);
        SqlServerTrash.RequireStageForgetReceipt(receipt,notification,operation,session,epoch,old.RequestFingerprint,31,20,digest);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetReceipt(receipt,notification,
            operation,session,epoch,old.RequestFingerprint,31,20,new string('C',64)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetReceipt(receipt,notification,
            operation,session,epoch,old.RequestFingerprint,31,21,digest));
        Assert.Throws<InvalidDataException>(()=>SqlServerTrash.RequireStageForgetReceipt(receipt,notification,
            operation,session,Guid.NewGuid(),old.RequestFingerprint,31,20,digest));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireStageForgetReceipt(receipt,notification,
            Guid.NewGuid(),session,epoch,old.RequestFingerprint,31,20,digest));
    }

    [Fact]
    public void ForgetWritesOnlyExactTrashRowAndSharesLiveGroupFences()
    {
        using var root=JsonDocument.Parse(Snapshot);
        var snapshot=new SqlStageRestoreCommand.Snapshot(17,31,20,15,1,"Этап","sum",0m,0m,new string('D',64),null);
        var group=new SqlStageCreationCommand.Original(epoch,20,15,null,"КП","header",[],false,null);
        var stage=new SqlStageRestoreCommand.Original(snapshot,group,new(V("sum"),V(0d),V(0d),[],false),[],"distribution",0,0,[],[]);
        var proof=new SqlServerTrash.StageForgetBasis(stage,NativeDigest(Snapshot),operation,session,new string('A',64),root.RootElement);
        var entry=new SqlServerTrash.TrashEntry(17,"contract","Этап","Объект",0,DateTime.Today,"user") { StageOf=20 };
        var source=new SqlTrashForgetCommand.Original(entry,snapshot.Digest,epoch,Stage:proof);
        var command=SqlTrashForgetCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),source,Guid.NewGuid(),Guid.NewGuid());
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Trash,17,"snapshot"),Assert.Single(command.Intent.Changes).Target);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,20,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            command.PrepareScope(command.Intent).Requests);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Trash,17,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
            command.PrepareScope(command.Intent).Requests);
        Assert.Throws<ArgumentException>(()=>SqlTrashForgetCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),source with { Stage=null },Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void SharedTerminalProofAndLegacyTrashDeletionRemainSeparate()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var proof=File.ReadAllText(Path.Combine(db,"SqlServerTrash.StageForget.cs"));
        Assert.Contains("SqlWriteNotificationCodec.Decode(notification,operation,session,epoch,requestHash,0)",proof);
        Assert.Contains("SqlServerWorkspace.SqlEmptyKpTrashCommand.ShapeSql(forWrite,present:false)",proof);
        Assert.Contains("SqlStageRestoreCommand.Read(conn,tx,record.Entry.Id,record,token,protectWholeGroup:true)",proof);
        var command=File.ReadAllText(Path.Combine(db,"SqlTrashForgetCommand.cs"));
        Assert.Contains("SqlStageRestoreCommand.LifecycleScopes(stage.Stage, restoring:false)",command);
        Assert.Contains("SqlServerTrash.VerifyStageForgetExternal(conn,tx,stage)",command);
        var core=File.ReadAllText(Path.Combine(db,"SqlServerTrashRestore.cs"));
        var forget=core[core.IndexOf("internal static bool ForgetCore",StringComparison.Ordinal)..core.IndexOf("public static int Purge",StringComparison.Ordinal)];
        Assert.Contains("TrashRestoreSafety.ValidateForget(root, kind)",forget);
        Assert.Contains("DELETE dbo.trash WHERE id=@id",forget);
        Assert.DoesNotContain("DELETE dbo.contracts",forget);
        var ui=File.ReadAllText(Path.Combine(app,"TrashWindow.xaml.cs"));
        Assert.Contains("row.Entry.EmptyStageForgetCandidate",ui);
        Assert.Contains("SqlTrashForgetCommand.CaptureOwnedEntryAsync",ui);
    }
}
