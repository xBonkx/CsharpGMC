using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>One unrounded sale line from a caller-proved ordinary, literal, unsigned snapshot.
/// A proof of display cents, never a writer, feed fence, section total or financial authority.</summary>
internal sealed class OrdinarySaleEvidence
{
    internal long ContractId { get; }
    internal long SystemId { get; }
    internal long PositionId { get; }
    internal double NativeQty { get; }
    internal double NativePrice { get; }
    private readonly double product;
    internal decimal Amount => Money.NativeSaleCents(product);

    private OrdinarySaleEvidence(long contract,long system,long position,double qty,double price,double product) =>
        (ContractId,SystemId,PositionId,NativeQty,NativePrice,this.product)=(contract,system,position,qty,price,product);

    // Keep on the source row/snapshot which supplied these raw inputs; a replacement
    // or a pending edit has no evidence unless its new pair is independently proven.
    internal static OrdinarySaleEvidence? Capture(long contractId,long systemId,long positionId,
        bool? explicitRoundRows,object? rawQty,object? rawPrice) =>
        explicitRoundRows is false ? CaptureCore(contractId,systemId,positionId,rawQty,rawPrice) : null;

    // Only an active native opening owner proves the tagged absent rule. The
    // older late/explicit-only helper cannot manufacture that qualification.
    internal static OrdinarySaleEvidence? Capture(OrdinarySaleOpeningOwner owner,long systemId,long positionId,
        object? rawQty,object? rawPrice) => owner.Valid ? CaptureCore(owner.ContractId,systemId,positionId,rawQty,rawPrice) : null;

    private static OrdinarySaleEvidence? CaptureCore(long contractId,long systemId,long positionId,object? rawQty,object? rawPrice) =>
        contractId>0 && systemId>0 && positionId>0 && rawQty is double qty && rawPrice is double price &&
        Money.TryNativeSaleProduct(qty,price,out var product) ? new(contractId,systemId,positionId,qty,price,product) : null;

    internal bool MatchesRaw(long contractId,long systemId,long positionId,object? rawQty,object? rawPrice) =>
        ContractId==contractId && SystemId==systemId && PositionId==positionId &&
        rawQty is double qty && BitConverter.DoubleToInt64Bits(qty)==BitConverter.DoubleToInt64Bits(NativeQty) &&
        rawPrice is double price && BitConverter.DoubleToInt64Bits(price)==BitConverter.DoubleToInt64Bits(NativePrice);
}

// Shared nullable native operands from the actual row decoder. Preserve
// record/value equality (used by legacy exports and financial history);
// authoritative readback and native preview compare this exact source instead.
internal readonly struct NativeRowOperands<TRow,TValues> : IEquatable<NativeRowOperands<TRow,TValues>>
    where TRow:class where TValues:struct
{
    private readonly TRow? source;
    private readonly TValues values;
    internal NativeRowOperands(TRow source,TValues values)=>(this.source,this.values)=(source,values);
    internal bool Captured=>source is not null;
    internal TValues? For(TRow owner)=>ReferenceEquals(source,owner)?values:null;
    internal NativeRowOperands<TRow,TValues> Rebind(TRow owner,TRow final)=>For(owner) is {} v ? new(final,v):default;
    public bool Equals(NativeRowOperands<TRow,TValues> other)=>true;
    public override bool Equals(object? other)=>other is NativeRowOperands<TRow,TValues>;
    public override int GetHashCode()=>0;
}

