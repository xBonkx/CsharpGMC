using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A real leaf of another expanded Same cohort may also reserve in the
    // existing company group lane. The synthetic header is display only;
    // bind its complete contiguous mounted members to the retained native
    // publication without scanning unrelated positions or inventing a group write.
    private sealed record CompanyExpandedEstimateGroup(EditableEstimateRow Header,EstimateRow HeaderSource,
        int Slot,long[] Ids,EstimateRow[] Sources);

    private CompanyExpandedEstimateGroup? CaptureCompanyExpandedEstimateGroup(EditableEstimateRow row,
        EstimateDocument document,SqlEstimateIdentityOriginal identity)
    {
        if(row.DisplayIndentLevel!=1 || !SingletonGroupedMoneyView(document) || !EstimateGroupPhysicalMounted(row) ||
            _scopedCellBurst is not {GroupLane:{Mode:"estimate",CompanyBasis:not null}} burst || !ReferenceEquals(burst.Document,document) ||
            !ReferenceEquals(identity,_scopedEstimateIdentity))return null;
        var items=EstimateGrid.Items;var key=EstimateGroupFifoKey(row);var position=items.CurrentPosition;
        if((uint)position>=(uint)items.Count || !ReferenceEquals(items[position],row))position=items.IndexOf(row);
        if(position<1)return null;
        int headerSlot=position-1;
        // A complete eligible peer group has at most 128 physical members.
        // Do not walk a large collapsed branch or its component descendants.
        while(headerSlot>=0 && position-headerSlot<=CompanyEstimateGroupLimit && items[headerSlot] is EditableEstimateRow {IsGroup:false,DisplayIndentLevel:1})
            headerSlot--;
        if(headerSlot<0 || position-headerSlot>CompanyEstimateGroupLimit ||
            items[headerSlot] is not EditableEstimateRow {IsGroup:true,IsCollapsed:false,DisplayIndentLevel:0} header || header.GroupKey!=key ||
            header.GroupMemberIds.Count is <2 or >CompanyEstimateGroupLimit || headerSlot+header.GroupMemberIds.Count>=items.Count)return null;
        var ids=header.GroupMemberIds.ToArray();var sources=new EstimateRow[ids.Length];
        if(ids.Distinct().Count()!=ids.Length || !ids.Contains(row.Id) || !ReferenceEquals(items[position],row))return null;
        for(int i=0;i<ids.Length;i++)
        {
            var id=ids[i];
            if(id is <=0 or >int.MaxValue || items[headerSlot+i+1] is not EditableEstimateRow
                {IsGroup:false,IsVirtual:false,IsSystem:false,IsSub:false,IsAreaSummary:false,OutOfKp:false,DisplayIndentLevel:1,Source.ParentPositionId:null} member ||
                member.Id!=id || !ReferenceEquals(RowViewIndex.MountedPosition((int)id),member) || EstimateGroupFifoKey(member)!=key ||
                !identity.Rows.TryGetValue(id,out var native) || native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} || identity.HasChildren(id) ||
                native.System!=member.Source.SystemId || !native.Name.MatchesNative(member.Source.Name) || !native.Unit.MatchesNative(member.Source.Unit))return null;
            sources[i]=member.Source;
        }
        return new(header,header.Source,headerSlot,ids,sources);
    }

    private bool CompanyExpandedEstimateGroupCurrent(CompanyExpandedEstimateGroup group)
    {
        var items=EstimateGrid.Items;
        return (uint)group.Slot<(uint)items.Count && ReferenceEquals(items[group.Slot],group.Header) &&
            ReferenceEquals(group.Header.Source,group.HeaderSource) && !group.Header.IsCollapsed && group.Header.GroupMemberIds.SequenceEqual(group.Ids) &&
            group.Slot+group.Ids.Length<items.Count && CompanyEstimateGroupSourcesCurrent(group.Ids,group.Sources) &&
            group.Ids.Select((id,i)=>items[group.Slot+i+1] is EditableEstimateRow {DisplayIndentLevel:1} member && member.Id==id &&
                ReferenceEquals(member.Source,group.Sources[i])).All(x=>x);
    }

    // The existing one-row financial projector and grouping arithmetic own
    // the exact visible header after one distinct physical reservation. Plan
    // does not change contractual money, but the common/mixed plan text must
    // still follow the native postimage rather than a formatted input string.
    private static EstimateGroups.Group? ProjectCompanyExpandedEstimateGroup(EstimateDocument document,
        CompanyExpandedEstimateGroup group,EstimateRow row,SqlFinancialGraphCommand.FinancialRootSeries.Reservation ticket)
    {
        try
        {
            if(ticket.Position!=row.Id || ticket.Previous is not null || ticket.Label is not null ||
                ticket.Field is not ("qty" or "price" or "purchase_price") || !group.Sources.Any(source=>ReferenceEquals(source,row)))return null;
            EstimateRow? after;
            if(ticket.Field=="purchase_price")
            {
                var before=ticket.Before.Plan.Price;var next=ticket.After.Plan.Price;
                if(ticket.Change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,"purchase_price") ||
                    !ticket.Change.Expected.Equals(before) || !ticket.Change.Desired.Equals(next) ||
                    (before.Value is null ? row.PurchasePrice is not null : before.Value is not double old || !double.IsFinite(old) ||
                        old<0d || old>(double)NumberText.MaxNumber || row.PurchasePrice!=Money.FromDouble(old)) ||
                    !row.MatchesNativeNumber("purchase_price",before) || next.Value is not (null or double) ||
                    next.Value is double raw && (!double.IsFinite(raw) || raw<0d || raw>(double)NumberText.MaxNumber))return null;
                after=row with {PurchasePrice=next.Value is double value?Money.FromDouble(value):null,
                    Formulas=ticket.After.Plan.Formulas.Value as string??""};
            }
            else after=EstimateEditPreview.LiteralRootMoney(document,row,new(row.Id,ticket.Field,ticket.Input){FinancialReservation=ticket});
            if(after is null)return null;
            var members=group.Sources.Select(source=>ReferenceEquals(source,row)?after:source).ToArray();
            return EstimateGroups.Prepare(members).Groups is [var projected] && projected.Key==group.Header.GroupKey &&
                projected.Members.Select(member=>(long)member.Id).SequenceEqual(group.Ids)?projected:null;
        }
        catch(Exception ex) when(ex is ArgumentException or System.IO.InvalidDataException or OverflowException){return null;}
    }

    private Action<PendingCellOutcome>? PaintCompanyExpandedEstimateGroup(CompanyExpandedEstimateGroup group,
        EstimateGroups.Group projected,string field,Func<bool> current)
    {
        if(!current())return null;
        var header=group.Header;
        var number=field switch {"qty"=>projected.Quantity,"price"=>projected.CommonPrice,"purchase_price"=>projected.CommonPurchase,_=>null};
        var text=field=="qty"?EstimateVisualPolicy.Quantity(projected.Quantity):
            field=="price" && projected.CommonPrice is null || field=="purchase_price" && projected.MixedPurchase ? "разные" : GroupRateDisplayText(field,number);
        // This is the actual Enter forecast, retained by the existing queue
        // callback until the native receipt or a definitive refusal arrives.
        _scopedEstimateGroupPreviewRows.Add(header);
        var settle=header.BeginNumericPreview(field,text,number);
        if(!current())
        {
            NotifyPendingCellOutcome(settle,PendingCellOutcome.Rejected);
            _scopedEstimateGroupPreviewRows.Remove(header);return null;
        }
        header.SetEditAmountPreview(false,projected.Amount);
        return outcome=>
        {
            NotifyPendingCellOutcome(settle,outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
            if(outcome!=PendingCellOutcome.Confirmed)
            {
                _scopedEstimateGroupPreviewRows.Remove(header);
                header.SetEditAmountPreview(false);
            }
        };
    }

    // While an actual company group lane owns КП, a distinct true physical
    // must use the very same immutable physical FinancialRootSeries operand
    // as the ordinary editor. The private cell here pins only the input text;
    // it never becomes a group numeric writer or a published scoped original.
    private (ScopedFinancialBasis Financial,ScopedCells Numbers,EstimateRow[] Sources,decimal? Amount)? CompanyEstimateGroupScalarNative(
        EditableEstimateRow row,string? field,bool readingOwn=false)
    {
        if(row.IsGroup || field is not ("qty" or "price" or "purchase_price" or "work_price") ||
            _scopedCellBurst?.GroupLane is not {Mode:"estimate"} ||
            CompanyEstimateGroupContext(row,field,readingOwn) is not {} context ||
            !FinancialRootNumericDisplayReady(row,field,context.Financial,allowExpandedGroupMember:row.DisplayIndentLevel==1) ||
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
        var expanded=row.DisplayIndentLevel==1?CaptureCompanyExpandedEstimateGroup(row,burst.Document,opening.Identity):null;
        var projected=expanded is not null?ProjectCompanyExpandedEstimateGroup(burst.Document,expanded,row.Source,ticket!):null;
        if(row.DisplayIndentLevel==1 && (expanded is null || projected is null))return false;
        bool Owner()=>ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(lane,burst.GroupLane) && lane.Owner() &&
            CompanyEstimateGroupOpeningCurrent(opening) && ReferenceEquals(financial,_scopedEstimateFinancial) &&
            FinancialBasisCurrent(financial,burst.Cursor) && nonce==burst.Nonce &&
            (expanded is null || CompanyExpandedEstimateGroupCurrent(expanded));
        if(!Owner() || ownerBeforeAdmission?.Invoke()==false)return false;
        var reservation=new CostGroupReservation(null,[id],numbers,field,input,row,_cellRecovery.Begin([id],field,input,row.Source.Name))
            {FinancialBasis=financial,FinancialReservation=ticket};
        Action<PendingCellOutcome>? Entered()
        {
            var child=BeginScopedPricePreview(row,field,input,nativeChange:ticket.Change);
            if(expanded is null || child is null)return child;
            var header=PaintCompanyExpandedEstimateGroup(expanded,projected!,field,Owner);
            if(header is null)
            {NotifyPendingCellOutcome(child,PendingCellOutcome.Rejected);return null;}
            return outcome=>{NotifyPendingCellOutcome(child,outcome);NotifyPendingCellOutcome(header,outcome);};
        }
        return QueueCostGroup(burst,reservation,row.Source.Name,Owner,Owner,
            Entered,prepare:null,onReserved:onReserved,
            companyNumberPaint:(prepared,current)=>
            {
                if(!current() || !ReferenceEquals(reservation.Prepared,prepared) ||
                    burst.Accepted.LastOrDefault() is not {} accepted || !ReferenceEquals(accepted.Command,prepared) ||
                    prepared.Adapter is not SqlFinancialGraphCommand writer ||
                    !series.OwnsCommand(writer,financial.Original,id,field,ticket))return null;
                TrackGroupMoneyEdit([id],field,input,strictPrepared:true,financialReservation:ticket);
                // The exact expanded child and header have already been
                // painted together. The common queue retains that callback.
                return expanded is null && current()?BeginScopedPricePreview(row,field,input,nativeChange:ticket.Change):null;
            },retainCompanyEntered:expanded is not null);
    }
}
