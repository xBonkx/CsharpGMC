using System.Text.Json;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>Exact structural proof for an existing legacy m² collapse.
/// No area is calculated and no S-01 area source receipt is manufactured.
/// The normal trash proof owns all other native values and external references.</summary>
internal sealed class LegacyAreaTrashProof
{
    private sealed record Position(long Id,long System,long? Parent,int? Order,string? Extra);
    private readonly Position[] positions;
    private readonly HashSet<long> systems;
    private readonly long[][] tiedOrders;
    private readonly long[] insertionOrder;
    private readonly IReadOnlyDictionary<long,long>? copiedHomes;

    // Older copies can have an empty mode and a complete per-section tree,
    // but refer to the system IDs of the source estimate. Only a protected
    // procurement receipt can carry this shape. Never infer a whole-project group.
    internal static LegacyAreaTrashProof? CaptureCopied(JsonElement snapshot, long document)
    {
        if (TextOrNull(snapshot.GetProperty("contracts")[0], "m2_mode", allowMissing:true) is { Length: > 0 })
            throw Refused("для старой копии требуется пустой режим");
        foreach (var row in snapshot.GetProperty("positions").EnumerateArray())
        {
            if (TextOrNull(row,"extra_json",allowMissing:true) is not { } raw || string.IsNullOrWhiteSpace(raw)) continue;
            using var json=JsonDocument.Parse(raw);
            if (json.RootElement.ValueKind==JsonValueKind.Object &&
                json.RootElement.EnumerateObject().Any(p=>p.Name is "m2_source" or "m2_sys" or "m2_order" or "m2"))
                return Capture(snapshot,document,copied:true);
        }
        return null;
    }

    internal string RemapLocation(string raw, IReadOnlyDictionary<long,long> systemsMap)
    {
        if (copiedHomes is null || AreaCollapsePlan.OriginalLocation(raw) is not { } origin)
            return AreaCollapsePlan.RemapOriginalLocation(raw,systemsMap);
        if (!copiedHomes.TryGetValue(origin.System,out var home) || !systemsMap.TryGetValue(home,out var mapped))
            throw Refused("не подтверждён раздел копии");
        return AreaCollapsePlan.RemapOriginalLocation(raw,new Dictionary<long,long>{{origin.System,mapped}});
    }

    private LegacyAreaTrashProof(Position[] positions,HashSet<long> systems,long[][] tiedOrders,long[] insertionOrder,
        IReadOnlyDictionary<long,long>? copiedHomes=null) =>
        (this.positions,this.systems,this.tiedOrders,this.insertionOrder,this.copiedHomes)=(positions,systems,tiedOrders,insertionOrder,copiedHomes);

    private static SqlWriteDependencyException Refused(string reason) =>
        new("Не подтверждён целый состав свёртки м²: "+reason+". Операция отменена.");

    // A non-area document is still the existing ordinary route. Any area
    // metadata needs its native mode; a protected S-01 source cannot be
    // interpreted as an old physical collapse just because its JSON parses.
    internal static LegacyAreaTrashProof? Capture(JsonElement snapshot,long document) => Capture(snapshot,document,copied:false);