internal readonly struct NativeSaleOperands<TRow> : IEquatable<NativeSaleOperands<TRow>> where TRow:class
{
    private readonly NativeRowOperands<TRow,Totals.NativeClientValues> input;
    internal NativeSaleOperands(TRow source,Totals.NativeClientValues values)=>input=new(source,values);
    private NativeSaleOperands(NativeRowOperands<TRow,Totals.NativeClientValues> input)=>this.input=input;
    internal bool Captured=>input.Captured;
    internal Totals.NativeClientValues? For(TRow owner)=>input.For(owner);
    internal NativeSaleOperands<TRow> Rebind(TRow owner,TRow final)=>new(input.Rebind(owner,final));
    // Only the confirmed, exact own native terminal graph may advance these
    // operands. A pending clone, a rounded equal before-image or a missing
    // pair never becomes a native SQL publication.
    internal NativeSaleOperands<TRow>? AfterConfirmed(TRow owner,TRow final,
        Totals.NativeClientValues before,Totals.NativeClientValues after,decimal qty,decimal price) =>
        !ReferenceEquals(owner,final) && For(owner)==before && after.MatchesSaleDisplay(qty,price)
            ? new NativeSaleOperands<TRow>(final,after) : null;
    internal static NativeSaleOperands<TRow> Capture(TRow owner,object? qty,object? price) =>
        Totals.NativeClientValues.Read(qty,price,null) is {} v ? new(owner,v):default;
    public bool Equals(NativeSaleOperands<TRow> other)=>input.Equals(other.input);
    public override bool Equals(object? other)=>other is NativeSaleOperands<TRow> value && Equals(value);
    public override int GetHashCode()=>input.GetHashCode();
}

// A stamp belongs to the exact opening header from the same native packet.
// A late financial read which supplies individual evidence is not an active
// display publication and cannot opt itself into the row policy.
internal sealed class OrdinarySaleOpeningOwner
{
    internal int ContractId { get; }
    internal long ObjectId { get; }
    internal string Form { get; }
    internal string Nonce { get; }
    internal TagRules.RoundRowsDecision Rule { get; }
    internal TagRules.FormEvidence? TagEvidence { get; }
    internal bool Diagnostic { get; }
    internal bool RequiresExactAbsentTag=>!Diagnostic && Rule.Rule==TagRules.RoundRowsRule.Absent;
    internal bool Valid { get; }

    internal OrdinarySaleOpeningOwner(int contractId,long objectId,string form,string nonce,TagRules.RoundRowsDecision rule,
        TagRules.FormEvidence? tagEvidence=null,bool diagnostic=false)
    {
        (ContractId,ObjectId,Form,Nonce,Rule,TagEvidence,Diagnostic)=(contractId,objectId,form,nonce,rule,tagEvidence,diagnostic);
        // Validate once on the immutable stamp, not again per visible row or
        // keystroke. A missing/malformed raw tag cannot be re-labelled absent.
        Valid=contractId>0 && objectId>0 && SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) &&
            SqlOrdinarySaleOpening.RuleAllowed(form,rule,diagnostic,tagEvidence) &&
            (!RequiresExactAbsentTag || tagEvidence is {Present:true,Raw:{Length:>0} raw} &&
                SqlOrdinarySaleOpening.ReadRule(form,form,raw,oversized:raw.Length>16000)==rule);
    }
}

