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
    private static string Child(long home) => $$""" { "m2_sys" : {{home}}, "m2_order":1, "other":1.00 } """;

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

    [Theory]
    [InlineData("wrong-home")]
    [InlineData("missing-mode")]
    [InlineData("protected-source")]
    [InlineData("two-families-same-home")]
    [InlineData("whole-mode-without-destination")]
    public void RefuseMismatchedModeProtectedHistoryAndUnprovedMixedUnfoldOrder(string shape)
    {
        var rows=Positions();
        if(shape=="wrong-home") rows[1]=rows[1] with {extra_json=Child(7)};
        if(shape=="protected-source") rows[0]=rows[0] with {extra_json="""{"m2":"steel:05","m2_source":"other"}"""};
        if(shape=="two-families-same-home")
        {
            rows[3]=rows[3] with {system_id=2,extra_json="""{"m2":"steel:07"}"""};
            rows[4]=rows[4] with {system_id=2,extra_json=Child(2).Replace("order\":1","order\":2")};
        }
        var mode=shape switch {"missing-mode"=>"","whole-mode-without-destination"=>"all",_=>"sys"};
        var snapshot=JsonSerializer.SerializeToElement(Dump(mode,rows));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerTrash.RequirePopulatedKpPayload(snapshot,12,84,legacyArea:true));
    }
}
