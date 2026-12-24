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
        packet[^1]=packet[^1] with { Owner=packet[^1].Owner with { CompanyId=5 } };
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogLeafMergeCommand(source,new(Target(),packet,floor),
            Target().Key,operation,session));
    }

    [Fact]
    public void ExactOwnerProofAndGuardRunBeforeCasAndAfterReceiptWithNoHistoryRedirect()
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
        Assert.Contains("RequireIndependentExchangeRows(conn,tx,owner,positions,standalone:true",source);
        Assert.Contains("BuildLeadingRangeProof([(\"acts\",\"contract_id\")])",source);
        Assert.Contains("RequireNoActs(conn,tx,byOwner.Select(group=>group.Key).ToArray(),pin,token)",source);
        Assert.Contains("SqlCatalogFillWorkRanges.BindKeys(check,owners)",source);
        Assert.Contains("RequireIndependentCatalogLeaves(conn,tx,owner,group.Select(row=>row.Row.Id).ToArray(),token)",source);
        Assert.Contains("RequireNoHistory(conn,tx,a.Id,b.Id,ranges[2],true",source);
        var apply=source.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("internal Task<")[0];
        var before=apply.IndexOf("MatchesBefore(source,target,leaves)",StringComparison.Ordinal);
        var redirect=apply.IndexOf("RedirectCatalogPositions(conn,tx,a.Id,b.Id,a.Uses,leaves.Select(leaf=>leaf.Id).ToArray(),ranges[1])",StringComparison.Ordinal);
        var merge=apply.IndexOf("MergeRoot(conn,tx,a.Id,a.Name,b.Name)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=apply.IndexOf("MatchesAfter(SqlCatalogRenameCommand.Read(",StringComparison.Ordinal);
        Assert.True(before>=0 && before<redirect && redirect<merge && merge<journal && journal<after);
        Assert.DoesNotContain("RedirectCatalogHistory",source);
        Assert.DoesNotContain("CreateInverse",source);
        var old=File.ReadAllText(Path.Combine(db,"SqlServerCatalog.cs"));
        Assert.Contains("UPDATE dbo.positions SET catalog_item_id=@other WHERE catalog_item_id=@id",old);
        Assert.Contains("positions is null?\"\":\" AND id IN (SELECT id FROM (VALUES ",old);
        Assert.Contains("SqlCatalogFillWorkRanges.BindKeys(redirect,positions)",old);
        Assert.Contains("expectedUses is long uses && redirected != uses",old);
        var ui=File.ReadAllText(Path.Combine(app,"CatalogWindow.ScopedRename.cs"));
        Assert.Contains("SqlCatalogLeafMergeCommand.PreviewAsync",ui);
        Assert.Contains("first.Owner.ContractId",ui);
        Assert.Contains("first.Owner.ObjectId",ui);
        Assert.Contains("leaf.Id",ui);
        Assert.Contains("review.Leaves.GroupBy(leaf=>leaf.Owner.ContractId)",ui);
        Assert.Contains("group.Select(leaf=>",ui);
        Assert.Contains("WorkspaceDeletionDialog.Confirm(this,\"Объединение карточек справочника\",message)",ui);
        Assert.Contains("КП: {owners.Length}, позиций: {review.Leaves.Count}",ui);
        var dialog=File.ReadAllText(Path.Combine(app,"WorkspaceDeletionDialog.cs"));
        Assert.Contains("VerticalScrollBarVisibility = ScrollBarVisibility.Auto",dialog);
        Assert.Contains("IsCancel = true, IsDefault = true",dialog);
        Assert.Contains("MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No",ui);
        Assert.Contains("WriteOrResolveRenameAsync(null,false,leaf:mergeLeaf)",ui);
    }
}
