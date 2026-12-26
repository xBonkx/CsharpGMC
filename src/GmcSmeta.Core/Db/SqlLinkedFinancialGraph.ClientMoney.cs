using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Read-only supplemental terms for the actual linked native graph. It carries
// no new writer admission and never inherits an old reader/transaction seal.
// Document totals use Totals, NOT the proportional stage allocation policy.
internal sealed partial class LinkedStageClientMoney
{
    internal sealed record Frame(IReadOnlyDictionary<int,SqlStageTargetCommand.ClientMoney> Before,
        IReadOnlyDictionary<int,SqlStageTargetCommand.ClientMoney> After);
    private readonly SqlLinkedFinancialGraph.Snapshot source;
    private readonly Dictionary<long,(SqlWriteValue Vat,SqlWriteValue Discount)> terms;
    private readonly Dictionary<long,long?> orders;
    private readonly long[] owners;
    private readonly TagRules rules;
    private IReadOnlyDictionary<int,SqlStageTargetCommand.ClientMoney>? currentMoney;
    // One immutable native postimage for this model, shared by the three views.
    // Never use value-equal input, a different graph reference or the writer's
    // prediction alone as evidence of a SQL commit.
    private sealed record PreparedMoney(SqlLinkedFinancialGraph.Snapshot Graph,Frame Frame);
    private PreparedMoney? preparedMoney;
    private const SqlWriteEntity C=SqlWriteEntity.Contract,S=SqlWriteEntity.System,P=SqlWriteEntity.Position;

    private LinkedStageClientMoney(SqlLinkedFinancialGraph.Snapshot source,
        Dictionary<long,(SqlWriteValue Vat,SqlWriteValue Discount)> terms,Dictionary<long,long?> orders,long[] owners,TagRules rules)
        =>(this.source,this.terms,this.orders,this.owners,this.rules)=(source,terms,orders,owners,rules);