    private static LegacyAreaTrashProof? Capture(JsonElement snapshot,long document,bool copied)
    {
        if(snapshot.GetProperty("contracts").GetArrayLength()!=1 ||
            snapshot.GetProperty("contracts")[0].GetProperty("id").GetInt64()!=document)
            throw Refused("владелец КП");
        var contract=snapshot.GetProperty("contracts")[0];
        string? mode=TextOrNull(contract,"m2_mode",allowMissing:true);
        var active=!string.IsNullOrEmpty(mode);
        if(active && !Area.IsCollapseMode(mode))throw Refused("неизвестный режим свёртки");
        var whole=active && Area.IsWholeCollapseMode(mode!);
        active |= copied;
        var positionRows=snapshot.GetProperty("positions");
        if(active && positionRows.GetArrayLength()>AreaCollapsePlan.MaxPositions)
            throw Refused("слишком много позиций");
        var positions=new List<Position>();
        var summaries=new Dictionary<long,(long System,string Key)>();
        var origins=new Dictionary<long,(long Parent,long Home,int Order)>();
        foreach(var row in positionRows.EnumerateArray())
        {
            var raw=TextOrNull(row,"extra_json",allowMissing:!active);
            bool m2=false,home=false,order=false;
            if(!string.IsNullOrWhiteSpace(raw))
            {
                using var json=JsonDocument.Parse(raw);
                if(active&&json.RootElement.ValueKind!=JsonValueKind.Object)
                    throw Refused("необъектные метаданные позиции");
                if(json.RootElement.ValueKind==JsonValueKind.Object)
                {
                    var names=new HashSet<string>(StringComparer.Ordinal);
                    var duplicate=false;
                    foreach(var property in json.RootElement.EnumerateObject())
                    {
                        duplicate|=!names.Add(property.Name);
                        switch(property.Name)
                        {
                            case "m2_source": throw Refused("служебная квитанция S-01 не относится к старой свёртке");
                            case "m2": m2=true;break;
                            case "m2_sys": home=true;break;
                            case "m2_order": order=true;break;
                        }
                    }
                    if((m2||home||order) && (duplicate||!active))
                        throw Refused("неоднозначные поля группировки или отсутствующий режим");
                }
            }
            if(!active)continue;
            var id=Positive(row,"id");var system=Positive(row,"system_id");
            long? parent=NullableId(row,"parent_id");
            var position=new Position(id,system,parent,NullableOrder(row),raw);
            positions.Add(position);
            if(m2)
            {
                var key=AreaCollapsePlan.ExistingKey(raw);
                if(home||order||parent is not null||string.IsNullOrWhiteSpace(key)||
                    !summaries.TryAdd(id,(system,key)))
                    throw Refused("некорректная сводная строка");
            }
            else if(home||order)
            {
                if(!home||!order||parent is not long group||
                    AreaCollapsePlan.OriginalLocation(raw) is not {} source||
                    !origins.TryAdd(id,(group,source.System,source.Order)))
                    throw Refused("нет точного исходного раздела и порядка вложенной позиции");
            }
        }
        if(!active)return null;
        if(summaries.Count==0||origins.Count==0||positions.Select(p=>p.Id).Distinct().Count()!=positions.Count)
            throw Refused("нет полного набора сводных и вложенных строк");

        var systems=new Dictionary<long,string>();
        long? destination=null;
        var systemRows=snapshot.GetProperty("systems");
        if(systemRows.GetArrayLength() is <1 or >AreaCollapsePlan.MaxPositions)
            throw Refused("размер состава разделов");
        foreach(var row in systemRows.EnumerateArray())
        {
            var id=Positive(row,"id");
            if(Positive(row,"contract_id")!=document ||
                TextOrNull(row,"name") is not {} name || !systems.TryAdd(id,name))
                throw Refused("чужой или неоднозначный раздел");
            if(whole && name==Area.AllSystems)
            {
                if(destination is not null||NullableId(row,"parent_id") is not null)
                    throw Refused("неоднозначный общий раздел м²");
                destination=id;
            }
        }
        if(whole && (destination is null || summaries.Values.Any(s=>s.System!=destination)) ||
            summaries.Values.Distinct().Count()!=summaries.Count)
            throw Refused("некорректные группы раздела");
        // Per-system unfolds renumber disjoint systems. For two families in
        // the same section we additionally prove both possible sequences of
        // mixed partial unfolds below. The separate copy proof below preserves the entire ID order.
        if(!whole && (!copied && summaries.Values.GroupBy(s=>s.System).Any(g=>g.Count()>2) ||
            summaries.Values.Any(s=>!systems.TryGetValue(s.System,out var name)||name==Area.AllSystems)))
            throw Refused("не подтверждён независимый состав групп по системам");

        var byId=positions.ToDictionary(p=>p.Id);
        var parents=positions.Where(p=>p.Parent.HasValue).Select(p=>p.Parent!.Value).ToHashSet();
        var copiedHomes=new Dictionary<long,long>();
        var sectionOrigins=new Dictionary<long,long>();
        bool? restoredHomes=null;
        var homes=new HashSet<(long,int)>();
        var seenGroups=new HashSet<long>();
        foreach(var p in positions)
        {
            if(!systems.ContainsKey(p.System)||p.Parent is long parent&&!byId.ContainsKey(parent))
                throw Refused("потерянная связь позиции");
            if(origins.TryGetValue(p.Id,out var origin))
            {
                if(copied)
                {
                    // After a successful restore all home IDs are local. Never mix
                    // these with stale ones or accept a different local section.
                    restoredHomes ??= origin.Home==p.System;
                    if(restoredHomes.Value!=(origin.Home==p.System) ||
                        !restoredHomes.Value && systems.ContainsKey(origin.Home) ||
                        !copiedHomes.TryAdd(origin.Home,p.System) && copiedHomes[origin.Home]!=p.System ||
                        !sectionOrigins.TryAdd(p.System,origin.Home) && sectionOrigins[p.System]!=origin.Home)
                        throw Refused("неоднозначное соответствие исходных разделов копии");
                    origin.Home=p.System;
                    origins[p.Id]=origin;
                }
                if(!summaries.TryGetValue(origin.Parent,out var group)||p.System!=group.System||
                    p.Parent!=origin.Parent||parents.Contains(p.Id)||
                    (whole ? origin.Home==destination : origin.Home!=group.System)||
                    !systems.ContainsKey(origin.Home)||!homes.Add((origin.Home,origin.Order)))
                    throw Refused("чужой исходный раздел, повтор порядка или неполная группа");
                seenGroups.Add(origin.Parent);
            }
            else if(p.Parent is long parentId&&summaries.ContainsKey(parentId))
                throw Refused("вложенная строка без исходной привязки");
        }
        if(seenGroups.Count!=summaries.Count)throw Refused("пустая сводная строка");

        if(copied)
        {
            // Preserve every original ID tie-break, including intermediate
            // ranks of arbitrary partial unfolds. No parent may move later.
            var ordered=positions.Select(p=>p.Id).Order().ToArray();
            if(positions.Any(p=>p.Parent is long parent && parent>=p.Id))
                throw Refused("родитель копии не предшествует вложенной строке");
            return new(positions.ToArray(),systems.Keys.ToHashSet(),[ordered],ordered,
                restoredHomes==true ? null : copiedHomes);
        }

        // The native legacy unfolding renumbers all rows in the touched
        // home systems by (order,id). A newer untouched home row can tie an
        // older collapsed child. Insert both in their original tie order,
        // while still inserting each actual parent before its children.
        var touched=origins.Values.Select(o=>o.Home).Concat(summaries.Values.Select(s=>s.System)).ToHashSet();
        var currentTies=positions.GroupBy(p=>(p.System,p.Parent,p.Order))
            .Where(g=>g.Count()>1).Select(g=>g.Select(p=>p.Id).Order().ToArray());
        var homeTies=positions.Where(p=>!summaries.ContainsKey(p.Id))
            .Select(p=>origins.TryGetValue(p.Id,out var o)
                ? (p.Id,System:o.Home,Order:(int?)o.Order) : (p.Id,p.System,p.Order))
            .Where(p=>touched.Contains(p.System)).GroupBy(p=>(p.System,p.Order))
            .Where(g=>g.Count()>1).Select(g=>g.Select(p=>p.Id).Order().ToArray());
        var mixedTies=new List<long[]>();
        if(!whole)
        {
            var bySystem=positions.ToLookup(p=>p.System);
            foreach(var groups in summaries.GroupBy(g=>g.Value.System).Where(g=>g.Count()==2))
            {
                var ids=groups.Select(g=>g.Key).ToArray();
                // ExpandAreaInTransaction removes the selected summary,
                // restores just its children's m2_order, then ranks every
                // physical row of that system by ([order],id), NULL first.
                // Equal native orders must keep their relative IDs at EACH
                // intermediate rank. Both permutations cover all nonempty
                // partial sequences of two groups; homeTies covers Expand All.
                void IncludeSequence(long first,long second)
                {
                    var state=bySystem[groups.Key].ToDictionary(p=>p.Id,p=>p.Order);
                    foreach(var summary in new[]{first,second})
                    {
                        state.Remove(summary);
                        foreach(var id in state.Keys.ToArray())
                            if(origins.TryGetValue(id,out var origin)&&origin.Parent==summary)
                                state[id]=origin.Order;
                        mixedTies.AddRange(state.GroupBy(p=>p.Value).Where(g=>g.Count()>1)
                            .Select(g=>g.Select(p=>p.Key).Order().ToArray()));
                        var nativeOrder=state.OrderBy(p=>p.Value).ThenBy(p=>p.Key).Select(p=>p.Key).ToArray();
                        for(var rank=0;rank<nativeOrder.Length;rank++)state[nativeOrder[rank]]=rank;
                    }
                }
                IncludeSequence(ids[0],ids[1]);
                IncludeSequence(ids[1],ids[0]);
            }
        }
        var ties=currentTies.Concat(homeTies).Concat(mixedTies).ToArray();
        long[] restoreIds;
        try
        {
            restoreIds=TrashRestoreSafety.ParentFirst(positions,p=>p.Id,p=>p.Parent,
                ties.SelectMany(ids=>ids.Zip(ids.Skip(1),(first,next)=>(Before:first,After:next))))
                .Select(p=>p.Id).ToArray();
        }
        catch(InvalidOperationException)
        {
            throw Refused("порядок равных позиций конфликтует с родительскими связями");
        }
        var rank=restoreIds.Select((id,i)=>(id,Rank:(long)i)).ToDictionary(p=>p.id,p=>p.Rank);
        if(!PreservesTies(ties,rank))throw Refused("порядок равных позиций изменился бы при восстановлении");
        return new(positions.ToArray(),systems.Keys.ToHashSet(),ties,restoreIds);
    }

