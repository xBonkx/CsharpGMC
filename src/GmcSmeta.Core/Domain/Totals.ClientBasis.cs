using System.Collections.Immutable;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

public static partial class Totals
{
    // The existing monetary projection intentionally rounds SQL FLOAT to a
    // decimal. Keep the actual pair (and native work price) beside it: decimal
    // equality alone cannot prove that an unaddressed operand stayed unchanged.
    internal readonly record struct NativeClientValues(long QtyBits,long PriceBits,long WorkBits)
    {
        // A NaN cannot be an admitted native FLOAT, so reserve one pattern for SQL NULL.
        private const long NullBits=0x7ff8000000000000L;
        internal static bool Bits(object? raw,out long bits)
        {
            bits=NullBits;
            if (raw is null or DBNull) return true;
            if (raw is not double value || !double.IsFinite(value)) return false;
            bits=BitConverter.DoubleToInt64Bits(value);
            return true;
        }
        internal static NativeClientValues? Read(object? qty,object? price,object? work) =>
            Bits(qty,out var q) && Bits(price,out var p) && Bits(work,out var w) ? new(q,p,w) : null;
        internal (double Qty,double Price)? SalePair => QtyBits!=NullBits && PriceBits!=NullBits
            ? (BitConverter.Int64BitsToDouble(QtyBits),BitConverter.Int64BitsToDouble(PriceBits)):null;
        internal bool MatchesSaleDisplay(decimal qty,decimal price)
        {
            static decimal Display(long bits)=>bits==NullBits?0m:Money.FromDouble(BitConverter.Int64BitsToDouble(bits));
            try { return Display(QtyBits)==qty && Display(PriceBits)==price; }
            catch(OverflowException) { return false; }
        }
        internal static NativeClientValues? ReadSale(SqlLinkedFinancialGraph.Snapshot graph,long id) =>
            graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var qty) &&
            graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"price"),out var price)
                ? Read(qty.Value,price.Value,null):null;
        // The caller already proved the exact own receipt window and graph
        // membership. Match the affected operand bits and preserve every
        // unaddressed operand, even where decimal displays happen to agree.
        internal static (NativeClientValues Before,NativeClientValues After)? ReadConfirmedSale(
            SqlLinkedFinancialGraph.Snapshot before,SqlLinkedFinancialGraph.Snapshot after,long id,
            IReadOnlyDictionary<SqlWriteTarget,SqlWriteAppliedChange> receipt)
        {
            if(before.OwnerId!=after.OwnerId || id<=0 || ReadSale(before,id) is not {} old ||
                ReadSale(after,id) is not {} next) return null;
            bool Matches(string field,long a,long b)
            {
                var target=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
                return receipt.TryGetValue(target,out var delta)
                    ? delta.Target==target && old.MatchesSaleBefore(field,delta.Before) &&
                        next.MatchesSaleBefore(field,delta.After)
                    : a==b;
            }
            return Matches("qty",old.QtyBits,next.QtyBits) && Matches("price",old.PriceBits,next.PriceBits)
                ? (old,next):null;
        }
        internal bool MatchesSaleBefore(string field,SqlWriteValue native) => field is not ("qty" or "price") ||
            Bits(native.Value,out var bits) && bits==(field=="qty"?QtyBits:PriceBits);
        // Display-only compatibility can use an older/synthetic projection,
        // but two actual raw pairs must agree bit-for-bit, including SQL NULL.
        internal static bool CompatibleSale(NativeClientValues? a,NativeClientValues? b) =>
            !a.HasValue || !b.HasValue || (a.Value.QtyBits==b.Value.QtyBits && a.Value.PriceBits==b.Value.PriceBits);
        internal bool UnchangedOutside(NativeClientValues after,SqlPositionFeedFields mask) =>
            ((mask & SqlPositionFeedFields.Quantity)!=0 || QtyBits==after.QtyBits) &&
            ((mask & SqlPositionFeedFields.SalePrice)!=0 || PriceBits==after.PriceBits) &&
            ((mask & SqlPositionFeedFields.WorkPrice)!=0 || WorkBits==after.WorkBits);
        internal NativeClientValues? Apply(SqlWriteChange change,ClientRow display)
        {
            if (!Bits(change.Expected.Value,out var expected) || !Bits(change.Desired.Value,out var desired)) return null;
            decimal value;
            try { value=desired==NullBits ? 0m : Money.FromDouble(BitConverter.Int64BitsToDouble(desired)); }
            catch (OverflowException) { return null; }
            return change.Target.Field switch
            {
                "qty" when expected==QtyBits && display.Qty==value => this with { QtyBits=desired },
                "price" when expected==PriceBits && display.Price==value => this with { PriceBits=desired },
                _ => null
            };
        }
    }

    internal readonly record struct ClientRow(long Id, int SystemId, decimal Qty, decimal Price, decimal WorkPrice)
    {
        internal NativeClientValues? Native { get; init; }
    }

    // Optional evidence collected during the existing ordered SQL totals scan.
    // No second query or raw position snapshot; bounded to the financial view.
    internal sealed class ClientCapture(bool requireNative = false)
    {
        private readonly ImmutableDictionary<long, ClientRow>.Builder rows =
            ImmutableDictionary.CreateBuilder<long, ClientRow>();
        private bool valid = true, finished;
        internal ClientBasis? Basis { get; private set; }

        internal void Add(ClientRow row, decimal material, decimal workContribution)
        {
            if (finished) throw new InvalidOperationException("Client capture is already finished.");
            if (!valid) return;
            if (rows.Count >= SqlFeedSnapshot.MaxLargeRows || row.Id <= 0 || rows.ContainsKey(row.Id) ||
                requireNative && row.Native is null || !ExactDecimalSum.Fits(material) || !ExactDecimalSum.Fits(workContribution))
            {
                valid = false;
                rows.Clear();
                return;
            }
            rows.Add(row.Id, row);
        }

        internal void Finish(TotalsContract contract, bool roundRows, bool vatTop, decimal systemsSmr,
            int count, decimal materials, decimal work, ContractTotals canonical)
        {
            if (finished) throw new InvalidOperationException("Client capture is already finished.");
            finished = true;
            // Contributions were already calculated by the canonical SQL
            // scan. Do not retain a second mutable map or multiply every row
            // again just to establish exactness.
            Basis = valid ? ClientBasis.FromCaptured(contract, roundRows, vatTop, systemsSmr, count,
                materials, work, rows.ToImmutable(), canonical) : null;
            rows.Clear();
        }
    }

    /// <summary>Exact unrounded client contributions and immutable source values.
    /// Use only with a complete admitted journal window and unchanged contract,
    /// system/tag context. No permission to write or publish on its own.</summary>
    internal sealed class ClientBasis
    {
        private readonly TotalsContract contract;
        private readonly bool roundRows, vatTop;
        private readonly decimal systemsSmr, materials, work;
        private readonly ImmutableDictionary<long, ClientRow> rows;
        internal ContractTotals Document { get; }

        private ClientBasis(TotalsContract contract, bool roundRows, bool vatTop, decimal systemsSmr,
            decimal materials, decimal work, ImmutableDictionary<long, ClientRow> rows, ContractTotals document)
        {
            this.contract = contract; this.roundRows = roundRows; this.vatTop = vatTop;
            this.systemsSmr = systemsSmr; this.materials = materials; this.work = work;
            this.rows = rows; Document = document;
        }

        private static bool TryContribution(ClientRow row, bool roundRows, out decimal material, out decimal work)
        {
            material = work = 0m;
            try
            {
                // Both paths use the canonical row arithmetic before the
                // exact-sum proof. A failed proof never changes rounding rules.
                AccumulatePosition(ref material, ref work, row.Qty, row.Price, row.WorkPrice, roundRows);
                return ExactDecimalSum.Fits(material) && ExactDecimalSum.Fits(work);
            }
            catch (OverflowException) { return false; }
        }

        private static ContractTotals Finish(TotalsContract c, bool vatTop, decimal materials, decimal work,
            decimal systemsSmr, int count) => FinishContract(new ContractRow
        {
            Id = c.Id, Kind = c.Kind, Form = c.Form, VatRate = c.VatRate,
            SmrMode = c.SmrMode, SmrAmount = c.SmrAmount, SmrPercent = c.SmrPercent,
            Transport = c.Transport, Pnr = c.Pnr, DiscountPercent = c.DiscountPercent
        }, vatTop, materials, work, systemsSmr, count);

        internal static ClientBasis? TryCreate(TotalsContract contract, bool roundRows, bool vatTop,
            decimal systemsSmr, int count, IEnumerable<ClientRow> source, ContractTotals canonical,
            CancellationToken token = default)
        {
            var capture = new ClientCapture();
            decimal materials = 0m, work = 0m;
            foreach (var row in source.Take(SqlFeedSnapshot.MaxLargeRows + 1))
            {
                token.ThrowIfCancellationRequested();
                if (!TryContribution(row, roundRows, out var m, out var w)) return null;
                capture.Add(row, m, w);
                materials += m; work += w;
            }
            token.ThrowIfCancellationRequested();
            capture.Finish(contract, roundRows, vatTop, systemsSmr, count, materials, work, canonical);
            return capture.Basis;
        }

        internal static ClientBasis? FromCaptured(TotalsContract contract, bool roundRows, bool vatTop,
            decimal systemsSmr, int count, decimal materials, decimal work,
            ImmutableDictionary<long, ClientRow> rows, ContractTotals canonical)
        {
            if (count < rows.Count) return null;
            try
            {
                if (Finish(contract, vatTop, materials, work, systemsSmr, count) != canonical)
                    return null;
                return new(contract, roundRows, vatTop, systemsSmr, materials, work, rows, canonical);
            }
            catch (OverflowException) { return null; }
        }

        // Only direct monetary inputs are replaced. Mode, tags, VAT and
        // membership remain protected by the complete journal window.
        internal bool MatchesTerms(string mode, decimal pnr, decimal transport, decimal smrAmount, decimal smrPercent) =>
            contract.SmrMode == mode && contract.Pnr == pnr && contract.Transport == transport &&
            contract.SmrAmount == smrAmount && contract.SmrPercent == smrPercent;

        internal bool MatchesTerms(TotalsContract actual, TagRules rules) =>
            actual == contract && roundRows == rules.Has(actual.Form,"round_rows") && vatTop == rules.Has(actual.Form,"vat_top");

        internal ClientBasis? TryReprice(string mode, decimal pnr, decimal transport, decimal smrAmount, decimal smrPercent)
        {
            if (contract.SmrMode != mode) return null;
            var next = contract with { Pnr = pnr, Transport = transport, SmrAmount = smrAmount, SmrPercent = smrPercent };
            if (next == contract) return this;
            try
            {
                var document = Finish(next, vatTop, materials, work, systemsSmr, Document.Positions);
                return new(next, roundRows, vatTop, systemsSmr, materials, work, rows,
                    document == Document ? Document : document);
            }
            catch (OverflowException) { return null; }
        }

        internal bool MatchesRoots(IReadOnlySet<long> ids) => ids.Count == rows.Count && ids.All(rows.ContainsKey);

        // A displayed parent is only a coordinate/value check. Bind typed
        // expected/desired native evidence before using an accepted draft.
        internal bool MatchesRow(ClientRow row,bool displayOnly=false) => rows.TryGetValue(row.Id,out var source) &&
            (displayOnly ? source with { Native=null } : source) == row;

        internal bool TryProjectLiteral(SqlWriteChange change,ClientRow display,out ClientRow projected)
        {
            projected=display;
            if (change.Target.Entity!=SqlWriteEntity.Position || change.Target.Field is not ("qty" or "price") ||
                change.Target.Id!=display.Id || !rows.TryGetValue(display.Id,out var source)) return false;
            if (source.Native is not { } native) return true; // synthetic arithmetic basis
            if (native.Apply(change,display) is not { } next) return false;
            projected=display with { Native=next };
            return true;
        }

        internal bool MatchesDisplayed(IReadOnlyList<CostSummaryRow> displayed)
        {
            if(displayed.Count!=rows.Count)return false;
            var ids=new HashSet<long>(displayed.Count);
            foreach(var row in displayed)
                if(!ids.Add(row.Id) || !rows.TryGetValue(row.Id,out var value) ||
                    value.SystemId!=row.SystemId || value.Qty!=row.Qty || value.Price!=row.UPrice ||
                    !NativeClientValues.CompatibleSale(value.Native,row.NativeSaleValues))return false;
            return true;
        }

        internal bool MatchesChanges(IReadOnlyDictionary<long, SqlPositionFeedFields> fields,
            IReadOnlyDictionary<long, ClientRow> observed, CancellationToken token)
        {
            if (fields.Count != observed.Count || fields.Count > SqlNoteWriteBaseline.MaxRefreshPositions) return false;
            foreach (var pair in observed)
            {
                token.ThrowIfCancellationRequested();
                var row = pair.Value;
                if (row.Id != pair.Key || !rows.TryGetValue(row.Id, out var old) ||
                    !fields.TryGetValue(row.Id, out var mask) || row.SystemId != old.SystemId ||
                    ((mask & SqlPositionFeedFields.Quantity) == 0 && row.Qty != old.Qty) ||
                    ((mask & SqlPositionFeedFields.SalePrice) == 0 && row.Price != old.Price) ||
                    ((mask & SqlPositionFeedFields.WorkPrice) == 0 && row.WorkPrice != old.WorkPrice) ||
                    row.Native.HasValue!=old.Native.HasValue ||
                    old.Native is { } original && row.Native is { } current && !original.UnchangedOutside(current,mask))
                    return false;
            }
            return true;
        }

        internal ClientBasis? TryAdvance(IReadOnlyDictionary<long, SqlPositionFeedFields> fields,
            IReadOnlyDictionary<long, ClientRow> observed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!MatchesChanges(fields, observed, token)) return null;
            var nextRows = rows.ToBuilder();
            var m = materials; var w = work;
            foreach (var pair in observed)
            {
                token.ThrowIfCancellationRequested();
                var row = pair.Value;
                var old = rows[row.Id];
                if (!TryContribution(old, roundRows, out var oldM, out var oldW) ||
                    !TryContribution(row, roundRows, out var newM, out var newW))
                    return null;
                m -= oldM; m += newM; w -= oldW; w += newW;
                if (row != old) nextRows[row.Id] = row;
            }
            try
            {
                var document = Finish(contract, vatTop, m, w, systemsSmr, Document.Positions);
                return new(contract, roundRows, vatTop, systemsSmr, m, w, nextRows.ToImmutable(),
                    document == Document ? Document : document);
            }
            catch (OverflowException) { return null; }
        }
    }
}
