using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Shipment=GmcSmeta.Core.Db.SqlServerShipments;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentOwnedAdditionTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private static readonly SqlWriteFeedCursor Cursor=new(Guid.Parse("11111111-1111-4111-8111-111111111111"),10,1,42);
    private static readonly DateTime Day=new(2026,12,20);
    private static readonly Shipment.ShipmentInfo Draft=new(5,"3",Day,"receiver","issuer",false,1,"header");
    private static readonly Shipment.ShipmentLineSnapshot Old=new(11,99,BitConverter.DoubleToInt64Bits(2.5),"note ",31,41,"main");
    // Numeric 2 precedes 10; canonical intent field names sort the other way.
    private static readonly Shipment.IssuableRow A=new(31,2,41,"System","Material A","pcs",10m,1m,7m,2m,false);
    private static readonly Shipment.IssuableRow B=new(32,10,42,"System2","Material B","pcs",8m,2m,0m,3m,false,true);
    private static Shipment.RowWriteEvidence E(Shipment.IssuableRow row)=>new(row,null);
    private static SqlWriteValue[] Header()=>new object?[]{7L,false,null,"","3",Day,"receiver","issuer","header",Day}
        .Select(SqlWriteValue.From).ToArray();
    private static Shipment.DraftAddition[] Selected()=>Shipment.SelectOwnedDraftAdditions(Draft,[Old],[E(B),E(A)]);
    private static Shipment.ShipmentLineSnapshot New(long line,long pos,double qty,long contract,long system,string kind)=>
        new(line,pos,BitConverter.DoubleToInt64Bits(qty),string.Empty,contract,system,kind);
    private static SqlServerShipmentPrintData.NativeLine Print(Shipment.ShipmentLineSnapshot line)=>
        new(line.LineId,line.PositionId,line.ContractId,line.SystemId,null,line.QtyBits,1,2,line.Kind,"3",
            "Document","System","Material","pcs",line.Note);

    private static DataTable Table(params Type[] types)
    {
        var result=new DataTable();foreach(var type in types)result.Columns.Add("c"+result.Columns.Count,type);return result;
    }

    private static DataTable[] CandidateTables(string mutation="exact")
    {
        var sources=Table(typeof(long),typeof(long),typeof(long),typeof(string),typeof(string),typeof(string),typeof(double),typeof(double),typeof(bool),
            typeof(long),typeof(long),typeof(string),typeof(long),typeof(long),typeof(long));
        sources.Rows.Add(2L,31L,41L,"System",mutation=="label"?"Material A ":"Material A","pcs",10d,1d,false,
            DBNull.Value,DBNull.Value,mutation=="kind"?"kp":"main",DBNull.Value,DBNull.Value,DBNull.Value);
        sources.Rows.Add(10L,32L,42L,"System2","Material B","pcs",8d,2d,false,20L,DBNull.Value,"dop",20L,
            mutation=="foreign-parent"?41L:42L,DBNull.Value);
        var ledger=Table(typeof(long),typeof(long),typeof(string),typeof(long),typeof(double));
        // Native SQL orders by position_id, movement_id. A peer replacing
        // movement 17 with newly generated 19 leaves unchanged quantity but
        // the new row is sorted after surviving movement 18.
        if(mutation!="replacement")ledger.Rows.Add(2L,17L,"in",DBNull.Value,7d);
        ledger.Rows.Add(2L,18L,"out",13L,mutation=="bits"?Math.BitIncrement(2d):2d);
        if(mutation=="replacement")ledger.Rows.Add(2L,19L,"in",DBNull.Value,7d);
        ledger.Rows.Add(10L,mutation=="duplicate"?18L:21L,"out",14L,3d);
        if(mutation=="extra")ledger.Rows.Add(20L,22L,"back",DBNull.Value,1d);
        return [sources,ledger];
    }
    private static Shipment.DraftAdditionNativeWitness Native(string mutation="exact")
    {
        using var reader=new DataTableReader(CandidateTables(mutation));
        return Shipment.CaptureDraftAdditionNativeWitness(reader,[2,10]);
    }
    private static Shipment.OwnedShipmentAddRows Command(Guid operation,Guid session)=>
        new(Nonce,Cursor,7,Draft,[Old],Selected(),Header(),Native(),operation,session);

    [Fact]
    public void ExistingStockSuggestionAndExplicitAbsentMembershipAreShared()
    {
        var selected=Selected();
        Assert.Equal(new long[]{2,10},selected.Select(row=>row.Candidate.PositionId));
        Assert.Equal(new decimal[]{5,5},selected.Select(row=>row.Quantity));
        Assert.Equal(ShipmentQuantityPolicy.SuggestedFromStock(A.Qty,A.Issued,A.Received),selected[0].Quantity);
        // A genuinely empty ordinary draft is not an immutable document.
        Assert.Single(Shipment.SelectOwnedDraftAdditions(Draft with{Lines=0},[],[E(A)]));
    }

    [Fact]
    public void WholeFilteredRequestMustFitBothBoundsWithoutDroppingRows()
    {
        var limit=Shipment.MaxOwnedDraftAdditionSelection;
        var selected=Enumerable.Range(0,limit+1).Select(i=>E(A with { PositionId=1000+i })).ToArray();
        var empty=Draft with { Lines=0 };
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftAdditions(empty,[],selected));
        Assert.Equal(limit,Shipment.SelectOwnedDraftAdditions(empty,[],selected.Take(limit).ToArray()).Length);
        var originals=Enumerable.Range(0,Shipment.MaxOwnedDraftAdditionLines-1)
            .Select(i=>Old with { LineId=1000+i,PositionId=2000+i }).ToArray();
        var almostFull=Draft with { Lines=originals.Length };
        Assert.Single(Shipment.SelectOwnedDraftAdditions(almostFull,originals,[E(A)]));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftAdditions(almostFull,originals,[E(A),E(B)]));
    }

    private static Shipment.ShipmentLineSnapshot QuantityLine()=>New(17,2,2.5d,31,41,"main") with{Note="keep "};
    private static Shipment.RowWriteEvidence QuantityEvidence()=>new(A,
        new Shipment.ShipmentLineRow(17,2,Draft.Id,A.Name,A.Unit,2.5m,A.Price,A.Qty,A.Issued){ContractId=A.ContractId});
    private static Shipment.DraftAdditionNativeWitness QuantityNative()
    {
        var all=Native();
        return new([all.Sources[0]],all.Ledger.Where(row=>row[0].MatchesNative(A.PositionId)).ToArray());
    }

    [Theory]
    [InlineData("0")][InlineData("-1")][InlineData("0.000001")][InlineData("8.0001")][InlineData("2.5")][InlineData("1.2345678")]
    public void DraftQuantityRequiresExistingPositiveChangedQuantityWithinNativeRemaining(string input)
    {
        var quantity=decimal.Parse(input,System.Globalization.CultureInfo.InvariantCulture);
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftQuantityLine(Draft,[QuantityLine()],QuantityEvidence(),quantity));
    }

    [Fact]
    public void DraftQuantityOwnExactFieldReceiptDoesNotConflictWithOtherLineReadback()
    {
        var line=QuantityLine();var session=Guid.NewGuid();var operation=Guid.NewGuid();
        var evidence=QuantityEvidence();
        Assert.Equal(line,Shipment.SelectOwnedDraftQuantityLine(Draft,[line],evidence,6m));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftQuantityLine(Draft with{Fixed=true},[line],evidence,6m));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftQuantityLine(Draft,[line],evidence with{Line=null},6m));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftQuantityLine(Draft,[line with{Kind="kp"}],evidence,6m));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftQuantityLine(Draft,[line],evidence with{Candidate=A with{IsSub=true}},6m));
        var command=new Shipment.OwnedShipmentDraftQuantity(Nonce,Cursor,7,Draft,line,evidence,6m,Header(),QuantityNative(),operation,session);
        var change=Assert.Single(command.Intent.Changes);
        Assert.True(Shipment.OwnedShipmentDraftQuantity.HasExactIntentShape(command.Intent));
        command.Intent.RequireDurableTargets();
        Assert.Equal(Nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(command.Kind,command));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(command.Kind,Command(Guid.NewGuid(),session)));
        Assert.Equal(6,command.Intent.Expectations.Count);
        Assert.Contains(new SqlWriteExpectation(change.Target,change.Expected),command.Intent.Expectations);
        var extra=command.Intent.Expectations.Where(e=>e.Target!=change.Target).ToArray();
        Assert.Equal(5,extra.Length);
        SqlWriteIntent Malformed(SqlWriteChange c,IEnumerable<SqlWriteExpectation>? expectations=null)=>
            new(Guid.NewGuid(),session,command.Kind,[c],expectations??extra,protocolEpoch:Cursor.ProtocolEpoch);
        foreach(var malformed in new[]{Malformed(change with{Desired=SqlWriteValue.From(0d)}),
            Malformed(change with{Desired=SqlWriteValue.From(6.1234567d)}),
            Malformed(change with{Target=new(SqlWriteEntity.Shipment,Draft.Id,"line_qty_017")}),
            Malformed(change with{Expected=SqlWriteValue.From(2L)}),
            Malformed(change,extra.Skip(1))})
        {
            Assert.False(Shipment.OwnedShipmentDraftQuantity.HasExactIntentShape(malformed));
            Assert.Throws<SqlWriteDependencyException>(malformed.RequireDurableTargets);
        }
        var unrelatedIntent=Malformed(change);
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.Prepare(unrelatedIntent,command));
        Assert.Equal("line_qty_17",change.Target.Field);
        Assert.Equal(2.5d,change.Expected.Value);Assert.Equal(6d,change.Desired.Value);
        var scope=command.PrepareScope(command.Intent).Requests;
        Assert.Equal(SqlWriteScopeKey.ForField(change.Target),Assert.Single(scope.Where(r=>r.Mode==SqlWriteLockMode.Exclusive)).Key);
        Assert.Contains(scope,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Shipment,Draft.Id,SqlWriteScopeRole.Aggregate)&&r.Mode==SqlWriteLockMode.Shared);
        var receipt=new SqlWriteReceipt(command.Intent,[new(change.Target,change.Expected,change.Desired)]);
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var after=line with{QtyBits=BitConverter.DoubleToInt64Bits(6d)};
        // Independent peer changed or even added a different line. Do not
        // compare or overwrite its native payload in this quantity readback.
        var peer=Old with{QtyBits=BitConverter.DoubleToInt64Bits(99d)};
        Assert.True(command.MatchesReadback([Draft with{Lines=2}],[Print(after),Print(peer)],session,confirmed));
        Assert.False(command.MatchesReadback([Draft],[Print(after with{QtyBits=BitConverter.DoubleToInt64Bits(Math.BitIncrement(6d))})],session,confirmed));
        Assert.False(command.MatchesReadback([Draft],[Print(after with{Note="keep"})],session,confirmed));
        Assert.False(command.MatchesReadback([Draft with{Fixed=true}],[Print(after)],session,confirmed));
        Assert.Throws<InvalidOperationException>(()=>command.MatchesReadback([Draft],[Print(after)],Guid.NewGuid(),confirmed));
    }

    [Fact]
    public void DraftQuantityWitnessUsesOnlyAddressedNativeLineRangeAndRefusesLinkedGraph()
    {
        var sql=Shipment.OwnedDraftQuantitySql(new(new(new("shipment_range","empty_movements"),"stock_range"),"line_position_range"),true);
        Assert.Contains("TOP(2) sl.position_id",sql);
        Assert.Contains("FORCESEEK ([line_position_range] (position_id))",sql);
        Assert.Contains("WHERE sl.shipment_id=@id AND sl.position_id=@pid",sql);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL AND c.stage_of IS NULL AND c.stage_rest=0",sql);
        Assert.Contains("TOP(1) m.position_id",sql);
        Assert.Contains("WHERE id=@line AND shipment_id=@sid AND position_id=@pid",Shipment.DraftQuantityUpdateSql);
        Assert.Contains("CONVERT(binary(8),qty)=CONVERT(binary(8),@old)",Shipment.DraftQuantityUpdateSql);
        Assert.DoesNotContain("meta.rev",Shipment.DraftQuantityUpdateSql);
    }

    [Theory]
    [InlineData("fixed")][InlineData("already-present")][InlineData("duplicate")][InlineData("no-remaining")]
    [InlineData("line-evidence")][InlineData("empty")][InlineData("large")][InlineData("foreign-original")]
    [InlineData("tiny")][InlineData("mixed-invalid")]
    public void InvalidOrMixedSelectionRefusesTheWholeDraftAddition(string scenario)
    {
        var draft=scenario switch{"fixed"=>Draft with{Fixed=true},"large"=>Draft with{Lines=256},_=>Draft};
        var old=scenario=="foreign-original"?Old with{Kind="kp"}:Old;
        IReadOnlyList<Shipment.RowWriteEvidence> entries=scenario switch
        {
            "already-present"=>[E(A with{PositionId=99})],"duplicate"=>[E(A),E(A)],
            "no-remaining"=>[E(A with{Issued=10m})],"line-evidence"=>[new(A,new(11,2,5,"Material","pcs",1,1,10,0))],
            "empty"=>[],"tiny"=>[E(A with{Qty=0.000001m,Received=0m,Issued=0m})],
            "mixed-invalid"=>[E(A),E(B with{PositionId=99})],_=>[E(A)]
        };
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftAdditions(draft,[old],entries));
    }

    [Fact]
    public void ExactOwnerReceiptBindsGeneratedIdsToNumericSelectionAndNativeReadback()
    {
        var session=Guid.NewGuid();var command=Command(Guid.NewGuid(),session);
        Assert.Equal(new[]{"add_position_10","add_position_2"},command.Intent.Changes.Select(c=>c.Target.Field));
        Assert.All(command.Intent.Changes,c=>{Assert.Null(c.Expected.Value);Assert.Equal(5d,c.Desired.Value);});
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="selected_source_digest");
        var requests=command.PrepareScope(command.Intent).Requests;
        Assert.Contains(requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Shipment,5,SqlWriteScopeRole.Aggregate)&&r.Mode==SqlWriteLockMode.Exclusive);
        foreach(var id in new long[]{2,10})
            Assert.Contains(requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,id,SqlWriteScopeRole.Aggregate)&&r.Mode==SqlWriteLockMode.Shared);
        Assert.DoesNotContain(requests,r=>r.Key.Resource.Contains("/Contract/")&&r.Mode==SqlWriteLockMode.Exclusive);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var generated=SqlWriteGeneratedIds.Encode(command.Intent,Nonce,[1001,1002]);
        Assert.Throws<InvalidDataException>(()=>command.ConfirmedLineIds(session,confirmed));
        var hydrated=command.BindConfirmedGeneratedIdentity(session,confirmed,generated);
        Assert.Equal(new long[]{1001,1002},command.ConfirmedLineIds(session,hydrated));
        Assert.Throws<InvalidOperationException>(()=>command.ConfirmedLineIds(Guid.NewGuid(),hydrated));
        Assert.Throws<InvalidDataException>(()=>command.BindConfirmedGeneratedIdentity(session,hydrated,
            SqlWriteGeneratedIds.Encode(command.Intent,Nonce,[1002,1001])));
        Assert.Throws<InvalidDataException>(()=>command.BindConfirmedGeneratedIdentity(session,confirmed,
            SqlWriteGeneratedIds.Encode(command.Intent,Nonce,[11,1002])));
        var one=New(1001,2,5,31,41,"main");var two=New(1002,10,5,32,42,"dop");
        var after=Draft with{Lines=3};
        Assert.True(command.MatchesReadback([after],[Print(Old),Print(one),Print(two)],session,hydrated));
        Assert.False(command.MatchesReadback([after],[Print(Old),Print(one with{LineId=1002}),Print(two with{LineId=1001})],session,hydrated));
        Assert.False(command.MatchesReadback([after],[Print(Old with{Note="note"}),Print(one),Print(two)],session,hydrated));
        Assert.False(command.MatchesReadback([after],[Print(Old),Print(one with{QtyBits=BitConverter.DoubleToInt64Bits(Math.BitIncrement(5d))}),Print(two)],session,hydrated));
        Assert.False(command.MatchesReadback([after with{Fixed=true}],[Print(Old),Print(one),Print(two)],session,hydrated));
    }

    [Theory]
    [InlineData("replacement")][InlineData("bits")][InlineData("label")]
    public void NativeWitnessRejectsSameTotalMovementReplacementAndRawSourceChanges(string mutation)
    {
        var first=Native();var second=Native(mutation);
        Assert.False(first.Matches(second));Assert.NotEqual(first.Digest(),second.Digest());
        Assert.True(first.Matches(first.Freeze()));
    }

    [Theory]
    [InlineData("foreign-parent")][InlineData("kind")][InlineData("duplicate")][InlineData("extra")]
    public void NativeWitnessRequiresExactSelectedIdentityHierarchyAndEveryMovement(string mutation)
    {
        Assert.Throws<DBConcurrencyException>(()=>Native(mutation));
    }

    private static DataTable Created(long id,long position,double qty=5,string? note="",long shipment=5)
    {
        var table=Table(typeof(long),typeof(long),typeof(long),typeof(double),typeof(string));
        table.Rows.Add(id,shipment,position,qty,note is null?DBNull.Value:note);return table;
    }
    [Theory]
    [InlineData("exact",true)][InlineData("duplicate",false)][InlineData("old-id",false)][InlineData("position",false)]
    [InlineData("bits",false)][InlineData("note",false)][InlineData("shipment",false)][InlineData("extra-result",false)]
    public void OutputMustContainOneExactGeneratedIdentityPerSelectedRow(string mutation,bool accepted)
    {
        var first=Created(mutation=="old-id"?Old.LineId:1001,2);
        var second=Created(mutation=="duplicate"?1001:1002,mutation=="position"?2:10,
            mutation=="bits"?Math.BitIncrement(5d):5d,mutation=="note"?null:"",mutation=="shipment"?6:5);
        using var reader=new DataTableReader(mutation=="extra-result"?[first,second,Created(1003,11)]:[first,second]);
        if(accepted)Assert.Equal(new long[]{1001,1002},Shipment.ReadCreatedDraftAdditions(reader,5,Selected(),[Old]));
        else Assert.Throws<DBConcurrencyException>(()=>Shipment.ReadCreatedDraftAdditions(reader,5,Selected(),[Old]));
    }

    private static DataTable[] GraphTables(bool after,string mutation="exact")
    {
        var header=Table(typeof(long),typeof(bool),typeof(DateTime),typeof(string),typeof(string),typeof(DateTime),typeof(string),typeof(string),typeof(string),typeof(DateTime));
        header.Rows.Add(7L,false,DBNull.Value,"","3",Day,"receiver","issuer",mutation=="header"?"changed":"header",Day);
        var lines=Table(typeof(long),typeof(long),typeof(double),typeof(string),typeof(long),typeof(long),typeof(long),typeof(string));
        lines.Rows.Add(99L,11L,2.5d,mutation=="old-note"?"note":"note ",41L,31L,7L,"main");
        if(after)
        {
            lines.Rows.Add(2L,1001L,5d,"",41L,31L,7L,"main");
            lines.Rows.Add(10L,mutation=="wrong-id"?1003L:1002L,5d,"",42L,32L,mutation=="foreign"?9L:7L,"dop");
        }
        var movements=Table(typeof(long),typeof(long),typeof(string),typeof(double),typeof(DateTime),typeof(string),typeof(string),typeof(string),typeof(DateTime));
        if(mutation=="movement")movements.Rows.Add(99L,27L,"out",1d,Day,"","","user",Day);
        return [header,lines,movements];
    }

    [Theory]
    [InlineData("exact",true)][InlineData("old-note",false)][InlineData("wrong-id",false)][InlineData("foreign",false)]
    [InlineData("header",false)][InlineData("movement",false)]
    public void CommonNativeTerminalProofChecksOldRowsNewRowsHeaderAndEmptyShipmentMovements(string mutation,bool accepted)
    {
        using var before=new DataTableReader(GraphTables(false));
        var witness=Shipment.CaptureShipmentRemovalWitness(before,7,false,new HashSet<long>(),[Old],retainWholeDraft:true);
        var expected=Shipment.ExpectedDraftAdditionGraph(witness,7,[New(1001,2,5,31,41,"main"),New(1002,10,5,32,42,"dop")]);
        using var after=new DataTableReader(GraphTables(true,mutation));
        if(accepted)Shipment.RequireDraftAdditionTerminal(after,expected);
        else Assert.Throws<DBConcurrencyException>(()=>Shipment.RequireDraftAdditionTerminal(after,expected));
    }

    [Fact]
    public void AdditionOptInRequiresBothOrdinaryDraftRightsAndNativeGeneratedProof()
    {
        const string kind=Shipment.OwnedShipmentAddRows.FixtureKind;
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        var adapter=Command(Guid.NewGuid(),Guid.NewGuid());
        Assert.Equal(Nonce,SqlWriteExecutor.Prepare(adapter.Intent,adapter).FixtureNonce);
        using var bind=new SqlCommand();
        var manifest=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(bind,guidRuntime:false);
        Assert.Equal(kind,bind.Parameters["@manifestShipmentAddRowsKind"].Value);
        Assert.Contains(" + CASE WHEN flags.k45=1 AND flags.k41=1 AND flags.k40=1 AND flags.k39=1 THEN 1 ELSE 0 END",manifest);
        using var fence=new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(fence,kind);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate,fence.CommandText);
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(row=>row.Kind==kind);
        Assert.Equal("MISSING",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,0,true,true).Status);
        Assert.Equal("GENERATED_ID_SLOT_NOT_VERIFIED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false,shipmentShape:true).Reason);
        Assert.Equal("SHIPMENT_DRAFT_ADDITION_NATIVE_RANGES_NOT_VERIFIED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,true).Reason);
        Assert.Equal("READY",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,true,shipmentShape:true).Status);
    }

    [Fact]
    public void OnlyExactAddressedRangesAndGeneratedOutputAreUsed()
    {
        var sql=Shipment.DraftAdditionNativeSql("movement_range",2,true);
        Assert.Contains("HOLDLOCK,ROWLOCK,FORCESEEK ([movement_range] (position_id))",sql);
        Assert.Contains("INNER LOOP JOIN dbo.positions p WITH (HOLDLOCK,ROWLOCK,FORCESEEK)",sql);
        Assert.Contains("TOP(@take)",sql);Assert.DoesNotContain("TABLOCK",sql,StringComparison.OrdinalIgnoreCase);
        var insert=Shipment.DraftAdditionInsertSql("line_range");
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.shipment_id,INSERTED.position_id,INSERTED.qty,INSERTED.note INTO @created",insert);
        Assert.Contains("WHERE NOT EXISTS",insert);Assert.Contains("FORCESEEK ([line_range] (shipment_id))",insert);
        Assert.Contains("generated_identity",SqlShipmentDraftAdditionRanges.NativeShapeSql);
        Assert.Contains("i.allow_row_locks=1",SqlShipmentDraftAdditionRanges.RangeProofSql);
    }
}
