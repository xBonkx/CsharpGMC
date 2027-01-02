using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Detached WPF controls only: no window is shown and no SQL reader is started.
internal static class KsEmbeddedLifecycleChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        var workspace = new ContractActsWorkspace();
        var host = (ContentControl)workspace.FindName("EditorGroupHost");
        var native = (ActsEditorView)workspace.FindName("EmbeddedEditor");
        var version = typeof(ContractActsWorkspace).GetField("_groupPresentationVersion", Private)!;
        var close = typeof(ContractActsWorkspace).GetMethod("CloseEditorGroupReport", Private,
            null, [typeof(long), typeof(bool)], null)!;
        var suspend = typeof(ContractActsWorkspace).GetMethod("SuspendEditorGroupReport", Private)!;
        var windows = Application.Current.Windows.Count;

        void Mount(object content)
        {
            host.Content = content;
            host.Visibility = Visibility.Visible;
            native.Visibility = Visibility.Collapsed;
        }
        void RequireClosed()
        {
            Require(host.Content is null && host.Visibility == Visibility.Collapsed &&
                native.Visibility == Visibility.Visible, "Did not restore the original editor");
            Require(Application.Current.Windows.Count == windows, "Created another window");
        }

        // A linked KS-2 used to be left attached: the old close method only handled KS-3.
        var linked = new ActsEditorView();
        Mount(linked);
        close.Invoke(workspace, [0L, false]);
        RequireClosed();
        Require(ReferenceEquals(native, workspace.FindName("EmbeddedEditor")), "Replaced the writable editor");

        // A delayed cleanup from the previous presentation must not dispose its replacement.
        var group = new KsGroupReportWindow("", 1, "1");
        group.IsEmbeddedInstalled = true;
        Mount(group);
        version.SetValue(workspace, 2L);
        close.Invoke(workspace, [1L, false]);
        Require(ReferenceEquals(host.Content, group) && group.IsEmbeddedInstalled,
            "An old visit disposed or detached the current KS-3");
        close.Invoke(workspace, [2L, false]);
        Require(!group.IsEmbeddedInstalled, "KS-3 was not disposed on departure");
        RequireClosed();

        // Hiding or unloading the workspace uses the same suspend path for either control.
        foreach (var content in new object[] { new ActsEditorView(), new KsGroupReportWindow("", 1, "2") })
        {
            Mount(content);
            suspend.Invoke(workspace, null);
            RequireClosed();
            if (content is KsGroupReportWindow report)
                Require(!report.IsEmbeddedInstalled, "Suspended report retained installation admission");
        }
        CheckProgressColumnsAndSelection(workspace);
        Console.WriteLine("PASS embedded KS lifecycle: linked detach, writable editor preserved, stale cleanup rejected, KS-3 disposed, suspend restores host; no SQL/windows");
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1")
        {
            KsReportPublicationChecks.Run();
            KsReportNavigationChecks.Run();
        }
    }

    private static void CheckProgressColumnsAndSelection(ContractActsWorkspace workspace)
    {
        var data=new SqlServerActs.SummaryData([],[(new(1,"Раздел",false),false)],
            [new(1,1,"1","Позиция 1","шт",5m,2.675m,7m,19m,-2m,-5.35m,0m,new Dictionary<long,decimal>()),
             new(2,1,"2","Позиция 2","шт",3m,0m,0m,0m,3m,0m,0m,new Dictionary<long,decimal>())]);
        var native=new Dictionary<long,KsSummaryVm>();
        var build=typeof(ContractActsWorkspace).GetMethod("BuildSummaryRows",BindingFlags.Static|BindingFlags.NonPublic,
            null,[typeof(SqlServerActs.SummaryData),typeof(bool),typeof(Dictionary<long,KsSummaryVm>),typeof(CancellationToken)],null)!;
        var rows=(List<KsSummaryVm>)build.Invoke(null,[data,false,native,CancellationToken.None])!;
        Require(native[1].PriceRaw==data.Positions[0].Price && native[1].Price==Money.Format(data.Positions[0].Price) &&
            native[1].LeftSumRaw==-5.35m && native[2].LeftSumRaw==0m && native[2].Price==Money.Format(0m),
            "Progress prices and remainders must use the actual native projection, not recalculated/display values");
        typeof(ContractActsWorkspace).GetMethod("BuildSummaryColumns",Private)!.Invoke(workspace,null);
        var grid=(DataGrid)workspace.FindName("SummaryGrid");
        var price=grid.Columns.Single(c=>Equals(c.Header,"Цена за ед., ₽"));
        var remainder=grid.Columns.Single(c=>Equals(c.Header,"Σ Остаток, ₽"));
        Require(TableColumnMenu.GetStableId(price)==nameof(KsSummaryVm.Price) &&
            TableColumnMenu.GetStableId(remainder)==nameof(KsSummaryVm.LeftSum) && price.SortMemberPath==nameof(KsSummaryVm.PriceRaw) &&
            remainder.SortMemberPath==nameof(KsSummaryVm.LeftSumRaw),"Progress columns lost numeric sorting or stable profile keys");
        Require(grid.Columns.IndexOf(remainder)==grid.Columns.IndexOf(price)+1 &&
            grid.Columns.Count==9,"Price and remainder must be adjacent; do not duplicate the remainder column");
        grid.ItemsSource=rows;
        price.Visibility=remainder.Visibility=Visibility.Visible;
        grid.SelectedCells.Add(new DataGridCellInfo(native[1],price));
        grid.SelectedCells.Add(new DataGridCellInfo(native[1],remainder));
        grid.SelectedCells.Add(new DataGridCellInfo(native[2],remainder));
        grid.SelectedCells.Add(new DataGridCellInfo(rows.First(r=>r.IsTop),remainder));
        var sum=KsWorkspaceProjection.SelectedRemainderSum(GridSelectionScope.Rows(grid).OfType<KsSummaryVm>()
            .Select(row=>(row.PositionId,row.LeftSumRaw)));
        Require(sum==-5.35m,"Selecting several cells of a position or a section doubled the monetary remainder");
        grid.UnselectAllCells();
        Require(KsWorkspaceProjection.SelectedRemainderSum(GridSelectionScope.Rows(grid).OfType<KsSummaryVm>()
            .Select(row=>(row.PositionId,row.LeftSumRaw))) is null,"Empty selection must not retain an old remainder");
        grid.ItemsSource=null;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