    // Optional on both full reads and proven exact own readback. A refused
    // sidecar does not revoke the existing financial writer.
    internal static LinkedStageClientMoney? TryRead(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,CancellationToken token,
        ParentOrderRead? fullParentOrders=null)
    {
        try{return Read(conn,tx,original,token,fullParentOrders);}
        catch(Exception ex) when(ex is SqlWriteDependencyException or SqlException or System.IO.InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    // Only the exact full linked own receipt readback invokes this overload,
    // after its complete current terms and changed native position proof.
    // The projected graph never acquires the native decoder's Snapshot seal.
    internal static LinkedStageClientMoney? TryReadOwnTerminal(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,
        SqlFinancialGraphCommand writer,SqlWriteReceipt own,Guid session,CancellationToken token,ParentOrderRead? fullParentOrders=null,
        TerminalRead? terminal=null)
    {
        if(session==Guid.Empty || own.GeneratedIdentity is not null || !ReferenceEquals(original.Graph,writer.ExpectedGraph) || original.Identity!=writer.Original.Identity ||
            own.OperationId!=writer.Intent.OperationId || own.RequestFingerprint!=writer.Intent.RequestFingerprint ||
            own.ClientSessionId!=session || writer.Intent.ClientSessionId!=session ||
            !own.Changes.SequenceEqual(writer.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))return null;
        try
        {
            var fresh=Read(conn,tx,original,token,fullParentOrders,ownTerminal:true,terminal:terminal);
            fresh?.TryReuseTerminalCalculation(writer,token);
            return fresh;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or SqlException or System.IO.InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    // The existing terminal reader has independently verified the native graph
    // and reread the sidecar (VAT, discount and order are not writer cells).
    // Only reuse a calculation. No change to write authority, conflict checks
    // or Undo if a peer changed a sidecar field after our receipt.
    internal bool TryReuseTerminalCalculation(SqlFinancialGraphCommand writer,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(source,writer.ExpectedGraph) || writer.Original.ClientStageMoney is not {} prior)return false;
        // An inverse returns to the exact original graph; otherwise only the
        // specific prepared postimage from that writer's preimage can transfer.
        var money=prior.Owns(source)?Volatile.Read(ref prior.currentMoney):
            prior.Owns(writer.Original.Graph) && Volatile.Read(ref prior.preparedMoney) is {} p &&
            ReferenceEquals(p.Graph,source)?p.Frame.After:null;
        if(money is null || terms.Count!=prior.terms.Count || orders.Count!=prior.orders.Count)return false;
        foreach(var (id,value) in terms)
            if(!prior.terms.TryGetValue(id,out var old) || !value.Equals(old))return false;
        foreach(var (id,value) in orders)
        {
            token.ThrowIfCancellationRequested();
            if(!prior.orders.TryGetValue(id,out var old) || value!=old)return false;
        }
        Interlocked.CompareExchange(ref currentMoney,money,null);
        return true;
    }

    // Ephemeral evidence from the actual terminal SQL, not the writer's
    // prediction or a provenance bit on the graph. The contracts result
    // covered @owner AND every direct child in this very Snapshot.
    internal sealed class TerminalRead
    {
        private readonly SqlTransaction transaction;
        private readonly SqlLinkedFinancialGraph.Snapshot verified;
        private TerminalRead(SqlTransaction tx,SqlLinkedFinancialGraph.Snapshot graph)=>(transaction,verified)=(tx,graph);
        internal static TerminalRead? Capture(SqlConnection conn,SqlTransaction tx,SqlLinkedFinancialGraph.Snapshot graph,
            IReadOnlySet<long> ids,CancellationToken token) =>
            SqlLinkedFinancialGraph.LinkedTerminalCurrent(conn,tx,graph,ids,token)?new(tx,graph):null;
        internal bool IsLeafIn(SqlTransaction tx,SqlLinkedFinancialGraph.Snapshot graph) =>
            ReferenceEquals(transaction,tx) && tx.Connection is not null && ReferenceEquals(verified,graph) && !graph.HasOtherContract;
    }

    // Issued only after the complete native document batch with discount and
    // physical orders. Never supplied by a sparse reader or a carried DTO.
    internal sealed class ParentOrderRead(SqlTransaction snapshot,DocRow owner,EstimateDocument document)
    {
        internal Dictionary<long,long?>? Orders(SqlTransaction tx,SqlFinancialGraphOriginal original,CancellationToken token)
            => original.Identity.StageOf is null && original.Graph.HasOtherContract ? OwnOrders(tx,original,token) : null;

        internal LinkedStageClientMoney? LeafStage(SqlTransaction tx,SqlFinancialGraphOriginal original,CancellationToken token,
            TerminalRead? terminal=null)
        {
            if(owner.StageOf is not int parent || parent<=0 || original.Identity.StageOf!=parent ||
                !(terminal?.IsLeafIn(tx,original.Graph) ?? original.Graph.IsLeafStageReadIn(tx)) || document.NativeVatRate is not {} vat ||
                document.NativeDiscountRate is not {} discount || OwnOrders(tx,original,token) is not {} positions)return null;
            // Same complete owner set as @clientOwners: a regular stage with
            // no children. FromNative still checks every native ID, tag and term.
            return FromNative(original.Graph,new Dictionary<long,(SqlWriteValue,SqlWriteValue)>{{owner.Id,(vat,discount)}},positions);
        }

        private Dictionary<long,long?>? OwnOrders(SqlTransaction tx,SqlFinancialGraphOriginal original,CancellationToken token)
        {
            if(!ReferenceEquals(tx,snapshot) || !original.EstimateCells || original.Identity.ContractId!=owner.Id || original.Identity.ObjectId!=owner.ObjectId ||
                original.Identity.CompanyId!=owner.CompanyId || owner.Id!=document.ContractId || document.Locked || document.MoneyFromStages ||
                document.NativePositionOrders is not {} native || native.Count!=document.Positions)return null;
            var result=new Dictionary<long,long?>(native.Count);
            foreach(var (id,position) in native)
            {
                token.ThrowIfCancellationRequested();
                if(!original.Graph.Cells.TryGetValue(new(P,id,"system_id"),out var sy) || !sy.MatchesNative((long)position.SystemId) ||
                    !original.Graph.Cells.TryGetValue(new(S,position.SystemId,"contract_id"),out var c) || !c.MatchesNative((long)owner.Id))return null;
                result.Add(id,position.Order);
            }
            return result;
        }
    }

    // One small sidecar read in the very same Snapshot as the graph. Only
    // missing terms/order columns, not a second position-price/quantity read.
    private static LinkedStageClientMoney? Read(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,CancellationToken token,
        ParentOrderRead? fullParentOrders,bool ownTerminal=false,TerminalRead? terminal=null)
    {
        if(original.Identity is not {Kind:"kp",Locked:false,AgreementId:null,BaseContractId:null,Schema32Fixture:true} ||
            original.SummaryLink is not null || original.Graph.OwnerId!=original.Identity.ContractId ||
            (!original.Graph.HasCompleteNativeSnapshot && !ownTerminal) || !EligibleOwners(original.Graph,out _) ||
            !V(original.Graph,C,original.Graph.OwnerId,"stage_of").MatchesNative(original.Identity.StageOf))return null;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if((!ownTerminal || terminal is not null) && fullParentOrders?.LeafStage(tx,original,token,terminal) is {} leaf)
        {
            StartupTrace.Mark(ownTerminal?"estimate_scoped_leaf_stage_terminal_terms_reused":"estimate_scoped_leaf_stage_native_terms_reused");
            return leaf;
        }
        if(fullParentOrders?.Orders(tx,original,token) is {} parent &&
            ReadSidecar(conn,tx,original,token,parent) is {} shared)
        {
            StartupTrace.Mark("estimate_scoped_linked_parent_orders_reused");
            return shared;
        }
        return ReadSidecar(conn,tx,original,token,null);
    }

    private static LinkedStageClientMoney? ReadSidecar(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,
        CancellationToken token,Dictionary<long,long?>? parent)
    {
        using var cmd=new SqlCommand("""
            DECLARE @clientOwners TABLE(id bigint PRIMARY KEY);
            INSERT @clientOwners SELECT id FROM dbo.contracts WHERE id=@owner OR stage_of=@owner;
            SELECT c.id,c.vat_rate,c.discount_percent FROM dbo.contracts c JOIN @clientOwners o ON o.id=c.id ORDER BY c.id;
            SELECT p.id,p.[order] FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            JOIN @clientOwners o ON o.id=s.contract_id
            """ + (parent is null ? "" : " WHERE o.id<>@owner") + " ORDER BY p.id;",conn,tx);
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=original.Identity.ContractId;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var terms=new Dictionary<long,(SqlWriteValue,SqlWriteValue)>();
        var order=parent??new Dictionary<long,long?>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(terms.Count>=original.Graph.Cells.Count ||
                !terms.TryAdd(SqlInteger.ReadInt64(reader,0),(SqlWriteValue.From(reader.IsDBNull(1)?null:reader.GetValue(1)),
                    SqlWriteValue.From(reader.IsDBNull(2)?null:reader.GetValue(2)))))return null;
        }
        if(!reader.NextResult())return null;
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(order.Count>=original.Graph.Cells.Count ||
                !order.TryAdd(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(1)?null:SqlInteger.ReadInt64(reader,1)))return null;
        }
        return reader.NextResult()?null:FromNative(original.Graph,terms,order);
    }

    private static long[] Ids(SqlLinkedFinancialGraph.Snapshot graph,SqlWriteEntity e,string field)=>
        graph.Cells.Keys.Where(k=>k.Entity==e && k.Field==field).Select(k=>k.Id).Order().ToArray();
    private static SqlWriteValue V(SqlLinkedFinancialGraph.Snapshot graph,SqlWriteEntity e,long id,string f)=>
        graph.Cells[new(e,id,f)];
    private static bool EligibleOwners(SqlLinkedFinancialGraph.Snapshot graph,out long[] owners)
    {
        owners=Ids(graph,C,"object_id");
        if(owners.Length==0 || owners.Length>10_000 || !owners.Contains(graph.OwnerId) ||
            owners.Any(id=>id is <=0 or >int.MaxValue) ||
            graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine))return false;
        try
        {
            var obj=V(graph,C,graph.OwnerId,"object_id").Value;
            var parent=V(graph,C,graph.OwnerId,"stage_of").Value;
            // A separately mounted regular stage owns only its own complete
            // graph, never the parent's edit authority. The parent model owns
            // all direct stages; a fixed/locked/act cohort still refuses.
            if(parent is null ? owners.Length<2 : parent is not long full || full<=0 || full==graph.OwnerId || owners.Length!=1)return false;
            return obj is long id && V(graph,SqlWriteEntity.Object,id,"archived").MatchesNative(false) &&
                owners.All(owner=>V(graph,C,owner,"object_id").MatchesNative(obj) && V(graph,C,owner,"kind").MatchesNative("kp") &&
                    V(graph,C,owner,"locked").MatchesNative(false) &&
                    V(graph,C,owner,"stage_of").MatchesNative(owner==graph.OwnerId?parent:graph.OwnerId) &&
                    (owner==graph.OwnerId?V(graph,C,owner,"stage_rest").MatchesNative(false):V(graph,C,owner,"stage_rest").Value is bool) &&
                    V(graph,C,owner,"stage_sum").Value is null);
        }
        catch(KeyNotFoundException){return false;}
    }

