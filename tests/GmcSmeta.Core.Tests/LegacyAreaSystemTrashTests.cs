using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Move = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.Core.Tests;

public sealed class LegacyAreaSystemTrashTests
{
    private sealed record Row(long id,long system_id,long? parent_id,int order,string? extra_json);
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private const string Summary="""{"m2":"steel:05"}""";
    private static string Child(long home,int originalOrder=1) => $$""" { "m2_sys" : {{home}}, "m2_order":{{originalOrder}}, "other":1.00 } """;

    // Deliberately interleave two sections with the same material key. A
    // regular unaffected row ties the former child's order in section 2.
    private static Row[] Positions() => [
        new(44,2,null,5,Summary),new(17,2,44,3,Child(2)),new(21,2,null,1,""),
        new(38,7,null,4,Summary),new(11,7,38,6,Child(7))];

    private static Dictionary<string,object?> Dump(string mode,Row[] rows) => new()
    {
        ["contracts"]=new[]{new {id=12,object_id=84,company_id=22,kind="kp",locked=false,m2_mode=mode}},
        ["systems"]=new[]{new {id=2,contract_id=12,name="A",parent_id=(long?)null},
                          new {id=7,contract_id=12,name="B",parent_id=(long?)null}},
        ["positions"]=rows,["acts"]=Array.Empty<object>(),["act_lines"]=Array.Empty<object>(),
        ["procurement"]=Array.Empty<object>(),["movements"]=Array.Empty<object>(),["shipment_lines"]=Array.Empty<object>(),
        ["smr_costs"]=Array.Empty<object>(),["attachments"]=Array.Empty<object>(),["spec_revisions"]=Array.Empty<object>(),
        ["contract_links"]=Array.Empty<object>(),["price_links"]=Array.Empty<object>()
    };