/// <summary>Display-only native product from an admitted local literal input.
/// Never a native row original, cursor, or confirmed SQL postimage.</summary>
internal sealed record OrdinarySaleForecast(OrdinarySaleEvidence Source,double NativeQty,double NativePrice,double Product,decimal Amount)
{
    // Only the deterministic IEEE product/cents are shared by independent
    // view proofs. Every caller still certifies its own DTO, cursor and raw
    // before-image. The actual command is a weak key, not another pending queue.
    private sealed class Arithmetic(double qty,double price)
    {
        internal bool Matches(double q,double p)=>BitConverter.DoubleToInt64Bits(qty)==BitConverter.DoubleToInt64Bits(q) &&
            BitConverter.DoubleToInt64Bits(price)==BitConverter.DoubleToInt64Bits(p);
        internal readonly Lazy<(double Product,decimal Amount)?> Value=new(()=>(Money.TryNativeSaleProduct(qty,price,out var product)
            ? (product,Money.NativeSaleCents(product)) : null));
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SqlWritePreparedCommand,Arithmetic> calculations=new();
    internal static OrdinarySaleForecast? Create(OrdinarySaleEvidence source,double qty,double price,SqlWritePreparedCommand last)
    {
        var arithmetic=calculations.GetValue(last,_=>new(qty,price));
        if(!arithmetic.Matches(qty,price))arithmetic=new(qty,price);
        return arithmetic.Value.Value is {} raw?new(source,qty,price,raw.Product,raw.Amount):null;
    }
}

/// <summary>Source ownership is by reference, not record/value equality. A copied projection,
/// a new cursor, or a pending edit cannot reuse a former native witness.</summary>
internal sealed class OrdinarySalePublication<TRow> where TRow:class
{
    private readonly object image, cursor;
    private readonly OrdinarySaleOpeningOwner? openingOwner;
    private readonly Dictionary<TRow,OrdinarySaleEvidence> byRow;
    // Opening proof belongs to the exact DTO, never its record equality or a
    // 'with' projection. A detached row/cursor cannot discover another image.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,OrdinarySalePublication<TRow>> openings=new();
    internal static void RetainOpening(OrdinarySalePublication<TRow> publication)
    {
        if(publication.openingOwner is {Valid:true} && publication.byRow.Count!=0)
            openings.GetValue(publication.image,_=>publication);
    }
    internal static OrdinarySaleEvidence? OpeningFor(object image,object cursor,TRow? row,bool pending=false) =>
        openings.TryGetValue(image,out var publication)?publication.For(image,cursor,row,pending):null;
    internal static OrdinarySalePublication<TRow>? OpeningPublicationFor(object image,SqlWriteFeedCursor cursor) =>
        openings.TryGetValue(image,out var publication) && ReferenceEquals(publication.cursor,cursor) ? publication:null;

    // Actual row formatters take this only from their exact published DTO.
    // The accessor owns the original image, cursor and reference-keyed rows;
    // unrelated clones and synthetic headers cannot discover its evidence.
    internal static Func<TRow,OrdinarySaleEvidence?>? OpeningAccessor(object image) =>
        openings.TryGetValue(image,out var publication)?row=>publication.For(image,publication.cursor,row):null;

    internal OrdinarySalePublication(object image,object cursor,IEnumerable<(TRow Row,OrdinarySaleEvidence Evidence)> proofs,
        OrdinarySaleOpeningOwner? openingOwner=null)
    {
        ArgumentNullException.ThrowIfNull(image);ArgumentNullException.ThrowIfNull(cursor);
        this.image=image;this.cursor=cursor;this.openingOwner=openingOwner;
        byRow=new(ReferenceEqualityComparer.Instance);
        // A row ID must have a single source inside a single contract and snapshot.
        long? contract=openingOwner?.ContractId;
        var ids=new HashSet<long>();
        foreach (var (row,proof) in proofs)
        {
            if (row is null || proof is null || contract.HasValue && contract!=proof.ContractId ||
                !ids.Add(proof.PositionId) || !byRow.TryAdd(row,proof))
            { byRow.Clear(); return; }
            contract=proof.ContractId;
        }
    }
    private OrdinarySalePublication(OrdinarySalePublication<TRow> prior,SqlWriteFeedCursor next)
    {image=prior.image;cursor=next;openingOwner=prior.openingOwner;byRow=prior.byRow;}

    internal OrdinarySaleEvidence? For(object? currentImage,object? currentCursor,TRow? currentRow,bool pending=false) =>
        !pending && currentRow is not null && ReferenceEquals(image,currentImage) && ReferenceEquals(cursor,currentCursor)
            ? byRow.GetValueOrDefault(currentRow) : null;

    // Only the already verified Summary opening loan can bind a different
    // cursor object at the exact same complete checkpoint. Keep the old
    // mounted publication/CWT immutable and share its private native rows.
    internal OrdinarySalePublication<TRow>? RebindSameCompletedCheckpoint(object currentImage,SqlWriteFeedCursor next,string nonce) =>
        openingOwner is {Valid:true} owner && owner.Nonce==nonce && ReferenceEquals(image,currentImage) &&
        cursor is SqlWriteFeedCursor prior && next.IsSameCompletedCheckpoint(prior)
            ? ReferenceEquals(prior,next)?this:new(this,next):null;

