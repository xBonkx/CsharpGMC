using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Pure display-only projection of an ordered series of cell edits and
/// local insertion drafts. Confirmed rows/revision and SQL guards remain authoritative.</summary>
public static class EstimateEditPreview
{
    public sealed record Edit(int PositionId, string Field, string Input)
    {
        // Display-only witness attached by the actual financial FIFO reservation.
        // The conventional full preview can still use Input; no write/Undo
        // original is ever inferred from this projected document.
        internal SqlFinancialGraphCommand.FinancialRootSeries.Reservation? FinancialReservation { get; init; }
        // The linked FIFO supplies the actual already validated native literal,
        // only for its sealed addressed-only (no stage/copy effects) capability.
        internal LinkedPriceMoney? LinkedPrice { get; init; }
        internal PreparedNumberMoney? PreparedNumber { get; init; }

        // Display-only preimage proof. A native row already published with its
        // raw sale operands is immutable; only its exact DTO, row and typed
        // command references can reuse this check. Copies with a new edit,
        // predecessor, source or row fall back to the original validation.
        private sealed record BeforeProof(EstimateDocument Source,EstimateRow Row,PreparedNumberMoney Native,
            int Position,string Field,string Input,Totals.NativeClientValues Raw);
        private BeforeProof? Before {get;init;}

        internal Edit? BindPreparedBefore(EstimateDocument source,EstimateRow row,PreparedNumberMoney? previous=null)
        {
            if(PreparedNumber is not {} native || !native.MatchesBefore(source,row,previous))return null;
            if(previous is not null || source.Locked || source.MoneyFromStages || source.RoundRows is null ||
                Field is not ("qty" or "price") || PositionId!=row.Id || native.Change.Target.Field!=Field ||
                native.Identity is not {Schema32Fixture:true,EstimateScalarOnly:false,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                native.Graph is not null || native.Formula.Expected.Value is not null || native.Formula.Desired.Value is not null ||
                row.NativeReadValues is not {} raw || (uint)row.SortKey>=source.Rows.Count || !ReferenceEquals(source.Rows[row.SortKey],row))return this;
            return this with {Before=new(source,row,native,PositionId,Field,Input,raw)};
        }

        internal bool HasCurrentPreparedBefore(EstimateDocument source,EstimateRow row,PreparedNumberMoney? previous=null) =>
            previous is null && Before is {} proof && ReferenceEquals(proof.Source,source) && ReferenceEquals(proof.Row,row) &&
            ReferenceEquals(proof.Native,PreparedNumber) && proof.Position==PositionId && row.Id==PositionId && proof.Field==Field && proof.Input==Input &&
            row.NativeReadValues==proof.Raw && (uint)row.SortKey<source.Rows.Count && ReferenceEquals(source.Rows[row.SortKey],row);

        internal bool MatchesPreparedBefore(EstimateDocument source,EstimateRow row,PreparedNumberMoney? previous=null) =>
            PreparedNumber is {} native && (HasCurrentPreparedBefore(source,row,previous) || native.MatchesBefore(source,row,previous));

        // Already checked addressed operand from the common cost-view parent
        // projection. It is not a writer or SQL readback authority.
        internal SqlWriteChange? NativeChange { get; init; }
    }

    internal sealed record LinkedPriceMoney(SqlFinancialGraphOriginal Original,
        SqlFinancialGraphCommand.LinkedLiteralPriceSeries? Series,EstimateRow Row,string Input,SqlWriteChange Change)
    {
        internal SqlEstimateIdentityCommand.LinkedQuantitySeries? QuantitySeries {get;init;}
        internal bool IsHistorical=>Series?.IsHistorical==true;
    }

