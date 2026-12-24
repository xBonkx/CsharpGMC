using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Attach the native operand proof to the SAME immutable financial Snapshot.
    // The existing graph remains available for the established single-input
    // routes when the small independent-root proof cannot be captured.
    private static ScopedFinancialBasis? WithFinancialRootSeries(ScopedFinancialBasis? basis,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? operands,CancellationToken token)
    {
        if(basis is null) return null;
        try
        {
            return basis with {FinancialRoots=operands is null ? null :
                SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis.Original,operands,token)};
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or ArgumentException or OverflowException)
        {return basis with {FinancialRoots=null};}
    }

    private bool FinancialRootBasisCurrent(ScopedFinancialBasis basis,string mode)
    {
        if(mode is not ("estimate" or "materials" or "summary") || !OrdinaryEstimateMoneyOwner ||
            _scopedCursor is not {IsPartial:false} floor || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || identity.Nonce!=_scopedReadNonce ||
            identity.Owner!=basis.Original.Identity || identity.Owner.ContractId!=_contractId ||
            identity.Owner.ObjectId!=_objectId || basis.Original.FixtureNonce!=_scopedReadNonce ||
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            basis.FinancialRoots is null || basis.Cursor.Version!=floor.Version ||
            !basis.Cursor.IsCompletedContinuationOf(floor) ||
            _scopedEstimateFinancial is not {} parent || !FinancialBasisCurrent(parent,floor) ||
            parent.Original.Identity!=basis.Original.Identity || parent.Original.FixtureNonce!=basis.Original.FixtureNonce)
            return false;
        return mode switch
        {
            "estimate"=>ReferenceEquals(basis,_scopedEstimateFinancial) && FinancialBasisCurrent(basis,floor),
            "materials"=>ReferenceEquals(basis,_scopedMaterialsFinancial) && FinancialBasisCurrent(basis,_scopedMaterialsCursor),
            "summary"=>ReferenceEquals(basis,_scopedSummaryFinancial) && FinancialBasisCurrent(basis,_scopedSummaryCursor),
            _=>false
        };
    }

    private bool FinancialRootAvailable(long id,string mode,ScopedFinancialBasis basis,string field) =>
        _visibleEstimateMode==mode && FinancialRootBasisCurrent(basis,mode) &&
        // An older non-FIFO worker may be preparing before it increments its
        // pending SQL count; never reserve ahead of that unadmitted operation.
        (_scopedCellBurst is not null || !_scopedWritePending && _scopedConfirmedReadback is null) &&
        _scopedUnresolved is null && _scopedEstimateIdentity is {} identity && identity.Rows.TryGetValue(id,out var native) &&
        native is {Parent:null,StageSource:null,SourceOwner:null,Outside:false} &&
        !identity.HasChildren(id) && !SqlEstimateIdentityOriginal.Summary(native) &&
        basis.FinancialRoots!.CanReserve(basis.Original,id,field) &&
        SameFinancialRootNativeParent(basis,id) &&
        CompanyRowAvailable(id,mode,addressed:false,financialRoot:basis);

    // Materials and its parent may be separate Snapshot transactions. A
    // matching watermark alone never substitutes a different native operand.
    private bool SameFinancialRootNativeParent(ScopedFinancialBasis tab,long id)
    {
        if(_scopedEstimateFinancial is not {} parent) return false;
        if(ReferenceEquals(parent,tab)) return true;
        var left=parent.Original.Graph.Cells;
        var right=tab.Original.Graph.Cells;
        foreach(var field in new[]{"system_id","parent_id","stage_src","out_of_kp","name","unit","qty","price","purchase_price","work_price","formulas"})
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
            if(!left.TryGetValue(target,out var value) || !right.TryGetValue(target,out var other) || !value.Equals(other))
                return false;
        }
        return true;
    }

    private bool FinancialRootEditorReady(EditableEstimateRow row,string? field,out ScopedFinancialBasis? basis)
    {
        basis=_scopedEstimateFinancial;
        if(field is not ("price" or "purchase_price" or "qty") || basis is null || _estimate is not {} document ||
            row.IsGroup || row.IsSub || row.IsAreaSummary || row.IsVirtual || row.IsSystem || row.OutOfKp ||
            row.Source.ParentPositionId is not null || !OrdinaryCellMoneyView || !EstimateTablePanel.IsVisible ||
            !RowViewIndex.ByPositionId.TryGetValue(row.Id,out var displayed) || !ReferenceEquals(displayed,row) ||
            _scopedCells?.Numbers.ContainsKey((row.Id,field))==true ||
            field=="qty" && !NeedsIdentityQuantity(row.Id) ||
            !FinancialRootAvailable(row.Id,"estimate",basis,field) ||
            !EstimateEditorPolicy.CellAllowed(field,row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,
                row.IsAreaSummary,document.Locked,document.SmrMode=="pos",document.BasisAllowed,_serverConflict,0))
            return false;
        var graph=basis.Original.Graph.Cells;
        var id=row.Id;
        bool Match(string name,object? value)=>graph.TryGetValue(new(SqlWriteEntity.Position,id,name),out var cell) && cell.MatchesNative(value);
        if (!(Match("unit",row.Source.Unit) || row.Source.Unit.Length==0 && Match("unit",null)) ||
            !Match("name",row.Source.Name) || !Match("system_id",(long)row.Source.SystemId) ||
            !MatchesNumber(field, field=="qty" ? row.Source.Qty : field=="price" ? row.Source.Price : row.Source.PurchasePrice,
                nullIsZero:field!="purchase_price")) return false;
        if(field!="qty")return true;

        // The established quantity editor pinned the complete identity original
        // and logical formula key. The new financial route must start from the
        // identical raw input, not a second version inferred from display text.
        if (_scopedEstimateIdentity is not {} identity || !identity.Rows.TryGetValue(id,out var native) ||
            basis.FinancialRoots is not {} series || !series.Operands.TryGetValue(id,out var operand) ||
            !native.Catalog.Equals(operand.Sale.Identity.CatalogId) ||
            !graph.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var quantity) || !native.Quantity.Equals(quantity) ||
            operand.Quantity?.Equals(quantity)!=true ||
            !graph.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var map) || !native.Formulas.Equals(map) ||
            (map.Value as string??"")!=row.Source.Formulas ||
            !MatchesNumber("price",row.Source.Price,nullIsZero:true) ||
            !MatchesNumber("work_price",row.Source.WorkPrice??0m,nullIsZero:true)) return false;
        try { return row.Source.Amount==Money.Amount(row.Source.Qty,row.Source.Price); }
        catch(OverflowException) { return false; }

        bool MatchesNumber(string name,decimal? shown,bool nullIsZero) =>
            graph.TryGetValue(new(SqlWriteEntity.Position,id,name),out var value) &&
            (value.Value switch
            {
                null => nullIsZero ? shown==0m : shown is null,
                double raw when double.IsFinite(raw) && raw>=0 && raw<=(double)NumberText.MaxNumber => Money.FromDouble(raw)==shown,
                _=>false
            });
    }

    private static bool TryFinancialRootLiteral(ScopedFinancialBasis basis,long id,string field,string input,out SqlWriteChange? change)
    {
        change=null;
        return basis.FinancialRoots?.TryLiteral(basis.Original,id,field,input,out change)==true;
    }

    // Only the actual owner may reserve the physical input. The existing
    // CompanyRows/Preparation owns its place in FIFO before the CPU/SQL work.
    private bool QueueFinancialRoot(object row,long id,string mode,string field,string input,string caption,
        ScopedFinancialBasis basis,Func<bool> owner,Func<Action<PendingCellOutcome>?> preview,
        Func<SqlWritePreparedCommand,Action<PendingCellOutcome>?>? preparedPreview=null) =>
        mode==_visibleEstimateMode && owner() &&
        QueueCompanyRow(row,id,caption,input,basis,null,owner,preview,preparedPreview,financialField:field);

    private bool TrySubmitFinancialRoot(EditableEstimateRow row,string field,string input,Func<bool>? ownerBeforeAdmission,out bool accepted)
    {
        accepted=false;
        if(!FinancialRootEditorReady(row,field,out var basis) || !TryFinancialRootLiteral(basis!,row.Id,field,input,out _))
            return _scopedCellBurst?.FinancialRootBasis is not null;
        accepted=QueueCompanyRow(row,row.Id,row.Source.Name,input,basis,null,
            financialField:field,financialEditorCurrent:ownerBeforeAdmission);
        return true;
    }

    private bool ExactFinancialRootPrefix(ScopedCellBurst burst)
    {
        if(burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            !FinancialRootBasisCurrent(basis,_visibleEstimateMode) || burst.Arrival is not null ||
            !burst.Preparation.IsCompletedSuccessfully || burst.CompanyRows is not {} ids || burst.Pending.Count!=0 ||
            ids.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || ids.Count!=burst.Accepted.Count ||
            ids.Count!=_scopedCellReadbacks.Count || burst.Next!=ids.Count || _scopedCellReadbackEpoch!=burst.Cursor.ProtocolEpoch)
            return false;
        var seen=new HashSet<long>();
        return burst.Accepted.All(a=>ids.Contains(a.Id) && seen.Add(a.Id) && OwnCellReceipt(burst,a) &&
            a.Command.Adapter is SqlFinancialGraphCommand graph && series.OwnsCommand(graph,basis.Original,a.Id,a.Field) &&
            series.OwnsReceipt(graph,a.ConfirmedReceipt!,_scopedSession));
    }

    private bool CanBeginFinancialRootReadback(ScopedCellBurst burst,long id,string mode) =>
        burst.FinancialRootBasis is {} basis && FinancialRootBasisCurrent(basis,mode) &&
        burst.CompanyRows is {} ids && !ids.Contains(id) &&
        (basis.FinancialRoots!.CanReserve(basis.Original,id,"price") ||
            basis.FinancialRoots.CanReserve(basis.Original,id,"purchase_price") || basis.FinancialRoots.CanReserve(basis.Original,id,"qty")) &&
        _inputReadback is {} lease && lease.Mode==mode && ReferenceEquals(lease.Burst,burst) &&
        lease.Count==ids.Count && InputVisitCurrent(lease) && CanContinueInputReadback(lease.Request,lease.Read,burst);

    private bool CanAppendFinancialRootInputs(ScopedCellBurst burst,SqlWritePreparedCommand next,long id,string field) =>
        burst.FinancialRootBasis is {} basis && basis.FinancialRoots is {} series &&
        FinancialRootBasisCurrent(basis,_visibleEstimateMode) && burst.Arrival is null &&
        burst.CompanyRows?.Contains(id)==true && next.Adapter is SqlFinancialGraphCommand command &&
        series.OwnsCommand(command,basis.Original,id,field) &&
        ScopedQueueIntentCurrent(next,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
        burst.Accepted.All(a=>a.Id!=id && a.Command.Intent.OperationId!=next.Intent.OperationId &&
            a.Command.Adapter is SqlFinancialGraphCommand previous && series.OwnsCommand(previous,basis.Original,a.Id,a.Field) &&
            a.Completion.IsCompletedSuccessfully && SqlWriteReceipt.IsConfirmed(_scopedSession,a.Command.Intent,a.Completion.Result.ScopedResult) &&
            series.OwnsReceipt(previous,a.Completion.Result.ScopedResult!.Receipt!,_scopedSession) &&
            !a.Command.DomainScope.ConflictsWith(next.DomainScope)) &&
        (burst.SupersededOwnRead is not {} lease ||
            InputVisitCurrent(lease) && lease.Count>0 && burst.Accepted.Count>=lease.Count &&
            burst.Accepted.Take(lease.Count).All(a=>OwnCellReceipt(burst,a)));

    private bool CanAppendFinancialRootInputs(ScopedCellBurst burst,SqlWritePreparedCommand next)
    {
        var roots=next.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position &&
            c.Target.Field is "price" or "purchase_price" or "qty").ToArray();
        return roots is [var root] && CanAppendFinancialRootInputs(burst,next,root.Target.Id,root.Target.Field);
    }
}
