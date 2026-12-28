using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Only called after RuntimeInputBurstChecks validates the explicitly disposable
// database GUID, local target, deployment and epoch. Do not seed or repair it.
internal static class RuntimeSummaryGroupSaveChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    internal static int Run(EstimateView page,string connection,string nonce,int contract)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_SAVE")!="1")
            throw new InvalidOperationException("Explicit disposable Summary group fixture required");
        if(RuntimeCompanySummaryGroupWorkRepeatChecks.RunRequested)
            return RuntimeCompanySummaryGroupWorkRepeatChecks.Run(page,connection,nonce,contract);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_FILTERED_GROUP_HELD")=="1")
            return RuntimeFilteredSummaryGroupHeldChecks.Run(page,connection,nonce,contract);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_WORK_BURST")=="1")
            return RuntimeSummaryGroupWorkBurstChecks.Run(page,connection,nonce,contract);
        object? Field(string name)=>typeof(EstimateView).GetField(name,Members)?.GetValue(page);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Failed()=>Field("_serverConflict") is true || Field("_saveError") is not null || Field("_scopedUnresolved") is not null;
        void Require(bool expected,string message){if(!expected)throw new InvalidOperationException(message);}
        var session=(Guid)Field("_scopedSession")!;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)Field("_scopedUndo")!).ToArray();
        var ledger=(CellEditRecoveryLedger)Field("_cellRecovery")!;
        SqlEstimateIdentityOriginal Identity()=> (SqlEstimateIdentityOriginal)Field("_scopedEstimateIdentity")!;
        CostSummaryData Data()=> (CostSummaryData)Field("_costSummaryData")!;
        SqlWriteFeedCursor Cursor()=> (SqlWriteFeedCursor)Field("_scopedCursor")!;
        SqlEstimateIdentityOriginal Native(SqlSectionIdentity owner)=>SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,
            (conn,tx,ct)=>SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,owner,ct,estimateCells:true),default)
            .GetAwaiter().GetResult();
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Idle() && Field("_costSummaryData") is not null && Field("_scopedEstimateIdentity") is not null,"Summary group fixture opened");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=CostTabToolbarChecks.Named<DataGrid>(panel,"SummaryGrid");
        if(Field("_summaryMode") as string!="same")CostTabToolbarChecks.Choose(
            CostTabToolbarChecks.Named<Button>(panel,"SummaryGroupButton"),"Одинаковые вместе");
        Program.PumpUntil(()=>Idle() && Field("_summaryMode") as string=="same" && Field("_summarySearchDirty") is false,"physical same-name grouping");
        var identity=Identity();var data=Data();var before=Native(identity.Owner);
        Require(identity.Owner is {Kind:"kp",Locked:false,StageOf:null,CompanyId:null,AgreementId:null,BaseContractId:null} &&
            identity.Owner.ContractId==contract && identity.Nonce==nonce && !Failed() && ledger.Count==0,"ordinary clean isolated group fixture required");
        var byId=data.Rows.ToDictionary(r=>r.Id);
        var group=grid.Items.OfType<EstimateView.SummaryRow>().FirstOrDefault(r=>r.IsMerged && !r.IsWork && r.MemberIds.Length>=2 &&
            r.MemberIds.All(byId.ContainsKey) && r.MemberIds.Any(id=>byId[id].FactPrice.HasValue && byId[id].NativeProcurementId is >0) &&
            r.MemberIds.Any(id=>byId[id].ProcurementIdentityKnown && byId[id].NativeProcurementId is null && !byId[id].Fact) &&
            SqlEstimateIdentityCommand.SupportsSummaryGroupText(identity,data,r.MemberIds,r.Name,r.Unit,"name"));
        if(group is null){Console.WriteLine("GROUP_FIXTURE_UNAVAILABLE: need complete ordinary fact + absent procurement group; no write attempted");return 1;}
        var ids=group.MemberIds.ToHashSet();var originalName=group.Name;
        Require(ids.All(id=>before.Rows.TryGetValue(id,out var r) && r.Name.Equals(identity.Rows[id].Name) &&
            r.Catalog.Equals(identity.Rows[id].Catalog)),"group native basis changed before edit");
        var col=grid.Columns.Single(c=>c.SortMemberPath=="name");
        string name=originalName.TrimEnd()+" [S01-group-"+Guid.NewGuid().ToString("N")[..8]+"]";
        Require(name.Length<=600 && !EstimateStatistics.IsWorkName(name),"safe same-kind test name required");
        var savedBefore=History();
        var box=ScopedEnterHarness.Begin(grid,group,col)??throw new InvalidOperationException("Mixed real group editor unavailable");
        box.Text="  "+name+"  ";ScopedEnterHarness.Enter(grid);
        Program.PumpUntil(()=>Idle() && (History().Length>savedBefore.Length || Failed() || ledger.Count!=0),"real mixed group save and readback");
        Require(!Failed() && ledger.Count==0 && History().Length==savedBefore.Length+1,"mixed group save not confirmed; no retry");
        var (prepared,result)=History()[^1];
        Require(prepared.Adapter is SqlEstimateIdentityCommand {IsSummaryGroupText:true} &&
            SqlWriteReceipt.IsConfirmed(session,prepared.Intent,result) && result.Receipt?.GeneratedIdentity is not null &&
            ids.SetEquals(prepared.Intent.Changes.Select(c=>c.Target.Id)) && prepared.Intent.Changes.All(c=>c.Target.Field=="name" && c.Desired.Equals(SqlWriteValue.From(name))),
            "exact grouped identity receipt missing");
        var writer=(SqlEstimateIdentityCommand)prepared.Adapter;
        var catalog=writer.DecodeProof(result.Receipt!.GeneratedIdentity!,new(prepared.Intent));
        var after=Native(identity.Owner);
        // Identity source only: purchase/fact/amounts are checked on both
        // authoritative Summary snapshots, including NULL vs zero and IDs.
        Require(before.Rows.Count==after.Rows.Count && before.Rows.All(kv=>after.Rows.TryGetValue(kv.Key,out var r) &&
            (ids.Contains(kv.Key)?r==kv.Value with {Name=SqlWriteValue.From(name),Catalog=SqlWriteValue.From(catalog[kv.Key].After)}:r==kv.Value)),
            "native group save changed an unrelated identity or operand");
        bool CostsRetained(CostSummaryData snapshot)=>snapshot.Rows.Count==data.Rows.Count && snapshot.Rows.All(r=>
            byId.TryGetValue(r.Id,out var prior) && prior.Qty==r.Qty && prior.NativeProcurementId==r.NativeProcurementId &&
            prior.Fact==r.Fact && prior.FactPrice==r.FactPrice && prior.Plan==r.Plan && prior.Supplier==r.Supplier &&
            prior.MCost==r.MCost && prior.MSell==r.MSell && prior.WCost==r.WCost && prior.WSell==r.WSell && prior.ComponentCost==r.ComponentCost &&
            (!ids.Contains(r.Id) || prior.NativeReadValues is not null && prior.NativeCostValues is not null && prior.SameNativeInputs(r)));
        Require(CostsRetained(Data()),"retained fact, purchase or amounts changed after group save");
        var undo=(Button)page.FindName("UndoButton");CostTabToolbarChecks.Click(undo);
        Program.PumpUntil(()=>Idle() && (History().Length==savedBefore.Length || Failed()),"real group own Undo");
        var restored=Native(identity.Owner);
        Require(!Failed() && History().Length==savedBefore.Length && restored.Rows.Count==before.Rows.Count &&
            before.Rows.All(kv=>restored.Rows.TryGetValue(kv.Key,out var r) && r==kv.Value) && CostsRetained(Data()),"own Undo lost native group basis");
        Console.WriteLine("PASS real mixed fact/absent group native save, receipt/readback, own Undo; retained procurement IDs, amounts and exact original names.");

        // The peer changes the same native group while this exact editor is
        // still mounted. Never use a peer receipt in the local history.
        var currentGroup=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsMerged && ids.SetEquals(r.MemberIds));
        var peerSource=Identity();var peerData=Data();var floor=Cursor();
        box=ScopedEnterHarness.Begin(grid,currentGroup,col)??throw new InvalidOperationException("Restored group editor unavailable");
        string raw="  "+originalName.TrimEnd()+" [local draft]  ";box.Text=raw;
        var peer=Guid.NewGuid();var peerName=originalName.TrimEnd()+" [S01-peer-"+Guid.NewGuid().ToString("N")[..8]+"]";
        Require(peerName.Length<=600 && !EstimateStatistics.IsWorkName(peerName),"safe peer name required");
        var peerPrepared=SqlEstimateIdentityCommand.PrepareSummaryGroupTextAsync(connection,peerSource,peerData,currentGroup.MemberIds,
            currentGroup.Name,currentGroup.Unit,"name",peerName,floor,peer).GetAwaiter().GetResult();
        var peerWriter=(SqlEstimateIdentityCommand)peerPrepared.Adapter;
        var peerResult=SqlWriteExecutor.Execute(connection,peerPrepared.Intent,peerWriter);
        Require(SqlWriteReceipt.IsConfirmed(peer,peerPrepared.Intent,peerResult),"peer command not confirmed; never retry");
        ScopedEnterHarness.Enter(grid);
        Program.PumpUntil(()=>ledger.Snapshot().Any(x=>x.Edit.Input==raw) || Failed(),"peer conflict retains actual raw group draft");
        var recovery=ledger.Snapshot().Where(x=>x.Edit.Input==raw && x.Edit.Field=="name" && ids.SetEquals(x.Edit.PositionIds)).ToArray();
        var peerNative=Native(identity.Owner);
        Require(recovery.Length==1 && !recovery[0].UnknownCommit && History().Length==savedBefore.Length &&
            ids.All(id=>peerNative.Rows[id].Name.Equals(SqlWriteValue.From(peerName))),"peer conflict lost input, changed peer rows or fabricated local Undo");
        // Restore only the peer's own exact command. It refuses any intervening
        // native change; on failure leave the disposable fixture for diagnosis.
        var peerUndo=peerWriter.CreateInverse(peer,peerResult,Guid.NewGuid());
        var peerRestored=SqlWriteExecutor.Execute(connection,peerUndo.Intent,peerUndo);
        Require(SqlWriteReceipt.IsConfirmed(peer,peerUndo.Intent,peerRestored),"peer cleanup not confirmed; never retry");
        var final=Native(identity.Owner);
        Require(before.Rows.Count==final.Rows.Count && before.Rows.All(kv=>final.Rows.TryGetValue(kv.Key,out var row) && row==kv.Value),"peer cleanup lost native identity");
        ledger.Acknowledge(recovery);
        Console.WriteLine("PASS real peer conflict preserved exact unsubmitted group input and no local Undo for peer.");
        return 0;
    }
}