    internal static LinkedStageClientMoney? FromNative(SqlLinkedFinancialGraph.Snapshot graph,
        IReadOnlyDictionary<long,(SqlWriteValue Vat,SqlWriteValue Discount)> terms,IReadOnlyDictionary<long,long?> orders)
    {
        if(!EligibleOwners(graph,out var owners) || terms.Count!=owners.Length || !owners.All(terms.ContainsKey) ||
            terms.Values.Any(t=>!NativeAmount(t.Vat)||!NativeAmount(t.Discount)) ||
            !orders.Keys.ToHashSet().SetEquals(Ids(graph,P,"system_id")))return null;
        try
        {
            using var table=new DataTable();table.Columns.Add("key",typeof(string));table.Columns.Add("rules",typeof(string));
            foreach(long tag in Ids(graph,SqlWriteEntity.Tag,"key"))
                table.Rows.Add(V(graph,SqlWriteEntity.Tag,tag,"key").Value,V(graph,SqlWriteEntity.Tag,tag,"rules").Value??DBNull.Value);
            using var reader=table.CreateDataReader();var tags=TagRules.Read(reader);
            foreach(long owner in owners)
            {
                var form=V(graph,C,owner,"form").Value as string??"";
                if(tags.ExactForm(form) is not {} rule || tags.RowRounding(form).Rule==TagRules.RoundRowsRule.Malformed)return null;
                var tag=V(graph,C,owner,"material_tag_id").Value;
                if(tag is long key)
                {
                    if(!V(graph,SqlWriteEntity.Tag,key,"key").MatchesNative(form) ||
                        !V(graph,SqlWriteEntity.Tag,key,"rules").MatchesNative(rule.Raw))return null;
                }
                else if(tag is not null || rule.Present)return null;
            }
            return new(graph,terms.ToDictionary(),orders.ToDictionary(),owners,tags);
        }
        catch(Exception ex) when(ex is KeyNotFoundException or ArgumentException or InvalidCastException){return null;}
    }

