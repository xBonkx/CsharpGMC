using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Command=GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyObjectTrashCommand;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyObjectTrashTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private static readonly SqlWriteFeedCursor Cursor=new(Guid.NewGuid(),78,4,125);
    private static readonly SqlServerTrash.TrashEntry Entry=new(332,"object","folder","folder",0,DateTime.Today,"user");

    [Fact]
    public void ForwardNotInstalledByDefaultAndCannotOfferWithoutBothKinds()
    {
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(Command.FixtureKind));
        Assert.DoesNotContain(Command.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.False(Command.CanOffer(new HashSet<string>{Command.FixtureKind}));
        Assert.False(Command.CanOffer(new HashSet<string>{SqlStandaloneTrashRestoreCommand.FixtureKind}));
        Assert.True(Command.CanOffer(new HashSet<string>{Command.FixtureKind,SqlStandaloneTrashRestoreCommand.FixtureKind}));
    }

    [Theory]
    [InlineData(false,null)]
    [InlineData(true,null)]
    [InlineData(true,"")]
    [InlineData(true," contracts ")]
    public void ExactModeAndNativeHeaderReconstructOwnReceipt(bool exists,string? value)
    {
        var mode=new SqlServerTrash.SavedFolderMode(exists,value);
        var dump=new Dictionary<string,object?>
        {
            ["objects"]=new[]{new{id=24L,name="folder",form="",archived=false,archived_on=(string?)null}},
            ["empty_object_mode"]=mode.Snapshot(),
            ["contracts"]=Array.Empty<object>(),["agreements"]=Array.Empty<object>(),
            ["access_lists"]=Array.Empty<object>(),["shipments"]=Array.Empty<object>(),["metal_links"]=Array.Empty<object>()
        };
        var command=new Command(Nonce,new(Cursor,24,Entry.Title,mode,SqlServerTrash.EmptyKpPayloadDigest(dump)),Guid.NewGuid(),Guid.NewGuid());
        var scopes=command.PrepareScope(command.Intent).Requests;
        Assert.Equal(3,scopes.Count);
        foreach(var role in new[]{SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.State})
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Object,24,role),SqlWriteLockMode.Exclusive),scopes);
        var payload=JsonSerializer.Serialize(SqlServerTrash.MarkEmptyObject(dump,command));
        using var root=JsonDocument.Parse(payload);
        var (doc,decoded)=SqlServerTrash.DecodeEmptyObject(root.RootElement,Entry,Nonce,Cursor.ProtocolEpoch);
        using(doc)
        {
            Assert.Equal(command.Intent.RequestFingerprint,decoded.Intent.RequestFingerprint);
            Assert.Equal(mode,decoded.Source.Mode);
            Assert.False(doc.RootElement.TryGetProperty(SqlServerTrash.EmptyObjectMarker,out _));
        }
        Assert.Throws<InvalidDataException>(()=>TrashRestoreSafety.ValidateSnapshot(root.RootElement,"object"));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.DecodeEmptyObject(root.RootElement,Entry,Nonce,Guid.NewGuid()));
        using var tampered=JsonDocument.Parse(payload.Replace("\"form\":\"\"","\"form\":null",StringComparison.Ordinal));
        var (bad,altered)=SqlServerTrash.DecodeEmptyObject(tampered.RootElement,Entry,Nonce,Cursor.ProtocolEpoch);
        using(bad)
        {
            Assert.NotEqual(command.Intent.RequestFingerprint,altered.Intent.RequestFingerprint);
            var original=SqlWriteGeneratedIds.Encode(command.Intent,Nonce,[Entry.Id]);
            Assert.Throws<InvalidDataException>(()=>SqlWriteGeneratedIds.Decode(original,altered.Intent,Nonce,1));
        }
    }

    [Theory]
    [InlineData("object","{\"objects\":[{\"id\":24,\"archived\":false}],\"contracts\":[],\"empty_object_mode\":[]}")]
    [InlineData("contract","{\"contracts\":[{\"id\":38,\"object_id\":24,\"kind\":\"kp\",\"locked\":false}]}")]
    public void HistoricalUnmarkedSnapshotIsNotConfusedWithReclassifiedProtectedMove(string kind,string payload)
    {
        using var root=JsonDocument.Parse(payload);
        SqlServerTrash.RequireOrdinaryTrashPayload(root.RootElement);
        // No protected audit: old snapshot uses the existing unchanged validator.
        SqlServerTrash.RequireNoProtectedFolderEvidence(false);
        TrashRestoreSafety.ValidateSnapshot(root.RootElement,kind);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireNoProtectedFolderEvidence(true));

        using var cmd=new SqlCommand();
        SqlServerTrash.BindEmptyObjectMoveProvenance(cmd,Entry.Id);
        Assert.Equal(":trash:"+Entry.Id,cmd.Parameters["@suffix"].Value);
        Assert.Contains("RIGHT(details,LEN(@suffix)) COLLATE Latin1_General_100_BIN2=@suffix",cmd.CommandText);
        Assert.DoesNotContain("kind",cmd.CommandText);
        Assert.Single(cmd.Parameters.Cast<SqlParameter>());
    }

    [Theory]
    [InlineData("s1_empty_object_v1")]
    [InlineData("S1_EMPTY_OBJECT_V1")]
    [InlineData("s1_empty_object_v1 ")]
    public void OrdinaryPathsRejectProtectedMarkerEvenIfPayloadOrKindWasChanged(string marker)
    {
        using var root=JsonDocument.Parse("{"+JsonSerializer.Serialize(marker)+":null}");
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequireOrdinaryTrashPayload(root.RootElement));
    }

    [Fact]
    public void EveryMutationRouteReusesThePhysicalIdGuardAndOnlyVerifiedEnvelopeCanRestoreFolder()
    {
        var restore=Source("SqlServerTrashRestore.cs");
        // Legacy Restore calls the common guard before remapping; legacy Forget
        // and scoped Forget share the same guarded ForgetCore.
        Assert.Contains("RequireOrdinaryTrashEntry(conn,tx,trashId,document.RootElement);",restore);
        Assert.Contains("RequireOrdinaryTrashEntry(conn,tx,trashId,root);",restore);
        Assert.Contains("RequireOrdinaryTrashEntry(conn,tx,record.Entry.Id,record.Document.RootElement);",restore);
        // ReadStageRestoreRecord is also the paired DOP's direct mutation gate.
        var read=restore[restore.IndexOf("internal static StageRestoreRecord ReadStageRestoreRecord(",StringComparison.Ordinal)
            ..restore.IndexOf("// Both transaction owners share",StringComparison.Ordinal)];
        Assert.Contains("RequireOrdinaryTrashEntry(conn,tx,trashId,document.RootElement,token);",read);
        Assert.DoesNotContain("entry.Kind==\"object\" &&",read);
        Assert.Contains("confirmedFolder.RequireSource(conn,tx,record);",restore);
        var typed=Source("SqlStandaloneTrashRestoreCommand.cs");
        Assert.Contains("confirmedFolder:empty",typed);
        Assert.DoesNotContain("record with { Document=",typed);
    }

    private static string Source(string name)
    {
        var path=Path.Combine("src","GmcSmeta.Core","Db",name);
        DirectoryInfo? directory=new(AppContext.BaseDirectory);
        while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,path)))directory=directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName,path));
    }

    [Fact]
    public void TerminalExternalReferenceAndMalformedArchiveAreKnownProofFailuresNotTransportErrors()
    {
        using var root=JsonDocument.Parse("{\"objects\":[{\"id\":24}]}");
        var scope=TrashDependencyScope.FromSnapshot(root.RootElement);
        Assert.True(SqlServerTrash.MatchExternalTrashPayload(scope,"{\"ObjectId\":24}",typedDependency:true));
        Assert.False(SqlServerTrash.MatchExternalTrashPayload(scope,"{\"ObjectId\":25}",typedDependency:true));
        Assert.IsType<SqlWriteDependencyException>(SqlServerTrash.TrashExternalReferenceFailure("known link",typedDependency:true));
        Assert.IsType<InvalidOperationException>(SqlServerTrash.TrashExternalReferenceFailure("known link",typedDependency:false));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.MatchExternalTrashPayload(scope,"{",typedDependency:true));
        Assert.ThrowsAny<JsonException>(()=>SqlServerTrash.MatchExternalTrashPayload(scope,"{",typedDependency:false));
        var helper=Source("SqlServerTrash.EmptyObject.cs");
        Assert.Contains("typedDependency:true",helper);
        var shared=Source("TrashExternalDependencies.cs");
        Assert.Contains("catch(JsonException error) when(typedDependency)",shared);
        Assert.Contains("throw new TimeoutException",shared);
        Assert.DoesNotContain("catch(SqlException",shared);
    }

    [Fact]
    public void AdministrativeDdlAndRestoreRefusalAddressFixedNativeOwnersOnly()
    {
        Assert.Equal(new[]{"access_lists","shipments","metal_entries"},SqlEmptyFolderTrashRanges.Preparable.Select(s=>s.Table));
        Assert.All(SqlEmptyFolderTrashRanges.Preparable,s=>Assert.Equal("object_id",s.Key));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlCatalogPurchaseIndexes.CreateEmptyFolderReferenceRangeSql(0));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlCatalogPurchaseIndexes.CreateEmptyFolderReferenceRangeSql(4));
        var held=SqlEmptyFolderTrashRanges.ReferenceSql(true,false);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.objects WITH(HOLDLOCK,FORCESEEK) WHERE id=@id)",held);
        foreach(var t in new[]{"contracts","agreements","access_lists","shipments","metal_entries"})
            Assert.Contains("dbo.["+t+"] WITH(HOLDLOCK,FORCESEEK) WHERE object_id=@id",held);
        Assert.Contains("dbo.meta WITH(HOLDLOCK,FORCESEEK)",held);
        Assert.DoesNotContain("[value]",held);
        Assert.DoesNotContain("HOLDLOCK",SqlEmptyFolderTrashRanges.ReferenceSql(false,true));
        Assert.Contains("archived_on IS NULL",SqlEmptyFolderTrashRanges.ReferenceSql(true,true));
        Assert.Contains("f.delete_referential_action=0",SqlEmptyFolderTrashRanges.SchemaSql);
        Assert.Contains("f.is_not_trusted=0",SqlEmptyFolderTrashRanges.SchemaSql);
    }
}
