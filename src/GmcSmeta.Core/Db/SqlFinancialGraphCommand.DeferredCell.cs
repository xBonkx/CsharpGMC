using System.Collections.Frozen;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal static partial class SqlLinkedFinancialGraph
{
    internal sealed partial class Snapshot
    {
        // This is a read of the already-built opening index. BeginningEdit is
        // not permission to scan a linked family or consult the database.
        internal LinkedSaleTopology? CachedLinkedTopology =>
            linkedTopologies.TryGetValue(this,out var topology)?topology:null;

        internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? CaptureDeferredPositionPair(long root,long? copy)
        {
            var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            var fields=NativeColumns[Array.IndexOf(Entities,SqlWriteEntity.Position)].Skip(1);
            foreach(var id in copy is long child?new[]{root,child}:new[]{root})
                foreach(var field in fields)
                {
                    var target=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
                    if(!Cells.TryGetValue(target,out var value)||!cells.TryAdd(target,value))return null;
                }
            return cells.ToFrozenDictionary();
        }
    }
}

internal sealed partial class SqlFinancialGraphCommand
{
    // A native graph conflict cannot acquire another concurrent SQL slot.
    // This immutable, display-only continuation reserves a literal for the
    // existing full writer AFTER the earlier quantity's exact own readback.
    // It is not a command, a scope reduction, or a new linked-price authority.
    internal sealed class DeferredFullGraphCell
    {
        internal SqlFinancialGraphOriginal Original {get;}
        internal EstimateDocument Document {get;}
        internal EstimateRow Row {get;}
        internal long PriorRoot {get;}
        internal string Field {get;}
        internal long? Copy {get;}
        private readonly IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> raw;
        private readonly LinkedLiteralPriceSeries? fixedPrice;
        internal bool FixedRootOnly=>fixedPrice is not null;

        private DeferredFullGraphCell(SqlFinancialGraphOriginal original,EstimateDocument document,EstimateRow row,
            long priorRoot,long? copy,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> raw,LinkedLiteralPriceSeries? fixedPrice=null,string field="price")
            =>(Original,Document,Row,PriorRoot,Copy,this.raw,this.fixedPrice,Field)=(original,document,row,priorRoot,copy,raw,fixedPrice,field);

        internal static DeferredFullGraphCell? Capture(SqlFinancialGraphOriginal original,EstimateDocument document,EstimateRow row,long priorRoot,string field="price")
        {
            var owner=original.Identity;var graph=original.Graph;
            if(field is not ("price" or "purchase_price")||!original.EstimateCells||original.SummaryLink is not null||original.HistoricalSale is not null||
                owner is not {Schema32Fixture:true,Kind:"kp",CompanyId:>0,AgreementId:null,BaseContractId:null,StageOf:null,Locked:false,AnnexNumber:""}||
                graph.OwnerId!=owner.ContractId||!graph.HasOtherContract||document.ContractId!=owner.ContractId||
                document is not {MoneyFromStages:true,SmrMode:"sum",Locked:false}||document.Form!=owner.Form||
                !SqlEstimateIdentityCommand.LinkedQuantitySeries.PhysicalRoot(row)||row.Id==priorRoot||
                graph.CachedLinkedTopology is not {} topology||topology.Incoming(priorRoot) is not [var priorCopy]||
                topology.Incoming(row.Id) is not [var copy]||copy<=0||priorCopy<=0||
                new long[]{priorRoot,priorCopy,row.Id,copy}.Distinct().Count()!=4||
                topology.Parents.Contains(row.Id)||topology.Parents.Contains(copy)||
                topology.ActPositions.Contains(row.Id)||topology.ActPositions.Contains(copy)||
                topology.ProtectedOwners.Contains(owner.ContractId)||
                !SupportsCell(original,row.Id,field)||graph.CaptureDeferredPositionPair(row.Id,copy) is not {} raw)return null;
            SqlWriteValue? V(SqlWriteEntity e,long id,string f)=>graph.Cells.GetValueOrDefault(new(e,id,f));
            bool Is(SqlWriteEntity e,long id,string f,object? value)=>V(e,id,f)?.MatchesNative(value)==true;
            const SqlWriteEntity P=SqlWriteEntity.Position,S=SqlWriteEntity.System,C=SqlWriteEntity.Contract;
            long? Stage(long id)=>V(P,id,"system_id")?.Value is long system?V(S,system,"contract_id")?.Value as long? : null;
            if(Stage(copy) is not long stage||stage==owner.ContractId||Stage(priorCopy)!=stage||
                topology.ProtectedOwners.Contains(stage)||!Is(C,stage,"kind","kp")||!Is(C,stage,"stage_of",owner.ContractId)||
                !Is(C,stage,"object_id",owner.ObjectId)||!Is(C,stage,"stage_rest",true)||!Is(C,stage,"stage_sum",null)||
                !Is(C,stage,"locked",false)||!Is(P,copy,"parent_id",null)||!Is(P,copy,"stage_src",(long)row.Id)||
                !Is(P,row.Id,"system_id",(long)row.SystemId)||!Is(S,row.SystemId,"contract_id",owner.ContractId)||
                !Is(P,row.Id,"parent_id",null)||!Is(P,row.Id,"stage_src",null)||!Is(P,row.Id,"out_of_kp",false)||
                !Is(P,row.Id,"name",row.Name)||!Is(P,row.Id,"unit",row.Unit)||
                V(P,row.Id,"price") is not {Value:double old} oldPrice||!double.IsFinite(old)||
                V(P,copy,"price") is not {Value:double copyPrice}||copyPrice!=old||
                V(P,row.Id,"qty") is not {} qty||row.NativeReadValues is not {} native||
                !native.MatchesSaleBefore("price",oldPrice)||!native.MatchesSaleBefore("qty",qty)||
                Money.FromDouble(old)!=row.Price||row.Amount!=Money.Amount(row.Qty,row.Price)||
                field=="purchase_price" && (V(P,row.Id,field) is not {Value:double purchase} || !double.IsFinite(purchase) || Money.FromDouble(purchase)!=row.PurchasePrice))return null;
            return new(original,document,row,priorRoot,copy,raw,field:field);
        }