    // Immutable admitted native change; expected bits are compared against the
    // original physical row or the preceding own native change, never its label.
    internal sealed record PreparedNumberMoney(SqlNoteWriteBaseline? Identity,SqlWriteChange Change,SqlWriteChange Formula)
    {
        internal SqlFinancialGraphOriginal? Graph { get; init; }
        internal bool MatchesBefore(EstimateDocument source,EstimateRow row,PreparedNumberMoney? previous=null,bool componentDisplayOnly=false)
        {
            var field=Change.Target.Field;
            // Exclusive graph groups have no provisional predecessor; the existing
            // plain FIFO still uses its separately frozen oldest native pair.
            if(Identity is {} identity)
            {
                if(Graph is not null || source.ContractId!=identity.ContractId || row.Id!=identity.PositionId || row.SystemId!=identity.SystemId ||
                    row.Name!=(identity.Name.Value as string) || row.Unit!=(identity.Unit.Value as string))return false;
            }
            else if(Graph is not {} graph || previous is not null ||
                !SqlFinancialGraphCommand.MatchesEstimateGroupPosition(graph,source,row,Change))return false;
            else
            {
                bool SameRaw(string operand)=>graph.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,operand),out var value) &&
                    row.MatchesNativeNumber(operand,value);
                if(!SameRaw("qty") || !SameRaw("price") || !SameRaw("work_price"))return false;
            }
            if(componentDisplayOnly && (field!="qty" || previous is not null || Identity is not {ComponentNumeric:true,ParentId:>0} child ||
                !row.IsSub || (long?)row.ParentPositionId!=child.ParentId || row.NativeReadValues is null ||
                row.SortKey<0 || row.SortKey>=source.Rows.Count || !ReferenceEquals(source.Rows[row.SortKey],row)))return false;
            if(row.IsSystem || !componentDisplayOnly && (row.IsSub || row.ParentPositionId is not null) || row.OutOfKp || row.IsAreaSummary ||
                Change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,field) ||
                Formula.Target!=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,"formula_"+field) ||
                !ReaderNumber(Change.Expected,out var old) || !ReaderNumber(Change.Desired,out _)) return false;
            if(previous is not null)return previous.Change.Target==Change.Target &&
                previous.Identity is {} priorIdentity && Identity is {} currentIdentity &&
                SqlPlainPositionRead.SameIdentity(priorIdentity,currentIdentity) && previous.Change.Desired.Equals(Change.Expected) &&
                previous.Formula.Desired.Equals(Formula.Expected);
            decimal? shown=field switch {"qty"=>row.Qty,"price"=>row.Price,"work_price"=>row.WorkPrice,"purchase_price"=>row.PurchasePrice,_=>null};
            if(shown!=(Change.Expected.Value is null && field is ("work_price" or "purchase_price") ? null : old) ||
                !row.MatchesNativeNumber(field,Change.Expected))return false;
            try { return SqlFormulaKeyEvidence.Read(SqlWriteValue.From(row.Formulas),field).Equals(Formula.Expected); }
            catch(InvalidDataException) { return false; }
        }
    }

    public static bool AffectsMoney(string field) =>
        field is not ("note" or "basis" or "purchase_price");

    public static EstimateDocument? TryCreate(EstimateDocument source, IReadOnlyList<Edit> edits) =>
        TryCreate(source, Array.Empty<EstimateRow>(), edits);

    public static EstimateDocument? TryCreate(EstimateDocument source,
        IReadOnlyList<EstimateRow> drafts, IReadOnlyList<Edit> edits,
        IReadOnlySet<int>? deletedDraftIds = null, CancellationToken token = default) =>
        TryCreateCore(source, drafts, edits, deletedDraftIds, token, null);

    // Private to the checked Materials component-quantity projection. Normal estimate edits,
    // groups, drafts and writes cannot opt into dependent existing positions.
    internal static EstimateDocument? TryComponentQuantity(EstimateDocument source, Edit quantity,
        int parent, CancellationToken token) => TryComponentQuantities(source, [quantity],
            new Dictionary<int, int> { [quantity.PositionId] = parent }, token);

    internal static EstimateDocument? TryComponentQuantities(EstimateDocument source, IReadOnlyList<Edit> edits,
        IReadOnlyDictionary<int, int> owners, CancellationToken token, Edit? independentSale = null)
    {
        if (edits.Count != owners.Count || edits.Count is < 1 or > 10_000 ||
            edits.Any(e => e.Field != "qty" || e.PositionId <= 0)) return null;
        if (independentSale is null) return TryCreateCore(source, [], edits, null, token, owners);
        if (edits is not [var qty] || independentSale.Field != "price" || independentSale.PositionId <= 0 ||
            !owners.TryGetValue(qty.PositionId,out var parent) || independentSale.PositionId == parent ||
            independentSale.PositionId == qty.PositionId) return null;
        return TryCreateCore(source, [], [qty, independentSale], null, token, owners, independentSale.PositionId);
    }

    // Prepared sale prices may affect a fixed, section, position-based or unchanged percentage SMR article.
    // Validate the OLD header first; apply its exact SQL postimage only in the final calculation.
    internal static EstimateDocument? TrySmrPriceDiscount(EstimateDocument source,IReadOnlyList<Edit> edits,decimal? fixedSmr) =>
        ((source.SmrMode=="sum" || source.SmrMode=="systems" && source.RoundRows==true) &&
         fixedSmr is >=0m && edits.All(e=>e.Field=="price") ||
         source.SmrMode=="pos" && fixedSmr is null && edits.All(e=>e.Field is "price" or "work_price") ||
         source.SmrMode=="percent" && source.RoundRows==true && fixedSmr is null && edits.All(e=>e.Field=="price")) ?
            TryCreateCore(source,[],edits,null,default,null,fixedSmr:fixedSmr,smrDiscount:true) : null;

    // Existing ordinary literals and incremental root money use precisely
    // the same native FLOAT-to-reader-decimal normalization.
    private static decimal ReaderNumber(double native)=>Money.FromDouble(native);

    private static bool ReaderNumber(SqlWriteValue? raw,out decimal value)
    {
        value=0m;
        if(raw is null)return false; // an uncaptured operand is NOT a native NULL
        if(raw.Value is null)return true;
        if(raw.Value is not double number || !double.IsFinite(number) || number<0d ||
            number>(double)NumberText.MaxNumber)return false;
        value=ReaderNumber(number);return true;
    }

    // The full fallback and incremental projection must follow the same
    // physical native FIFO prefix. Purchase-only predecessors leave the
    // quantity and sale operands unchanged.
    internal static bool FollowsNativeReservation(SqlFinancialGraphCommand.FinancialRootSeries.Reservation reservation,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? latest)
    {
        var previous=reservation.Previous;
        while(previous is {Field:"purchase_price"})previous=previous.Previous;
        return ReferenceEquals(previous,latest) && (previous is null ||
            Equals(previous.After.Quantity,reservation.Before.Quantity) &&
            previous.After.Sale.Price.Equals(reservation.Before.Sale.Price) &&
            Equals(previous.After.WorkPrice,reservation.Before.WorkPrice));
    }

    internal static EstimateRow? LiteralRootMoney(EstimateDocument source,EstimateRow row,Edit edit)
    {
        if(edit.PositionId!=row.Id||edit.Field is not ("qty" or "price" or "work_price")||row.Id<=0||row.IsSystem||row.IsSub||
            row.ParentPositionId is not null||row.OutOfKp||row.IsAreaSummary)return null;
        if(edit.LinkedPrice is {} linked)
        {
            // No general MoneyFromStages relaxation: only the exact root
            // pinned by the addressed-only linked series, with the reserved
            // writer's already validated native old/new amount. This projects
            // the PARENT estimate only; it is not stage allocation evidence.
            if(linked.QuantitySeries is {} quantitySeries)
            {
                if(linked.Series is not null || !source.MoneyFromStages || edit.FinancialReservation is not null ||
                    edit.PreparedNumber is not null || edit.Field!="qty" || edit.Input!=linked.Input || !ReferenceEquals(linked.Row,row) ||
                    !quantitySeries.MatchesDisplayChange(linked.Original,source,row,edit.Input,linked.Change) ||
                    !ReaderNumber(linked.Change.Desired,out var quantity))return null;
                return row with {Qty=quantity,Amount=Money.Amount(quantity,row.Price)};
            }
            if(linked.Series is null)return null;
            var target=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,"price");
            if(source.MoneyFromStages==linked.Series.IsHistorical||edit.FinancialReservation is not null||edit.Field!="price"||
                edit.Input!=linked.Input||!ReferenceEquals(linked.Row,row)||!linked.Series.RootOnlyPrice||
                !linked.Series.CanReserve(linked.Original,source,row)||linked.Change.Target!=target||
                !linked.Original.Graph.Cells.TryGetValue(target,out var old)||!old.Equals(linked.Change.Expected)||
                old.Equals(linked.Change.Desired)||linked.Change.Desired.Value is not double||
                !ReaderNumber(old,out var oldPrice)||row.Price!=oldPrice||
                !ReaderNumber(linked.Change.Desired,out var price))return null;
            if(row.NativeReadValues is {} raw && (!raw.MatchesSaleBefore("price",old) ||
                !linked.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"qty"),out var rawQty) ||
                !raw.MatchesSaleBefore("qty",rawQty)))return null;
            return row with {Price=price,Amount=Money.Amount(row.Qty,price)};
        }
        if(source.MoneyFromStages)return null;
        if(edit.FinancialReservation is {} reservation)
        {
            // The caller pins the sealed reservation from the existing FIFO.
            // Compare against this projection's preceding row, never the
            // original after a previous edit of the same physical position.
            // Purchase-only predecessors leave these two native operands intact.
            var before=reservation.Before;var after=reservation.After;
            if(reservation.Position!=row.Id||reservation.Field!=edit.Field||reservation.Input!=edit.Input||
                before.PositionId!=row.Id||after.PositionId!=row.Id||
                reservation.Change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,edit.Field)||
                !ReaderNumber(before.Quantity,out var oldQty)||!ReaderNumber(before.Sale.Price,out var oldPrice)||
                !ReaderNumber(after.Quantity,out var qty)||!ReaderNumber(after.Sale.Price,out var price)||
                row.Qty!=oldQty||row.Price!=oldPrice)return null;
            if(row.NativeReadValues is {} raw && (!raw.MatchesSaleBefore("qty",before.Quantity!) ||
                !raw.MatchesSaleBefore("price",before.Sale.Price)))return null;
            if(edit.Field=="work_price")
            {
                if(source.SmrMode!="pos" || before.WorkPrice is not {} oldWork || after.WorkPrice is not {} newWork ||
                    !ReaderNumber(oldWork,out var oldRate) || !ReaderNumber(newWork,out var rate) ||
                    row.WorkPrice!=(oldWork.Value is null?(decimal?)null:oldRate) ||
                    !row.MatchesNativeNumber("work_price",oldWork) ||
                    !reservation.Change.Expected.Equals(oldWork) || !reservation.Change.Desired.Equals(newWork) ||
                    !Equals(before.Quantity,after.Quantity) || !before.Sale.Price.Equals(after.Sale.Price))return null;
                return row with {WorkPrice=newWork.Value is null?null:rate,Formulas=after.Plan.Formulas.Value as string??""};
            }
            var oldAmount=edit.Field=="qty"?before.Quantity:before.Sale.Price;
            var newAmount=edit.Field=="qty"?after.Quantity:after.Sale.Price;
            if(!reservation.Change.Expected.Equals(oldAmount)||!reservation.Change.Desired.Equals(newAmount)||
                (edit.Field=="qty"?!before.Sale.Price.Equals(after.Sale.Price):!before.Quantity!.Equals(after.Quantity)))return null;
            return row with {Qty=qty,Price=price,Amount=Money.Amount(qty,price),Formulas=after.Plan.Formulas.Value as string??""};
        }
        // The pure literal route uses the existing checked reader normalization.
        // App financial-root projections supply the actual reservation instead.
        if(edit.Field=="work_price"||string.IsNullOrWhiteSpace(edit.Input)||edit.Input.TrimStart().StartsWith('=')||
            NumberText.FormulaText(edit.Input) is not null||
            SqlServerDatabase.ValidateCellInput(edit.Field,edit.Input,out _,out _,out var value) is not null||
            value is not decimal parsed||parsed<0m)return null;
        var number=ReaderNumber((double)parsed);
        var result=edit.Field=="qty"?row with {Qty=number}:row with {Price=number};
        return result with {Amount=Money.Amount(result.Qty,result.Price)};
    }

    // Apply the exact already prepared scalar once. The full planner and
    // certified ordinary distinct-root accumulator share native decoding and
    // before/after validation; neither reparses the displayed literal.
    internal static EstimateRow? ApplyPreparedMoney(EstimateDocument source,EstimateRow original,EstimateRow row,
        Edit edit,PreparedNumberMoney? previous)
    {
        if(edit.PreparedNumber is not {} native || edit.PositionId!=row.Id || original.Id!=row.Id ||
            edit.Field!=native.Change.Target.Field || !edit.MatchesPreparedBefore(source,original,previous) ||
            !ReaderNumber(native.Change.Desired,out var number) || edit.Field is not ("qty" or "price" or "work_price"))return null;
        var next=edit.Field switch
        {
            "qty"=>row with {Qty=number},"price"=>row with {Price=number},
            "work_price"=>row with {WorkPrice=native.Change.Desired.Value is null ? null : number},_=>row
        };
        return next with {Amount=Money.Amount(next.Qty,next.Price)};
    }

    private static EstimateDocument? TryCreateCore(EstimateDocument source, IReadOnlyList<EstimateRow> drafts,
        IReadOnlyList<Edit> edits, IReadOnlySet<int>? deletedDraftIds, CancellationToken token, IReadOnlyDictionary<int, int>? componentParents,
        int? independentSale = null,decimal? fixedSmr = null,bool smrDiscount = false)
    {
        token.ThrowIfCancellationRequested();
        if (source.RoundRows is not bool roundRows || source.MoneyFromStages || source.Locked ||
            drafts.Count > 10_000 || edits.Count > 10_000 ||
            (drafts.Count == 0 && edits.Count == 0 && fixedSmr is null)) return null;
        // Linked literals retain their dedicated addressed owner projection;
        // never reparse a refused linked token as an unrelated plain input.
        if(edits.Any(e=>e.LinkedPrice is not null))return null;
        var nativeLatest=edits.Any(e=>e.FinancialReservation is not null)
            ? new Dictionary<int,SqlFinancialGraphCommand.FinancialRootSeries.Reservation>() : null;
        if(nativeLatest is not null && (drafts.Count!=0 || deletedDraftIds?.Count>0 || componentParents is not null || smrDiscount))return null;
        var preparedLatest=edits.Any(e=>e.PreparedNumber is not null)
            ? new Dictionary<(int,string),PreparedNumberMoney>() : null;
        if(preparedLatest is not null && (componentParents is not null || smrDiscount))return null;
        var preparedIds=preparedLatest is null ? null : edits.Where(e=>e.PreparedNumber is not null).Select(e=>e.PositionId).ToHashSet();
        // A proven ordinary group and an independent physical financial
        // reservation can share the canonical display fold, not each other's
        // raw witness. Only disjoint physical IDs with both real typed roles
        // are admitted; neither parser supplies the other command's original.
        if(nativeLatest is not null && preparedIds is not null &&
            edits.Any(e=>e.FinancialReservation is not null?e.PreparedNumber is not null || preparedIds.Contains(e.PositionId):
                e.PreparedNumber is null))return null;
        var rawTargets=edits.Any(edit=>edit.NativeChange is not null) ? new HashSet<(int,string)>() : null;
        if(rawTargets is not null && (nativeLatest is not null || preparedLatest is not null || smrDiscount || drafts.Count!=0))return null;
        var positions = new List<EstimateRow>();
        var systems = new List<EstimateRow>();
        foreach (var row in source.Rows)
        {
            token.ThrowIfCancellationRequested();
            if(row.IsSystem)systems.Add(row);
            else
            {
                if(!EstimateDeletePreview.MatchesPositionSlot(source,row,positions.Count))return null;
                positions.Add(row);
            }
        }
        if (positions.Count != source.Totals.Positions || positions.Count != source.Positions ||
            systems.Count != source.Systems) return null;
        var systemIds = new HashSet<int>();
        foreach (var system in systems)
        {
            token.ThrowIfCancellationRequested();
            if (!systemIds.Add(system.SystemId)) return null;
        }
        if(systems.Any(system=>!EstimateDeletePreview.HasKnownSectionParent(system,systemIds.Contains)))return null;
        var byId = new Dictionary<int, EstimateRow>(positions.Count);
        foreach (var row in positions)
        {
            token.ThrowIfCancellationRequested();
            if (row.Id <= 0 || !systemIds.Contains(row.SystemId) || !byId.TryAdd(row.Id, row)) return null;
        }

        var originals=preparedLatest is null && rawTargets is null ? null : new Dictionary<int,EstimateRow>(byId);
        try
        {
            // Validate confirmed money independently of all local drafts.
            if (!EstimateDeletePreview.MatchesMoneyBasis(source, positions, systems, roundRows, token, smrDiscount)) return null;
            foreach (var draft in drafts)
            {
                token.ThrowIfCancellationRequested();
                if (draft.IsSystem || draft.Id >= 0 || !systemIds.Contains(draft.SystemId) ||
                    draft.IsAreaSummary || draft.OutOfKp || draft.Qty < 0 || draft.Price < 0 ||
                    draft.WorkPrice < 0 || draft.IsSub != draft.ParentPositionId.HasValue)
                    return null;
                // SQL stores FLOAT. Use the same round trip as the reader.
                var row = draft with
                {
                    Qty = (decimal)(double)draft.Qty,
                    Price = (decimal)(double)draft.Price,
                    WorkPrice = draft.WorkPrice is decimal work ? (decimal)(double)work : null
                };
                row = row with { Amount = Money.Amount(row.Qty, row.Price) };
                if (!byId.TryAdd(row.Id, row)) return null;
            }
            // Validate parent ownership after all drafts are indexed, independent
            // of visual order. A dependent area row needs authoritative SQL.
            foreach (var draft in drafts)
            {
                token.ThrowIfCancellationRequested();
                if (draft.ParentPositionId is int parent &&
                    (!byId.TryGetValue(parent, out var owner) || owner.IsSub ||
                     owner.IsAreaSummary || owner.OutOfKp || owner.SystemId != draft.SystemId))
                    return null;
            }

            foreach (var edit in edits)
            {
                token.ThrowIfCancellationRequested();
                if (!byId.TryGetValue(edit.PositionId, out var row))return null;
                if(preparedLatest is not null && preparedIds!.Contains(edit.PositionId))
                {
                    if(!AffectsMoney(edit.Field))continue;
                    if(edit.PreparedNumber is not {} native || ApplyPreparedMoney(source,originals![row.Id],row,edit,
                        preparedLatest.GetValueOrDefault((row.Id,edit.Field))) is not {} applied)return null;
                    // Retain the actual raw pair separately for the next own edit.
                    preparedLatest[(row.Id,edit.Field)]=native;
                    byId[row.Id]=applied;
                    continue;
                }
                decimal? value;string trimmed="";
                if(edit.NativeChange is {} raw)
                {
                    if(rawTargets is null || row.Id<=0 || edit.Field is not ("qty" or "price") ||
                        raw.Target!=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,edit.Field) || !rawTargets.Add((row.Id,edit.Field)) ||
                        !ReaderNumber(raw.Expected,out var old) || !ReaderNumber(raw.Desired,out var decoded) ||
                        (edit.Field=="qty"?row.Qty:row.Price)!=old || !originals![row.Id].MatchesNativeNumber(edit.Field,raw.Expected))return null;
                    value=decoded;
                }
                else
                {
                    if(rawTargets is not null && edit.Field is ("qty" or "price" or "work_price"))return null;
                    if(SqlServerDatabase.ValidateCellInput(edit.Field,edit.Input,out _,out trimmed,out value) is not null)return null;
                }
                if (!AffectsMoney(edit.Field)) continue;
                if(nativeLatest is not null)
                {
                    if(edit.FinancialReservation is not {} reservation || !FollowsNativeReservation(reservation,nativeLatest.GetValueOrDefault(row.Id)) ||
                        LiteralRootMoney(source,row,edit) is not {} nativeRow)return null;
                    nativeLatest[row.Id]=reservation;
                    byId[row.Id]=nativeRow;
                    continue;
                }
                // Default to rejecting dependent existing rows. Only the checked Materials
                // path supplies a parent, and only for a quantity on that exact direct child.
                if (row.IsAreaSummary) return null;
                if (row.Id == independentSale && (row.IsSub || row.ParentPositionId is not null || row.OutOfKp || edit.Field != "price")) return null;
                if (componentParents is not null && row.Id != independentSale)
                {
                    if (!componentParents.TryGetValue(row.Id, out var parentId) || !row.IsSub ||
                        row.ParentPositionId != parentId || row.OutOfKp || edit.Field != "qty" ||
                        !byId.TryGetValue(parentId, out var owner) || owner.IsSub || owner.ParentPositionId is not null ||
                        owner.IsAreaSummary || owner.OutOfKp || owner.SystemId != row.SystemId) return null;
                }
                else if (row.Id > 0 && (row.IsSub || row.ParentPositionId is not null)) return null;
                if (edit.Field is "name" or "unit")
                {
                    row = edit.Field == "name" ? row with { Name = trimmed } : row with { Unit = trimmed };
                }
                else
                {
                    if (edit.Field is not ("qty" or "price" or "work_price")) return null;
                    if (row.IsSub && edit.Field != "qty") return null;
                    // An addressed cost-view operand is already decoded from
                    // the native desired FLOAT by the shared reader policy.
                    // Do not format/reparse it (including checked children).
                    var number = edit.NativeChange is not null ? value!.Value :
                        row.Id > 0 && componentParents is null && fixedSmr is null && edit.Field is ("qty" or "price")
                        ? ReaderNumber((double)(value??0m)) : (decimal)(double)(value??0m);
                    row = edit.Field switch
                    {
                        "qty" => row with { Qty = number },
                        "price" => row with { Price = number },
                        _ => row with { WorkPrice = number }
                    };
                }
                byId[row.Id] = row with { Amount = Money.Amount(row.Qty, row.Price) };
            }
            if (deletedDraftIds is not null &&
                (deletedDraftIds.Any(id => id >= 0 || !byId.ContainsKey(id)) ||
                 drafts.Any(row => row.ParentPositionId is int parent &&
                    deletedDraftIds.Contains(parent) && !deletedDraftIds.Contains(row.Id)))) return null;
            // This order is for financial aggregation only. Never publish it
            // as a structural row list, export or authoritative readback.
            var projected = new List<EstimateRow>(source.Rows.Count + drafts.Count);
            foreach (var row in source.Rows)
            {
                token.ThrowIfCancellationRequested();
                projected.Add(row.IsSystem ? row : byId[row.Id]);
            }
            foreach (var row in drafts)
            {
                token.ThrowIfCancellationRequested();
                if (deletedDraftIds?.Contains(row.Id) != true) projected.Add(byId[row.Id]);
            }
            if (fixedSmr is decimal next) source=source with {Totals=source.Totals with {Smr=next}};
            var result=EstimateDeletePreview.Calculate(source, projected, roundRows, token);
            return smrDiscount ? result with {Statistics=EstimateReader.Statistics(result.Totals)} : result;
        }
        catch (OverflowException) { return null; }
    }
}