    // Capture and restoration use the same frozen order of original IDs;
    // the ordinary SQL insert/remap still owns every native value and FK.
    internal List<T> OrderForRestore<T>(IReadOnlyList<T> rows,Func<T,long> id)
    {
        var byId=rows.ToDictionary(id);
        if(byId.Count!=insertionOrder.Length||!insertionOrder.All(byId.ContainsKey))
            throw Refused("неполный состав строк для восстановления");
        return insertionOrder.Select(key=>byId[key]).ToList();
    }

    // The existing restore implementation has already inserted the exact
    // original rows via its complete old→new maps. Check all physical IDs,
    // relationships, native order and raw metadata (only the origin ID may
    // change) before the ordinary post-receipt native readback and COMMIT.
    internal void RequireRemapped(IReadOnlyDictionary<long,long> systemMap,
        IReadOnlyDictionary<long,long> positionMap,IReadOnlyList<Dictionary<string,object?>> remapped)
    {
        var oldPositions=positions.Select(p=>p.Id).ToHashSet();
        if(systemMap.Count!=systems.Count||!systems.All(systemMap.ContainsKey)||
            systemMap.Values.Any(id=>id<=0||systems.Contains(id))||systemMap.Values.Distinct().Count()!=systems.Count||
            positionMap.Count!=positions.Length||!oldPositions.All(positionMap.ContainsKey)||
            positionMap.Values.Any(id=>id<=0||oldPositions.Contains(id))||positionMap.Values.Distinct().Count()!=positions.Length||
            !PreservesTies(tiedOrders,positionMap)||remapped.Count!=positions.Length)
            throw Refused("неполное отображение восстановленных ID");
        var actual=new Dictionary<long,Dictionary<string,object?>>();
        foreach(var row in remapped)
            if(!actual.TryAdd(SqlInteger.RequireInt64(row["id"]),row))
                throw Refused("повтор восстановленной позиции");
        foreach(var original in positions)
        {
            var id=positionMap[original.Id];
            if(!actual.TryGetValue(id,out var row)||
                SqlInteger.RequireInt64(row["system_id"])!=systemMap[original.System]||
                !row.TryGetValue("parent_id",out var parentValue)||
                !MatchesId(parentValue,original.Parent is long parent?positionMap[parent]:null)||
                !row.TryGetValue("order",out var orderValue)||!MatchesId(orderValue,original.Order)||
                !row.TryGetValue("extra_json",out var extra)||
                !Equals(extra,original.Extra is null?null:RemapLocation(original.Extra,systemMap)))
                throw Refused("изменились исходные разделы, порядок или метаданные восстановленной позиции");
        }
    }