        // The existing addressed price series owns this root and exact fixed
        // terms. The earlier independent no-copy quantity is a different root.
        internal static DeferredFullGraphCell? CaptureFixedOnly(SqlFinancialGraphOriginal original,EstimateDocument document,
            EstimateRow row,long priorRoot,LinkedLiteralPriceSeries series)
        {
            var owner=original.Identity;var graph=original.Graph;
            if(!original.EstimateCells || original.SummaryLink is not null || original.HistoricalSale is not null ||
                !SqlEstimateIdentityCommand.LinkedQuantitySeries.Owner(owner) || graph.OwnerId!=owner.ContractId || !graph.HasOtherContract ||
                document.ContractId!=owner.ContractId || document is not {MoneyFromStages:true,SmrMode:"sum",Locked:false} ||
                document.Form!=owner.Form || !SqlEstimateIdentityCommand.LinkedQuantitySeries.PhysicalRoot(row) ||
                priorRoot<=0 || row.Id==priorRoot || graph.CachedLinkedTopology is not {} topology ||
                topology.Incoming(priorRoot).Count!=0 || !series.IsAddressedOnly || !series.CanReserve(original,document,row) ||
                graph.CaptureDeferredPositionPair(row.Id,null) is not {} raw ||
                !raw.TryGetValue(new(SqlWriteEntity.Position,row.Id,"price"),out var price) ||
                !raw.TryGetValue(new(SqlWriteEntity.Position,row.Id,"qty"),out var qty) ||
                row.NativeReadValues is not {} native || !native.MatchesSaleBefore("price",price) || !native.MatchesSaleBefore("qty",qty))
                return null;
            return new(original,document,row,priorRoot,null,raw,series);
        }

        internal Reservation? Reserve(string input)
        {
            if(string.IsNullOrWhiteSpace(input)||input.Length>32||input.TrimStart().StartsWith('=')||
                NumberText.FormulaText(input) is not null)return null;
            try
            {
                var target=new SqlWriteTarget(SqlWriteEntity.Position,Row.Id,Field);
                var map=new SqlWriteTarget(SqlWriteEntity.Position,Row.Id,"formulas");
                var old=raw[target];var oldMap=raw[map];
                if(SqlFormulaKeyEvidence.Read(oldMap,Field).Value is not null)return null;
                var next=SqlServerDatabase.PrepareScopedPurchasePrice(old,oldMap,input,Field);
                if(next.Price.Value is not double price||!double.IsFinite(price)||price<0||
                    old.Equals(next.Price)||SqlFormulaKeyEvidence.Read(next.Formulas,Field).Value is not null)return null;
                if(Field=="price")_=Money.Amount(Row.Qty,Money.FromDouble(price));
                var change=new SqlWriteChange(target,old,next.Price);
                SqlWriteChange? copy=null;
                if(fixedPrice is not null)
                {
                    if(!fixedPrice.TryLiteral(Original,Document,Row,input,out var checkedChange) || checkedChange!=change)return null;
                }
                else if(Field=="price")
                {
                    if(Copy is not long child)return null;
                    var copyTarget=new SqlWriteTarget(SqlWriteEntity.Position,child,"price");
                    copy=new(copyTarget,raw[copyTarget],next.Price);
                }
                return new(this,input,change,new(map,oldMap,next.Formulas),copy);
            }
            catch(Exception ex) when(ex is ArgumentException or System.IO.InvalidDataException or OverflowException){return null;}
        }

        internal sealed class Reservation
        {
            internal DeferredFullGraphCell Offer {get;}
            internal string Input {get;}
            internal SqlWriteChange Change {get;}
            private readonly SqlWriteChange map;
            private readonly SqlWriteChange? copy;
            internal Reservation(DeferredFullGraphCell offer,string input,SqlWriteChange change,SqlWriteChange map,SqlWriteChange? copy)
                =>(Offer,Input,Change,this.map,this.copy)=(offer,input,change,map,copy);