    private EstimateEditPreview.PreparedNumberMoney? Literal(SqlPurchasePriceKeyCommand writer,SqlWriteFeedCursor floor,long? forecastGroupRow=null)
    {
        if(openingOwner is not {Valid:true} owner || writer.FixtureNonce!=owner.Nonce ||
            writer.Intent.ProtocolEpoch!=floor.ProtocolEpoch ||
            (writer.OrdinarySaleLiteral() ?? (forecastGroupRow is long id?writer.OrderedSummarySaleLiteral(id):null)) is not {} input ||
            input.Identity is not {} identity || identity.ContractId!=owner.ContractId || identity.ObjectId!=owner.ObjectId ||
            identity.ProtocolEpoch!=floor.ProtocolEpoch || !identity.Form.MatchesNative(owner.Form))return null;
        return input;
    }

    private static bool Apply(OrdinarySaleEvidence source,EstimateEditPreview.PreparedNumberMoney input,ref double qty,ref double price)
    {
        if(input.Identity is not {} identity || identity.PositionId!=source.PositionId || identity.SystemId!=source.SystemId ||
            input.Change.Desired.Value is not double desired)return false;
        if(input.Change.Target.Field=="qty")
        {if(!input.Change.Expected.MatchesNative(qty))return false;qty=desired;}
        else if(input.Change.Target.Field=="price")
        {if(!input.Change.Expected.MatchesNative(price))return false;price=desired;}
        else return false;
        return true;
    }

    internal OrdinarySaleForecast? Forecast(object currentImage,SqlWriteFeedCursor floor,TRow row,SqlWritePreparedCommand prepared)=>
        Forecast(currentImage,floor,row,[prepared]);

    internal OrdinarySaleForecast? Forecast(object currentImage,SqlWriteFeedCursor floor,TRow row,IReadOnlyList<SqlWritePreparedCommand> prepared)
    {
        if(floor.IsPartial || For(currentImage,floor,row) is not {} source ||
            prepared.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands)return null;
        var qty=source.NativeQty;var price=source.NativePrice;
        var operations=new HashSet<Guid>();var session=prepared[0].Intent.ClientSessionId;
        foreach(var command in prepared)
        {
            if(command.Adapter is not SqlPurchasePriceKeyCommand writer || !ReferenceEquals(command.Intent,writer.Intent) ||
                command.FixtureNonce!=writer.FixtureNonce || session==Guid.Empty || command.Intent.ClientSessionId!=session ||
                !operations.Add(command.Intent.OperationId) || Literal(writer,floor,source.PositionId) is not {} input ||
                !Apply(source,input,ref qty,ref price))return null;
        }
        return OrdinarySaleForecast.Create(source,qty,price,prepared[^1]);
    }

    // An after-image is not an arbitrary container supplied alongside a
    // convenient row list. Use only its own actual native position sequence;
    // keep the existing ordinary row-rule/lock/domain checks as well.
    private static bool OwnsRows(object currentImage,IReadOnlyList<TRow> rows,OrdinarySaleOpeningOwner owner)=>currentImage switch
    {
        EstimateDocument estimate=>ReferenceEquals(estimate.PositionsInOrder,rows) && estimate.ContractId==owner.ContractId &&
            estimate.Form==owner.Form && estimate.RowRounding==owner.Rule && estimate.RoundRows==false &&
            (!owner.RequiresExactAbsentTag || estimate.FormRuleEvidence==owner.TagEvidence) &&
            !estimate.Locked && !estimate.MoneyFromStages && !estimate.VatTop && estimate.VatRate==0m &&
            estimate.Totals.DiscountPercent==0m && estimate.Totals.DiscountAmount==0m,
        CostMaterialsData materials=>ReferenceEquals(materials.Positions,rows) && !materials.Locked &&
            materials.NativeRowRounding is {} rules && rules.Form==owner.Form && rules.Decision==owner.Rule,
        CostSummaryData summary=>ReferenceEquals(summary.Rows,rows) && summary.DocumentTotals is {Kind:"kp",VatRate:0m,DiscountPercent:0m,DiscountAmount:0m} totals &&
            totals.Id==owner.ContractId && totals.Form==owner.Form && summary.RowRounding==owner.Rule && !summary.RoundClientRows,
        _=>false
    };

