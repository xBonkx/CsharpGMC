using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCatalogLeafMergeTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid operation=Guid.NewGuid(),session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private SqlCatalogRenameCommand.Basis Source()=>new(nonce,floor,
        new(10,Catalog.Key("Лист","шт"),"Лист","шт",1,new string('A',64)),LeafMergeReady:true);
    private static SqlCatalogRenameCommand.Row Target()=>new(20,Catalog.Key("Другой","шт"),"Другой","шт",0,
        SqlCatalogRenameCommand.EmptyLinksDigest);
    private SqlCatalogLeafMergeCommand.NativeLeaf Leaf()=>new(
        new(31,32,floor.ProtocolEpoch,"kp","kp",null,null,null,"",null,null,null,false,true),
        new SqlEstimateIdentityOriginal.Row(40,41,null,null,false,SqlWriteValue.From("Лист "),SqlWriteValue.From("шт"),
            SqlWriteValue.From(10L),SqlWriteValue.From(2.67543249d),SqlWriteValue.From(null),SqlWriteValue.From("{}"),
            SqlWriteValue.From("{}")) { Price=SqlWriteValue.From(11.25d),Purchase=SqlWriteValue.From(null),Order=SqlWriteValue.From(3) },
        SqlWriteValue.From(19.125000000000004d),"Объект","КП","Раздел");
    private SqlCatalogLeafMergeCommand Command()=>new(Source(),new(Target(),[Leaf()],floor),Target().Key,operation,session);

    [Fact]
    public void OneLeafOrdinaryKpKeepsExactNativeOwnerAndOnlyChangesTheCatalogLink()
    {
        var command=Command(); var original=Assert.Single(command.Confirmed.Leaves);
        Assert.True(original.Eligible(10));
        Assert.False(original.Eligible(20));
        Assert.False((original with { Owner=original.Owner with { Locked=true } }).Eligible(10));
        Assert.False((original with { Owner=original.Owner with { StageOf=42 } }).Eligible(10));
        Assert.False((original with { Owner=original.Owner with { CompanyId=5 } }).Eligible(10));
        Assert.True((original with { Owner=original.Owner with { CompanyId=5 } }).Eligible(10,allowCompany:true));
        Assert.False((original with { Owner=original.Owner with { CompanyId=0 } }).Eligible(10,allowCompany:true));
        Assert.False((original with { Owner=original.Owner with { CompanyId=5,StageOf=40 } }).Eligible(10,allowCompany:true));
        Assert.False((original with { Row=original.Row with { Parent=41 } }).Eligible(10));
        Assert.False((original with { Row=original.Row with { StageSource=42 } }).Eligible(10));
        Assert.False((original with { Row=original.Row with { Formulas=SqlWriteValue.From("{\"qty\":\"1+2\"}") } }).Eligible(10));
        Assert.False((original with { Row=original.Row with { Extra=SqlWriteValue.From("{\"m2\":1}") } }).Eligible(10));
        Assert.True(command.MatchesBefore(command.Original.Item,command.Confirmed.Target,[original]));
        Assert.False(command.MatchesBefore(command.Original.Item,command.Confirmed.Target,[original with {
            Row=original.Row with { Quantity=SqlWriteValue.From(2.675d) }}]));
        Assert.False(command.MatchesBefore(command.Original.Item,command.Confirmed.Target,[original with { DocumentName="Переименован" }]));
        Assert.True(command.MatchesAfter(command.ExpectedTarget,[original.Redirected(20)]));
        Assert.False(command.MatchesAfter(command.ExpectedTarget,[original.Redirected(20) with {
            Row=original.Redirected(20).Row with { Price=SqlWriteValue.From(11.24d) }}]));
        Assert.Equal(2,command.Intent.Changes.Count);
        var link=Assert.Single(command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position,40,"catalog_item_id"),link.Target);
        Assert.Equal(10L,link.Expected.Value); Assert.Equal(20L,link.Desired.Value);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,31,"name"),SqlWriteValue.From("КП")),command.Intent.Expectations);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Position,40,"work_price"),original.Work),command.Intent.Expectations);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,31,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            command.PrepareScope(command.Intent).Requests);
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,command.Intent,schema32FixtureNonce:nonce);
        Assert.Contains("CONVERT(varbinary(128),@manifestCatalogLeafMergeKind)",entry.CommandText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoIndependentLeavesOfOneKpFormOneExactReviewedPacket(bool differentSection)
    {
        var source=Source() with { Item=Source().Item with { Uses=2 } };
        var first=Leaf();
        var second=first with { Row=first.Row with { Id=50,System=differentSection?51:41,Name=SqlWriteValue.From("Другой лист") },
            SystemName=differentSection?"Другой раздел":first.SystemName };
        var packet=new[]{first,second};
        var command=new SqlCatalogLeafMergeCommand(source,new(Target(),packet,floor),Target().Key,operation,session);
        Assert.True(SqlCatalogLeafMergeCommand.Supports(2));
        Assert.True(SqlCatalogLeafMergeCommand.Supports(3));
        Assert.Equal(2,command.ExpectedTarget.Uses);
        Assert.Equal(3,command.Intent.Changes.Count);
        Assert.Equal(new[]{40L,50L},command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position).Select(c=>c.Target.Id));
        Assert.All(command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position),c=>{
            Assert.Equal("catalog_item_id",c.Target.Field);
            Assert.Equal(10L,c.Expected.Value); Assert.Equal(20L,c.Desired.Value);
        });
        var scopes=command.PrepareScope(command.Intent).Requests;
        foreach(var leaf in packet)
        {
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position,leaf.Id,SqlWriteScopeRole.Field,"catalog_item_id"),
                SqlWriteLockMode.Exclusive),scopes);
            Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Position,leaf.Id,"work_price"),leaf.Work),command.Intent.Expectations);
        }
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,31,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),scopes);
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        Assert.True(command.MatchesBefore(source.Item,Target(),packet));
        Assert.True(command.MatchesAfter(command.ExpectedTarget,[first.Redirected(20),second.Redirected(20)]));
        Assert.False(command.MatchesAfter(command.ExpectedTarget,[first.Redirected(20)]));
        Assert.False(command.MatchesAfter(command.ExpectedTarget,[first.Redirected(20),second.Redirected(20) with {
            Row=second.Redirected(20).Row with { Unit=SqlWriteValue.From("м") }}]));
        packet[1]=second with { Row=second.Row with { Quantity=SqlWriteValue.From(0.5d) } };
        Assert.False(command.MatchesBefore(source.Item,Target(),packet));
        Assert.Equal(second,command.Confirmed.Leaves[1]);
        foreach(var invalid in new SqlCatalogLeafMergeCommand.NativeLeaf[][] {
            [first], [first,first], [second,first], [first,second,second],
            [first,second with { Owner=second.Owner with { ContractId=33,Locked=true } }],
            [first,second with { Row=second.Row with { Parent=first.Id } }],
            [first,second with { Row=second.Row with { Catalog=SqlWriteValue.From(99L) } }] })
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(source,new(Target(),invalid,floor),
                Target().Key,operation,session));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(SqlCatalogLeafMergeCommand.MaxLeaves)]
    public void FullSameKpPacketFitsOrdinaryScopeBudgetAndRetainsLastPeerWitness(int count)
    {
        var first=Leaf();
        var packet=Enumerable.Range(1,count).Select(i=>first with { Row=first.Row with {
            Id=40+i,System=100+i,Name=SqlWriteValue.From(new string('A',2000)) },SystemName=$"Раздел {i}" }).ToArray();
        var source=Source() with { Item=Source().Item with { Uses=count } };
        var command=new SqlCatalogLeafMergeCommand(source,new(Target(),packet,floor),Target().Key,operation,session);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.Equal(52,SqlCatalogLeafMergeCommand.MaxLeaves);
        Assert.InRange(count,3,SqlCatalogRenameCommand.MaxLinks);
        Assert.InRange(count,3,SqlWriteQueueMode.MaxPendingCommands);
        Assert.Equal(nonce,prepared.FixtureNonce);
        var scopes=command.PrepareScope(command.Intent);
        Assert.False(scopes.IsFinancialSelection);
        Assert.Equal(9+19*count,scopes.Requests.Count);
        Assert.True(scopes.Requests.Count<=SqlWriteScopeLocks.MaxDomainRequests);
        Assert.True(9+19*(SqlCatalogLeafMergeCommand.MaxLeaves+1)>SqlWriteScopeLocks.MaxDomainRequests);
        Assert.Equal(count+1,command.Intent.Changes.Count);
        Assert.Equal(packet.Select(leaf=>leaf.Id),command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position).Select(c=>c.Target.Id));
        var expected=packet.Select(leaf=>leaf.Redirected(20)).ToArray();
        Assert.True(command.MatchesAfter(command.ExpectedTarget,expected));
        expected[^1]=expected[^1] with { Work=SqlWriteValue.From(0d) };
        Assert.False(command.MatchesAfter(command.ExpectedTarget,expected));
        packet[^1]=packet[^1] with { Owner=packet[^1].Owner with { ContractId=33 } };
        Assert.False(command.MatchesBefore(source.Item,Target(),packet));
        packet[^1]=packet[^1] with { Owner=packet[^1].Owner with { Locked=true } };
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(source,new(Target(),packet,floor),
            Target().Key,operation,session));
        var tooMany=SqlCatalogLeafMergeCommand.MaxLeaves+1;
        Assert.False(SqlCatalogLeafMergeCommand.Supports(tooMany));
        var oversized=Enumerable.Range(1,tooMany).Select(i=>first with { Row=first.Row with { Id=40+i } }).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(source with { Item=source.Item with { Uses=tooMany } },
            new(Target(),oversized,floor),Target().Key,operation,session));
    }

    [Theory]
    [InlineData(true,2)]
    [InlineData(false,2)]
    [InlineData(true,51)]
    [InlineData(false,51)]
    public void TwoReviewedUnsignedKpsKeepSeparateOwnerProofsInOneAtomicCatalogMerge(bool sameObject,int count)
    {
        var first=Leaf();
        var second=first with { Owner=first.Owner with { ContractId=55,ObjectId=sameObject?32:56 },
            DocumentName="Другое КП",ObjectName=sameObject?first.ObjectName:"Другой объект",SystemName="Новый раздел" };
        var packet=Enumerable.Range(1,count).Select(i=>{
            var leaf=i%2==0?second:first;
            return leaf with { Row=leaf.Row with { Id=40+i,System=100+i } };
        }).ToArray();
        var source=Source() with { Item=Source().Item with { Uses=count } };
        var command=new SqlCatalogLeafMergeCommand(source,new(Target(),packet,floor),Target().Key,operation,session);
        var scopes=command.PrepareScope(command.Intent);
        Assert.Equal(9+19*count+(sameObject?3:5),scopes.Requests.Count);
        Assert.True(scopes.Requests.Count<=SqlWriteScopeLocks.MaxDomainRequests);
        foreach(var owner in new[]{first.Owner,second.Owner})
        {
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Membership),
                SqlWriteLockMode.Shared),scopes.Requests);
            Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,owner.ContractId,"object_id"),
                SqlWriteValue.From(owner.ObjectId)),command.Intent.Expectations);
        }
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        Assert.Equal(count+1,command.Intent.Changes.Count);
        Assert.True(command.MatchesBefore(source.Item,Target(),packet));
        Assert.True(command.MatchesAfter(command.ExpectedTarget,packet.Select(leaf=>leaf.Redirected(20)).ToArray()));
        var changed=(SqlCatalogLeafMergeCommand.NativeLeaf[])packet.Clone();
        changed[1]=changed[1] with { Owner=changed[1].Owner with { Locked=true } };
        Assert.False(command.MatchesBefore(source.Item,Target(),changed));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(source,new(Target(),changed,floor),
            Target().Key,operation,session));
        var third=second with { Owner=second.Owner with { ContractId=57 }, Row=second.Row with { Id=999,System=999 } };
        var three=new[]{packet[0],packet[1],third};
        Assert.True(SqlCatalogLeafMergeCommand.EligiblePacket(three,10,3));
        var wrongSystem=packet[1] with { Row=packet[1].Row with { System=packet[0].Row.System }, SystemName=packet[0].SystemName };
        Assert.False(SqlCatalogLeafMergeCommand.EligiblePacket([packet[0],wrongSystem],10,2));
        var tooMany=Enumerable.Range(1,SqlCatalogLeafMergeCommand.MaxLeaves).Select(i=>{
            var leaf=i%2==0?second:first;
            return leaf with { Row=leaf.Row with { Id=40+i,System=100+i } };
        }).ToArray();
        Assert.False(SqlCatalogLeafMergeCommand.EligiblePacket(tooMany,10,tooMany.Length));
    }

    [Theory]
    [InlineData(true,3)]
    [InlineData(false,3)]
    [InlineData(true,45)]
    [InlineData(false,41)]
    public void AnyNumberOfExplicitOrdinaryOwnersFitsTheActualScopeBudget(bool sameObject,int count)
    {
        var first=Leaf();
        var packet=Enumerable.Range(1,count).Select(i=>first with {
            Owner=first.Owner with { ContractId=100+i,ObjectId=sameObject?32:200+i },
            Row=first.Row with { Id=300+i,System=400+i },
            DocumentName=$"КП {i}",ObjectName=sameObject?first.ObjectName:$"Объект {i}",SystemName=$"Раздел {i}" }).ToArray();
        var objects=sameObject?1:count;
        Assert.True(SqlCatalogLeafMergeCommand.SupportsPacketOwners(count,count,objects));
        Assert.False(SqlCatalogLeafMergeCommand.SupportsPacketOwners(count,count+1,objects));
        if(count>3) Assert.False(SqlCatalogLeafMergeCommand.SupportsPacketOwners(count+1,count+1,sameObject?1:count+1));
        var source=Source() with { Item=Source().Item with { Uses=count } };
        var command=new SqlCatalogLeafMergeCommand(source,new(Target(),packet,floor),Target().Key,operation,session);
        var scopes=command.PrepareScope(command.Intent);
        Assert.Equal(4+19*count+3*count+2*objects,scopes.Requests.Count);
        Assert.True(scopes.Requests.Count<=SqlWriteScopeLocks.MaxDomainRequests);
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        Assert.Equal(count+1,command.Intent.Changes.Count);
        foreach(var leaf in packet)
        {
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,leaf.Owner.ContractId,SqlWriteScopeRole.Membership),
                SqlWriteLockMode.Shared),scopes.Requests);
            Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,leaf.Owner.ContractId,"name"),SqlWriteValue.From(leaf.DocumentName)),command.Intent.Expectations);
        }
        Assert.True(command.MatchesBefore(source.Item,Target(),packet));
        Assert.True(command.MatchesAfter(command.ExpectedTarget,packet.Select(leaf=>leaf.Redirected(20)).ToArray()));
        if(count>3)
        {
            var extra=first with { Owner=first.Owner with { ContractId=999,ObjectId=sameObject?32:998 },
                Row=first.Row with { Id=999,System=999 },DocumentName="Ещё одно КП",ObjectName=sameObject?first.ObjectName:"Ещё объект" };
            var oversized=packet.Append(extra).ToArray();
            Assert.False(SqlCatalogLeafMergeCommand.EligiblePacket(oversized,10,oversized.Length));
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(source with { Item=source.Item with { Uses=oversized.Length } },
                new(Target(),oversized,floor),Target().Key,operation,session));
        }
        // A separate actual company KP is an eligible owner, not a way to
        // accept a different company on an already reviewed native row.
        packet[^1]=packet[^1] with { Owner=packet[^1].Owner with { CompanyId=5 } };
        Assert.False(command.MatchesBefore(source.Item,Target(),packet));
        var companyCommand=new SqlCatalogLeafMergeCommand(source,new(Target(),packet,floor),Target().Key,operation,session);
        Assert.Equal(scopes.Requests.Count,companyCommand.PrepareScope(companyCommand.Intent).Requests.Count);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,packet[^1].Owner.ContractId,"company_id"),SqlWriteValue.From(5L)),companyCommand.Intent.Expectations);
        Assert.False(SqlCatalogLeafMergeCommand.EligiblePacket(packet,10,packet.Length)); // delete still refuses
        packet[^1]=packet[^1] with { Owner=packet[^1].Owner with { CompanyId=0 } };
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(source,new(Target(),packet,floor),
            Target().Key,operation,session));
    }

    private static object?[] Price(long id,long? contract=7L,string? date="date ",long bits=11L,long? purchase=null)=>
        [id,contract,BitConverter.GetBytes(bits),purchase is long raw?BitConverter.GetBytes(raw):null,date,
            new DateTime(2026,1,1).AddTicks(1234567)];
    private static object?[] Position(SqlCatalogLeafMergeCommand.NativeLeaf leaf)=>
        [leaf.Id,leaf.Row.System,null,BitConverter.GetBytes((double)leaf.Row.Quantity.Value!),
            BitConverter.GetBytes((double)leaf.Row.Price.Value!),leaf.Row.Purchase.Value is double purchase?BitConverter.GetBytes(purchase):null,
            BitConverter.GetBytes((double)leaf.Work.Value!),
            new byte[32],leaf.Row.Unit.Value];
    private static SqlCatalogRenameCommand.NativeCard Card(SqlCatalogRenameCommand.Row item,
        IReadOnlyList<object?[]> positions,IReadOnlyList<object?[]> history)=>
        new(item with { Uses=positions.Count,Links=SqlCatalogRenameCommand.DigestLinks(positions,history) },positions,history);

    [Theory]
    [InlineData(1,0,1)]
    [InlineData(0,1,2)]
    [InlineData(1,1,2)]
    [InlineData(4097,5903,52)]
    [InlineData(10000,0,1)]
    [InlineData(0,10000,1)]
    public void OrdinaryLeavesAndBothNativeHistoryRangesHaveOneExactReceiptAndUnchangedScopeBudget(
        int sourceCount,int targetCount,int leafCount)
    {
        var first=Leaf();
        var leaves=Enumerable.Range(1,leafCount).Select(i=>first with { Row=first.Row with { Id=40+i,System=100+i } }).ToArray();
        var positions=leaves.Select(Position).ToArray();
        var source=Enumerable.Range(targetCount+1,sourceCount).Select(i=>Price(i,contract:null)).ToArray();
        var target=Enumerable.Range(1,targetCount).Select(i=>Price(i,purchase:0L)).ToArray();
        var a=Card(Source().Item,positions,source);
        var b=Card(Target(),[],target);
        var basis=Source() with { Item=a.Item,LeafHistoryMergeReady=true };
        var review=SqlCatalogLeafMergeCommand.ReviewLinks(a,b).History!;
        var command=new SqlCatalogLeafMergeCommand(basis,new(b.Item,leaves,floor,review),b.Item.Key,operation,session);
        Assert.Equal(SqlCatalogLeafMergeCommand.FixtureKind,command.Kind);
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        Assert.Equal(9+19*leafCount,command.PrepareScope(command.Intent).Requests.Count);
        Assert.Equal(leafCount+1+(sourceCount>0?1:0),command.Intent.Changes.Count);
        Assert.Equal(leaves.Select(x=>x.Id),command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position).Select(c=>c.Target.Id));
        Assert.Equal(SqlWriteValue.From(review.DigestSource(a.Item)),command.Intent.Changes.Single(c=>c.Target.Field=="merge_leaf").Expected);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.CatalogItem,b.Item.Id,"merge_destination"),
            SqlWriteValue.From(review.DigestTarget(b.Item))),command.Intent.Expectations);
        if(sourceCount>0)
            Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.CatalogItem,b.Item.Id,"merged_history") &&
                c.Expected.Equals(SqlWriteValue.From(review.TargetDigest)) && c.Desired.Equals(SqlWriteValue.From(review.MergedDigest)));
        else Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Field=="merged_history");
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var decoded=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),command.Intent);
        Assert.Equal(receipt.Changes,decoded.Changes);
        Assert.True(command.MatchesBefore(a.Item,b.Item,leaves,review));
        Assert.False(command.MatchesBefore(a.Item,b.Item,leaves)); // missing exact native history
        var merged=target.Concat(source).ToArray();
        var redirected=leaves.Select(leaf=>leaf.Redirected(b.Item.Id)).ToArray();
        var expected=Card(b.Item,positions,merged);
        Assert.Equal(expected.Item,command.ExpectedTarget);
        Assert.True(command.MatchesAfter(expected.Item,redirected,merged));
        Assert.False(command.MatchesAfter(expected.Item,redirected)); // receipt alone proves no postimage
        Assert.False(command.MatchesAfter(expected.Item,redirected,merged.Skip(1).ToArray()));
        Assert.False(command.MatchesAfter(expected.Item,redirected.Skip(1).ToArray(),merged));
        // Change just the last native history row, without a display digest/owner change.
        var changed=merged.ToArray();
        changed[^1]=Price(sourceCount+targetCount,bits:12L);
        Assert.False(command.MatchesAfter(expected.Item,redirected,changed));
        if(sourceCount>SqlCatalogFillWorkRanges.MaxHistoryTotal)
            Assert.False(command.MatchesAfter(expected.Item,redirected,target.Concat(source.Take(2048)).ToArray()));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(basis with { LeafHistoryMergeReady=false },
            new(b.Item,leaves,floor,review),b.Item.Key,operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(basis,
            new(b.Item with { Uses=1 },leaves,floor,review),b.Item.Key,operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCatalogLeafMergeCommand.ReviewLinks(a,Card(b.Item,[positions[0]],target)));
    }

    [Fact]
    public void ReviewedCompositeRejectsChangedSourceOrTargetHistoryExactBitsAndPositionWitness()
    {
        var leaf=Leaf();
        var a=Card(Source().Item,[Position(leaf)],[Price(31,contract:null)]);
        var b=Card(Target(),[],[Price(22,purchase:0L)]);
        var history=SqlCatalogLeafMergeCommand.ReviewLinks(a,b).History!;
        var command=new SqlCatalogLeafMergeCommand(Source() with { Item=a.Item,LeafHistoryMergeReady=true },
            new(b.Item,[leaf],floor,history),b.Item.Key,operation,session);
        foreach(var changed in new object?[][]{Price(31,contract:1L),Price(31,contract:null,date:"date"),
            Price(31,contract:null,bits:12L),Price(31,contract:null,purchase:0L),Price(32,contract:null)})
            Assert.False(command.MatchesBefore(a.Item,b.Item,[leaf],SqlCatalogLeafMergeCommand.ReviewLinks(
                a with { History=[changed] },b).History));
        var ticks=b.History[0].ToArray();
        ticks[5]=((DateTime)ticks[5]!).AddTicks(1);
        Assert.False(command.MatchesBefore(a.Item,b.Item,[leaf],SqlCatalogLeafMergeCommand.ReviewLinks(a,b with { History=[ticks] }).History));
        Assert.False(command.MatchesBefore(a.Item,b.Item,[leaf with { Work=SqlWriteValue.From(0d) }],history));
        // Matching card display does not replace the exact joint native digest.
        var changedPosition=a.Positions[0].ToArray();
        changedPosition[3]=BitConverter.GetBytes(2.67543248d);
        Assert.False(command.MatchesBefore(a.Item,b.Item,[leaf],SqlCatalogLeafMergeCommand.ReviewLinks(
            a with { Positions=[changedPosition] },b).History));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCatalogLeafMergeCommand.ReviewLinks(a,b with { History=a.History }));
        var tooMany=Enumerable.Range(1,10000).Select(i=>Price(100L+i)).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCatalogLeafMergeCommand.ReviewLinks(a,b with { History=tooMany }));
    }

    [Theory]
    [InlineData(1,1,false,0,0,false)]
    [InlineData(1,1,true,6000,4000,false)]
    [InlineData(26,26,false,0,0,false)]
    [InlineData(51,1,false,6000,4000,false)]
    [InlineData(1,51,false,6000,4000,false)]
    [InlineData(25,26,true,6000,4000,false)]
    [InlineData(0,1,false,0,0,false)]
    [InlineData(0,52,false,0,0,false)]
    [InlineData(0,52,false,10000,0,false)]
    [InlineData(0,52,false,0,10000,false)]
    [InlineData(0,52,true,4097,5903,false)]
    [InlineData(1,1,false,0,0,true)]
    [InlineData(25,26,true,0,0,true)]
    [InlineData(26,26,false,4097,5903,true)]
    [InlineData(0,52,false,0,0,true)]
    [InlineData(0,52,false,0,10000,true)]
    public void UsedTargetRetainsAllNativeLeavesInTheSameOrdinaryScopeBudget(
        int sourceCount,int retainedCount,bool differentOwner,int sourceHistoryCount,int targetHistoryCount,bool company)
    {
        var first=Leaf();
        if(company)first=first with { Owner=first.Owner with { CompanyId=5 } };
        var moving=Enumerable.Range(1,sourceCount).Select(i=>first with {
            Row=first.Row with { Id=100+i*2,System=100+i*2 }
        }).ToArray();
        var owner=differentOwner?first.Owner with { ContractId=55,ObjectId=56,CompanyId=company?null:first.Owner.CompanyId }:first.Owner;
        var retained=Enumerable.Range(1,retainedCount).Select(i=>first with {
            Owner=owner,DocumentName=differentOwner?"Другое КП":first.DocumentName,ObjectName=differentOwner?"Другой объект":first.ObjectName,
            Row=first.Row with { Id=100+i*2-1,System=100+i*2-1,Catalog=SqlWriteValue.From(20L),
                Name=SqlWriteValue.From("Не менять"),Purchase=SqlWriteValue.From(0d) }
        }).ToArray();
        var history=sourceHistoryCount+targetHistoryCount>0;
        var sourceHistory=Enumerable.Range(targetHistoryCount+1,sourceHistoryCount).Select(i=>Price(i,contract:null)).ToArray();
        var targetHistory=Enumerable.Range(1,targetHistoryCount).Select(i=>Price(i,purchase:0L)).ToArray();
        var a=Card(Source().Item,moving.Select(Position).ToArray(),sourceHistory);
        var b=Card(Target(),retained.Select(Position).ToArray(),targetHistory);
        var links=SqlCatalogLeafMergeCommand.ReviewLinks(a,b);
        var basis=Source() with { Item=a.Item,LeafHistoryMergeReady=history };
        var review=new SqlCatalogLeafMergeCommand.Review(b.Item,moving,floor,links.History) {
            RetainedLeaves=retained,MergedLinks=links.MergedLinks };
        var command=new SqlCatalogLeafMergeCommand(basis,review,b.Item.Key,operation,session);
        Assert.True(SqlCatalogLeafMergeCommand.EligiblePair(moving,a.Item.Id,sourceCount,retained,b.Item.Id,retainedCount,allowCompany:company));
        if(company)
        {
            Assert.False(SqlCatalogLeafMergeCommand.EligiblePair(moving,a.Item.Id,sourceCount,retained,b.Item.Id,retainedCount));
            foreach(var nativeOwner in SqlCatalogLeafMergeCommand.Owners(moving.Concat(retained).ToArray()))
                Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,nativeOwner.ContractId,"company_id"),
                    SqlWriteValue.From(nativeOwner.CompanyId)),command.Intent.Expectations);
            foreach(var actual in moving.Concat(retained))
                Assert.True(actual.Eligible(actual.Row.Catalog.Value as long?,allowCompany:true));
        }
        var scopes=command.PrepareScope(command.Intent).Requests;
        Assert.Equal(9+19*(sourceCount+retainedCount)+(sourceCount>0&&differentOwner?5:0),scopes.Count);
        Assert.InRange(scopes.Count,1,SqlWriteScopeLocks.MaxDomainRequests);
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        Assert.Equal(sourceCount+1+(sourceHistoryCount>0?1:0),command.Intent.Changes.Count);
        Assert.Equal(moving.Select(leaf=>leaf.Id),command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position).Select(c=>c.Target.Id));
        foreach(var leaf in retained)
        {
            var link=new SqlWriteTarget(SqlWriteEntity.Position,leaf.Id,"catalog_item_id");
            Assert.DoesNotContain(command.Intent.Changes,c=>c.Target==link);
            Assert.Contains(new SqlWriteExpectation(link,SqlWriteValue.From(b.Item.Id)),command.Intent.Expectations);
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position,leaf.Id,SqlWriteScopeRole.Field,"catalog_item_id"),
                SqlWriteLockMode.Shared),scopes);
            Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Position,leaf.Id,"work_price"),leaf.Work),command.Intent.Expectations);
        }
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        Assert.Equal(receipt.Changes,SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),command.Intent).Changes);
        Assert.True(command.MatchesBefore(a.Item,b.Item,moving,links.History,retained,links.MergedLinks));
        Assert.False(command.MatchesBefore(a.Item,b.Item,moving,links.History,[],links.MergedLinks));
        Assert.False(command.MatchesBefore(a.Item,b.Item,moving,links.History,retained,new string('X',64)));
        var mergedPositions=a.Positions.Concat(b.Positions).OrderBy(row=>(long)row[0]!).ToArray();
        var mergedHistory=targetHistory.Concat(sourceHistory).ToArray();
        var expected=Card(b.Item,mergedPositions,mergedHistory);
        var after=moving.Select(leaf=>leaf.Redirected(b.Item.Id)).Concat(retained).OrderBy(leaf=>leaf.Id).ToArray();
        Assert.Equal(expected.Item,command.ExpectedTarget);
        Assert.True(command.MatchesAfter(expected.Item,after,mergedHistory));
        Assert.False(command.MatchesAfter(expected.Item,after.Where(leaf=>leaf.Id!=retained[0].Id).ToArray(),mergedHistory));
        var changed=retained.ToArray();
        changed[0]=changed[0] with { Row=changed[0].Row with { Purchase=SqlWriteValue.From(null) } };
        Assert.False(command.MatchesBefore(a.Item,b.Item,moving,links.History,changed,links.MergedLinks));
        var changedAfter=moving.Select(leaf=>leaf.Redirected(b.Item.Id)).Concat(changed).OrderBy(leaf=>leaf.Id).ToArray();
        Assert.False(command.MatchesAfter(expected.Item,changedAfter,mergedHistory));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(basis,
            review with { RetainedLeaves=[] },b.Item.Key,operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(basis,
            review with { MergedLinks=null },b.Item.Key,operation,session));
        changed[0]=retained[0] with { Owner=retained[0].Owner with { CompanyId=9 } };
        Assert.False(command.MatchesBefore(a.Item,b.Item,moving,links.History,changed,links.MergedLinks));
        Assert.False(command.MatchesAfter(expected.Item,moving.Select(leaf=>leaf.Redirected(b.Item.Id)).Concat(changed).OrderBy(leaf=>leaf.Id).ToArray(),mergedHistory));
        foreach(var invalid in new[]{retained[0] with { Owner=retained[0].Owner with { CompanyId=0 } },
            retained[0] with { Owner=retained[0].Owner with { StageOf=13 } },
            retained[0] with { Owner=retained[0].Owner with { Locked=true } },
            retained[0] with { Row=retained[0].Row with { Parent=99L } },
            retained[0] with { Row=retained[0].Row with { Id=sourceCount>0?moving[0].Id:retainedCount>1?retained[1].Id:0 } } })
        {
            changed[0]=invalid;
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(basis,
                review with { RetainedLeaves=changed },b.Item.Key,operation,session));
        }
        if(sourceCount==0)
        {
            // No position changes at all; native source emptiness is still
            // an exact dependency and cannot turn into a late redirect.
            Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.Position);
            Assert.False(command.MatchesBefore(a.Item with { Uses=1 },b.Item,moving,links.History,retained,links.MergedLinks));
            Assert.False(command.MatchesBefore(a.Item,b.Item,[first],links.History,retained,links.MergedLinks));
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(basis,
                new(Target(),[],floor),Target().Key,operation,session)); // two empty cards use their own adapter
        }
        if(history)
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(basis with { LeafHistoryMergeReady=false },
                review,b.Item.Key,operation,session));
        if(sourceCount+retainedCount==SqlCatalogLeafMergeCommand.MaxLeaves)
        {
            var extra=retained.Append(retained[0] with { Row=retained[0].Row with { Id=999,System=999 } }).ToArray();
            Assert.False(SqlCatalogLeafMergeCommand.EligiblePair(moving,a.Item.Id,sourceCount,extra,b.Item.Id,extra.Length));
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(basis,
                review with { RetainedLeaves=extra,Target=b.Item with { Uses=extra.Length } },b.Item.Key,operation,session));
        }
    }

    [Fact]
    public void ExactOwnerAndBothCatalogRangesAreProvedBeforeDmlAndAfterOneReceipt()
    {
        var sql=SqlCatalogLeafMergeCommand.LeafSql("ix]leaf",true);
        Assert.Contains($"SELECT TOP({SqlCatalogLeafMergeCommand.MaxLeaves+1})",sql);
        Assert.Contains("dbo.positions p WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([ix]]leaf] (catalog_item_id)))",sql);
        Assert.Contains("JOIN dbo.contracts c WITH(HOLDLOCK)",sql);
        Assert.Contains("WHERE p.catalog_item_id=@catalog",sql);
        Assert.DoesNotContain("HOLDLOCK",SqlCatalogLeafMergeCommand.LeafSql("ix",false));
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlCatalogLeafMergeCommand.cs"));
        Assert.Contains("SupportsPacketOwners(rows.Count,byOwner.Length,rows.Select(row=>row.ObjectId).Distinct().Count())",source);
        Assert.Contains("SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,group.Key,token)",source);
        var owner=File.ReadAllText(Path.Combine(db,"SqlSectionOrderCommand.cs"));
        Assert.Contains("renameAndOrder ? RenameOrderIdentitySql : OwnedIdentitySql",owner);
        Assert.Contains("RequireIndependentExchangeRows(conn,tx,owner,positions,standalone:owner.CompanyId is null",source);
        Assert.Contains("owner.CompanyId is not null && !allowCompany",source);
        Assert.Contains("allowCompany:false,detachedIds:detachedIds",source);
        Assert.Contains("ReadLeaves(conn,tx,source.Item.Id,source.Item.Uses,ranges[1],false,ct,allowCompany:true,b.Id,b.Uses)",source);
        Assert.Contains("ReadLeaves(conn,tx,a.Id,a.Uses,ranges[1],true,default,allowCompany:true,b.Id,b.Uses)",source);
        var exchange=File.ReadAllText(Path.Combine(db,"SqlFinancialGraphCommand.CompanyQuantity.cs"));
        Assert.Contains("owner.CompanyId",exchange);
        Assert.Contains("c.company_id=@company",exchange);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts linked{hold} WHERE linked.stage_of=c.id)",exchange);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.act_lines al{hold} WHERE al.position_id=p.id)",exchange);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.procurement pr{hold} WHERE pr.position_id=p.id",exchange);
        Assert.Contains("BuildLeadingRangeProof([(\"acts\",\"contract_id\")])",source);
        Assert.Contains("RequireNoActs(conn,tx,byOwner.Select(group=>group.Key).ToArray(),pin,token)",source);
        Assert.Contains("SqlCatalogFillWorkRanges.BindKeys(check,owners)",source);
        Assert.Contains("RequireIndependentCatalogLeaves(conn,tx,owner,group.Select(row=>row.Row.Id).ToArray(),token,allowCompany)",source);
        Assert.Contains("SqlCatalogRenameCommand.MaxHistoryRows-a.History.Count",source);
        Assert.Contains("if(!SupportsSide(a.Item.Uses+b.Item.Uses)) throw Changed()",source);
        Assert.Contains("if(count>0) ReadRange(catalog,count)",source);
        Assert.Contains("if(retainedCount>0) ReadRange(retainedCatalog,retainedCount)",source);
        Assert.Contains("ReadLeaves(conn,tx,b.Id,a.Uses+b.Uses,ranges[1],pin,token,allowCompany:true).Moving",source);
        Assert.Contains("RequireSourceRemoved(conn,tx,a.Id,ranges,pin)",source);
        Assert.Contains("source.LeafHistoryMergeReady",source);
        Assert.Contains("SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(SqlCatalogUnusedMergeCommand.HistoryKind)",source);
        Assert.Contains("kind=@kind AND DATALENGTH(kind)=DATALENGTH(@kind)",SqlCatalogLeafMergeCommand.HistoryAdmissionSql);
        Assert.Contains("WITH(HOLDLOCK)",SqlCatalogLeafMergeCommand.HistoryAdmissionSql);
        var apply=source.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("internal Task<")[0];
        var admission=apply.IndexOf("if(history) RequireHistoryAdmission(conn,tx)",StringComparison.Ordinal);
        var ranges=apply.IndexOf("Ranges(conn,tx,default,history)",StringComparison.Ordinal);
        var before=apply.IndexOf("MatchesBefore(pair.Source.Item,pair.Target.Item,leaves.Moving,links.History,leaves.Retained,links.MergedLinks)",StringComparison.Ordinal);
        var movingGuard=apply.IndexOf("if(a.Uses>0)",StringComparison.Ordinal);
        var redirect=apply.IndexOf("RedirectCatalogPositions(conn,tx,a.Id,b.Id,a.Uses,leaves.Moving.Select(leaf=>leaf.Id).ToArray(),ranges[1])",StringComparison.Ordinal);
        var historyRedirect=apply.IndexOf("RedirectCatalogHistory(conn,tx,a.Id,b.Id,pair.Source.History.Select(SqlCatalogUnusedMergeCommand.HistoryId).ToArray(),ranges[2])",StringComparison.Ordinal);
        var merge=apply.IndexOf("MergeRoot(conn,tx,a.Id,a.Name,b.Name)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=apply.IndexOf("ReadAndMatchAfter(conn,tx,ranges,true,default)",StringComparison.Ordinal);
        Assert.True(admission>=0 && admission<ranges && ranges<before && before<movingGuard && movingGuard<redirect && redirect<historyRedirect &&
            historyRedirect<merge && merge<journal && journal<after);
        Assert.Equal(1,apply.Split("SqlWriteReceiptStore.Record").Length-1);
        Assert.DoesNotContain(".Commit(",source);
        Assert.Contains("return (ReadAndMatchAfter(conn,tx,ranges,false,ct),cursor);",source);
        Assert.DoesNotContain("CreateInverse",source);
        var old=File.ReadAllText(Path.Combine(db,"SqlServerCatalog.cs"));
        Assert.Contains("UPDATE dbo.positions SET catalog_item_id=@other WHERE catalog_item_id=@id",old);
        Assert.Contains("positions is null?\"\":\" AND id IN (SELECT id FROM (VALUES ",old);
        Assert.Contains("SqlCatalogFillWorkRanges.BindKeys(redirect,positions)",old);
        Assert.Contains("expectedUses is long uses && redirected != uses",old);
        var ui=File.ReadAllText(Path.Combine(app,"CatalogWindow.ScopedRename.cs"));
        Assert.Contains("SqlCatalogLeafMergeCommand.PreviewAsync",ui);
        Assert.Contains("if(source.Item.Uses==0 && b.Uses==0)",source);
        Assert.Contains("return (null,SqlCatalogUnusedMergeCommand.ReviewPair(source,unused,cursor,key))",source);
        Assert.Contains("(leafReview,unusedReview)=await SqlCatalogLeafMergeCommand.PreviewAsync",ui);
        Assert.Contains("else unusedReview=await SqlCatalogUnusedMergeCommand.PreviewAsync",ui);
        Assert.Contains("Позиции в КП не изменятся.",ui);
        Assert.Contains("first.Owner.ContractId",ui);
        Assert.Contains("first.Owner.ObjectId",ui);
        Assert.Contains("leaf.Id",ui);
        Assert.Contains("review.Leaves.Concat(review.RetainedLeaves).GroupBy(leaf=>leaf.Owner.ContractId)",ui);
        Assert.Contains("group.Select(leaf=>",ui);
        Assert.Contains("WorkspaceDeletionDialog.Confirm(this,\"Объединение карточек справочника\",message)",ui);
        Assert.Contains("КП: {owners.Length}, переносится позиций: {review.Leaves.Count}, остаётся в целевой карточке: {review.RetainedLeaves.Count}",ui);
        Assert.Contains("История цен: {history.SourceCount} записей в исходной, {history.TargetCount} в целевой карточке",ui);
        var dialog=File.ReadAllText(Path.Combine(app,"WorkspaceDeletionDialog.cs"));
        Assert.Contains("VerticalScrollBarVisibility = ScrollBarVisibility.Auto",dialog);
        Assert.Contains("IsCancel = true, IsDefault = true",dialog);
        Assert.Contains("MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No",ui);
        Assert.Contains("WriteOrResolveRenameAsync(null,false,leaf:mergeLeaf)",ui);
    }
}
