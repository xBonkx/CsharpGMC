using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // While an actual company group lane owns КП, a distinct true singleton
    // must use the very same immutable physical FinancialRootSeries operand
    // as the ordinary editor. The private cell here pins only the input text;
    // it never becomes a group numeric writer or a published scoped original.
    private (ScopedFinancialBasis Financial,ScopedCells Numbers,EstimateRow[] Sources,decimal? Amount)? CompanyEstimateGroupScalarNative(
        EditableEstimateRow row,string? field,bool readingOwn=false)
    {
        if(row.IsGroup || field is not ("qty" or "price" or "purchase_price" or "work_price") ||
            _scopedCellBurst?.GroupLane is not {Mode:"estimate"} ||
            CompanyEstimateGroupContext(row,field,readingOwn) is not {} context ||
            !FinancialRootNumericDisplayReady(row,field,context.Financial) ||
            !FinancialRootScalarNativeReady(row.Id,context.Financial,field) ||
            context.Financial.FinancialRoots?.Operands.TryGetValue(row.Id,out var operand)!=true ||
            FinancialRootOperand(operand,field) is not {} raw)return null;
        try
        {
            var numeric=field switch
            {
                "qty"=>SqlPositionNumericField.Quantity,"price"=>SqlPositionNumericField.SalePrice,
                "purchase_price"=>SqlPositionNumericField.PurchasePrice,"work_price"=>SqlPositionNumericField.WorkPrice,
                _=>throw new ArgumentException("Unsupported physical group-lane field")
            };
            var formula=SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,field);
            var original=new SqlScopedNumericCell(operand.Plan.Identity,numeric,raw,formula);
            return (context.Financial,new(new Dictionary<long,SqlNoteWriteBaseline>(),
                new Dictionary<(long,string),SqlScopedNumericCell>{{(row.Id,field),original}},
                new Dictionary<(long,string),SqlNoteWriteBaseline>()),[row.Source],field=="price"?row.Source.Amount:null);
        }
        catch(Exception ex) when(ex is ArgumentException or System.IO.InvalidDataException or SqlWriteDependencyException or OverflowException)
        {return null;}
    }

    private bool? TryQueueCompanyEstimateGroupScalar(EditableEstimateRow row,string field,string input,string nonce,
        Func<bool>? ownerBeforeAdmission,Action? onReserved)
    {
        if(row.IsGroup || _doc.CompanyId is not >0 || _scopedCellBurst is not {GroupLane:{Mode:"estimate",CompanyBasis:{} basis} lane} burst)
            return null;
        if(_scopedFormulaEdit?.GroupFifo is not {CompanyBasis:{} financial,CompanyOriginals:{} numbers} opening ||
            !ReferenceEquals(financial,basis) || !ReferenceEquals(opening.Row,row) || opening.Field!=field || opening.Ids is not [var id] || id!=row.Id ||
            !CompanyEstimateGroupOpeningCurrent(opening) || ownerBeforeAdmission?.Invoke()==false ||
            CompanyEstimateGroupScalarNative(row,field) is not {} available || !ReferenceEquals(available.Financial,financial) ||
            !numbers.Numbers.TryGetValue((id,field),out var pinned) || !available.Numbers.Numbers.TryGetValue((id,field),out var original) ||
            !pinned.Value.Equals(original.Value) || !pinned.FormulaEvidence.Equals(original.FormulaEvidence) ||
            !SqlPlainPositionRead.SameIdentity(pinned.Identity,original.Identity) || financial.FinancialRoots is not {} series)return false;
        if(!series.TryProject(financial.Original,id,field,input,null,out var ticket))
        {
            // Same exact native no-op behavior as the ordinary root lane.
            if(pinned.Value.Value is double raw && double.IsFinite(raw) && raw>=0d && raw<=(double)NumberText.MaxNumber &&
                pinned.FormulaEvidence.Value is null && NumberText.SamePlainLiteral(pinned.InputText,input) && ownerBeforeAdmission?.Invoke()!=false)
            {try{onReserved?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}return true;}
            SetStatus(SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out _)??"Недопустимое значение исходной позиции.",true);
            return false;
        }
        bool Owner()=>ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(lane,burst.GroupLane) && lane.Owner() &&
            CompanyEstimateGroupOpeningCurrent(opening) && ReferenceEquals(financial,_scopedEstimateFinancial) &&
            FinancialBasisCurrent(financial,burst.Cursor) && nonce==burst.Nonce;
        if(!Owner() || ownerBeforeAdmission?.Invoke()==false)return false;
        var reservation=new CostGroupReservation(null,[id],numbers,field,input,row,_cellRecovery.Begin([id],field,input,row.Source.Name))
            {FinancialBasis=financial,FinancialReservation=ticket};
        return QueueCostGroup(burst,reservation,row.Source.Name,Owner,Owner,
            ()=>BeginScopedPricePreview(row,field,input,nativeChange:ticket.Change),prepare:null,onReserved:onReserved,
            companyNumberPaint:(prepared,current)=>
            {
                if(!current() || !ReferenceEquals(reservation.Prepared,prepared) ||
                    burst.Accepted.LastOrDefault() is not {} accepted || !ReferenceEquals(accepted.Command,prepared) ||
                    prepared.Adapter is not SqlFinancialGraphCommand writer ||
                    !series.OwnsCommand(writer,financial.Original,id,field,ticket))return null;
                TrackGroupMoneyEdit([id],field,input,strictPrepared:true,financialReservation:ticket);
                return current()?BeginScopedPricePreview(row,field,input,nativeChange:ticket.Change):null;
            });
    }
}