    [Theory]
    [InlineData("sys")]
    [InlineData("sys_rect")]
    public void DeleteMarkerAndRestoreBindBothLocalGroupsWithoutRecalculatingTheirSources(string mode)
    {
        var rows=Positions();
        var dump=Dump(mode,rows);
        var original=JsonSerializer.SerializeToElement(dump);
        var proof=Assert.IsType<LegacyAreaTrashProof>(LegacyAreaTrashProof.Capture(original,12));
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),8,3,5);
        var command=new Move(Nonce,new(cursor,12,84,"estimate","object",SqlServerTrash.EmptyKpPayloadDigest(dump))
            {Sections=2,Positions=rows.Length,HasLegacyArea=true},Guid.NewGuid(),Guid.NewGuid());
        var marked=JsonSerializer.SerializeToElement(SqlServerTrash.MarkReviewedKpPayload(dump,command,true));
        var entry=new SqlServerTrash.TrashEntry(46,"contract","estimate","object",rows.Length,DateTime.Now,"qa");
        var decoded=SqlServerTrash.DecodeReviewedKpPayload(marked,entry,Nonce,cursor.ProtocolEpoch,true);
        Assert.Equal(command.Intent.RequestFingerprint,decoded.Command.Intent.RequestFingerprint);
        Assert.Equal(new long[]{11,17,21,38,44},decoded.Rows.Positions);
        Assert.ThrowsAny<InvalidOperationException>(()=>SqlServerTrash.RequirePopulatedKpPayload(original,12,84));

        var systemMap=new Dictionary<long,long>{{2,100},{7,200}};
        var order=proof.OrderForRestore(rows,r=>r.id);
        var posMap=order.Select((r,i)=>(r.id,New:800L+i)).ToDictionary(x=>x.id,x=>x.New);
        Assert.True(posMap[44]<posMap[17] && posMap[38]<posMap[11] && posMap[17]<posMap[21]);
        var restored=order.Select(r=>new Dictionary<string,object?>
        {
            ["id"]=posMap[r.id],["system_id"]=systemMap[r.system_id],
            ["parent_id"]=r.parent_id is long parent?posMap[parent]:(long?)null,
            ["order"]=r.order,["extra_json"]=r.parent_id.HasValue?Child(systemMap[r.system_id]):r.extra_json
        }).ToList();
        proof.RequireRemapped(systemMap,posMap,restored);
        restored.Single(r=>Equals(r["id"],posMap[17]))["extra_json"]=Child(200);
        Assert.Throws<SqlWriteDependencyException>(()=>proof.RequireRemapped(systemMap,posMap,restored));
    }

    [Theory]
    [InlineData("all")]
    [InlineData("all_rect")]
    public void WholeDocumentUsesOnlyTheReservedDestinationAndRemapsItsHome(string mode)
    {
        Row[] rows=[new(44,7,null,5,Summary),new(17,7,44,3,Child(2))];
        var dump=Dump(mode,rows);
        dump["systems"]=new[]{new {id=2,contract_id=12,name="A",parent_id=(long?)null},
                              new {id=7,contract_id=12,name=Area.AllSystems,parent_id=(long?)null}};
        var snapshot=JsonSerializer.SerializeToElement(dump);
        Assert.Equal(new long[]{17,44},SqlServerTrash.RequirePopulatedKpPayload(snapshot,12,84,legacyArea:true).Positions);
        dump["positions"]=new[]{rows[0],rows[1] with {extra_json=Child(7)}};
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequirePopulatedKpPayload(
            JsonSerializer.SerializeToElement(dump),12,84,legacyArea:true));
    }

    private static Row[] CopiedRows() => [
        new(10,2,null,5,Summary),new(11,2,10,3,Child(101)),
        new(12,2,null,6,"""{"m2":"steel:07"}"""),new(13,2,12,4,Child(101,2)),
        new(14,2,null,7,"""{"m2":"steel:08"}"""),new(15,2,14,5,Child(101,3)),
        new(16,7,null,4,Summary),new(17,7,16,6,Child(102))];

    [Fact]
    public void CopiedAreaRestoresOriginalIdOrderAndOnlyRebindsHomeTokens()
    {
        var rows=CopiedRows().Reverse().ToArray();
        var snapshot=JsonSerializer.SerializeToElement(Dump("",rows));
        var proof=Assert.IsType<LegacyAreaTrashProof>(LegacyAreaTrashProof.CaptureCopied(snapshot,12));
        Assert.Throws<SqlWriteDependencyException>(()=>LegacyAreaTrashProof.Capture(snapshot,12));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequirePopulatedKpPayload(snapshot,12,84));
        var ids=proof.OrderForRestore(rows,r=>r.id).Select(r=>r.id).ToArray();
        Assert.Equal(ids.Order(),ids);
        var systemMap=new Dictionary<long,long>{{2,200},{7,700}};
        var positionMap=ids.ToDictionary(id=>id,id=>id+1000);
        var restored=rows.Select(r=>new Dictionary<string,object?>
        {
            ["id"]=positionMap[r.id],["system_id"]=systemMap[r.system_id],
            ["parent_id"]=r.parent_id is long parent?positionMap[parent]:(long?)null,
            ["order"]=r.order,["extra_json"]=proof.RemapLocation(r.extra_json!,systemMap)
        }).ToList();
        var local=rows.Select(r=>r with {extra_json=proof.RemapLocation(r.extra_json!,new Dictionary<long,long>{{2,2},{7,7}})}).ToArray();
        Assert.NotNull(LegacyAreaTrashProof.CaptureCopied(JsonSerializer.SerializeToElement(Dump("",local)),12));
        Assert.Equal(Child(700),restored[0]["extra_json"]);
        Assert.Equal(Child(200,3),restored[2]["extra_json"]);
        proof.RequireRemapped(systemMap,positionMap,restored);
        restored[0]["extra_json"]=Child(200);
        Assert.Throws<SqlWriteDependencyException>(()=>proof.RequireRemapped(systemMap,positionMap,restored));
    }

    [Fact]
    public void CopiedAreaRejectsAmbiguousHomesHistoryAndReversedParents()
    {
        void Reject(int index, Row altered)
        {
            var rows=CopiedRows();
            rows[index]=altered;
            Assert.Throws<SqlWriteDependencyException>(()=>LegacyAreaTrashProof.CaptureCopied(
                JsonSerializer.SerializeToElement(Dump("",rows)),12));
        }
        var source=CopiedRows();
        Reject(7,source[7] with {extra_json=Child(101,5)});
        Reject(3,source[3] with {extra_json=Child(103,2)});
        Reject(7,source[7] with {extra_json=Child(2)});
        Reject(7,source[7] with {extra_json=Child(7)});
        Reject(3,source[3] with {extra_json=Child(101)});
        Reject(3,source[3] with {extra_json="""{"m2_source":{}}"""});
        Reject(3,source[3] with {extra_json="""{"m2_sys":101,"m2_sys":101,"m2_order":2}"""});
        Reject(3,source[3] with {id=1});
        Reject(3,source[3] with {parent_id=16});
    }

    private static Row[] MixedRows() => [
        new(44,2,null,5,Summary),new(17,2,44,3,Child(2)),new(21,2,null,1,""),
        new(38,2,null,4,"""{"m2":"steel:07"}"""),new(11,2,38,6,Child(2,2))];

    [Theory]
    [InlineData("sys")]
    [InlineData("sys_rect")]
    public void TwoIndependentFamiliesPreserveLegacyRenumberingInBothPartialUnfoldOrders(string mode)
    {
        var rows=MixedRows();
        var proof=Assert.IsType<LegacyAreaTrashProof>(LegacyAreaTrashProof.Capture(
            JsonSerializer.SerializeToElement(Dump(mode,rows)),12));
        var order=proof.OrderForRestore(rows,r=>r.id);
        var map=order.Select((r,i)=>(r.id,New:800L+i)).ToDictionary(x=>x.id,x=>x.New);
        // B then A creates a new tie: B's child now ranks 1 and A's
        // source order is 1. It is not a tie in the original full unfold.
        Assert.True(map[11]<map[17]&&map[17]<map[21]&&map[44]<map[17]&&map[38]<map[11]);
        long[][] Unfold(long first,long second,Func<long,long> nativeId)
        {
            var result=new List<long[]>();
            var state=rows.ToDictionary(r=>r.id,r=>r.order);
            foreach(var selected in new[]{first,second})
            {
                state.Remove(selected);
                foreach(var child in rows.Where(r=>r.parent_id==selected))
                    state[child.id]=AreaCollapsePlan.OriginalLocation(child.extra_json)!.Value.Order;
                var sorted=state.OrderBy(r=>r.Value).ThenBy(r=>nativeId(r.Key)).Select(r=>r.Key).ToArray();
                result.Add(sorted);
                state=sorted.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>x.i);
            }
            return result.ToArray();
        }
        foreach(var (first,second) in new[]{(44L,38L),(38L,44L)})
        {
            var old=Unfold(first,second,id=>id);var restored=Unfold(first,second,id=>map[id]);
            Assert.Equal(old[0],restored[0]);Assert.Equal(old[1],restored[1]);
        }
        var systemMap=new Dictionary<long,long>{{2,100},{7,200}};
        List<Dictionary<string,object?>> Remapped(IReadOnlyDictionary<long,long> ids) => rows.Select(r=>new Dictionary<string,object?>
        {
            ["id"]=ids[r.id],["system_id"]=systemMap[r.system_id],
            ["parent_id"]=r.parent_id is long parent?ids[parent]:(long?)null,
            ["order"]=r.order,["extra_json"]=r.extra_json is null?null:AreaCollapsePlan.RemapOriginalLocation(r.extra_json,systemMap)
        }).ToList();
        proof.RequireRemapped(systemMap,map,Remapped(map));
        // This order satisfies both parent edges and the old full-unfold
        // tie, with exact remapped data; only the mixed tie is reversed.
        var bad=new long[]{44,17,21,38,11}.Select((id,i)=>(id,New:800L+i)).ToDictionary(x=>x.id,x=>x.New);
        Assert.Throws<SqlWriteDependencyException>(()=>proof.RequireRemapped(systemMap,bad,Remapped(bad)));
    }

    [Theory]
    [InlineData("wrong-home")]
    [InlineData("missing-mode")]
    [InlineData("protected-source")]
    [InlineData("mixed-parent-tie-cycle")]
    [InlineData("three-families-same-home")]
    [InlineData("whole-mode-without-destination")]
    public void RefuseMismatchedModeProtectedHistoryAndUnprovedMixedUnfoldOrder(string shape)
    {
        var rows=Positions();
        if(shape=="wrong-home") rows[1]=rows[1] with {extra_json=Child(7)};
        if(shape=="protected-source") rows[0]=rows[0] with {extra_json="""{"m2":"steel:05","m2_source":"other"}"""};
        if(shape=="mixed-parent-tie-cycle")
        {
            rows=MixedRows();
            // After expanding A, the still-collapsed B child and parent
            // tie across levels. Native child-before-parent order cannot be
            // reproduced by generated parent-first insertion.
            rows[4]=rows[4] with {order=4};
        }
        if(shape=="three-families-same-home")
            rows=[..MixedRows(),new(50,2,null,8,"""{"m2":"steel:09"}"""),new(25,2,50,9,Child(2,3))];
        var mode=shape switch {"missing-mode"=>"","whole-mode-without-destination"=>"all",_=>"sys"};
        var snapshot=JsonSerializer.SerializeToElement(Dump(mode,rows));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequirePopulatedKpPayload(snapshot,12,84,legacyArea:true));
    }
}
