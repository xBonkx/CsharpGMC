using System.Diagnostics;
using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Opt-in S-01 diagnostic: actual routed Enter, 2500 ordinary rows and a held SQL writer.
// A failure is useful evidence, not permission to remove concurrency admission.
internal static class InstantInputBurstChecks
{
    internal static void Run()
    {
        const int rowCount = 2500, editCount = 30;
        const double budgetMs = 50;
        var roots = Enumerable.Range(1, rowCount).Select(i => new EstimateRow(RowKind.Position, 1, i, 1000+i,
            false, i.ToString(), "Test row " + i, "pc", 2, 10, 20, null, false, "") { SystemId = 8 }).ToArray();
        var heading = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "Test section", "", 0, 0,
            20m*rowCount, null, false, "") { SystemId = 8 };
        decimal total = 20m*rowCount;
        var doc = new EstimateDocument(12,"KP","KP","","","",0m,true,false,"",1,rowCount,[heading,..roots],roots,
            new(12,"kp","",0,total,0,total,total,0,rowCount)) { RoundRows=true, SmrMode="pos", Statistics=new(total,0,0),
            NativeSectionOrders=new Dictionary<int,int?>{[8]=0}, NativeSectionSources=new Dictionary<int,long?>{[8]=null},
            NativePositionOrders=roots.Select((r,i)=>(r,i)).ToDictionary(x=>x.r.Id,x=>(8,(int?)null,(int?)x.i,(long?)null,(bool?)false)) };
        using var h = new ScopedEnterHarness(doc);
        var owner = new SqlSectionIdentity(12,14,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var nums = new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var row in roots)
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("work_price",null),("area_manual",null)})
                nums[(row.Id,f)]=ScopedEnterHarness.Number(h.Cursor,12,14,row,f,v);
        var type=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        h.Set("_scopedEstimateIdentity",new SqlEstimateIdentityOriginal(h.Nonce,owner,roots.Select(r=>
            new SqlEstimateIdentityOriginal.Row(r.Id,8,null,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V(2d),V(null),V(null),V(null)))) { EstimateCells=true });
        h.Set("_scopedIdentityCursor",h.Cursor); h.Set("_scopedStructureIdentity",owner);
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        var rows=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem).ToArray();
        var cols=grid.Columns.Where(c=>c.SortMemberPath is "qty" or "price").ToDictionary(c=>c.SortMemberPath);
        var timings=new List<double>(); var enterTimings=new List<double>();
        var expected=new List<(long Id,string Field,decimal Value,decimal Amount)>();
        var watch=Stopwatch.StartNew(); h.Window.Activate();
        for(int i=0;i<editCount;i++)
        {
            string field=i%2==0?"qty":"price"; decimal value=31+i;
            var timer=Stopwatch.StartNew();
            var box=ScopedEnterHarness.Begin(grid,rows[i],cols[field]);
            double beginMs=timer.Elapsed.TotalMilliseconds;
            if(i>0) timings.Add(beginMs);
            if(box is null) throw new Exception($"INSTANT_INPUT FAIL: editor {i+1}/{editCount} blocked; admitted={expected.Count}, SQL submitted={h.Submitted.Length}, begin_ms={beginMs:F1}.");
            box.Text=value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            timer.Restart(); ScopedEnterHarness.Enter(grid); enterTimings.Add(timer.Elapsed.TotalMilliseconds);
            decimal amount=field=="qty"?value*10:value*2;
            expected.Add((roots[i].Id,field,value,amount));
            Console.WriteLine($"edit={i+1} field={field} begin_ms={beginMs:F1} enter_ms={enterTimings[^1]:F1} visible_amount={rows[i].DisplayAmount} expected={amount} SQL_submitted={h.Submitted.Length}");
        }
        // Release SQL only after every editor has been exercised; check native targets and values in order.
        for(int i=0;i<editCount;i++)
        {
            int n=i+1; ScopedEnterHarness.Wait(()=>h.Submitted.Length==n,$"burst SQL command {n}");
            var e=expected[i]; var change=h.Submitted[i].Intent.Changes.SingleOrDefault(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==e.Id && c.Target.Field==e.Field);
            if(change is null || !change.Desired.MatchesNative((double)e.Value)) throw new Exception($"Lost or misdirected edit {n}");
            if(i+1<editCount) h.AckNext();
        }
        h.FinishCrossTab(editCount,unknown:false,rejectMiddle:false);
        for(int i=0;i<editCount;i++) if(rows[i].DisplayAmount!=expected[i].Amount) throw new Exception($"Incorrect final visible amount {i+1}");
        double p95=timings.Order().ElementAt((int)Math.Ceiling(timings.Count*.95)-1);
        Console.WriteLine($"INSTANT_INPUT edits={editCount}/{editCount}, next_editor_p95_ms={p95:F1}, max_ms={timings.Max():F1}, enter_max_ms={enterTimings.Max():F1}, elapsed_ms={watch.ElapsedMilliseconds}, budget_ms={budgetMs:F0}");
        if(p95>budgetMs || enterTimings.Max()>budgetMs) throw new Exception("INSTANT_INPUT latency budget exceeded");
    }
}