            // The sparse reader's exact A-only native receipt/range proof is
            // additionally required by the caller. This structural graph edge
            // proves that *every* B operand/selector remains the same.
            internal bool MatchesRebase(SqlFinancialGraphOriginal current,EstimateDocument document,EstimateRow row,SqlWriteAppliedChange prior)
            {
                var offer=Offer;
                return prior.Target==new SqlWriteTarget(SqlWriteEntity.Position,offer.PriorRoot,"qty")&&
                    SqlLinkedFinancialGraph.IsExactCellChange(offer.Original.Graph,current.Graph,new(prior.Target,prior.Before,prior.After))&&
                    MatchesUnchangedTarget(current,document,row);
            }

            // Use only after the caller has proved each predecessor's actual
            // own receipt and exact authoritative publication. Still pin every
            // physical root/copy operand and the original displayed identity.
            internal bool MatchesUnchangedTarget(SqlFinancialGraphOriginal current,EstimateDocument document,EstimateRow row)
            {
                var offer=Offer;
                return current.Identity==offer.Original.Identity&&current.FixtureNonce==offer.Original.FixtureNonce&&
                    current.EstimateCells&&current.SummaryLink is null&&document.ContractId==offer.Document.ContractId&&
                    document is {MoneyFromStages:true,SmrMode:"sum",Locked:false}&&row.Id==offer.Row.Id&&
                    row.SystemId==offer.Row.SystemId&&row.Name==offer.Row.Name&&row.Unit==offer.Row.Unit&&
                    row.Qty==offer.Row.Qty&&row.Price==offer.Row.Price&&row.PurchasePrice==offer.Row.PurchasePrice&&
                    row.NativeReadValues==offer.Row.NativeReadValues&&
                    offer.raw.All(p=>current.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value));
            }

            internal bool MatchesFixedOnlyRebase(SqlFinancialGraphOriginal current,EstimateDocument document,EstimateRow row,
                LinkedLiteralPriceSeries? series) => !Offer.FixedRootOnly ||
                series is {IsAddressedOnly:true} && series.TryLiteral(current,document,row,Input,out var currentChange) && currentChange==Change;

            // Do not dispatch the reservation as a fabricated command. The
            // normal full factory may discover extra dependencies/effects;
            // this bounded first continuation must refuse those, not weaken it.
            internal bool MatchesPrepared(SqlFinancialGraphOriginal current,SqlFinancialGraphCommand command)=>
                ReferenceEquals(command.Original,current) && command.Intent.AtomicGroupId is null &&
                command.Intent.Changes.Contains(Change) && command.Intent.Changes.Contains(map) &&
                (Offer.FixedRootOnly
                    ? copy is null && command.addressedLinkedSale is {FixedOnly:true} addressed && addressed.Position==Offer.Row.Id &&
                        command.priceSeries is {IsAddressedOnly:true} && command.priceSeriesRoots is {Count:1} roots &&
                        roots.Contains(Offer.Row.Id) && command.Intent.Changes.Count==2
                    : Offer.Field=="purchase_price" ? copy is null && command.IsAddressedRestCopyPurchase && command.Intent.Changes.Count==2 &&
                        command.restCopySale is {} purchase && purchase.Root==Offer.Row.Id && purchase.Copy==Offer.Copy
                    : !command.IsAddressedLinkedSale && command.Intent.Changes.Count==3 && copy is {} linkedCopy &&
                        command.Intent.Changes.Contains(linkedCopy) &&
                        (command.restCopySale is {} rest && rest.Root==Offer.Row.Id && rest.Copy==Offer.Copy ||
                         command.fullCellSelection is {Field:"price",Positions:[var id]} && id==Offer.Row.Id));

            internal SqlFinancialGraphCommand? TryPrepareAddressedRestCopy(Microsoft.Data.SqlClient.SqlConnection conn,
                Microsoft.Data.SqlClient.SqlTransaction tx,SqlFinancialGraphOriginal current,Guid operation,Guid session,CancellationToken token,bool diagnosticStrict=false)
            {
                if(Offer.FixedRootOnly||Offer.Copy is not long child||Offer.Field=="price" && copy is null)return null;
                // The exact A publication and unchanged B have already been
                // proved by MatchesRebase. No new editor authority is granted.
                try
                {
                    var proof=AddressedRestCopySale.Capture(conn,tx,current,Offer.Row.Id,child,token,field:Offer.Field);
                    if(proof is null)return null;
                    var command=CreateCellsCore(current,Offer.Field,new Dictionary<long,string>{{Offer.Row.Id,Input}},
                        operation,session,nullActPriceIsZero:true,restCopySale:proof);
                    return MatchesPrepared(current,command)?command:null;
                }
                catch(Exception ex) when(!diagnosticStrict && !token.IsCancellationRequested && ex is SqlWriteDependencyException or
                    Microsoft.Data.SqlClient.SqlException or InvalidDataException or ArgumentException or OverflowException)
                {return null;} // Existing full guard remains the fallback.
            }
        }
    }
}
