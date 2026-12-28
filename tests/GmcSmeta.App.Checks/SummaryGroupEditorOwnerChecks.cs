using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A real group editor and real collection notification. Subscribe before WPF:
// the collection already owns a replacement when the old editor is still alive.
internal static class SummaryGroupEditorOwnerChecks
{
    private const int contract=41, system=8;
    private const string name="Valve", unit="pcs", raw="  Монтаж Valve  ";

    internal static void Run()
    {
        var roots=new[]{1,2}.Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),name,unit,2,10,20,5,false,""){ SystemId=system }).ToArray();
        var doc=new EstimateDocument(contract,"Test","KP","","","",0,false,false,"",1,2,roots,roots,
            new(contract,"kp","",0,40,0,40,40,0,2)){RoundRows=true,SmrMode="sum",Statistics=new(40,0,0)};
        using var h=new ScopedEnterHarness(doc);
        try { Verify(h,doc); }
        catch
        {
            h.FinishLinkedQuantityFixture();
            throw;
        }
    }

    private static void Verify(ScopedEnterHarness h,EstimateDocument doc)
    {
        var panel=EstimateView.EnsureSummaryView((Border)h.Page.FindName("SummaryPanel"),h.Page);
        h.Set("_estimate",null);h.Page.RetentionCostMode("summary");h.Set("_estimate",doc);
        var grid=panel.SummaryGrid;
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var first=new SqlEstimateIdentityOriginal.Row(1,system,null,null,false,V(name),V(unit),V(77L),V(2d),V(null),V(null),V(null));
        var owner=new SqlSectionIdentity(contract,14,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
        var original=new SqlEstimateIdentityOriginal(h.Nonce,owner,[first,first with{Id=2},first with{Id=3,Parent=1,Name=V("part")}]);
        var plain=new CostSummaryRow(2,system,name,unit,2,"",10,20,0,0,false,false,false,false,5,10,null,null,false,5,false,false)
            {ProcurementIdentityKnown=true};
        // An existing zero fact is not the absence of a fact. Keep its exact
        // physical procurement and component IDs next to a second, absent plan.
        var complex=plain with{Id=1,Fact=true,FactPrice=0m,UCost=0m,MCost=0m,NativeProcurementId=91,Kids=true};
        var data=new CostSummaryData([(system,"System",false)],[complex,plain],[],[],0)
            {Origin=new(contract,"server","fixture","fixture",false),DocumentTotals=doc.Totals,PlanComponents=[new(3,1,system,97,true)]};
        h.Set("_scopedEstimateIdentity",original);h.Set("_scopedIdentityCursor",h.Cursor);
        h.Set("_summaryMode","same");h.Set("_costSummaryData",data);
        foreach(var k in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"})h.Set(k,h.Cursor);
        h.Set("_summaryFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_summaryRevision",h.Get("_serverRevision"));
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        typeof(EstimateView).GetMethod("SummaryRebuild",flags)!.Invoke(h.Page,[false,null]);
        var published=new ObservableCollection<EstimateView.SummaryRow>(grid.Items.OfType<EstimateView.SummaryRow>());
        var group=published.Single(r=>r.IsMerged);
        var column=grid.Columns.Single(c=>c.SortMemberPath=="name");
        var ledger=(CellEditRecoveryLedger)h.Get("_cellRecovery")!;
        bool notified=false;
        published.CollectionChanged+=(_,args)=>
        {
            if(args.Action!=NotifyCollectionChangedAction.Replace)return;
            notified=true;
            if(!ReferenceEquals(grid.CurrentCell.Item,group) ||
                GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))?.Text!=raw)
                throw new InvalidOperationException("The replaced native owner's original editor was not still mounted");
            // WPF closes a recovered editor successfully. Only the actual
            // queue and the captured draft tell us whether any write escaped.
            if(!grid.CommitEdit(DataGridEditingUnit.Cell,true) || GridEditInteraction.HasActiveCellEditor(grid) ||
                h.Get("_scopedSummaryInlineEdit") is not null || h.Get("_scopedWritePending") is true ||
                h.Submitted.Length!=0 || ledger.Count!=1)
                throw new InvalidOperationException("Replaced editor stayed open, lost its draft or issued a write");
        };
        grid.ItemsSource=published;h.Window.Activate();h.Window.UpdateLayout();
        var box=ScopedEnterHarness.Begin(grid,group,column)??throw new InvalidOperationException("Exact complete mixed family group editor not admitted");
        box.Text=raw;
        var captured=h.Get("_scopedSummaryInlineEdit")!;
        bool Current()=>(bool)typeof(EstimateView).GetMethod("SummaryGroupEditorCurrent",flags)!.Invoke(h.Page,[captured])!;
        if(!Current() || ledger.Count!=0 || !EstimateStatistics.IsWorkName(raw.Trim()))
            throw new InvalidOperationException("Current dirty material-to-work editor was retired");
        // A reprojected list alone must not end or submit the active editor.
        typeof(EstimateView).GetMethod("SummaryReplaceRows",flags)!.Invoke(h.Page,
            [published.Select(r=>r with {}).Reverse().ToList(),false,null,false,null]);
        if(!Current() || !ReferenceEquals(box,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))) ||
            box.Text!=raw || ledger.Count!=0 || h.Submitted.Length!=0)
            throw new InvalidOperationException("Unrelated rebinding overwrote or submitted the active group draft");
        var clone=group with{};
        if(!clone.Equals(group) || ReferenceEquals(clone,group))throw new InvalidOperationException("Expected a value-equal replacement");
        published[published.IndexOf(group)]=clone;
        var failed=ledger.Snapshot();
        if(!notified || Current() || failed.Length!=1 || failed[0].UnknownCommit || failed[0].Edit.Field!="name" ||
            failed[0].Edit.Label!=name || failed[0].Edit.Input!=raw || !failed[0].Edit.PositionIds.SequenceEqual(group.MemberIds) ||
            h.Submitted.Length!=0 || !ReferenceEquals(data.Rows[0],complex) || data.Rows[0].NativeProcurementId!=91 ||
            data.PlanComponents.Single().Procurement!=97)
            throw new InvalidOperationException("Retired group lost/duplicated exact input, relabeled a fact or wrote to another owner");
        Console.WriteLine("PASS actual Summary group editor: mixed retained fact/component and absent plan, raw draft retained exactly once across equal-row replacement, no SQL dispatch.");
        // The entire recovered input and database non-dispatch have been checked.
        // Acknowledge only this fixture's exact report so disposal cannot prompt.
        ledger.Acknowledge(failed);
        if(ledger.Count!=0) throw new InvalidOperationException("The verified recovery report was not acknowledged");
        typeof(EstimateView).GetMethod("DetachSaveCloseGuard",flags)!.Invoke(h.Page,[false]);
    }
}
