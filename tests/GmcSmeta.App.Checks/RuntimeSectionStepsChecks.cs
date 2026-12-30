using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Explicit disposable Pilot only. The shared launcher also verifies the native
// database GUID, runtime deployment, epoch and ordinary KP before opening WPF.
internal static class RuntimeSectionStepsChecks
{
    internal static void RequireTarget()
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var db=new SqlConnectionStringBuilder(Env("GMC_SMETA_SQL_CONNECTION")).InitialCatalog;
        var guid=Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"));
        if (Env("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase) &&
                k is not ("GMC_INPUT_DISPOSABLE_COPY" or "GMC_INPUT_DATABASE_GUID") && Env(k)!="") ||
            (db,Env("GMC_COST_DOCUMENT")) switch
            {
                ("GmcSmetaPilot_Test_Dot_DocOps_20261230Y","30073")=>guid!=Guid.Parse("32c03b9a-5592-42a9-9a00-1eaf90c4e60f"),
                ("GmcSmetaPilot_Test_Dot_LargeInput13_20261226","30072")=>guid!=Guid.Parse("d84ae60a-356f-43c1-83e8-ee31fcde9bd1"),
                _=>true
            }) throw new InvalidOperationException("Exact disposable section test target required.");
    }

    internal static int Run(EstimateView page,string cs,int document,string scenario)
    {
        var w=Window.GetWindow(page);
        w.Activate();
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var add=(Button)page.FindName("AddRowButton");
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object? Field(string name)=>typeof(EstimateView).GetField(name,flags)!.GetValue(page);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.HasNestedCacheActivity;
        Program.PumpUntil(Idle,"idle");
        EstimateDocument Document()=>(EstimateDocument)Field("_estimate")!;
        var before=Document();
        var first=grid.Items.OfType<EditableEstimateRow>().First(r=>r.IsSystem);
        void Select(EditableEstimateRow row)
        {
            grid.SelectedItem=row;
            grid.CurrentCell=new DataGridCellInfo(row,(DataGridColumn)page.FindName("NameColumn"));
            grid.Focus();
        }
        Select(first);
        var tag="QA068-"+Guid.NewGuid().ToString("N")[..8];
        void State(string msg)=>Console.WriteLine($"{msg} active={w.IsActive} selected={(grid.SelectedItem as EditableEstimateRow)?.Source.SystemId} current={ReferenceEquals(grid.SelectedItem,grid.CurrentItem)} drafts={grid.Items.OfType<EditableEstimateRow>().Count(r=>r.IsPendingInsert)} recovery={page.HasCellRecovery}");
        State("initial");
        var timer=new Stopwatch();
        SqlTransaction? held=null;
        void Prompt(bool child,bool cancel=false,bool sibling=false)
        {
            CostTabToolbarChecks.OpenModal<PromptDialog>(()=>typeof(EstimateView).GetMethod("AddSectionAsync",flags)!.Invoke(page,[child]), dialog=>{
                CostTabToolbarChecks.Walk<TextBox>(dialog).Single().Text=tag+(sibling?"-second":child?"-child":"");
                var button=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,cancel?"Отмена":"Сохранить"));
                if(child && !cancel && scenario=="modal")
                {
                    held!.Rollback();
                    Program.PumpUntil(()=>grid.Items.OfType<EditableEstimateRow>().Any(r=>!r.IsVirtual && r.Name==tag),"parent published under prompt");
                }
                timer.Restart();button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
            });
            State("prompt "+timer.Elapsed.TotalMilliseconds);
        }
        void Add()
        {
            if(!add.IsEnabled)throw new Exception("add disabled");
            timer.Restart();add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,add));State("add "+timer.Elapsed.TotalMilliseconds);
        }
        int resets=0;
        ((System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged+=(_,e)=>{
            if(e.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Reset)resets++;
        };
        Prompt(false,true);
        if(!Idle() || !ReferenceEquals(first,grid.SelectedItem))throw new Exception("cancel");
        using var conn=new SqlConnection(cs);conn.Open();
        using var tx=conn.BeginTransaction();held=tx;
        using var gate=new SqlCommand("select top 1 id from dbo.systems with(tablockx,holdlock)",conn,tx);gate.ExecuteScalar();
        Prompt(false);
        if (page.HasCellRecovery) throw new Exception("context invalidated");
        Program.PumpUntil(()=>grid.Items.OfType<EditableEstimateRow>().Any(r=>r.IsPendingInsert),"draft");
        State("before SQL");
        if (scenario!="modal") Add();
        Prompt(true,true);
        if (grid.Items.OfType<EditableEstimateRow>().Any(r=>r.Name==tag+"-child")) throw new Exception("cancel child");
        Prompt(true);Add();Add();
        if (scenario=="stay") Prompt(true,sibling:true);
        var drafts=grid.Items.OfType<EditableEstimateRow>().Where(r=>r.IsPendingInsert).ToArray();
        if (drafts.Length!=(scenario=="modal"?3:scenario=="stay"?6:5) ||
            drafts.Any(r=>r.Id>=0) || drafts.Select(r=>r.Id).Distinct().Count()!=drafts.Length ||
            !ReferenceEquals(grid.SelectedItem,drafts.Last(r=>r.IsSystem)) || !ReferenceEquals(grid.CurrentCell.Item,grid.SelectedItem) ||
            !page.HasUnsettledCacheWrites || page.CanTransferDocument || scenario!="modal" && !ReferenceEquals(Document(),before))
            throw new Exception("Pending selection, temporary IDs or transfer guard");

        if(scenario=="move") Select(first);
        timer.Restart();if(scenario!="modal")tx.Rollback();
        Program.PumpUntil(()=>Field("_blankBurst")==null,"drain");State("drained "+timer.Elapsed.TotalMilliseconds);
        Console.WriteLine($"resets={resets} error={Field("_saveError")}");
        if(page.HasCellRecovery||Field("_saveError")!=null)return 2;
        using var query=new SqlCommand("select s.id,s.parent_id,count(p.id) from dbo.systems s left join dbo.positions p on p.system_id=s.id where s.contract_id=@doc and s.name like @tag group by s.id,s.parent_id order by s.id",conn);
        query.Parameters.AddWithValue("@doc",document);query.Parameters.AddWithValue("@tag",tag+"%");
        using var reader=query.ExecuteReader();
        if(!reader.Read()||!reader.IsDBNull(1)||reader.GetInt32(2)!=(scenario=="modal"?0:1))throw new Exception("root");
        var root=Convert.ToInt64(reader[0]);
        if(!reader.Read()||Convert.ToInt64(reader[1])!=root||reader.GetInt32(2)!=2)throw new Exception("child");
        if(scenario=="stay" && (!reader.Read()||Convert.ToInt64(reader[1])!=root||reader.GetInt32(2)!=0))throw new Exception("sibling");
        if(reader.Read() || Document().Totals.Total!=before.Totals.Total || Document().Totals.Vat!=before.Totals.Vat ||
            Document().Positions!=before.Positions+(scenario=="modal"?2:3)) throw new Exception("duplicates, counts or totals");
        var names=Document().Rows.Where(r=>r.IsSystem && r.Name.StartsWith(tag,StringComparison.Ordinal)).Select(r=>r.Name);
        if (!names.SequenceEqual(scenario=="stay" ? [tag,tag+"-child",tag+"-second"] : new[]{tag,tag+"-child"}))
            throw new Exception("section order");
        if(grid.SelectedItem is not EditableEstimateRow selected || !ReferenceEquals(grid.CurrentCell.Item,selected) ||
            (scenario=="move" ? selected.Source.SystemId!=first.Source.SystemId : selected.Name!=tag+(scenario=="stay"?"-second":"-child")))
            throw new Exception("focus");
        if (resets!=0) throw new Exception("Full WPF reset during confirmed insert");
        return 0;
    }
}
