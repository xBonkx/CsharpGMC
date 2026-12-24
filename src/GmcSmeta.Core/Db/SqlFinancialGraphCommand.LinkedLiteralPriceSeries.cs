using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed partial class AddressedPurchase
    {
        internal bool MatchesPriceSeriesRoot(SqlFinancialGraphOriginal original, long id) =>
            Position == id && Matches(original);

        // This reviewed zero-copy sale reuses the already captured root
        // identity/absence proof but may replace the price formula key. Keep
        // its exact raw native postimage for the terminal guard and own inverse.
        internal AddressedPurchase AdvancePriceSeriesRoot(SqlLinkedFinancialGraph.Snapshot expected)
        {
            var next=native.ToDictionary(p=>p.Key,p=>p.Value);
            next[Target("formulas")]=expected.Cells[Target("formulas")];
            return new(owner,nonce,Position,next);
        }
    }

    private LinkedLiteralPriceSeries? priceSeries;
    private ImmutableHashSet<long>? priceSeriesRoots;

    // Exact local forward/history receipt for the newly tested fixed-only route.
    // The full canonical factory remains independently usable for older slices.
    internal SqlWriteAppliedChange? OwnAddressedLinkedSaleValue(SqlWriteReceipt receipt,Guid session)
        => addressedLinkedSale is {FixedOnly:true} proof ? OwnLinkedSaleValue(proof.Position,receipt,session) : null;

    internal bool IsHistoricalSale=>historical is not null;
    internal SqlWriteAppliedChange? OwnRootOnlyLinkedSaleValue(SqlWriteReceipt receipt,Guid session) =>
        historical is {} proof ? OwnLinkedSaleValue(proof.Id,receipt,session) : OwnAddressedLinkedSaleValue(receipt,session);

    private SqlWriteAppliedChange? OwnLinkedSaleValue(long position,SqlWriteReceipt receipt,Guid session)
    {
        if(session==Guid.Empty ||
            receipt.ClientSessionId!=session || Intent.ClientSessionId!=session ||
            receipt.OperationId!=Intent.OperationId || receipt.RequestFingerprint!=Intent.RequestFingerprint ||
            receipt.GeneratedIdentity is not null || Intent.AtomicGroupId is not null ||
            receipt.Changes.Count!=2 || !receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>
                new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))return null;
        var amount=receipt.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,position,"price"));
        var formula=receipt.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,position,"formulas"));
        if(amount is null || formula is null || amount.Before.Equals(amount.After) ||
            historical is not null && !formula.Before.Equals(formula.After))return null;
        return (formula.Before.Equals(formula.After)?SqlLinkedFinancialGraph.IsExactCellChange(original.Graph,expected,
            new(amount.Target,amount.Before,amount.After)):SqlLinkedFinancialGraph.IsExactCellChanges(original.Graph,expected,Intent.Changes))
            ?amount:null;
    }

    // The actual ACCEPTED order and positive receipts must be captured before
    // opening the same feed/row Snapshot. A graph terminal alone cannot prove
    // intermediate writes, including the empty raw map -> {} transition.
    private static bool ExactLinkedPriceSeries(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,
        [NotNullWhen(true)] out SqlFinancialGraphCommand? last)
    {
        last=null;
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty ||
            floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch ||
            currentCursor.Version!=page.Cursor.Version || !currentCursor.IsCompletedContinuationOf(page.Cursor) ||
            !ReferenceEquals(writes[0].Command.original,displayed) || writes[0].Command.priceSeries is not { } series)
            return false;

        var receipts=new SqlWriteReceipt[writes.Count];
        var priorRoots=ImmutableHashSet<long>.Empty;
        var priorGraph=displayed.Graph;
        var priceMaps=series.IsAddressedOnly?new HashSet<SqlWriteTarget>():null;
        for(int i=0;i<writes.Count;i++)
        {
            var (command,receipt)=writes[i];
            if(!ReferenceEquals(command.priceSeries,series) || command.priceSeriesRoots is not { } roots ||
                roots.Count!=i+1 || !priorRoots.IsSubsetOf(roots) || command.inverse ||
                command.IsAddressedLinkedSale!=series.IsAddressedOnly || command.IsHistoricalSale!=series.IsHistorical ||
                command.original.Identity!=displayed.Identity || command.FixtureNonce!=displayed.FixtureNonce ||
                !ReferenceEquals(command.original.Graph,priorGraph) || command.Intent.ProtocolEpoch!=floor.ProtocolEpoch ||
                command.Intent.ClientSessionId!=session || command.Intent.AtomicGroupId is not null ||
                receipt.OperationId!=command.Intent.OperationId || receipt.ClientSessionId!=session ||
                receipt.RequestFingerprint!=command.Intent.RequestFingerprint || receipt.GeneratedIdentity is not null ||
                receipt.Changes.Count!=command.Intent.Changes.Count) return false;
            for(int j=0;j<receipt.Changes.Count;j++)
            {
                var wanted=command.Intent.Changes[j];var actual=receipt.Changes[j];
                if(actual.Target!=wanted.Target || !actual.Before.Equals(wanted.Expected) || !actual.After.Equals(wanted.Desired))
                    return false;
            }
            // One NEW physical root per step in this linked series.
            var id=roots.Except(priorRoots).Single();
            var valueTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,"price");
            var formulaTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas");
            if(series.IsAddressedOnly)
            {
                if(command.OwnAddressedLinkedSaleValue(receipt,session)?.Target!=valueTarget)return false;
                priceMaps!.Add(formulaTarget);
            }
            else if(series.IsHistorical)
            {
                if(command.OwnRootOnlyLinkedSaleValue(receipt,session)?.Target!=valueTarget || !command.historical!.Matches(displayed))return false;
            }
            else if(!receipt.Changes.Any(c=>c.Target==valueTarget && !c.Before.Equals(c.After)) ||
                !receipt.Changes.Any(c=>c.Target==formulaTarget && c.Before.Equals(c.After)))return false;
            receipts[i]=receipt;
            priorRoots=roots;
            priorGraph=command.expected;
        }
        if(!page.ProvesCellWrites(floor,receipts,exactFifo:true,ownedPriceMaps:priceMaps))return false;
        last=writes[^1].Command;return true;
    }

    internal static bool MatchesLinkedPriceSeries(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        SqlFinancialGraphOriginal current,Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        SqlWriteFeedCursor currentCursor)
    {
        if(current.Identity!=displayed.Identity || current.FixtureNonce!=displayed.FixtureNonce ||
            (!current.EstimateCells && current.HistoricalSale is null) || current.SummaryLink is not null ||
            !ExactLinkedPriceSeries(displayed,writes,session,floor,page,currentCursor,out var last) ||
            !last.MatchesReadback(current))return false;
        // Full fallback on this lane must also prove the terminal native root
        // operands, not only the graph labels/values.
        if(displayed.HistoricalSale is not null || current.HistoricalSale is not null)
            return last.priceSeries!.IsHistorical && SqlLinkedFinancialGraph.Same(last.expected,current.Graph) &&
                writes.All(w=>w.Command.historical is not null && w.Command.MatchesReadback(current));
        return !last.IsAddressedLinkedSale || writes.All(w=>
            w.Command.addressedLinkedSale!.Advance(w.Command.ExpectedGraph).MatchesPublished(current));
    }

    // Exact sparse native publication of a tested addressed-only series, or
    // one own confirmed inverse/redo. The caller still owns canonical visible
    // rows/totals and the same completed Snapshot checkpoint.
    internal static SqlFinancialGraphOriginal? ReadOwnAddressedLinkedPriceSeries(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,
        CancellationToken token=default,bool history=false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(displayed.SummaryLink is not null || floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch ||
            page.Cursor.Version!=currentCursor.Version || !currentCursor.IsCompletedContinuationOf(page.Cursor))return null;
        try
        {
            if(displayed.HistoricalSale is {} historicalProof)
            {
                // The historical native owner is deliberately NOT a general
                // estimate-cell identity; only its own root sale receipts enter.
                if(displayed.EstimateCells || displayed.Graph.HasOtherContract)return null;
                if(history)
                {
                    if(writes.Count!=1 || !writes[0].Command.inverse ||
                        writes[0].Command.Original.Identity!=displayed.Identity || writes[0].Command.FixtureNonce!=displayed.FixtureNonce ||
                        writes[0].Command.historical is not {} proof || !proof.Matches(displayed) ||
                        writes[0].Command.OwnRootOnlyLinkedSaleValue(writes[0].Receipt,session) is not {} amount ||
                        !page.ProvesCellWrites(floor,[writes[0].Receipt],exactFifo:true))return null;
                    var projected=displayed.Graph.ProjectCell(new(amount.Target,amount.Before,amount.After));
                    return historicalProof.ConfirmSeries(conn,tx,displayed,projected,[proof.Advance(projected)],token);
                }
                if(!ExactLinkedPriceSeries(displayed,writes,session,floor,page,currentCursor,out var historicalLast) ||
                    !historicalLast.priceSeries!.IsHistorical)return null;
                return historicalProof.ConfirmSeries(conn,tx,displayed,historicalLast.ExpectedGraph,
                    writes.Select(w=>w.Command.historical!.Advance(w.Command.ExpectedGraph)).ToArray(),token);
            }
            if(!displayed.EstimateCells || displayed.AddressedPurchases is not {} prior)return null;
            var posts=new Dictionary<long,AddressedLinkedSale>();
            SqlLinkedFinancialGraph.Snapshot terminal;
            if(history)
            {
                if(writes.Count!=1 || !writes[0].Command.inverse ||
                    writes[0].Command.addressedLinkedSale is not {FixedOnly:true} proof ||
                    !proof.MatchesPublished(displayed) ||
                    writes[0].Command.OwnAddressedLinkedSaleValue(writes[0].Receipt,session) is not { } amount)return null;
                var formulaTarget=new SqlWriteTarget(SqlWriteEntity.Position,proof.Position,"formulas");
                if(!page.ProvesCellWrites(floor,[writes[0].Receipt],exactFifo:true,
                    ownedPriceMaps:new HashSet<SqlWriteTarget>{formulaTarget}))return null;
                var formula=writes[0].Receipt.Changes.Single(c=>c.Target==formulaTarget);
                var number=new SqlWriteChange(amount.Target,amount.Before,amount.After);
                terminal=formula.Before.Equals(formula.After)?displayed.Graph.ProjectCell(number):
                    displayed.Graph.ProjectCells([number,new(formulaTarget,formula.Before,formula.After)]);
                posts.Add(proof.Position,proof.Advance(terminal));
            }
            else
            {
                if(!ExactLinkedPriceSeries(displayed,writes,session,floor,page,currentCursor,out var last) ||
                    !last.IsAddressedLinkedSale)return null;
                terminal=last.ExpectedGraph;
                foreach(var (command,receipt) in writes)
                {
                    var proof=command.addressedLinkedSale!;
                    posts.Add(proof.Position,proof.Advance(command.ExpectedGraph));
                }
            }
            if(SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,displayed.Identity.ContractId,token)!=displayed.Identity ||
                !AddressedLinkedSale.ConfirmFixedSeries(conn,tx,displayed,posts,token))return null;
            var proofs=new Dictionary<long,AddressedPurchase>(prior);
            foreach(var (id,proof) in posts)proofs[id]=proof.RootProof;
            return displayed with {Graph=terminal,AddressedPurchases=new ReadOnlyDictionary<long,AddressedPurchase>(proofs)};
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    // Admission evidence, not a second writer or a queue. Capture on the existing
    // worker using the parent EstimateDocument and financial graph from ONE complete
    // checkpoint. Only exact references may subsequently admit a physical editor.
    // The original full linked FIFO remains available when the exact addressed
    // slice is not captured. Never mix that full lane with an addressed burst.
    internal sealed class LinkedLiteralPriceSeries
    {
        private sealed record Root(EstimateRow Row, AddressedPurchase? Proof, SqlWriteValue Price, SqlWriteValue Map,
            IReadOnlySet<long>? StagePrices,AddressedLinkedSale? Addressed=null);
        private readonly SqlFinancialGraphOriginal basis;
        private readonly EstimateDocument document;
        private readonly FrozenDictionary<long, Root> roots;
        internal bool IsAddressedOnly {get;}
        internal bool IsHistorical=>basis.HistoricalSale is not null;
        internal bool RootOnlyPrice=>IsAddressedOnly || IsHistorical;

        private LinkedLiteralPriceSeries(SqlFinancialGraphOriginal basis,EstimateDocument document,
            Dictionary<long,Root> roots,bool addressedOnly=false)
            => (this.basis,this.document,this.roots,IsAddressedOnly)=(basis,document,roots.ToFrozenDictionary(),addressedOnly);

        internal static LinkedLiteralPriceSeries? CaptureNative(SqlConnection conn,SqlTransaction tx,
            SqlFinancialGraphOriginal basis,EstimateDocument document,CancellationToken token=default)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            AddressedLinkedSale.Indexes? indexes=null;
            // Do not query optional native index metadata for an ordinary,
            // unrelated or already protected display.
            if(basis is {EstimateCells:true,SummaryLink:null,AddressedPurchases:{Count:>0}} &&
                basis.Graph.HasOtherContract && document.MoneyFromStages && !document.Locked &&
                basis.Identity.ContractId==document.ContractId)
                try { indexes=AddressedLinkedSale.Indexes.Capture(conn,tx,token); }
                catch(SqlException) when(!token.IsCancellationRequested) { } // legacy full lane, explicitly not addressed
            token.ThrowIfCancellationRequested();
            return Capture(basis,document,token,indexes);
        }

        internal static LinkedLiteralPriceSeries? Capture(SqlFinancialGraphOriginal basis, EstimateDocument document,
            CancellationToken token = default,AddressedLinkedSale.Indexes? indexes=null)
        {
            if(basis.HistoricalSale is {} historical)
            {
                if(document.MoneyFromStages || document.Locked || document.RoundRows is null ||
                    document.Positions!=document.PositionsInOrder.Count || document.ContractId!=basis.Identity.ContractId ||
                    document.Form!=basis.Identity.Form || basis.Graph.HasOtherContract)return null;
                var admitted=new Dictionary<long,Root>();
                var graph=basis.Graph.Cells;
                foreach(var row in document.PositionsInOrder)
                {
                    token.ThrowIfCancellationRequested();
                    long id=row.Id;
                    if(id<=0 || row.IsSystem || row.IsSub || row.ParentPositionId is not null || row.IsAreaSummary || row.OutOfKp ||
                        !historical.CanEdit(basis,id))continue;
                    SqlWriteValue? HistoricalCell(string field)=>graph.GetValueOrDefault(new(SqlWriteEntity.Position,id,field));
                    if(HistoricalCell("system_id")?.MatchesNative((long)row.SystemId)!=true || HistoricalCell("name")?.MatchesNative(row.Name)!=true ||
                        HistoricalCell("unit")?.MatchesNative(row.Unit)!=true || HistoricalCell("qty") is not {} qty || HistoricalCell("price") is not {} price ||
                        HistoricalCell("formulas") is not {} map || (map.Value as string??"")!=row.Formulas ||
                        !MatchesAmount(qty,row.Qty) || !MatchesAmount(price,row.Price) || row.Amount!=Money.Amount(row.Qty,row.Price))
                        continue;
                    if(!admitted.TryAdd(id,new(row,null,price,map,null)))return null;
                }
                return admitted.Count==0?null:new(basis,document,admitted);
            }
            if (basis is not { EstimateCells:true, SummaryLink:null, AddressedPurchases:{ } proofs } ||
                basis.Identity is not { Schema32Fixture:true,Kind:"kp",CompanyId:>0,AgreementId:null,BaseContractId:null,
                    StageOf:null,Locked:false,Form:"" or "kp",AnnexNumber:"" } owner ||
                owner.ContractId!=basis.Graph.OwnerId || owner.ContractId!=document.ContractId || document.Locked ||
                !document.MoneyFromStages || document.RoundRows is null || document.Form!=owner.Form || document.Positions!=document.PositionsInOrder.Count ||
                !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(basis.FixtureNonce) || !basis.Graph.HasOtherContract)
                return null;

            var cells=basis.Graph.Cells;
            SqlWriteValue? Cell(SqlWriteEntity entity,long id,string field) => cells.GetValueOrDefault(new(entity,id,field));
            bool Is(SqlWriteEntity entity,long id,string field,object? value) => Cell(entity,id,field)?.MatchesNative(value)==true;
            const SqlWriteEntity C=SqlWriteEntity.Contract,S=SqlWriteEntity.System,P=SqlWriteEntity.Position;
            if(!Is(C,owner.ContractId,"object_id",owner.ObjectId) || !Is(C,owner.ContractId,"kind","kp") ||
                !Is(C,owner.ContractId,"stage_of",null) || !Is(C,owner.ContractId,"locked",false) ||
                !Is(SqlWriteEntity.Object,owner.ObjectId,"archived",false)) return null;

            // A fixed non-rest stage suppresses the entire proportional money
            // refresh (PlanMoney/StageMoneyRefreshFrom). Mere absence of a linked
            // row cannot prove that the owner's price will not reallocate money.
            var topology=basis.Graph.LinkedTopology(token);
            bool fixedStage=topology.StageHeaders.Any(h=>h.Source.MatchesNative(owner.ContractId) &&
                Is(C,h.Id,"stage_rest",false) && Cell(C,h.Id,"stage_sum")?.Value is double target && double.IsFinite(target));
            if(!fixedStage)return null;
            var blocked=topology.Parents.ToHashSet();
            blocked.UnionWith(topology.ActPositions);

            var stagePrices=new Dictionary<long,HashSet<long>>();
            foreach(var (position,root) in topology.Links)
            {
                token.ThrowIfCancellationRequested();
                if (Cell(P,position,"system_id")?.Value is not long sy || sy<=0 ||
                    Cell(S,sy,"contract_id")?.Value is not long stage || stage<=0 || stage==owner.ContractId ||
                    !Is(C,stage,"stage_of",owner.ContractId) || !Is(C,stage,"object_id",owner.ObjectId) || !Is(C,stage,"kind","kp") ||
                    Cell(C,stage,"stage_rest")?.Value is not bool rest || Cell(C,stage,"locked")?.Value is not bool locked ||
                    Cell(C,stage,"stage_sum") is not { } target || target.Value is not (null or double))
                { blocked.Add(root); continue; }
                // Fixed targets and locked non-rest stages are explicitly
                // excluded from the canonical linked price UPDATE. Do not
                // admit any change to a rest/locked/signed stage or act.
                if(target.Value is double || !rest && locked) continue;
                if(rest || locked || topology.ProtectedOwners.Contains(stage) || topology.ActPositions.Contains(position))
                { blocked.Add(root); continue; }
                if(!stagePrices.TryGetValue(root,out var allowed)) stagePrices.Add(root,allowed=new());
                allowed.Add(position);
            }

            var roots=new Dictionary<long,Root>();
            var addressedRoots=new Dictionary<long,Root>();
            var seen=new HashSet<long>();
            foreach(var row in document.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                if(!seen.Add(row.Id)) return null;
                long id=row.Id;
                // Area shape is from the authoritative estimate decoder reading
                // extra_json, not inferred from absence of a child in a filtered grid.
                if(id<=0 || row.SystemId<=0 || row.IsSystem || row.IsSub || row.ParentPositionId is not null || row.IsAreaSummary || row.OutOfKp ||
                    blocked.Contains(id) || !proofs.TryGetValue(id,out var proof) || !proof.MatchesPriceSeriesRoot(basis,id) ||
                    !SupportsCell(basis,id,"price") || !Is(P,id,"parent_id",null) || !Is(P,id,"stage_src",null) ||
                    !Is(P,id,"out_of_kp",false) || !Is(P,id,"system_id",(long)row.SystemId) ||
                    !Is(S,row.SystemId,"contract_id",owner.ContractId) || !Is(S,row.SystemId,"stage_sys_src",null) ||
                    !Is(P,id,"name",row.Name) || !Is(P,id,"unit",row.Unit) ||
                    Cell(P,id,"qty") is not { } qty || Cell(P,id,"price") is not { } price ||
                    Cell(P,id,"formulas") is not { Value:string raw } map || raw.Length>1024 || row.Formulas!=raw)
                    continue;
                try
                {
                    if(!MatchesAmount(qty,row.Qty) || !MatchesAmount(price,row.Price) ||
                        row.Amount!=Money.Amount(row.Qty,row.Price) || SqlFormulaKeyEvidence.Read(map,"price").Value is not null)
                        continue;
                    // Check the old writer's exact normalization even for a
                    // changed literal. A no-op can otherwise retain a raw map
                    // that the next real edit would rewrite.
                    var sample=Convert.ToDecimal(price.Value)==1m ? "2" : "1";
                    var next=SqlServerDatabase.PrepareScopedPurchasePrice(price,map,sample,"price");
                    var candidate=new Root(row,proof,price,map,stagePrices.GetValueOrDefault(id));
                    if(next.Formulas.Equals(map)) roots.Add(id,candidate);
                    // Real differential proved roots with only fixed/locked
                    // copies; no potentially eligible copy (even NULL/equal)
                    // and no PRICE formula key enters the live new lane.
                    if(indexes is not null && candidate.StagePrices is null &&
                        AddressedLinkedSale.TryCreate(basis,indexes,id,
                            new(new(P,id,"price"),price,next.Price),new(new(P,id,"formulas"),map,next.Formulas)) is {FixedOnly:true} addressed)
                        addressedRoots.Add(id,candidate with {Addressed=addressed});
                }
                catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OverflowException) { }
            }
            return addressedRoots.Count!=0?new(basis,document,addressedRoots,addressedOnly:true):
                roots.Count!=0?new(basis,document,roots):null;

            static bool MatchesAmount(SqlWriteValue native,decimal shown) => shown>=0 && (native.Value switch
            {
                null=>shown==0m,
                double d when double.IsFinite(d) && d>=0=>Money.FromDouble(d)==shown,
                _=>false
            });
        }

        // O(1), exact physical row reference; caller still owns nonce/session,
        // cursor/grid/layout/projection and reserved-root checks on the dispatcher.
        internal bool CanReserve(SqlFinancialGraphOriginal original,EstimateDocument displayed,EstimateRow row) =>
            ReferenceEquals(basis,original) && ReferenceEquals(document,displayed) &&
            roots.TryGetValue(row.Id,out var root) && ReferenceEquals(root.Row,row);

        internal bool TryLiteral(SqlFinancialGraphOriginal original,EstimateDocument displayed,EstimateRow row,
            string input,[NotNullWhen(true)] out SqlWriteChange? change)
        {
            change=null;
            if(!CanReserve(original,displayed,row) || string.IsNullOrWhiteSpace(input) || input.Length>32 ||
                input.TrimStart().StartsWith('=') || NumberText.FormulaText(input) is not null) return false;
            var root=roots[row.Id];
            try
            {
                var next=SqlServerDatabase.PrepareScopedPurchasePrice(root.Price,root.Map,input,"price",preserveLiteralFormulaMap:IsHistorical);
                if(root.Price.Equals(next.Price) || next.Price.Value is not double native)return false;
                var amount=new SqlWriteChange(new(SqlWriteEntity.Position,row.Id,"price"),root.Price,next.Price);
                var formula=new SqlWriteChange(new(SqlWriteEntity.Position,row.Id,"formulas"),root.Map,next.Formulas);
                if(root.Addressed is { } addressed ? !addressed.AllowsDirect(amount,formula):!next.Formulas.Equals(root.Map))return false;
                _=Money.Amount(row.Qty,Money.FromDouble(native));
                change=amount;return true;
            }
            catch(Exception ex) when(ex is ArgumentException or OverflowException) { return false; }
        }

        // Worker only. No draft can become the next authoritative graph: a
        // previous member must be our own exact confirmed receipt and Advance.
        internal SqlFinancialGraphCommand Prepare(SqlFinancialGraphOriginal original,EstimateDocument displayed,EstimateRow row,
            string input,Guid operation,Guid session,SqlFinancialGraphCommand? predecessor=null,SqlWriteExecutionResult? confirmation=null)
        {
            if(!TryLiteral(original,displayed,row,input,out var amount) || session==Guid.Empty)
                throw Invalid();
            var visited=ImmutableHashSet<long>.Empty;
            var current=original;
            if(predecessor is not null)
            {
                if(!ReferenceEquals(predecessor.priceSeries,this) || predecessor.priceSeriesRoots is not { } prior ||
                    predecessor.IsAddressedLinkedSale!=IsAddressedOnly ||
                    prior.Count>=SqlWriteQueueMode.MaxPendingCommands || prior.Contains(row.Id) ||
                    !SqlWriteReceipt.IsConfirmed(session,predecessor.Intent,confirmation)) throw Invalid();
                current=predecessor.Advance(session,confirmation);
                visited=prior;
            }
            else if(confirmation is not null) throw Invalid();

            var root=roots[row.Id];
            if(!(IsHistorical ? current.HistoricalSale?.CanEdit(current,row.Id)==true : root.Proof?.MatchesPriceSeriesRoot(current,row.Id)==true) ||
                !SupportsCell(current,row.Id,"price") ||
                !current.Graph.Cells.TryGetValue(amount.Target,out var present) || !present.Equals(amount.Expected)) throw Invalid();
            var inputs=new Dictionary<long,string>{[row.Id]=input};
            var addressed=root.Addressed?.Rebase(current);
            if(IsAddressedOnly && addressed is null)throw Invalid(); // never silently enter a full writer in this lane
            var command=current.HistoricalSale is {} history ? history.Prepare(current,row.Id,input,operation,session) :
                addressed is null?CreateCells(current,"price",inputs,operation,session):
                CreateCellsCore(current,"price",inputs,operation,session,nullActPriceIsZero:true,addressedLinkedSale:addressed);
            var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,"formulas");
            var terminalMap=addressed is null?root.Map:
                SqlServerDatabase.PrepareScopedPurchasePrice(root.Price,root.Map,input,"price").Formulas;
            if(command.IsAddressedLinkedSale!=IsAddressedOnly || !command.Intent.Changes.Contains(amount) ||
                !command.Intent.Changes.Contains(new(mapTarget,root.Map,terminalMap)) ||
                (IsAddressedOnly?command.Intent.Changes.Count!=2:
                    command.Intent.Changes.Any(c=>c.Target!=amount.Target && c.Target!=mapTarget &&
                        (c.Target.Entity!=SqlWriteEntity.Position || c.Target.Field!="price" || root.StagePrices?.Contains(c.Target.Id)!=true))))
                throw Invalid(); // never publish an unproved linked/signed/money effect
            command.priceSeries=this;
            command.priceSeriesRoots=visited.Add(row.Id);
            return command;
        }

        // The same prepared series may continue after superseding only its
        // own reader. The actual preceding positive receipt is still required.
        internal bool CanFollowConfirmed(SqlFinancialGraphCommand next,SqlFinancialGraphCommand prior,
            SqlWriteExecutionResult? result,Guid session) => RootOnlyPrice &&
            ReferenceEquals(next.priceSeries,this) && ReferenceEquals(prior.priceSeries,this) &&
            next.priceSeriesRoots is {} roots && prior.priceSeriesRoots is {} previous && roots.Count==previous.Count+1 &&
            previous.IsSubsetOf(roots) && !next.inverse && !prior.inverse &&
            next.IsAddressedLinkedSale==IsAddressedOnly && next.IsHistoricalSale==IsHistorical &&
            next.original.Identity==basis.Identity && next.FixtureNonce==basis.FixtureNonce && next.Intent.ClientSessionId==session &&
            ReferenceEquals(next.original.Graph,prior.expected) && SqlWriteReceipt.IsConfirmed(session,prior.Intent,result) &&
            prior.OwnRootOnlyLinkedSaleValue(result!.Receipt!,session) is not null;

        private static SqlWriteDependencyException Invalid() => new("Independent linked literal sale proof is no longer current.");
    }
}
