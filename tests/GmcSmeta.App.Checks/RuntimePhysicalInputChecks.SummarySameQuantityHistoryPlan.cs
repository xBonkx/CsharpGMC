using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using GmcSmeta.Core;

namespace GmcSmeta.App.Checks;

// Shared fixed source roles and trace oracle for the separately pinned fresh
// P1 history selector. This file alone cannot select a database or run tests.
internal static partial class RuntimePhysicalInputChecks
{
    private static readonly long[] SummarySameQtyHistoryIds=[57966,81227,68663];
    private sealed record SummarySameQtyHistoryWindow(int Journal,long Position,bool Undo,bool Sparse,long Start,long Terminal,long OracleEnd);
    private static SummarySamePresentPlan SummarySameQtyHistoryPlan(long[] reviewedTop,long[][] reviewedPartition)
    {
        const string empty="E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";
        const string unit="16AC2A6104B1D574AE708935212F4B7CB58B94E35343D0D321EA0C9CBFAD59A6";
        // Exact independently measured original source roles, not a fixture
        // pin for the now consumed General A or any other existing database.
        SummaryFourRole[] roles=[
            new(81191,32559,65205,4618,30,"E64E9102F35AD5B53FDF401B2AADB545352BCE05F4EB9C3337B8BEA8E5B09095",1d,18180d,10448d,3600d,null,null,
                null,null,null,0,empty,false,"DCDCDB44167CBEBEBBD14BBFC5C560B1224B8F8914075F8268CD0B4DFA28284F",unit,
                "46E1A3BF641898749BC562BD60F24C91316E49913970E05AD3833D666EBE0A48",18191d),
            new(81192,32560,65205,4619,30,"E64E9102F35AD5B53FDF401B2AADB545352BCE05F4EB9C3337B8BEA8E5B09095",1d,18180d,10448d,3600d,null,null,
                null,null,null,0,empty,false,"DCDCDB44167CBEBEBBD14BBFC5C560B1224B8F8914075F8268CD0B4DFA28284F",unit,
                "46E1A3BF641898749BC562BD60F24C91316E49913970E05AD3833D666EBE0A48",18191d),
            new(57966,32562,55190,4270,3,"A655E77B1CE60B77510CCEFACCA04E595FA303110BEB9C5DDF92D79147E0508C",3d,1120d,560d,500d,null,null,
                null,null,null,476,"A671022DB44D14B0E5CE4043C54AFB3AC0B8D6F4598AB68074D0A407A1B1FFC5",false,
                "CE776526F4B004BAFDAC313DA8C13B765C3DCCEFE8EBB4707E2203CDE4D76451",unit,
                "E910B947C848B32F87A02633DF96093D019F1F7D7762AC09E60836C6F934165E",4d),
            new(81227,52969,733,4654,9,"695F483DE91D3260183B280FDCBBFB308B93C62A1BB2D1F2569FE8849DE31E7D",1d,4830d,3200d,null,null,null,
                null,null,null,0,empty,false,"CCB94F4C2E7160FBD5E5FA899A0510D3C60A3F47EF27E8E29301C231FD721FCD",unit,
                "D0C1F5B6FBE5EA784D2B6F4EC3F82D23986F98DB56CE9FC15EF3395520DA9083",2d),
            new(68663,32647,161,null,null,"D05AA0AF897B6A29BA009E206C88DDD69C0A60256E5244FA2D4BDE0EFB7AE626",1d,0d,1000000d,null,null,null,
                null,null,null,0,empty,false,"FF8A7353E384592A6785BE81870A0923D461064FB6C1CC7B701FC1FE74FF5581",unit,null,2d)
        ];
        string Ids(IEnumerable<long> ids)=>string.Join(",",ids.Select(id=>id.ToString(CultureInfo.InvariantCulture)));
        string Sha(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        int[] topIndices=[7,17,24,135,430],groupIndices=[7,15,59,168];
        if(reviewedTop.Length!=431||reviewedPartition.Length!=169||
            Sha(Ids(reviewedTop))!="BA15EB682E60F05A977D89D2AC84D51D9231334B08B171878E41FD9663A2ACAF"||
            Sha(string.Join(";",reviewedPartition.Select(Ids)))!="EB7A4367653C4AE97769ED118F4251A03DEF943D972C7E77438E0BB64CB94530"||
            !topIndices.Select(i=>reviewedTop[i]).SequenceEqual(roles.Select(r=>r.Id))||!reviewedPartition[7].SequenceEqual(SummaryFourA)||
            !groupIndices.Skip(1).Select((i,index)=>reviewedPartition[i].SequenceEqual([SummarySameQtyHistoryIds[index]])).All(ok=>ok))
            throw new InvalidOperationException("SUMMARY_SAME_PRESENT_HISTORY exact independently reviewed original owner partition required; no replay");
        return new("SUMMARY_SAME_PRESENT_HISTORY",roles,SummaryFourA,SummarySameQtyHistoryIds,topIndices,groupIndices,[3,9],10000,
            reviewedTop,reviewedPartition,HistoryContour:true);
    }

    // StartupTrace.Mark is synchronous and the existing regular (not the
    // async-only live) CSV records these exact P1 markers. Read only the
    // current process's trace AFTER all own native inverses have restored the
    // fixture. Missing/duplicate/refused markers => no sparse success claim.
    private static bool VerifySummarySameQtyHistoryTrace(IReadOnlyList<SummarySameQtyHistoryWindow> windows)
    {
        const string tag="SUMMARY_SAME_PRESENT_HISTORY";
        var dir=Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")??"";
        if(!StartupTrace.Enabled||!Path.IsPathFullyQualified(dir)||windows.Count!=8||
            windows.Where(w=>w.Sparse).Count()!=6||windows.Where(w=>!w.Sparse).Count()!=2)return false;
        try
        {
            var startup=Directory.EnumerateFiles(dir,$"startup-{Environment.ProcessId}-*.csv").Take(2).ToArray();
            var perf=Directory.EnumerateFiles(dir,$"performance-{Environment.ProcessId}-*.csv").Take(2).ToArray();
            if(startup.Length!=1||perf.Length!=1)
            {Console.WriteLine($"{tag}_TRACE_FILES exact=False startup={startup.Length} performance={perf.Length}");return false;}
            var marks=new List<(string Phase,long Ticks)>();
            var timings=new List<(string Phase,long Ticks,double Milliseconds)>();
            foreach(var line in File.ReadLines(startup[0]).Skip(1))
            {
                var fields=line.Split(',');
                if(fields.Length!=6||!int.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out var pid)||pid!=Environment.ProcessId||
                    !long.TryParse(fields[4],NumberStyles.None,CultureInfo.InvariantCulture,out var ticks)||
                    !long.TryParse(fields[5],NumberStyles.None,CultureInfo.InvariantCulture,out var freq)||freq!=Stopwatch.Frequency)return false;
                marks.Add((fields[2],ticks));
            }
            foreach(var line in File.ReadLines(perf[0]).Skip(1))
            {
                var fields=line.Split(',');
                if(fields.Length!=14||!int.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out var pid)||pid!=Environment.ProcessId||
                    !long.TryParse(fields[4],NumberStyles.None,CultureInfo.InvariantCulture,out var ticks)||
                    !long.TryParse(fields[5],NumberStyles.None,CultureInfo.InvariantCulture,out var freq)||freq!=Stopwatch.Frequency||
                    !double.TryParse(fields[6],NumberStyles.Float,CultureInfo.InvariantCulture,out var duration)||!double.IsFinite(duration)||duration<0d)return false;
                timings.Add((fields[3],ticks,duration));
            }
            const string prefix="p1_summary_same_qty_history_";
            string[] exactMarkers=[prefix+"capture_exact",prefix+"native_exact",prefix+"parent_project_exact",prefix+"tab_exact",prefix+"sparse_exact",prefix+"published"];
            bool exact=true;long previousEnd=0;int lastJournal=4;
            foreach(var window in windows)
            {
                if(window.Start<=previousEnd||window.Terminal<window.Start||window.OracleEnd<window.Terminal||window.Journal!=++lastJournal)return false;
                previousEnd=window.OracleEnd;
                // Oracle reads are separate, outside the marker window and
                // measured terminal wall time. No other user action overlaps.
                var phases=marks.Where(x=>x.Ticks>=window.Start&&x.Ticks<=window.Terminal).Select(x=>x.Phase).ToArray();
                var workers=timings.Where(x=>x.Ticks>=window.Start&&x.Ticks<=window.Terminal&&x.Phase=="p0_native_snapshot_worker").ToArray();
                int full=phases.Count(p=>p=="p0_native_full_fallback_enter");
                int refused=phases.Count(p=>p.StartsWith(prefix,StringComparison.Ordinal)&&p.EndsWith("_refused",StringComparison.Ordinal));
                int genericExact=phases.Count(p=>p=="estimate_scoped_financial_root_history_sparse_exact");
                // No sparse credit for the unsupported vacant/group inverse.
                bool route=workers.Length==1&&refused==0&&(window.Sparse?
                    full==0&&genericExact==1&&exactMarkers.All(m=>phases.Count(p=>p==m)==1):
                    full==1&&genericExact==0&&exactMarkers.All(m=>!phases.Contains(m)));
                exact&=route;
                Console.WriteLine($"{tag}_HISTORY_TRACE J={window.Journal} target={window.Position} undo={window.Undo} expected_sparse={window.Sparse} route_exact={route} full={full} p1_exact={exactMarkers.Count(m=>phases.Count(p=>p==m)==1)} p1_refused={refused} generic_sparse={genericExact} native_workers={workers.Length} native_worker_ms={(workers.Length==1?workers[0].Milliseconds:double.NaN):F2}");
            }
            return exact;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException or OverflowException)
        {
            Console.WriteLine($"{tag}_TRACE_READ_FAILED type={ex.GetType().Name}");return false;
        }
    }
}