    private static bool NativeAmount(SqlWriteValue v)=>v.Value is null || v.Value is double d && double.IsFinite(d);
    private static decimal Amount(SqlWriteValue v)=>NativeAmount(v)?v.Value is double d?Money.FromDouble(d):0m:
        throw new SqlWriteDependencyException("Не подтверждена исходная сумма этапа.");

    internal bool Owns(SqlLinkedFinancialGraph.Snapshot graph)=>ReferenceEquals(source,graph);
    internal bool MatchesOrder(long id,int? order)=>orders.TryGetValue(id,out var raw)&&raw==order;
    internal bool MatchesRules(EstimateDocument document)=>document.RowRounding==rules.RowRounding(document.Form);
    // Only the confirmed aggregate system readback calls this after its exact
    // own receipt, retained native peer terms and ClientBasis check. The
    // existing complete supplemental terms/order remain attached to its
    // projected graph, never granting that graph native Snapshot provenance.
    internal LinkedStageClientMoney? AfterOwnSystemReadback(SqlLinkedFinancialGraph.Snapshot before,
        SqlLinkedFinancialGraph.Snapshot after,EstimateDocument document)
    {
        if(!Owns(before) || before.OwnerId!=after.OwnerId || before.Cells.Count!=after.Cells.Count ||
            !terms.TryGetValue(document.ContractId,out var own) || document.ContractId!=before.OwnerId ||
            !Equals(own.Vat,document.NativeVatRate) || !Equals(own.Discount,document.NativeDiscountRate) ||
            document.FormRuleEvidence!=rules.ExactForm(document.Form) || !MatchesRules(document) ||
            rules.Has(document.Form,"vat_top")!=document.VatTop)return null;
        return new(after,terms,orders,owners,rules);
    }
    internal static bool IsClientEffect(SqlWriteTarget target)=>
        (target.Entity,target.Field) is (P,"price") or (P,"qty") or (P,"work_price") or (P,"formulas")
            or (S,"smr_amount") or (C,"smr_amount") or (C,"smr_mode") or (C,"smr_percent") or (C,"transport_amount") or (C,"pnr_amount");

