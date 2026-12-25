using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

// The 30-position scenario reuses RuntimeSummaryWorkBurstChecks' actual
// routed editors, common FIFO, aggregate oracle, receipt/Undo/Redo and SQL
// hold. This class only freezes the separately reviewed native seed.
internal static class RuntimeOrdinarySummaryWorkBurst30Checks
{
    internal const string Database="GmcSmetaPilot_Test_Dot_WorkSummaryD_20261225";
    internal static readonly Guid DatabaseGuid=Guid.Parse("274a3b82-8fbf-44d1-94ee-a4ca18a3ac7d");
    internal static readonly Guid Epoch=Guid.Parse("155141da-e3f6-413c-9000-f11a58249779");
    internal const string Deployment="e4cfc3481a154b869a9e7868f52660b8";
    internal const int Document=30072;
    internal static readonly long[] Ids=Enumerable.Range(71132,30).Select(id=>(long)id).ToArray();
    internal static bool Enabled=>Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST_30")=="1";
    internal static bool ColdEnabled=>Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST_30_COLD")=="1";
    internal const string ColdDatabase="GmcSmetaPilot_Test_Dot_WorkSummaryE_20261225";
    internal static readonly Guid ColdDatabaseGuid=Guid.Parse("b58841c2-9521-449c-81b0-7c734915e658");
    internal static readonly Guid ColdEpoch=Guid.Parse("5dd12375-f1c9-408b-9a75-3caa52888ba5");
    internal const string ColdDeployment="fe516590ed614acbbeaeb0a562ad3170";

    // Raw FLOATs captured from the exact D fixture, after validating DB GUID
    // and document ownership. NULL is its exact SQL value, not rounded zero.
    private static readonly (long System,double Qty,double Cost,double? Sell)[] Seed=
    [
        (42951,8.6d,321d,312312d),(42951,2d,321d,312312d),
        (42951,2d,321d,312312d),(42951,1d,321d,312312d),
        (42952,1d,1300d,null),(42952,2d,520d,null),
        (42953,1d,8500d,null),(42953,1d,1300d,null),(42953,1d,520d,null),
        (42954,1d,1300d,null),(42955,1d,1300d,null),(42956,1d,1300d,null),
        (42957,1d,1300d,null),(42958,1d,1300d,null),
        (42959,1d,1300d,null),(42959,1d,800d,null),(42959,1d,8500d,null),
        (42959,3d,520d,null),(42959,10d,780d,null),
        (42960,1d,1300d,null),(42961,1d,1300d,null),
        (42962,1d,1300d,null),(42962,1d,500d,null),
        (42963,1d,1300d,null),(42963,21d,780d,null),
        (42964,5d,780d,null),(42964,3d,520d,null),
        (42965,1d,40000d,null),(42966,1d,8500d,null),(42966,1d,800d,null)
    ];

    internal static bool MatchesSeed(IReadOnlyDictionary<(long,string),SqlWriteValue> original,bool exactPair=false,bool exactLarge=false)
    {
        if((!Enabled&&!exactPair&&!(exactLarge&&RuntimeLargeSummaryWorkInputChecks.Enabled)) || !original.Keys.Select(k=>k.Item1).Distinct().Order()
            .SequenceEqual(Enumerable.Range(71124,47).Select(id=>(long)id)) || Seed.Length!=Ids.Length)
            return false;
        bool Match(long id,string field,object? value)=>
            original.TryGetValue((id,field),out var actual)&&actual.MatchesNative(value);
        bool PlainText(long id,string field)=>original.TryGetValue((id,field),out var actual) &&
            actual.Value is null or "" or "{}";
        bool ExactId(long id,string field,long value)=>original.TryGetValue((id,field),out var actual) &&
            (actual.MatchesNative(value) || actual.MatchesNative(checked((int)value)));

        foreach(var id in Enumerable.Range(71124,47).Select(v=>(long)v))
        {
            if(!Match(id,"parent_id",null)||!Match(id,"stage_src",null)||!Match(id,"out_of_kp",false)||
                !Match(id,"procurement_count",0L)||!PlainText(id,"formulas"))return false;
        }
        for(int i=0;i<Ids.Length;i++)
        {
            var id=Ids[i];var seed=Seed[i];
            if(!ExactId(id,"system_id",seed.System)||!Match(id,"qty",seed.Qty)||seed.Qty<=0||
                !Match(id,"work_price",null)||!Match(id,"work_cost",seed.Cost)||!Match(id,"work_sell",seed.Sell))return false;
            // These are also checked in the exact fixture preflight. If the
            // common runner retains them, they must remain plain on its own
            // authoritative read and on every receipt/inverse comparison.
            if(original.ContainsKey((id,"area_manual"))&&!Match(id,"area_manual",null) ||
                original.ContainsKey((id,"extra_json"))&&!PlainText(id,"extra_json"))return false;
        }
        return true;
    }
}
