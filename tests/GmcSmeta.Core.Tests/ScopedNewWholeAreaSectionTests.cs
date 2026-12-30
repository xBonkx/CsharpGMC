using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedNewWholeAreaSectionTests
{
    private const string Nonce = "11223344556677889900aabbccddeeff";

    private static SqlAreaBySystemCommand.Original Basis(bool schema = true, string? problem = null, string? principal=null)
    {
        var identity = new SqlSectionIdentity(1,21,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        Dictionary<string,object?> System(long id, int order) => new()
        {
            ["id"]=id, ["contract_id"]=1L, ["name"]="П"+id, ["order"]=order, ["parent_id"]=null,
            ["smr_amount"]=null, ["heading"]="", ["source_num"]="", ["stage_sys_src"]=null
        };
        Dictionary<string,object?> Position(long id,long section,int order,string name)
        {
            var row=SqlServerDatabase.ProjectAreaSummary(id,section,order,new(section,"dummy",name,[]),new(1m,1m,null));
            row["unit"]="м"; row["qty"]=2d; row["price"]=15d; row["extra_json"]=" { \"custom\": 7 } ";
            return row;
        }
        var a=System(3,1);
        var b=System(4,4);
        if (problem=="existing") b["name"]=Area.AllSystems;
        if (problem=="shape") b["unreviewed"]=7;
        if (problem=="stage") b["stage_sys_src"]=8L;
        if (problem=="order") b["order"]=int.MaxValue;
        if (problem=="foreign") b["contract_id"]=9L;
        var image=new UndoSnapshot(1,new()
        {
            ["contract"]=[new() { ["id"]=1L,["name"]="КП",["m2_mode"]="" }],
            ["systems"]=[a,b],
            ["positions"]=[
                Position(31,3,7,"Воздуховод 200x100 b=0.5"), Position(32,4,8,"Воздуховод 200x100 b=0.5"),
                Position(33,4,6,problem=="single"?"Клапан":"Воздуховод 200x100 b=0.7"), Position(34,3,2,"Решётка")]
        });
        return new(identity,new(image,"observed"),()=>schema,principal);
    }

    [Theory]
    [InlineData("single",true)]
    [InlineData("single",false)]
    [InlineData("existing",false)]
    [InlineData(null,false)]
    public void RemovalRequiresOneOwnCommittedGroupInItsGeneratedSection(string? shape,bool rectangular)
    {
        const string sid="0105000001";
        var seed=Basis(problem:shape,principal:sid);
        var basis=(rectangular?seed.WholeRectangularVariant:seed.WholeVariant)!;
        var session=Guid.NewGuid();
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),session);
        var section=rectangular?89L:90L;
        long[] wire=shape switch { "single"=>[section,90],"existing"=>[90],_=>[90,90,91] };
        var bytes=Ack(collapse,wire).Receipt!.GeneratedIdentity!;
        var key=SqlAreaBySystemCommand.AreaLocator.From(collapse.Intent,bytes.Length);
        var image=basis.WithMarker(key.ToString()).ProjectCollapsed(shape=="existing"?wire:[..wire.Skip(1),wire[0]]);
        var observed=new SqlAreaBySystemCommand.Inspection(basis.Identity,image,sid);
        byte[]? Read(SqlWriteGeneratedIds.RequestIdentity id,int size)=>
            id==new SqlWriteGeneratedIds.RequestIdentity(collapse.Intent) && size==bytes.Length?bytes:null;
        var plan=SqlAreaBySystemCommand.ReopenedSource.ResolveRemoval(Nonce,observed,session,90,Read);
        if(shape!="single") { Assert.Null(plan); return; }
        Assert.NotNull(plan);
        Assert.Equal(section,plan.Section);
        Assert.Equal(90L,plan.Summary);
        Assert.Equal(new long[]{31,32},plan.Children.Order());
        Assert.Equal(new long[]{33,34},plan.Deleted.Snapshot.Rows("positions").Select(r=>(long)r["id"]!));
        Assert.Equal("",plan.Deleted.Snapshot.Rows("contract").Single()["m2_mode"]);
        Assert.Equal(2,plan.Deleted.Snapshot.Rows("systems").Count);
        var deletion=SqlAreaBySystemCommand.PrepareRemoval(Nonce,plan,Guid.NewGuid(),session);
        var deleted=Ack(deletion,wire);
        var absent=observed with {Image=plan.Deleted};
        Assert.True(deletion.MatchesReadback(absent,deleted));
        Assert.False(deletion.MatchesReadback(observed,deleted));
        Assert.False(deletion.HasOwnSummary(deleted,session,90));
        Assert.Throws<InvalidOperationException>(()=>deletion.ReverseRemoval(deleted,Guid.NewGuid(),Guid.NewGuid()));
        var undo=deletion.ReverseRemoval(deleted,Guid.NewGuid(),session);
        var restored=Ack(undo,wire);
        Assert.True(undo.RestoresRemoval);
        Assert.True(undo.MatchesReadback(observed,restored));
        Assert.False(undo.MatchesReadback(absent,restored));
        var redo=undo.ReverseRemoval(restored,Guid.NewGuid(),session);
        Assert.False(redo.RestoresRemoval);
        Assert.True(redo.MatchesReadback(absent,Ack(redo,wire)));
        Assert.False(redo.MatchesReadback(absent,Ack(redo,91,90)));
        Assert.NotEqual(deletion.Intent.RequestFingerprint,redo.Intent.RequestFingerprint);
        Assert.Null(SqlAreaBySystemCommand.ReopenedSource.ResolveRemoval(Nonce,observed,session,31,Read));
        Assert.Null(SqlAreaBySystemCommand.ReopenedSource.ResolveRemoval(Nonce,observed,session,90,(_,_)=>null));
        Assert.Null(SqlAreaBySystemCommand.ReopenedSource.ResolveRemoval(Nonce,observed,Guid.NewGuid(),90,(_,_)=>bytes));
        Assert.Null(SqlAreaBySystemCommand.ReopenedSource.ResolveRemoval(Nonce,observed with {Principal="0105000002"},session,90,Read));
        image.Snapshot.Rows("positions").Single(r=>Equals(r["id"],31L))["price"]=99d;
        Assert.Null(SqlAreaBySystemCommand.ReopenedSource.ResolveRemoval(Nonce,observed,session,90,Read));
    }

    private static SqlWriteExecutionResult Ack(SqlAreaBySystemCommand command, params long[] wire)
    {
        var intent=command.Intent;
        return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,intent.Changes.Select(x=>
            new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
        { GeneratedIdentity=wire.Length==0?null:command.EncodeProtectedIds(wire) });
    }

    [Fact]
    public void ReopenedV2_shared_login_needs_its_original_live_session_even_with_the_exact_journal()
    {
        const string login="session:0105000020";
        var basis=Basis(principal:login).WholeVariant!;
        var session=Guid.NewGuid();
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),session);
        var bytes=Ack(collapse,80,90,91).Receipt!.GeneratedIdentity!;
        var key=SqlAreaBySystemCommand.AreaLocator.From(collapse.Intent,bytes.Length);
        var image=basis.WithMarker(key.ToString()).ProjectCollapsed([90,91,80]);
        var observed=new SqlAreaBySystemCommand.Inspection(basis.Identity,image,login);
        Assert.NotNull(SqlAreaBySystemCommand.RecoverSource(Nonce,observed,session,key,bytes));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed,Guid.NewGuid(),key,bytes));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed with {Principal="session:0105000021"},session,key,bytes));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed with {Principal=null},session,key,bytes));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void ReopenedRenewalAuthenticatesLatestActualGroupAndRetiredIdsAreNotReusable(bool whole,bool selected)
    {
        const string sid="010500000000000515000000AAAAAAAA";
        var seed=Basis(principal:sid);
        var basis=whole?seed.WholeVariant!:seed;
        var owner=Guid.NewGuid();
        var initial=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),owner);
        var ids=Enumerable.Range(0,basis.Groups.Count).Select(i=>90L+i).ToArray();
        long[] Wire(long[] summaries,long section)=>whole?[section,..summaries]:summaries;
        long[] Logical(long[] summaries,long section)=>whole?[..summaries,section]:summaries;
        var first=Ack(initial,Wire(ids,80));
        var oldKey=SqlAreaBySystemCommand.AreaLocator.From(initial.Intent,first.Receipt!.GeneratedIdentity!.Length);
        var initialImage=basis.WithMarker(oldKey.ToString()).ProjectCollapsed(Logical(ids,80));
        var opened=initial.PrepareOwnExpand(first,Guid.NewGuid(),owner,selected?ids[0]:null);
        var openAck=Ack(opened,whole?Wire(ids,80):[]);
        var redo=opened.PrepareOwnRedo(openAck,Guid.NewGuid(),owner);
        var fresh=ids.Select((id,i)=>!selected||i==0?id+100:id).ToArray();
        var section=selected?80L:180L;
        var current=Ack(redo,Wire(fresh,section));
        var artifact=current.Receipt!.GeneratedIdentity!;
        var key=SqlAreaBySystemCommand.AreaLocator.From(redo.Intent,artifact.Length) with
        {
            BeforeHash=(string)redo.Intent.Expectations.Single(x=>x.Target.Field=="m2_document_image").Expected.Value!,
            Group=selected?0:null,Section=whole?80L:null,Prior=whole?opened.Intent.OperationId:null
        };
        var visit=Guid.NewGuid();
        var observed=new SqlAreaBySystemCommand.Inspection(basis.Identity,
            basis.WithMarker(key.ToString()).ProjectCollapsed(Logical(fresh,section)),sid);
        Assert.True(redo.MatchesReadback(observed,current));
        Assert.Equal(key,SqlAreaBySystemCommand.AreaLocator.Find(observed));
        Assert.Equal(key,SqlAreaBySystemCommand.AreaLocator.Parse(key.ToString()));
        var reopened=Assert.IsType<SqlAreaBySystemCommand.ReopenedSource>(
            SqlAreaBySystemCommand.RecoverSource(Nonce,observed,visit,key,artifact));
        Assert.False(reopened.CanExpand(owner,null));
        Assert.False(reopened.CanExpand(visit,ids[0]));
        Assert.All(fresh,id=>Assert.True(reopened.CanExpand(visit,id)));
        // In the original live visit, the selected Redo's retained inverse
        // covers only its recreated physical row. The same authenticated
        // renewed marker can prove an untouched collapsed sibling instead.
        Assert.Equal(selected,redo.IsPartialOwnRecollapse);
        Assert.True(redo.HasOwnSummary(current,owner,fresh[0]));
        if(selected)
        {
            Assert.False(redo.HasOwnSummary(current,owner,fresh[1]));
            var liveSource=Assert.IsType<SqlAreaBySystemCommand.ReopenedSource>(
                SqlAreaBySystemCommand.RecoverSource(Nonce,observed,owner,key,artifact));
            Assert.True(liveSource.CanExpand(owner,fresh[1]));
            var siblingExpand=liveSource.Prepare(Guid.NewGuid(),owner,fresh[1]);
            Assert.Contains(siblingExpand.Intent.Expectations,e=>e.Target.Field=="m2_source_operation" && Equals(e.Expected.Value,redo.Intent.OperationId));
            var siblingImage=basis.WithMarker(key.ToString()).ProjectExpanded(Logical(fresh,section),[1]);
            Assert.True(siblingExpand.MatchesReadback(new(basis.Identity,siblingImage,sid),Ack(siblingExpand,whole?Wire(fresh,section):[])));
        }
        else Assert.True(redo.HasOwnSummary(current,owner,fresh[1]));
        var expand=reopened.Prepare(Guid.NewGuid(),visit,null);
        Assert.Equal(visit,expand.Intent.ClientSessionId);
        Assert.Contains(expand.Intent.Expectations,e=>e.Target.Field=="m2_source_operation"&&Equals(e.Expected.Value,redo.Intent.OperationId));
        Assert.True(expand.MatchesReadback(new(basis.Identity,basis.Image,sid),Ack(expand,whole?Wire(fresh,section):[])));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed with{Principal="010000FF"},visit,key,artifact));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed,visit,key with{BeforeHash=new string('A',64)},artifact));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed,visit,key with{Prior=Guid.NewGuid()},artifact));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,new(basis.Identity,initialImage,sid),visit,key,artifact));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed,visit,oldKey,first.Receipt.GeneratedIdentity!));
        if(whole)
        {
            var second=basis.WithMarker(key.ToString()).ProjectCollapsed(Logical(fresh,section+1));
            Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed with{Image=second},visit,key,artifact));
        }
        // A left-over or forged sibling marker cannot silently identify a
        // different operation, even when both service section names agree.
        var sibling=observed.Image.Snapshot.Rows("positions").Single(r=>Equals(r["id"],fresh[^1]));
        sibling["extra_json"]=basis.WithMarker(oldKey.ToString()).ProjectCollapsed(Logical(fresh,section))
            .Snapshot.Rows("positions").Single(r=>Equals(r["id"],fresh[^1]))["extra_json"];
        Assert.Null(SqlAreaBySystemCommand.AreaLocator.Find(observed));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed,visit,key,artifact));
    }

    [Theory]
    [InlineData(true,false)]
    [InlineData(true,true)]
    [InlineData(false,false)]
    [InlineData(false,true)]
    public void ReopenedV2_uses_exact_authenticated_source_without_importing_foreign_session_history(bool whole,bool rectangular)
    {
        const string sid="010500000000000515000000AAAAAAAA";
        var first=Basis(principal:sid);
        // Three native originals mapping to the same normalized collapsed JSON.
        var raw=new string?[]{null,"","  "};
        for(var i=0;i<raw.Length;i++) first.Image.Snapshot.Rows("positions")[i]["extra_json"]=raw[i];
        var basis=whole ? (rectangular?first.WholeRectangularVariant:first.WholeVariant)! :
            (rectangular?first.RectangularVariant:first)!;
        var old=Guid.NewGuid(); var visit=Guid.NewGuid();
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),old);
        var ids=Enumerable.Range(0,basis.Groups.Count).Select(i=>90L+i).ToArray();
        long[] wire=whole?[90L,..ids]:ids; // equal numeric IDs across namespaces, never equal across groups
        long[] logical=whole?[..ids,90L]:ids;
        var ack=Ack(collapse,wire);
        var bytes=ack.Receipt!.GeneratedIdentity!;
        var locator=SqlAreaBySystemCommand.AreaLocator.From(collapse.Intent,bytes.Length);
        var marked=basis.WithMarker(locator.ToString());
        var observed=new SqlAreaBySystemCommand.Inspection(basis.Identity,marked.ProjectCollapsed(logical),sid);
        Assert.True(collapse.MatchesReadback(observed,ack));
        Assert.Equal(locator,SqlAreaBySystemCommand.AreaLocator.Find(observed));
        var reopened=Assert.IsType<SqlAreaBySystemCommand.ReopenedSource>(
            SqlAreaBySystemCommand.RecoverSource(Nonce,observed,visit,locator,bytes));
        Assert.False(reopened.CanExpand(old,null));
        Assert.False(reopened.CanExpand(visit,777));
        Assert.Throws<SqlWriteDependencyException>(()=>reopened.Prepare(Guid.NewGuid(),old,null));
        var expand=reopened.Prepare(Guid.NewGuid(),visit,null);
        Assert.NotEqual(old,expand.Intent.ClientSessionId);
        Assert.Equal(visit,expand.Intent.ClientSessionId);
        Assert.Contains(expand.Intent.Expectations,e=>e.Target.Field=="m2_source_operation" && Equals(e.Expected.Value,collapse.Intent.OperationId));
        Assert.True(expand.MatchesReadback(new(basis.Identity,basis.Image,sid),Ack(expand,whole?wire:[])));
        Assert.True(reopened.CanExpand(visit,ids[0]));
        var one=reopened.Prepare(Guid.NewGuid(),visit,ids[0]);
        var receipt=Ack(one,whole?wire:[]);
        var partial=observed with {Image=marked.ProjectExpanded(logical,0)};
        Assert.True(one.MatchesReadback(partial,receipt));
        var again=Assert.IsType<SqlAreaBySystemCommand.ReopenedSource>(
            SqlAreaBySystemCommand.RecoverSource(Nonce,partial,visit,locator,bytes));
        Assert.False(again.CanExpand(visit,ids[0]));
        Assert.True(again.CanExpand(visit,ids[1]));
        var remaining=again.Prepare(Guid.NewGuid(),visit,null);
        Assert.True(remaining.MatchesReadback(new(basis.Identity,basis.Image,sid),Ack(remaining,whole?wire:[])));

        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed with { Principal="010000FF" },visit,locator,bytes));
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed,visit,locator,SqlWriteGeneratedIds.Encode(collapse.Intent,Nonce,wire,whole)));
        if (whole)
        {
            var impostor=observed with { Image=marked.ProjectCollapsed([..ids,999L]) };
            Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,impostor,visit,locator,bytes));
        }
        var changed=marked.ProjectCollapsed(logical);
        changed.Snapshot.Rows("positions").First(r=>Equals(r["id"],ids[0]))["name"]="Чужая редакция";
        Assert.Null(SqlAreaBySystemCommand.RecoverSource(Nonce,observed with {Image=changed},visit,locator,bytes));
        var shared=SqlAreaBySystemCommand.Prepare(Nonce,Basis(),Guid.NewGuid(),old);
        Assert.DoesNotContain(shared.Intent.Expectations,e=>e.Target.Field=="m2_owner_sid");
        Assert.Null(SqlAreaBySystemCommand.AreaLocator.Find(observed with {Image=basis.ProjectCollapsed(logical)}));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("foreign-owner")]
    [InlineData("shared-login")]
    [InlineData("same-name-wrong-id")]
    [InlineData("peer-image")]
    [InlineData("no-marker")]
    [InlineData("old-id-only")]
    public void StaleRetainedOwnCollapseDoesNotMaskTheCurrentExactDurableOrigin(string mode)
    {
        const string sid="010500000000000515000000AAAAAAAA";
        string principal=mode=="shared-login"?"session:"+sid:sid;
        var basis=Basis(principal:principal).WholeVariant!;
        var visit=Guid.NewGuid();var earlierVisit=Guid.NewGuid();
        var stale=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),visit);
        var staleAck=Ack(stale,80,90,91);
        var current=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),earlierVisit);
        var committed=Ack(current,180,190,191);
        var payload=committed.Receipt!.GeneratedIdentity!;
        var key=SqlAreaBySystemCommand.AreaLocator.From(current.Intent,payload.Length);
        var marked=basis.WithMarker(key.ToString());
        var image=marked.ProjectCollapsed([190,191,mode=="same-name-wrong-id"?280L:180L]);
        if(mode=="peer-image")image.Snapshot.Rows("positions").Single(r=>Equals(r["id"],190L))["price"]=999d;
        if(mode=="no-marker")image=basis.ProjectCollapsed([190,191,180]);
        var observed=new SqlAreaBySystemCommand.Inspection(basis.Identity,image,mode=="foreign-owner"?"010000FF":principal);
        Assert.False(stale.MatchesReadback(observed,staleAck));
        var locator=SqlAreaBySystemCommand.AreaLocator.Find(observed);
        var reopened=locator is null?null:SqlAreaBySystemCommand.RecoverSource(Nonce,observed,visit,locator,
            mode=="old-id-only"?SqlWriteGeneratedIds.Encode(current.Intent,Nonce,[180L,190L,191L],true):payload);
        if(mode!="exact"){Assert.Null(reopened);return;}
        Assert.NotNull(reopened);
        Assert.False(reopened.CanExpand(visit,90L));
        Assert.True(reopened.CanExpand(visit,190L));
        var expanded=reopened.Prepare(Guid.NewGuid(),visit,null);
        Assert.Contains(expanded.Intent.Expectations,e=>e.Target.Field=="m2_source_operation" && Equals(e.Expected.Value,current.Intent.OperationId));
        Assert.Equal(visit,expanded.Intent.ClientSessionId);
        Assert.True(expanded.MatchesReadback(new(basis.Identity,basis.Image,principal),Ack(expanded,180,190,191)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstWholeAreaUsesSqlSectionIdentityAndNativeGroupOrderInBothModes(bool rectangular)
    {
        var seed=Basis();
        var basis=Assert.IsType<SqlAreaBySystemCommand.Original>(rectangular?seed.WholeRectangularVariant:seed.WholeVariant);
        Assert.Null(basis.ExistingWholeSystemId);
        Assert.Equal(5,basis.NewWholeSystemOrder);
        Assert.Equal(rectangular?"all_rect":"all",basis.Mode);
        Assert.Equal(2,basis.Groups.Count);
        // Same numeric ID is legal in the section and position namespaces.
        var projected=basis.ProjectCollapsed([90,91,90]);
        var section=projected.Snapshot.Rows("systems").Single(r=>Equals(r["id"],90L));
        Assert.Equal(Area.AllSystems,section["name"]);
        Assert.Equal(5,section["order"]);
        Assert.Null(section["parent_id"]);
        var rows=projected.Snapshot.Rows("positions").ToDictionary(r=>SqlInteger.RequireInt64(r["id"]));
        Assert.Equal(0,rows[90]["order"]);
        Assert.Equal(1+basis.Groups[0].Rows.Max(x=>x.Order),rows[91]["order"]);
        foreach (var (group,i) in basis.Groups.Select((g,i)=>(g,i)))
            foreach (var child in group.Rows)
            {
                Assert.Equal(90L,rows[child.Id]["system_id"]);
                Assert.Equal(90L+i,rows[child.Id]["parent_id"]);
                Assert.Equal((child.SystemId,child.Order),AreaCollapsePlan.OriginalLocation((string)rows[child.Id]["extra_json"]!));
            }
        Assert.Equal(3L,rows[34]["system_id"]);
        Assert.Throws<InvalidDataException>(()=>basis.ProjectCollapsed([90,91]));
        Assert.Throws<InvalidDataException>(()=>basis.ProjectCollapsed([90,90,92]));
        Assert.Throws<InvalidDataException>(()=>basis.ProjectCollapsed([90,91,3]));
        var selective = basis.ProjectExpanded([90,91,90],0);
        Assert.Equal(90L,selective.Snapshot.Rows("systems").Single(r=>Equals(r["name"],Area.AllSystems))["id"]);
        Assert.DoesNotContain(selective.Snapshot.Rows("positions"),r=>Equals(r["id"],90L));
        Assert.Contains(selective.Snapshot.Rows("positions"),r=>Equals(r["id"],91L));
    }

    [Fact]
    public void WholeUndoAndRedoRequireOwnDurableOrderedSectionAndSummaryIds()
    {
        var basis=Assert.IsType<SqlAreaBySystemCommand.Original>(Basis().WholeVariant);
        var owner=Guid.NewGuid();
        var forward=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),owner);
        var ack=Ack(forward,90,90,91);
        using (var stream = new MemoryStream(ack.Receipt!.GeneratedIdentity!))
        using (var reader = new BinaryReader(stream))
        {
            Assert.Equal(2, reader.ReadInt32());
            var size = reader.ReadInt32();
            Assert.Equal(new long[] { 90, 90, 91 }, SqlWriteGeneratedIds.Decode(reader.ReadBytes(size),
                new SqlWriteGeneratedIds.RequestIdentity(forward.Intent), Nonce, 3, independentParent: true));
            Assert.Equal(basis.Identity.ContractId, reader.ReadInt64());
            Assert.Equal(basis.Identity.ObjectId, reader.ReadInt64());
            Assert.Equal(basis.Image.DocumentFingerprintV1(), SqlWriteBinaryCodec.Text(reader));
            Assert.Equal(basis.Mode, SqlWriteBinaryCodec.Text(reader));
            Assert.Null(SqlWriteBinaryCodec.Scalar(reader).Value);
            Assert.Equal(basis.NewWholeSystemOrder, SqlWriteBinaryCodec.Scalar(reader).Value);
        }
        var collapsed=basis.ProjectCollapsed([90,91,90]);
        Assert.True(forward.MatchesReadback(new(basis.Identity,collapsed),ack));
        Assert.False(forward.MatchesReadback(new(basis.Identity,collapsed),Ack(forward,90,91,90)));
        Assert.True(forward.HasOwnSummary(ack,owner,90));
        Assert.False(forward.HasOwnSummary(ack,owner,99));
        Assert.True(forward.HasOwnUnexpandedGroups(ack,owner));
        Assert.Throws<SqlWriteDependencyException>(()=>forward.PrepareOwnExpand(ack,Guid.NewGuid(),owner,99));
        Assert.Throws<InvalidOperationException>(()=>forward.PrepareOwnExpand(ack,Guid.NewGuid(),Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(()=>forward.PrepareOwnExpand(Ack(forward),Guid.NewGuid(),owner));
        var undo=forward.PrepareOwnExpand(ack,Guid.NewGuid(),owner);
        var undone=Ack(undo,90,90,91);
        Assert.True(undo.MatchesReadback(new(basis.Identity,basis.Image),undone));
        Assert.False(undo.MatchesReadback(new(basis.Identity,collapsed),undone));
        Assert.False(undo.MatchesReadback(new(basis.Identity,basis.Image),Ack(undo,96,90,91)));
        Assert.Throws<InvalidDataException>(()=>undo.PrepareOwnRedo(Ack(undo),Guid.NewGuid(),owner));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.PrepareOwnRedo(Ack(undo,96,90,91),Guid.NewGuid(),owner));
        var redo=undo.PrepareOwnRedo(undone,Guid.NewGuid(),owner);
        Assert.Contains(redo.Intent.Expectations,e=>e.Target.Field=="m2_source_operation" && Equals(e.Expected.Value,undo.Intent.OperationId));
        Assert.True(redo.MatchesReadback(new(basis.Identity,basis.ProjectCollapsed([112,113,111])),Ack(redo,111,112,113)));
        Assert.False(redo.MatchesReadback(new(basis.Identity,collapsed),Ack(redo,111,112,113)));
        Assert.Throws<InvalidOperationException>(()=>forward.PrepareOwnExpand(new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid(),owner));
        collapsed.Snapshot.Rows("systems").Single(r=>Equals(r["id"],90L))["heading"]="другая редакция";
        Assert.False(forward.MatchesReadback(new(basis.Identity,collapsed),ack));
    }

    [Fact]
    public void EarlierOwnWholeOperationOnlyMatchesItsExactGeneratedSectionNotALaterSameNamedSection()
    {
        var basis=Assert.IsType<SqlAreaBySystemCommand.Original>(Basis().WholeVariant);
        var owner=Guid.NewGuid();
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),owner);
        var receipt=Ack(collapse,80,90,91);
        var collapsed=basis.ProjectCollapsed([90,91,80]);
        var changedTables=collapsed.Snapshot.TableNames.ToDictionary(t=>t,t=>collapsed.Snapshot.Rows(t)
            .Select(r=>new Dictionary<string,object?>(r,StringComparer.Ordinal)).ToList());
        // A later peer creates a distinct, same-name service section; it is
        // never the section owned by our earlier immutable operation.
        changedTables["systems"].Add(new(changedTables["systems"].Single(r=>Equals(r["id"],80L)),StringComparer.Ordinal)
            {["id"]=81L,["order"]=6});
        var withPeer=new CellWriteBaseline(new UndoSnapshot(1,changedTables),collapsed.Context);
        Assert.False(collapse.MatchesReadback(new(basis.Identity,withPeer),receipt));
        Assert.False(collapse.MatchesReadback(new(basis.Identity,basis.ProjectCollapsed([90,91,81])),receipt));
        Assert.Throws<InvalidOperationException>(()=>collapse.PrepareOwnExpand(receipt,Guid.NewGuid(),Guid.NewGuid()));
        // A later local edit followed by exact restoration leaves the older
        // operation eligible; explicit expansion owns its own new intent,
        // not an unrelated newer Undo entry.
        var restored=basis.ProjectCollapsed([90,91,80]);
        Assert.True(collapse.MatchesReadback(new(basis.Identity,restored),receipt));
        var expand=collapse.PrepareOwnExpand(receipt,Guid.NewGuid(),owner);
        Assert.NotEqual(collapse.Intent.OperationId,expand.Intent.OperationId);
        Assert.Contains(expand.Intent.Expectations,e=>e.Target.Field=="m2_source_operation" &&
            Equals(e.Expected.Value,collapse.Intent.OperationId));
        Assert.True(expand.MatchesReadback(new(basis.Identity,basis.Image),Ack(expand,80,90,91)));
    }

    [Theory]
    [InlineData(false,0)]
    [InlineData(false,1)]
    [InlineData(true,0)]
    [InlineData(true,1)]
    public void OwnSelectedAreaPreservesSiblingAndReusesOnlyItsStillOccupiedSection(bool rectangular,int selected)
    {
        var seed=Basis();
        var basis=Assert.IsType<SqlAreaBySystemCommand.Original>(rectangular?seed.WholeRectangularVariant:seed.WholeVariant);
        var owner=Guid.NewGuid();
        var first=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),owner);
        long[] ids=[90,91,80]; // logical order: summaries, then independent section
        var opened=first.PrepareOwnExpand(Ack(first,80,90,91),Guid.NewGuid(),owner,ids[selected]);
        var receipt=Ack(opened,80,90,91);
        var partial=basis.ProjectExpanded(ids,selected);
        Assert.True(opened.MatchesReadback(new(basis.Identity,partial),receipt));
        Assert.False(opened.MatchesReadback(new(basis.Identity,basis.Image),receipt));
        Assert.Equal("m2_group",Assert.Single(opened.Intent.Changes).Target.Field);
        Assert.Equal(basis.Mode,partial.Snapshot.Rows("contract").Single()["m2_mode"]);
        Assert.Equal(80L,partial.Snapshot.Rows("systems").Single(r=>Equals(r["name"],Area.AllSystems))["id"]);
        Assert.False(opened.HasOwnSummary(receipt,owner,ids[selected]));
        Assert.True(opened.HasOwnSummary(receipt,owner,ids[1-selected]));
        Assert.Throws<SqlWriteDependencyException>(()=>opened.PrepareOwnExpand(Ack(opened,80,91,90),Guid.NewGuid(),owner,ids[1-selected]));
        Assert.Throws<InvalidOperationException>(()=>opened.PrepareOwnRedo(new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid(),owner));
        foreach (var child in basis.Groups[selected].Rows)
        {
            var restored=partial.Snapshot.Rows("positions").Single(r=>Equals(r["id"],child.Id));
            var original=basis.Image.Snapshot.Rows("positions").Single(r=>Equals(r["id"],child.Id));
            Assert.Equal(original.OrderBy(c=>c.Key),restored.OrderBy(c=>c.Key)); // includes exact native JSON
        }
        foreach (var child in basis.Groups[1-selected].Rows)
            Assert.Equal(ids[1-selected],partial.Snapshot.Rows("positions").Single(r=>Equals(r["id"],child.Id))["parent_id"]);

        var redo=opened.PrepareOwnRedo(receipt,Guid.NewGuid(),owner);
        Assert.Contains(redo.Intent.Expectations,e=>e.Target.Field=="m2_document_image" && Equals(e.Expected.Value,partial.DocumentFingerprintV1()));
        var next=(long[])ids.Clone();
        next[selected]=98;
        var recollapsed=basis.ProjectCollapsed(next);
        var renewed=Ack(redo,80,next[0],next[1]);
        Assert.True(redo.MatchesReadback(new(basis.Identity,recollapsed),renewed));
        Assert.False(redo.MatchesReadback(new(basis.Identity,basis.ProjectCollapsed(ids)),Ack(redo,80,90,91))); // recycled position
        Assert.False(redo.MatchesReadback(new(basis.Identity,basis.ProjectCollapsed([next[0],next[1],81])),Ack(redo,81,next[0],next[1])));
        var wrong=(long[])next.Clone();
        wrong[1-selected]=99;
        Assert.False(redo.MatchesReadback(new(basis.Identity,basis.ProjectCollapsed(wrong)),Ack(redo,80,wrong[0],wrong[1])));
        var reopen=redo.PrepareOwnExpand(renewed,Guid.NewGuid(),owner);
        Assert.True(reopen.MatchesReadback(new(basis.Identity,partial),Ack(reopen,80,next[0],next[1])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LastGroupRemovalAndRedoAllocateANewSectionWithoutRecreatingEarlierExpandedGroup(bool selectLast)
    {
        var basis=Assert.IsType<SqlAreaBySystemCommand.Original>(Basis().WholeVariant);
        var owner=Guid.NewGuid();
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),owner);
        var one=collapse.PrepareOwnExpand(Ack(collapse,80,90,91),Guid.NewGuid(),owner,90);
        var last=one.PrepareOwnExpand(Ack(one,80,90,91),Guid.NewGuid(),owner,selectLast?91L:null);
        Assert.Contains(last.Intent.Expectations,e=>e.Target.Field=="m2_source_operation" && Equals(e.Expected.Value,one.Intent.OperationId));
        var lastAck=Ack(last,80,90,91);
        Assert.True(last.MatchesReadback(new(basis.Identity,basis.Image),lastAck));
        Assert.False(last.HasOwnUnexpandedGroups(lastAck,owner));
        var redo=last.PrepareOwnRedo(lastAck,Guid.NewGuid(),owner);
        var partial=basis.ProjectExpanded([90,99,81],0);
        Assert.True(redo.MatchesReadback(new(basis.Identity,partial),Ack(redo,81,90,99)));
        Assert.False(redo.MatchesReadback(new(basis.Identity,basis.ProjectExpanded([90,99,80],0)),Ack(redo,80,90,99))); // old section
        Assert.False(redo.MatchesReadback(new(basis.Identity,partial),Ack(redo,81,95,99))); // a missing ordinal is still protected
        Assert.False(redo.HasOwnSummary(Ack(redo,81,90,99),owner,90));
        Assert.True(redo.HasOwnSummary(Ack(redo,81,90,99),owner,99));
        var removeAgain=redo.PrepareOwnExpand(Ack(redo,81,90,99),Guid.NewGuid(),owner);
        Assert.True(removeAgain.MatchesReadback(new(basis.Identity,basis.Image),Ack(removeAgain,81,90,99)));
    }

    [Theory]
    [InlineData("0105000020","0105000021")]
    [InlineData("session:0105000020","session:0105000020")]
    public void CommittedAreaExpansionBelongsToVisitorAndRequiresExactJournal(string creator,string visitor)
    {
        var basis=Basis(principal:creator).WholeVariant!;
        var owner=Guid.NewGuid();
        var visit=Guid.NewGuid();
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),owner);
        var bytes=Ack(collapse,80,90,91).Receipt!.GeneratedIdentity!;
        var key=SqlAreaBySystemCommand.AreaLocator.From(collapse.Intent,bytes.Length);
        var marked=basis.WithMarker(key.ToString());
        var observed=new SqlAreaBySystemCommand.Inspection(basis.Identity,marked.ProjectCollapsed([90,91,80]),visitor);
        byte[]? Read(SqlWriteGeneratedIds.RequestIdentity request,int size) =>
            request==new SqlWriteGeneratedIds.RequestIdentity(collapse.Intent) && size==bytes.Length ? bytes : null;
        Assert.Null(SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,observed,visit,(_,_)=>null));
        Assert.Null(SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,observed with {Principal=null},visit,Read));
        Assert.Null(SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,
            observed with {Image=marked.ProjectCollapsed([90,91,180])},visit,Read));
        Assert.Null(SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,
            observed with {Image=basis.ProjectCollapsed([90,91,80])},visit,Read));
        var source=Assert.IsType<SqlAreaBySystemCommand.ReopenedSource>(
            SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,observed,visit,Read));
        Assert.False(source.CanExpand(owner,null));
        var expand=source.Prepare(Guid.NewGuid(),visit,90);
        Assert.Equal(visit,expand.Intent.ClientSessionId);
        Assert.Contains(expand.Intent.Expectations,e=>e.Target.Field=="m2_owner_sid" && Equals(e.Expected.Value,visitor));
        var partial=observed with {Image=marked.ProjectExpanded([90,91,80],0)};
        Assert.True(expand.MatchesReadback(partial,Ack(expand,80,90,91)));
        var remaining=Assert.IsType<SqlAreaBySystemCommand.ReopenedSource>(
            SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,partial,visit,Read));
        Assert.False(remaining.CanExpand(visit,90));
        var last=remaining.Prepare(Guid.NewGuid(),visit,null);
        Assert.True(last.MatchesReadback(new(basis.Identity,basis.Image,visitor),Ack(last,80,90,91)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("{}")]
    [InlineData("{  }")]
    [InlineData(" { \"custom\": \"м²\" } ")]
    public void ReopenedWholeKeepsPreexistingNamedSectionAndRawMetadata(string? raw)
    {
        const string sid="010500000000000515000000AAAAAAAA";
        var basis=Basis(problem:"existing",principal:sid).WholeVariant!;
        Assert.Equal(4L,basis.ExistingWholeSystemId);
        Assert.Null(basis.NewWholeSystemOrder);
        // Existing service-section rows are deliberately excluded by the ordinary
        // area planner. Only the rectangular family from system 3 is collapsed.
        Assert.Equal(31L,Assert.Single(Assert.Single(basis.Groups).Rows).Id);
        basis.Image.Snapshot.Rows("positions")[0]["extra_json"]=raw;
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),Guid.NewGuid());
        var bytes=Ack(collapse,90).Receipt!.GeneratedIdentity!;
        var key=SqlAreaBySystemCommand.AreaLocator.From(collapse.Intent,bytes.Length);
        var image=basis.WithMarker(key.ToString()).ProjectCollapsed([90]);
        const string visitor="010500000000000515000000BBBBBBBB";
        var observed=new SqlAreaBySystemCommand.Inspection(basis.Identity,image,visitor);
        var visit=Guid.NewGuid();
        var source=Assert.IsType<SqlAreaBySystemCommand.ReopenedSource>(
            SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,observed,visit,(identity,size)=>
                identity==new SqlWriteGeneratedIds.RequestIdentity(collapse.Intent) && size==bytes.Length ? bytes : null));
        var expand=source.Prepare(Guid.NewGuid(),visit,null);
        var receipt=Ack(expand);
        Assert.True(expand.MatchesReadback(new(basis.Identity,basis.Image,visitor),receipt));
        Assert.Equal(visit,expand.PrepareOwnRedo(receipt,Guid.NewGuid(),visit).Intent.ClientSessionId);
        Assert.Throws<InvalidOperationException>(()=>expand.PrepareOwnRedo(receipt,Guid.NewGuid(),collapse.Intent.ClientSessionId));
        var wrong=Basis(problem:"existing",principal:sid).Image;
        wrong.Snapshot.Rows("positions")[0]["extra_json"]=raw is null ? "" : null;
        Assert.False(expand.MatchesReadback(new(basis.Identity,wrong,visitor),receipt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VisitorCannotRemoveSameNamedReplacementOrPeerSectionAfterPartialExpansion(bool replacement)
    {
        const string creator="0105000001", visitor="0105000002";
        var basis=Basis(principal:creator).WholeVariant!;
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),Guid.NewGuid());
        var bytes=Ack(collapse,80,90,91).Receipt!.GeneratedIdentity!;
        var key=SqlAreaBySystemCommand.AreaLocator.From(collapse.Intent,bytes.Length);
        var marked=basis.WithMarker(key.ToString());
        var image=marked.ProjectExpanded([90,91,80],0);
        var tables=image.Snapshot.TableNames.ToDictionary(t=>t,t=>image.Snapshot.Rows(t)
            .Select(r=>new Dictionary<string,object?>(r,StringComparer.Ordinal)).ToList());
        var service=tables["systems"].Single(r=>Equals(r["id"],80L));
        var peer=new Dictionary<string,object?>(service,StringComparer.Ordinal){["id"]=81L};
        if(replacement)
        {
            tables["systems"].Remove(service);
            // The remaining summary and its components now reference another
            // physical section, indistinguishable by name and native order.
            foreach (var row in tables["positions"].Where(r=>Equals(r["system_id"],80L))) row["system_id"]=81L;
        }
        else peer["order"]=(int)service["order"]!+1;
        tables["systems"].Add(peer);
        var changed=new CellWriteBaseline(new UndoSnapshot(1,tables),image.Context);
        var before=changed.DocumentFingerprintV1();
        int reads=0;
        var source=SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,new(basis.Identity,changed,visitor),Guid.NewGuid(),
            (identity,size)=>{
                reads++;
                Assert.Equal(new SqlWriteGeneratedIds.RequestIdentity(collapse.Intent),identity);
                Assert.Equal(bytes.Length,size);
                return bytes;
            });
        Assert.Equal(1,reads);
        Assert.Null(source);
        Assert.Equal(before,changed.DocumentFingerprintV1());
        Assert.Contains(changed.Snapshot.Rows("systems"),r=>Equals(r["id"],81L));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrLegacyJournalDoesNotOfferVisitorAnyExpansion(bool legacy)
    {
        var basis=Basis(principal:"0105000001").WholeVariant!;
        var collapse=SqlAreaBySystemCommand.Prepare(Nonce,basis,Guid.NewGuid(),Guid.NewGuid());
        var bytes=Ack(collapse,80,90,91).Receipt!.GeneratedIdentity!;
        var key=SqlAreaBySystemCommand.AreaLocator.From(collapse.Intent,bytes.Length);
        var image=basis.WithMarker(key.ToString()).ProjectCollapsed([90,91,80]);
        var before=image.DocumentFingerprintV1();
        bytes[0]=1; // not a V2 native before-image
        int reads=0;
        var source=SqlAreaBySystemCommand.ResolveCommittedArea(Nonce,new(basis.Identity,image,"0105000002"),
            Guid.NewGuid(),(_,_)=>{ reads++; return legacy ? bytes : null; });
        Assert.Null(source);
        Assert.Equal(1,reads);
        Assert.Equal(before,image.DocumentFingerprintV1());
    }

    [Fact]
    public void ForeignCollapseMetadataAloneCannotRecoverTheNativeBeforeImage()
    {
        var collapsed=AreaCollapsePlan.CollapsedMetadata(null,3,7);
        foreach (var input in new[] { "", "   ", "{}", "{  }" })
            Assert.Equal(collapsed,AreaCollapsePlan.CollapsedMetadata(input,3,7));
        const string formatted = " { \"custom\": 7 } ";
        Assert.NotEqual(formatted,AreaCollapsePlan.RestoredMetadata(AreaCollapsePlan.CollapsedMetadata(formatted,3,7)));
    }

    [Theory]
    [InlineData(false,null)]
    [InlineData(true,"shape")]
    [InlineData(true,"stage")]
    [InlineData(true,"order")]
    [InlineData(true,"foreign")]
    public void DoesNotEnableFirstWholeAreaWithoutNativeCreationProof(bool eligible,string? problem)
    {
        var original=Basis(eligible,problem);
        Assert.NotEmpty(original.Groups);
        Assert.Null(original.WholeVariant);
        Assert.Null(original.WholeRectangularVariant);
    }
}