    // Caller owns the existing confirmed native readback of these exact
    // ordinary literal commands. This method additionally proves the own
    // receipt window and each terminal raw row before reattaching display
    // evidence. No optimistic row/decimal amount can advance a publication.
    internal OrdinarySalePublication<TRow>? AdvanceConfirmed(object beforeImage,SqlWriteFeedCursor floor,
        object afterImage,SqlWriteFeedCursor terminal,IReadOnlyList<TRow> beforeRows,IReadOnlyList<TRow> afterRows,
        Func<TRow,(long System,long Id,Totals.NativeClientValues? Raw)> read,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes,SqlWriteFeedPage page,Guid session,
        CancellationToken token=default)
    {
        if(openingOwner is not {Valid:true} owner || !ReferenceEquals(image,beforeImage)||!ReferenceEquals(cursor,floor) ||
            ReferenceEquals(beforeImage,afterImage) || !OwnsRows(beforeImage,beforeRows,owner) || !OwnsRows(afterImage,afterRows,owner) ||
            !terminal.IsSameCompletedCheckpoint(page.Cursor) ||
            !terminal.IsCompletedContinuationOf(floor) || beforeRows.Count!=afterRows.Count || session==Guid.Empty ||
            writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            !page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true))return null;
        var changed=new Dictionary<long,List<EstimateEditPreview.PreparedNumberMoney>>();
        foreach(var (adapter,receipt) in writes)
        {
            token.ThrowIfCancellationRequested();
            if(adapter is not SqlPurchasePriceKeyCommand writer || Literal(writer,floor) is not {} input ||
                writer.Intent.ClientSessionId!=session || receipt.ClientSessionId!=session || receipt.GeneratedIdentity is not null ||
                receipt.OperationId!=writer.Intent.OperationId || receipt.RequestFingerprint!=writer.Intent.RequestFingerprint ||
                receipt.Changes.Count!=writer.Intent.Changes.Count || !receipt.Changes.SequenceEqual(writer.Intent.Changes.Select(c=>
                    new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))return null;
            if(!changed.TryGetValue(input.Change.Target.Id,out var sequence))changed.Add(input.Change.Target.Id,sequence=[]);
            sequence.Add(input);
        }
        var items=new List<(TRow,OrdinarySaleEvidence)>(byRow.Count);
        var seen=new HashSet<long>();
        for(int i=0;i<beforeRows.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var beforeRow=beforeRows[i];var afterRow=afterRows[i];var native=read(beforeRow);
            if(native.Id<=0 || !seen.Add(native.Id))return null;
            var prior=byRow.GetValueOrDefault(beforeRow);
            if(!changed.Remove(native.Id,out var series))
            {
                // No borrowed proof for a copied, unrelated or reordered row.
                if(!ReferenceEquals(beforeRow,afterRow))return null;
                if(prior is not null)items.Add((afterRow,prior));
                continue;
            }
            if(prior is null || native.Raw?.SalePair is not {} old ||
                !prior.MatchesRaw(owner.ContractId,native.System,native.Id,old.Qty,old.Price))return null;
            var qty=old.Qty;var price=old.Price;
            foreach(var input in series)if(!Apply(prior,input,ref qty,ref price))return null;
            var next=read(afterRow);
            if(next.Id!=native.Id || next.System!=native.System || next.Raw?.SalePair is not {} actual ||
                BitConverter.DoubleToInt64Bits(qty)!=BitConverter.DoubleToInt64Bits(actual.Qty) ||
                BitConverter.DoubleToInt64Bits(price)!=BitConverter.DoubleToInt64Bits(actual.Price) ||
                OrdinarySaleEvidence.Capture(owner,next.System,next.Id,actual.Qty,actual.Price) is not {} confirmed)return null;
            items.Add((afterRow,confirmed));
        }
        if(changed.Count!=0 || items.Count!=byRow.Count)return null;
        return new(afterImage,terminal,items,owner);
    }
}
