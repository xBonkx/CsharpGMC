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
        explicitRoundRows is false && contractId>0 && systemId>0 && positionId>0 &&
        rawQty is double qty && rawPrice is double price && Money.TryNativeSaleProduct(qty,price,out var product)
            ? new(contractId,systemId,positionId,qty,price,product) : null;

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

/// <summary>Source ownership is by reference, not record/value equality. A copied projection,
/// a new cursor, or a pending edit cannot reuse a former native witness.</summary>
internal sealed class OrdinarySalePublication<TRow> where TRow:class
{
    private readonly object image, cursor;
    private readonly Dictionary<TRow,OrdinarySaleEvidence> byRow=new(ReferenceEqualityComparer.Instance);
    // Opening proof belongs to the exact DTO, never its record equality or a
    // 'with' projection. A detached row/cursor cannot discover another image.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,OrdinarySalePublication<TRow>> openings=new();
    internal static void RetainOpening(OrdinarySalePublication<TRow> publication) =>
        openings.GetValue(publication.image,_=>publication);
    internal static OrdinarySaleEvidence? OpeningFor(object image,object cursor,TRow? row,bool pending=false) =>
        openings.TryGetValue(image,out var publication)?publication.For(image,cursor,row,pending):null;


    // Actual row formatters take this only from their exact published DTO.
    // The accessor owns the original image, cursor and reference-keyed rows;
    // unrelated clones and synthetic headers cannot discover its evidence.
    internal static Func<TRow,OrdinarySaleEvidence?>? OpeningAccessor(object image) =>
        openings.TryGetValue(image,out var publication)?row=>publication.For(image,publication.cursor,row):null;

    internal OrdinarySalePublication(object image,object cursor,IEnumerable<(TRow Row,OrdinarySaleEvidence Evidence)> proofs)
    {
        ArgumentNullException.ThrowIfNull(image);ArgumentNullException.ThrowIfNull(cursor);
        this.image=image;this.cursor=cursor;
        // A row ID must have a single source inside a single contract and snapshot.
        long? contract=null;
        var ids=new HashSet<long>();
        foreach (var (row,proof) in proofs)
        {
            if (row is null || proof is null || contract.HasValue && contract!=proof.ContractId ||
                !ids.Add(proof.PositionId) || !byRow.TryAdd(row,proof))
            { byRow.Clear(); return; }
            contract=proof.ContractId;
        }
    }

    internal OrdinarySaleEvidence? For(object? currentImage,object? currentCursor,TRow? currentRow,bool pending=false) =>
        !pending && currentRow is not null && ReferenceEquals(image,currentImage) && ReferenceEquals(cursor,currentCursor)
            ? byRow.GetValueOrDefault(currentRow) : null;
}