    private static bool PreservesTies(IEnumerable<long[]> ties,IReadOnlyDictionary<long,long> remap)
    {
        foreach(var ids in ties)
            for(var i=1;i<ids.Length;i++)
                if(remap[ids[i-1]]>=remap[ids[i]])return false;
        return true;
    }

    private static bool MatchesId(object? native,long? expected) =>
        expected.HasValue ? native is not null&&SqlInteger.RequireInt64(native)==expected.Value : native is null;

    private static string? TextOrNull(JsonElement row,string field,bool allowMissing=false)
    {
        if(!row.TryGetProperty(field,out var value))
        {
            if(allowMissing)return null;
            throw Refused("нет поля "+field);
        }
        return value.ValueKind switch
        {
            JsonValueKind.Null=>null,
            JsonValueKind.String=>value.GetString(),
            _=>throw Refused("неверный тип поля "+field)
        };
    }

    private static long Positive(JsonElement row,string field) =>
        row.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Number&&
        value.TryGetInt64(out var id)&&id>0?id:throw Refused("неверный ID "+field);

    private static long? NullableId(JsonElement row,string field) =>
        row.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Null?null:Positive(row,field);

    private static int? NullableOrder(JsonElement row) =>
        row.TryGetProperty("order",out var value)? value.ValueKind==JsonValueKind.Null?null:
            value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out var order)?order:
                throw Refused("неверный порядок строки"):throw Refused("нет порядка строки");
}