    internal Frame? Project(SqlLinkedFinancialGraph.Snapshot before,SqlLinkedFinancialGraph.Snapshot after,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!Owns(before) || before.OwnerId!=after.OwnerId || before.Cells.Count!=after.Cells.Count)return null;
        if(Volatile.Read(ref preparedMoney) is {} cached && ReferenceEquals(cached.Graph,after))return cached.Frame;
        try
        {
            // Expected is the existing writer's immutable postimage. Reject
            // any unrecognized structural or protected change; nothing here
            // can synthesize new graph membership or actual SQL authority.
            var changedOwners=new HashSet<long>();
            foreach(var pair in before.Cells)
            {
                token.ThrowIfCancellationRequested();
                if(!after.Cells.TryGetValue(pair.Key,out var value))return null;
                if(pair.Value.Equals(value))continue;
                if(!IsClientEffect(pair.Key))return null;
                // Membership cannot change in this projection: the same pass
                // compares every native key, including every owner link.
                var t=pair.Key;
                long? owner=t.Entity switch
                {
                    C=>t.Id,
                    S=>V(before,S,t.Id,"contract_id").Value as long?,
                    P when V(before,P,t.Id,"system_id").Value is long sy=>V(before,S,sy,"contract_id").Value as long?,
                    _=>null
                };
                if(owner is not long id)return null;
                changedOwners.Add(id);
            }
            var current=CurrentMoney(token);
            if(ReferenceEquals(before,after))return new(current,current);
            if(changedOwners.Any(id=>id is <=0 or >int.MaxValue || !current.ContainsKey((int)id)))return null;
            var terminal=changedOwners.Count==0?current:changedOwners.Count==current.Count?Calculate(after,token):
                Calculate(after,token,changedOwners,current);
            var frame=new Frame(current,terminal);
            Interlocked.Exchange(ref preparedMoney,new(after,frame));
            return frame;
        }
        catch(Exception ex) when(ex is KeyNotFoundException or OverflowException or ArgumentException or SqlWriteDependencyException)
        {return null;}
    }

    private IReadOnlyDictionary<int,SqlStageTargetCommand.ClientMoney> CurrentMoney(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(Volatile.Read(ref currentMoney) is {} current)return current;
        current=Calculate(source,token);
        return Interlocked.CompareExchange(ref currentMoney,current,null)??current;
    }

    private IReadOnlyDictionary<int,SqlStageTargetCommand.ClientMoney> Calculate(SqlLinkedFinancialGraph.Snapshot graph,CancellationToken token,
        HashSet<long>? changedOwners=null,IReadOnlyDictionary<int,SqlStageTargetCommand.ClientMoney>? unchanged=null)
    {
        var ownerSet=owners.ToHashSet();
        long Owner(long sy)=>V(graph,S,sy,"contract_id").Value is long id && ownerSet.Contains(id)?id:
            throw new SqlWriteDependencyException("Изменился владелец раздела.");
        var systems=Ids(graph,S,"contract_id").Where(s=>changedOwners is null || changedOwners.Contains(Owner(s))).ToLookup(Owner);
        long Section(long p)=>V(graph,P,p,"system_id").Value is long sy?sy:
            throw new SqlWriteDependencyException("Изменился раздел позиции.");
        var positions=orders.Keys.Where(p=>changedOwners is null || changedOwners.Contains(Owner(Section(p))))
            .OrderBy(Section).ThenBy(p=>orders[p]).ThenBy(p=>p).ToLookup(p=>Owner(Section(p)));
        var result=unchanged?.ToDictionary()??new Dictionary<int,SqlStageTargetCommand.ClientMoney>();
        foreach(long owner in owners)
        {
            token.ThrowIfCancellationRequested();
            if(changedOwners is not null && !changedOwners.Contains(owner))continue;
            var form=V(graph,C,owner,"form").Value as string??"";
            var mode=V(graph,C,owner,"smr_mode").Value as string??"";
            if(mode is not ("sum" or "pos" or "percent" or "systems"))throw new SqlWriteDependencyException("Не подтверждён режим СМР.");
            var (vat,discount)=terms[owner];
            decimal CAmount(string field)=>Amount(V(graph,C,owner,field));
            var header=new TotalsContract((int)owner,"kp",form,Amount(vat),mode,CAmount("smr_amount"),CAmount("smr_percent"),
                CAmount("transport_amount"),CAmount("pnr_amount"),Amount(discount));
            var sy=systems[owner].Select(s=>new TotalsSystem(checked((int)s),Amount(V(graph,S,s,"smr_amount")))).ToArray();
            var rows=positions[owner].Select(p=>new TotalsPosition(checked((int)Section(p)),Amount(V(graph,P,p,"qty")),
                Amount(V(graph,P,p,"price")),Amount(V(graph,P,p,"work_price")),
                V(graph,P,p,"out_of_kp").Value is true,V(graph,P,p,"parent_id").Value is not null)).ToArray();
            var total=Totals.CalculateOne(rules,header,sy,rows,rows.Length);
            result[(int)owner]=new(total,mode,rules.Has(form,"vat_top"),rules.ExactForm(form),vat,discount);
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<int,SqlStageTargetCommand.ClientMoney>(result);
    }
}

