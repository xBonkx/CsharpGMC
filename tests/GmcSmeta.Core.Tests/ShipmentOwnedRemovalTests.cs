using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentOwnedRemovalTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private static readonly SqlWriteFeedCursor Cursor=new(Guid.Parse("11111111-1111-4111-8111-111111111111"),10,1,42);
    private static readonly DateTime Day=new(2026,12,20);
    private static readonly SqlServerShipments.ShipmentInfo Draft=new(5,"3",Day,"receiver","issuer",false,2,"header");
    private static readonly SqlServerShipments.ShipmentLineSnapshot First=new(11,21,BitConverter.DoubleToInt64Bits(2.5),null,31,41,"main");
    private static readonly SqlServerShipments.ShipmentLineSnapshot Second=new(12,22,BitConverter.DoubleToInt64Bits(Math.BitIncrement(0.1d)),"note ",32,42,"dop");
    private static SqlWriteValue[] Header()=>new object?[]{7L,false,null,"","3",Day,"receiver","issuer","header",Day}
        .Select(SqlWriteValue.From).ToArray();
    private static SqlServerShipmentPrintData.NativeLine Print(SqlServerShipments.ShipmentLineSnapshot line)=>
        new(line.LineId,line.PositionId,line.ContractId,line.SystemId,null,line.QtyBits,1,2,line.Kind,"3",
            "Document","System","Material","pcs",line.Note);
    private static SqlServerShipments.OwnedShipmentRemoveRows Command(Guid operation,Guid session)=>
        new(Nonce,Cursor,7,Draft,[First,Second],[21],Header(),operation,session);

    [Fact]
    public void OneSelectedRowHasOneTypedReceiptAndPreservesUnselectedNativeRow()
    {
        var session=Guid.NewGuid();
        var command=Command(Guid.NewGuid(),session);
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Shipment,Draft.Id,"line_11"),change.Target);
        Assert.Equal(true,change.Expected.Value);Assert.Equal(false,change.Desired.Value);
        Assert.Contains(command.Intent.Expectations,x=>x.Target.Field=="line_digest");
        var scope=command.PrepareScope(command.Intent);
        Assert.Contains(scope.Requests,r=>r.Key.Resource.Contains("/Shipment/")&&r.Key.Resource.EndsWith("/Aggregate")&&r.Mode==SqlWriteLockMode.Exclusive);
        Assert.DoesNotContain(scope.Requests,r=>r.Key.Resource.Contains("/Contract/")&&r.Mode==SqlWriteLockMode.Exclusive);
        var receipt=new SqlWriteReceipt(command.Intent,[new(change.Target,change.Expected,change.Desired)]);
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var after=Draft with{Lines=1};
        Assert.True(command.MatchesReadback([after],[Print(Second)],session,result));
        Assert.False(command.MatchesReadback([after],[Print(First)],session,result));
        Assert.False(command.MatchesReadback([after],[Print(Second) with {Note="note"}],session,result));
        Assert.False(command.MatchesReadback([Draft],[Print(First),Print(Second)],session,result));
        Assert.False(command.MatchesReadback([after with{Fixed=true}],[Print(Second)],session,result));
        Assert.Equal(Nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
    }

    [Theory]
    [InlineData("fixed")]
    [InlineData("large")]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("foreign-kind")]
    [InlineData("empty")]
    public void OnlyBoundedOrdinaryDraftSelectionIsAdmitted(string scenario)
    {
        var shipment=scenario switch
        { "fixed"=>Draft with{Fixed=true}, "large"=>Draft with{Lines=257}, _=>Draft };
        var first=scenario=="foreign-kind"?First with{Kind="kp"}:First;
        IReadOnlyList<long> ids=scenario switch
        { "duplicate"=>[21,21], "missing"=>[99], "empty"=>[], _=>[21] };
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlServerShipments.SelectOwnedDraftRemovalLines(shipment,[first,Second],ids));
    }

    private static DataTable Table(params Type[] types)
    {
        var result=new DataTable();
        foreach(var type in types)result.Columns.Add("c"+result.Columns.Count,type);
        return result;
    }
    private static DataTable[] Tables(string mutation,bool terminal)
    {
        var h=Table(typeof(long),typeof(bool),typeof(DateTime),typeof(string),typeof(string),
            typeof(DateTime),typeof(string),typeof(string),typeof(string),typeof(DateTime));
        h.Rows.Add(7L,false,DBNull.Value,"","3",Day,"receiver","issuer","header",Day);
        var l=Table(typeof(long),typeof(long),typeof(double),typeof(string),typeof(long),
            typeof(long),typeof(long),typeof(string));
        if(!terminal)
            l.Rows.Add(21L,mutation=="id"?19L:11L,mutation=="bits"?Math.BitIncrement(2.5):2.5,
                mutation=="note"?String.Empty:DBNull.Value,41L,31L,mutation=="owner"?8L:7L,"main");
        l.Rows.Add(22L,12L,Math.BitIncrement(0.1d),terminal&&mutation=="survivor"?"note":"note ",42L,32L,7L,"dop");
        var m=Table(typeof(long),typeof(long),typeof(string),typeof(double),typeof(DateTime),
            typeof(string),typeof(string),typeof(string),typeof(DateTime));
        if(mutation=="movement")m.Rows.Add(22L,1L,"out",2d,Day,"","","user",Day);
        if(!terminal)return [h,l,m];
        var a=Table(typeof(int),typeof(int));a.Rows.Add(mutation=="relocated"?1:0,0);
        return [h,l,m,a];
    }

    [Theory]
    [InlineData("id")]
    [InlineData("bits")]
    [InlineData("note")]
    [InlineData("owner")]
    [InlineData("movement")]
    public void ActualSelectedNativePreimageAndMovementAbsenceAreRequiredBeforeAnyRemoval(string mutation)
    {
        using var reader=new DataTableReader(Tables(mutation,false));
        Assert.Throws<DBConcurrencyException>(()=>SqlServerShipments.CaptureShipmentRemovalWitness(
            reader,7,false,new HashSet<long>{21},[First,Second]));
    }

    [Theory]
    [InlineData("exact",true)]
    [InlineData("survivor",false)]
    [InlineData("relocated",false)]
    public void ExistingTerminalReaderProvesExactSurvivorAndGlobalRemovedLineAbsence(string mutation,bool accepted)
    {
        using var before=new DataTableReader(Tables("exact",false));
        var witness=SqlServerShipments.CaptureShipmentRemovalWitness(before,7,false,new HashSet<long>{21},[First,Second]);
        Assert.Equal(new long[]{11},witness.RemovedLineIds);
        Assert.Single(witness.Lines);Assert.Empty(witness.Movements);
        using var after=new DataTableReader(Tables(mutation,true));
        if(accepted)SqlServerShipments.RequireShipmentRemovalTerminal(after,witness);
        else Assert.Throws<DBConcurrencyException>(()=>SqlServerShipments.RequireShipmentRemovalTerminal(after,witness));
    }

    [Fact]
    public void ExplicitOptInUsesExactBoundedSeekProofWithoutDefaultRegistryChanges()
    {
        const string kind=SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind;
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        using var manifest=new SqlCommand();
        var sql=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(manifest);
        Assert.Equal(kind,manifest.Parameters["@manifestShipmentRemoveRowsKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestShipmentRemoveRowsKind)",sql);
        var ranges=SqlShipmentDraftRemovalRanges.Ranges;
        Assert.Equal(new[]{("shipment_lines","shipment_id"),("movements","shipment_id")},ranges);
        Assert.Contains("i.allow_row_locks=1",SqlShipmentDraftRemovalRanges.RangeProofSql);
        Assert.Contains("ON dbo.shipment_lines(shipment_id)",SqlShipmentDraftRemovalRanges.CreateSql(1));
        Assert.Contains("ON dbo.movements(shipment_id)",SqlShipmentDraftRemovalRanges.CreateSql(2));
        var scoped=SqlServerShipments.OwnedDraftRemovalSql(new("line_range","move_range"),true);
        Assert.Contains("HOLDLOCK,ROWLOCK,FORCESEEK ([line_range] (shipment_id))",scoped);
        Assert.Contains("HOLDLOCK,ROWLOCK,FORCESEEK ([move_range] (shipment_id))",scoped);
        Assert.Contains("SELECT TOP(257) sl.position_id",scoped);
        Assert.Contains("SELECT TOP(1) m.position_id",scoped);
        Assert.DoesNotContain("TABLOCK",scoped,StringComparison.OrdinalIgnoreCase);
        var cap=SqlRuntimeOptionalAdapterStatus.Kinds.Single(k=>k.Kind==kind);
        Assert.Equal("INCOMPATIBLE",SqlRuntimeOptionalAdapterStatus.Classify(cap,true,1,true,false).Status);
        Assert.Equal("READY",SqlRuntimeOptionalAdapterStatus.Classify(cap,true,1,true,false,shipmentShape:true).Status);
    }
}
