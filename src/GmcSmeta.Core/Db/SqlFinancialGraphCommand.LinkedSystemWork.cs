using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;
using RestProof=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // One complete unfiltered linked KP System; no ordinary group command,
    // formula/markup, derived area, facts, procurement, protected acts or
    // selected subset. Native Rest witnesses come from the parent Snapshot.
    internal sealed class LinkedSystemWorkOpening
    {
        internal readonly SqlFinancialGraphOriginal Parent,Summary;
        internal readonly SqlWriteFeedCursor Cursor;
        internal readonly long System;
        internal readonly string Field;
        private readonly RestProof[] pairs;
        internal IReadOnlyList<RestProof> Pairs=>Array.AsReadOnly(pairs);
        internal long[] Members=>Pairs.Select(p=>p.Root).ToArray();

        private LinkedSystemWorkOpening(SqlFinancialGraphOriginal parent,SqlFinancialGraphOriginal summary,
            SqlWriteFeedCursor cursor,long system,string field,RestProof[] pairs)
        {Parent=parent;Summary=summary;Cursor=cursor;System=system;Field=field;this.pairs=pairs.ToArray();}

        // Full graph and System membership include every root, not merely
        // visible or cost-bearing rows. A child or protected root rejects all.
        internal static LinkedSystemWorkOpening? Capture(SqlFinancialGraphOriginal parent,SqlFinancialGraphOriginal summary,
            SqlWriteFeedCursor cursor,long system,string field,IReadOnlyList<long> members,IReadOnlyList<RestProof> pairs)
        {
            if(field is not ("work_cost" or "work_sell")||system<=0||members.Count is <2 or >8||
                members.Distinct().Count()!=members.Count||pairs.Count!=members.Count||
                !parent.EstimateCells||summary.EstimateCells||parent.SummaryLink is not null||summary.SummaryLink is not null||
                parent.Identity!=summary.Identity||parent.FixtureNonce!=summary.FixtureNonce||
                parent.Identity is not {Schema32Fixture:true,Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}||
                cursor.IsPartial||cursor.ProtocolEpoch!=parent.Identity.ProtocolEpoch||
                !parent.Graph.HasCompleteNativeSnapshot||!summary.Graph.HasCompleteNativeSnapshot||!parent.Graph.HasOtherContract||
                !SqlLinkedFinancialGraph.Same(parent.Graph,summary.Graph))return null;
            var graph=parent.Graph;var cells=graph.Cells;var owner=parent.Identity.ContractId;
            bool Is(SqlWriteEntity e,long id,string f,object? value)=>cells.TryGetValue(new(e,id,f),out var raw)&&raw.MatchesNative(value);
            if(!Is(SqlWriteEntity.Contract,owner,"smr_mode","sum")||
                !Is(SqlWriteEntity.System,system,"contract_id",owner)||!Is(SqlWriteEntity.System,system,"stage_sys_src",null)||
                !cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field=="system_id"&&p.Value.MatchesNative(system))
                    .Select(p=>p.Key.Id).ToHashSet().SetEquals(members))return null;
            var topology=graph.LinkedTopology(default);var ordered=pairs.OrderBy(p=>p.Root).ToArray();
            if(!ordered.Select(p=>p.Root).ToHashSet().SetEquals(members)||
                ordered.SelectMany(p=>new[]{p.Root,p.Copy}).Distinct().Count()!=2*ordered.Length)return null;
            foreach(var p in ordered)
                if(!p.IsNativeFor(parent,cursor,p.Root)||topology.Incoming(p.Root) is not [var copy]||copy!=p.Copy||
                    topology.Incoming(copy).Count!=0||topology.Parents.Contains(p.Root)||topology.Parents.Contains(copy)||
                    topology.ActPositions.Contains(p.Root)||topology.ActPositions.Contains(copy)||
                    !SupportsSummaryWork(summary,p.Root,field)||!Is(SqlWriteEntity.Position,p.Root,"system_id",system)||
                    !p.NativeValues.TryGetValue(new(SqlWriteEntity.Position,p.Root,field),out var before)||
                    !cells[new(SqlWriteEntity.Position,p.Root,field)].Equals(before))return null;
            return new(parent,summary,cursor,system,field,ordered);
        }
    }

    private sealed class LinkedSystemWorkWrite(LinkedSystemWorkOpening opening,SqlWriteValue rate,
        SqlWriteChange[] changes,SqlLinkedFinancialGraph.Snapshot after,AddressedSystemWork? addressed=null)
    {
        internal readonly LinkedSystemWorkOpening Opening=opening;
        internal readonly SqlWriteValue Rate=rate;
        internal readonly SqlWriteChange[] Changes=changes;
        internal readonly SqlLinkedFinancialGraph.Snapshot After=after;
        internal bool IsAddressed=>addressed is not null;
        internal SqlWriteScopePlan? AddressedScope(IReadOnlySet<SqlWriteTarget> writes)=>addressed?.Scope(writes);

        internal bool MatchesCommand(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,
            IReadOnlyList<SqlWriteChange> submitted,bool inverse)=>
            original.Identity==Opening.Summary.Identity&&original.FixtureNonce==Opening.Summary.FixtureNonce&&!original.EstimateCells&&
            // CreateInverse is also the Redo constructor. Either exact
            // confirmed orientation may use its restore writer, but only
            // the opening-to-After edge may use the forward business writer.
            (SqlLinkedFinancialGraph.Same(original.Graph,Opening.Summary.Graph)&&SqlLinkedFinancialGraph.Same(expected,After)&&
                submitted.OrderBy(c=>c.Target.Id).SequenceEqual(Changes)||
             inverse&&SqlLinkedFinancialGraph.Same(original.Graph,After)&&SqlLinkedFinancialGraph.Same(expected,Opening.Summary.Graph)&&
                submitted.OrderBy(c=>c.Target.Id).SequenceEqual(Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected))));

        // These are actual native witness operands/ranges, not an ordinary
        // independent-quantity grant. Only our selected rate cells are owned
        // writes and must not also pin an old value on the inverse.
        internal IEnumerable<SqlWriteExpectation> Dependencies()
        {
            var writes=Changes.Select(c=>c.Target).ToHashSet();
            if(addressed is not null)
            {
                foreach(var dep in addressed.Dependencies(writes))yield return dep;
                yield break;
            }
            foreach(var dep in Opening.Pairs.SelectMany(p=>p.Dependencies()).Where(d=>!writes.Contains(d.Target)).Distinct())
                yield return dep;
            foreach(var pair in Opening.Pairs)
                yield return new(new(SqlWriteEntity.Position,pair.Root,"qty"),
                    pair.NativeValues[new(SqlWriteEntity.Position,pair.Root,"qty")]);
            yield return new(new(SqlWriteEntity.System,Opening.System,"linked_system_work_members"),
                SqlWriteValue.From(string.Join(",",Opening.Members)));
        }

        internal bool NativeCurrent(SqlConnection connection,SqlTransaction tx,SqlLinkedFinancialGraph.Snapshot graph,bool snapshot,
            CancellationToken token=default,bool terminal=false)=>
            (SqlLinkedFinancialGraph.Same(graph,Opening.Summary.Graph)||SqlLinkedFinancialGraph.Same(graph,After))&&
            (addressed is null||addressed.Current(connection,tx,graph,snapshot,token,terminal))&&
            RestProof.CheckSystemWorkNativeCurrent(connection,tx,Opening.Pairs,graph,Opening.System,Opening.Field,snapshot,token);

        internal bool SummaryCurrent(CostSummaryData data,SqlLinkedFinancialGraph.Snapshot graph)
        {
            var all=data.Rows.Where(r=>r.SystemId==Opening.System).ToArray();
            return all.Length==Opening.Pairs.Count&&all.Select(r=>r.Id).ToHashSet().SetEquals(Opening.Members)&&
                all.All(r=>r is {ProcurementIdentityKnown:true,NativeProcurementId:null,Fact:false,FactPrice:null,Kids:false,Work:false,NativeCostValues:{SupplierKnown:true,SupplierId:null}}&&r.Supplier.Length==0&&
                    new[]{"work_cost","work_sell"}.All(f=>graph.Cells.TryGetValue(new(SqlWriteEntity.Position,r.Id,f),out var raw)&&r.NativeCostValues is {} native&&native.MatchesBefore(f,raw)));
        }
    }

    private readonly LinkedSystemWorkWrite? linkedSystemWork;
    internal bool IsLinkedSystemWorkGroup=>linkedSystemWork is not null;
    internal bool IsAddressedLinkedSystemWorkGroup=>linkedSystemWork?.IsAddressed==true;

    // Optional read-only native capture, same completed checkpoint of both
    // displayed financial owners. No post-start fallback or second writer.
    internal static SqlFinancialGraphCommand? TryPrepareAddressedLinkedSystemWork(SqlConnection conn,SqlTransaction tx,
        LinkedSystemWorkOpening opening,SqlWriteFeedCursor tabCursor,string input,Guid operation,Guid session,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            if(NumberText.FormulaText(input) is not null||SqlServerCostSummary.ValidatePlanningInput(input,out _,out var value) is not null||
                value is not decimal number||number<0m)return null;
            var rate=SqlWriteValue.From((double)number);
            var changes=opening.Pairs.Select(p=>
            {
                var target=new SqlWriteTarget(SqlWriteEntity.Position,p.Root,opening.Field);
                return new SqlWriteChange(target,opening.Summary.Graph.Cells[target],rate);
            }).ToArray();
            if(changes.All(c=>c.Expected.Equals(c.Desired))||
                AddressedSystemWork.Capture(conn,tx,opening,tabCursor,changes,token) is not {} native)return null;
            return CreateLinkedSystemWorkCore(opening,input,operation,session,native);
        }
        catch(Exception ex) when(!token.IsCancellationRequested&&ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    internal static SqlFinancialGraphCommand CreateLinkedSystemWork(LinkedSystemWorkOpening opening,string input,Guid operation,Guid session)=>
        CreateLinkedSystemWorkCore(opening,input,operation,session,null);

    private static SqlFinancialGraphCommand CreateLinkedSystemWorkCore(LinkedSystemWorkOpening opening,string input,Guid operation,Guid session,AddressedSystemWork? addressed)
    {
        if(NumberText.FormulaText(input) is not null||SqlServerCostSummary.ValidatePlanningInput(input,out var trimmed,out var value) is not null||
            value is not decimal number||number<0m)
            throw new SqlWriteDependencyException("Linked system Work requires one nonnegative literal rate.");
        var rate=SqlWriteValue.From((double)number);
        var original=opening.Summary;
        var changes=opening.Pairs.Select(p=>
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,p.Root,opening.Field);
            return new SqlWriteChange(target,original.Graph.Cells[target],rate);
        }).ToArray();
        if(changes.All(c=>c.Expected.Equals(c.Desired)))throw new SqlWriteDependencyException("Linked system Work rate is already current.");
        var expected=original.Graph.ProjectLinkedSystemWorkCells(opening.System,opening.Field,changes);
        var proof=new LinkedSystemWorkWrite(opening,rate,changes,expected,addressed);
        return new(original,expected,operation,session,(conn,tx,_)=>
        {
            // Preserve the existing linked scalar SQL and per-row business
            // audit; a single executor transaction owns all changed roots.
            foreach(var change in changes.Where(c=>!c.Expected.Equals(c.Desired)))
                if(!SqlServerCostSummary.WriteSummaryWorkCore(conn,tx,checked((int)original.Identity.ContractId),
                    change.Target.Id,opening.Field,trimmed,number))
                    throw new SqlWriteDependencyException("Linked system Work member was not updated.");
        },extraDependencies:proof.Dependencies(),witnesses:changes,linkedSystemWork:proof);
    }

    // Only the canonical authoritative Snapshot can verify the exact native
    // after-image (including protected references absent on all root/copies).
    internal bool MatchesLinkedSystemWorkReadback(SqlConnection connection,SqlTransaction tx,
        SqlFinancialGraphOriginal captured,CancellationToken token)=>
        linkedSystemWork is not {} proof||captured.Identity==original.Identity&&captured.FixtureNonce==FixtureNonce&&
        SqlLinkedFinancialGraph.Same(captured.Graph,expected)&&proof.NativeCurrent(connection,tx,captured.Graph,snapshot:true,token);

    internal bool MatchesLinkedSystemWorkSummary(CostSummaryData data)=>linkedSystemWork?.SummaryCurrent(data,expected)==true;
}