internal sealed partial record SqlFinancialGraphOriginal
{
    internal LinkedStageClientMoney? ClientStageMoney { get; init; }
}

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed record LinkedClientPreview(EstimateDocument Parent,LinkedStageClientMoney.Frame Owners);
    internal bool HasLinkedClientMoney=>original.ClientStageMoney?.Owns(original.Graph)==true;

    // Keep the entire actual intent. Select its addressed parent-only display
    // operands; never drop the other owners' effects from the write or receipt.
    internal SqlWriteChange[]? LinkedParentChanges(IReadOnlyCollection<long>? selected=null)
    {
        if(inverse || !HasLinkedClientMoney)return null;
        var parent=new List<SqlWriteChange>();
        foreach(var c in Intent.Changes)
        {
            if(!original.Graph.Cells.TryGetValue(c.Target,out var before) ||
                !expected.Cells.TryGetValue(c.Target,out var after) ||
                !before.Equals(c.Expected) || !after.Equals(c.Desired) ||
                !c.Expected.Equals(c.Desired) && !LinkedStageClientMoney.IsClientEffect(c.Target)) return null;
            if(c.Target.Entity!=SqlWriteEntity.Position ||
                !original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,c.Target.Id,"system_id"),out var sy) ||
                sy.Value is not long id ||
                !original.Graph.Cells.TryGetValue(new(SqlWriteEntity.System,id,"contract_id"),out var owner) ||
                !owner.MatchesNative(original.Identity.ContractId))continue;
            if(c.Target.Field is not ("price" or "work_price" or "formulas") ||
                selected is not null && !selected.Contains(c.Target.Id))return null;
            parent.Add(c);
        }
        var numeric=parent.Where(c=>c.Target.Field is "price" or "work_price").ToArray();
        if(numeric.Length==0 || numeric.Select(c=>c.Target.Field).Distinct().Count()!=1 ||
            !numeric.Any(c=>!c.Expected.Equals(c.Desired)) ||
            selected is not null && !numeric.Select(c=>c.Target.Id).ToHashSet().SetEquals(selected))return null;
        foreach(var map in parent.Where(c=>c.Target.Field=="formulas"))
            if(!numeric.Any(c=>c.Target.Id==map.Target.Id) ||
                SqlServerCostSummary.ProjectGraphFormula(map,numeric[0].Target.Field) is null)return null;
        return parent.ToArray();
    }

    internal LinkedClientPreview? PreviewLinkedClientMoney(EstimateDocument source,CancellationToken token,
        IReadOnlyCollection<long>? selected=null,CostMaterialsData? materials=null,CostSummaryData? summary=null)
    {
        // MoneyFromStages denotes an actual fixed contractual stage target.
        // It is false for the ordinary nonfixed family and freely mounted stage.
        if(source.MoneyFromStages || source.Locked || source.ContractId!=original.Identity.ContractId ||
            source.RoundRows is not bool round || source.NativePositionOrders is null ||
            original.ClientStageMoney is not {} model || !model.MatchesRules(source) || LinkedParentChanges(selected) is not {} changes ||
            model.Project(original.Graph,expected,token) is not {} frame ||
            !frame.Before.TryGetValue(source.ContractId,out var before) || !frame.After.TryGetValue(source.ContractId,out var after) ||
            before.Totals!=source.Totals || before.Mode!=source.SmrMode || before.VatTop!=source.VatTop ||
            !Equals(before.Vat,source.NativeVatRate) || !Equals(before.Discount,source.NativeDiscountRate) ||
            before.Rules!=source.FormRuleEvidence || source.Rows.Count!=source.Positions+source.Systems)return null;
        try
        {
            var numeric=changes.Where(c=>c.Target.Field is "price" or "work_price").ToDictionary(c=>c.Target.Id);
            var positions=new HashSet<long>();var sections=new HashSet<long>();
            var rows=new List<EstimateRow>(source.Rows.Count);
            var oldCells=original.Graph.Cells;
            bool Is(SqlWriteEntity e,long id,string f,object? v)=>oldCells.TryGetValue(new(e,id,f),out var raw)&&raw.MatchesNative(v);
            var material=materials?.Positions.Where(r=>numeric.ContainsKey(r.Id)).ToDictionary(r=>r.Id);
            var summaries=summary?.Rows.Where(r=>numeric.ContainsKey(r.Id)).ToDictionary(r=>r.Id);
            int i=0;
            foreach(var row in source.Rows)
            {
                token.ThrowIfCancellationRequested();
                if(row.IsSystem)
                {
                    if(!sections.Add(row.SystemId) || !Is(SqlWriteEntity.System,row.SystemId,"contract_id",(long)source.ContractId))return null;
                    rows.Add(row);continue;
                }
                if(!EstimateDeletePreview.MatchesPositionSlot(source,row,i++) || !positions.Add(row.Id) ||
                    !source.NativePositionOrders.TryGetValue(row.Id,out var coordinate) ||
                    coordinate.SystemId!=row.SystemId || coordinate.ParentId!=row.ParentPositionId ||
                    !model.MatchesOrder(row.Id,coordinate.Order) ||
                    !Is(SqlWriteEntity.Position,row.Id,"system_id",(long)row.SystemId) ||
                    !Is(SqlWriteEntity.System,row.SystemId,"contract_id",(long)source.ContractId) ||
                    !Is(SqlWriteEntity.Position,row.Id,"parent_id",row.ParentPositionId is int p?(long)p:null) ||
                    !oldCells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"out_of_kp"),out var outside) ||
                    (outside.Value is true)!=row.OutOfKp ||
                    !oldCells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"qty"),out var q) ||
                    !oldCells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"price"),out var price) ||
                    Totals.NativeClientValues.Read(q.Value,price.Value,null) is not {} raw || row.NativeReadValues!=raw ||
                    !raw.MatchesSaleDisplay(row.Qty,row.Price) ||
                    !oldCells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"work_price"),out var work) ||
                    !row.MatchesNativeNumber("work_price",work) ||
                    (work.Value is double w?(decimal?)Money.FromDouble(w):null)!=row.WorkPrice)return null;
                if(!numeric.TryGetValue(row.Id,out var change)){rows.Add(row);continue;}
                if(row.IsSub||row.IsAreaSummary||row.OutOfKp||!MatchesEstimateGroupPosition(original,source,row,change))return null;
                if(material is not null && (!material.TryGetValue(row.Id,out var m) || m.ParentId is not null || m.IsAreaSummary || m.Work ||
                    m.SystemId!=row.SystemId || m.Name!=row.Name || m.Unit!=row.Unit || m.NativeReadValues!=raw ||
                    m.Qty!=row.Qty || m.Price!=row.Price))return null;
                if(summaries is not null && (!summaries.TryGetValue(row.Id,out var r) || r.Kids || r.Work ||
                    r.SystemId!=row.SystemId || r.Name!=row.Name || r.Unit!=row.Unit || r.NativeSaleValues!=raw ||
                    r.Qty!=row.Qty || r.UPrice!=row.Price))return null;
                var number=change.Desired.Value is double d?Money.FromDouble(d):0m;
                var next=change.Target.Field=="price"?row with {Price=number}:
                    row with {WorkPrice=change.Desired.Value is null?null:number};
                rows.Add(next with {Amount=Money.Amount(next.Qty,next.Price)});
            }
            // Every physical parent member, not only the selected/visible
            // subgroup. Canonical before/after totals must agree independently.
            var ownerSections=oldCells.Where(p=>p.Key.Entity==SqlWriteEntity.System && p.Key.Field=="contract_id" &&
                p.Value.MatchesNative((long)source.ContractId)).Select(p=>p.Key.Id).ToHashSet();
            var ownerPositions=oldCells.Where(p=>p.Key.Entity==SqlWriteEntity.Position && p.Key.Field=="system_id" &&
                p.Value.Value is long sy && ownerSections.Contains(sy)).Select(p=>p.Key.Id).ToHashSet();
            if(!sections.SetEquals(ownerSections) || !positions.SetEquals(ownerPositions) || !numeric.Keys.All(positions.Contains))return null;
            var baseline=EstimateDeletePreview.Calculate(source,source.Rows,round,token);
            if(baseline.Totals!=before.Totals || baseline.Rows.Where(r=>r.IsSystem).Select(r=>r.Amount)
                .SequenceEqual(source.Rows.Where(r=>r.IsSystem).Select(r=>r.Amount))==false)return null;
            var image=EstimateDeletePreview.Calculate(source,rows,round,token);
            return image.Totals==after.Totals?new(image with {Statistics=EstimateReader.Statistics(image.Totals)},frame):null;
        }
        catch(Exception ex) when(ex is OverflowException or ArgumentException or SqlWriteDependencyException){return null;}
    }
}
