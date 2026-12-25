using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

// The large fixture reuses the common real Summary work burst runner. Only
// exact restored identity and the additional 2500 unchanged native roots
// differ from the previously verified 47-root ordinary work seed.
internal static class RuntimeLargeSummaryWorkInputChecks
{
    internal const string Database="GmcSmetaPilot_Test_Dot_LargeSummaryWork_20261226";
    internal static readonly Guid DatabaseGuid=Guid.Parse("f43c8472-98a1-45c2-b0ad-5f35eb2510de");
    internal static readonly Guid Epoch=Guid.Parse("9a1de9ea-318c-426a-a78f-4242c4ca55e9");
    internal const string Deployment="e1c9b9a529564a32a09e9d22a1ece9f4";
    internal const int Document=30072,NativeRootCount=2547;
    internal const string SmrMode="pos";
    internal static readonly long[] Ids=RuntimeOrdinarySummaryWorkBurst30Checks.Ids;
    internal static bool Enabled=>Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_LARGE")=="1";

    internal static bool MatchesSeed(IReadOnlyDictionary<(long,string),SqlWriteValue> original)
    {
        if(!Enabled || !original.Keys.Select(k=>k.Item1).Distinct().Order().SequenceEqual(
            Enumerable.Range(71124,47).Concat(Enumerable.Range(81362,2500)).Select(id=>(long)id)))return false;
        bool Match(long id,string field,object? value)=>
            original.TryGetValue((id,field),out var actual)&&actual.MatchesNative(value);
        bool PlainText(long id,string field)=>original.TryGetValue((id,field),out var actual) &&
            actual.Value is null or "" or "{}";
        bool ExactId(long id,string field,long value)=>Match(id,field,value)||Match(id,field,checked((int)value));
        bool Plain(long id)=>Match(id,"parent_id",null)&&Match(id,"stage_src",null)&&
            Match(id,"out_of_kp",false)&&Match(id,"area_manual",null)&&PlainText(id,"formulas")&&PlainText(id,"extra_json")&&
            new[]{"procurement_count","child_count","linked_count","act_count","shipment_count","movement_count"}
                .All(field=>Match(id,field,0L));
        foreach(var id in Enumerable.Range(71124,47).Select(v=>(long)v))
            if(!Plain(id))return false;
        foreach(var id in Enumerable.Range(81362,2500).Select(v=>(long)v))
            if(!Plain(id)||!ExactId(id,"system_id",42952)||!Match(id,"qty",1d)||!Match(id,"price",1d)||
                !Match(id,"purchase_price",0d)||!Match(id,"work_price",0d)||
                !Match(id,"work_cost",null)||!Match(id,"work_sell",null))return false;
        // The large backup preserves the same exact native SMR rates as the
        // earlier ordinary dataset. Reuse its original proof, not another seed.
        var original47=original.Where(x=>x.Key.Item1 is >=71124 and <=71170)
            .ToDictionary(x=>x.Key,x=>x.Value);
        return RuntimeOrdinarySummaryWorkBurst30Checks.MatchesSeed(original47,exactLarge:true);
    }
}
