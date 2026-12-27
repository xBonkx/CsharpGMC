using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact ordinary KS-2 logical line membership and quantity,
/// including insertion/deletion, bounded formula graphs and their exact positional SMR.
/// Uses the ordinary batch mutation/audit and common protocol/inverse.
/// The logical line key is (act,position), not the disposable identity of
/// a row in act_lines. Only the reviewed leaf schema without inbound FKs
/// admits this route; historical native line prices are journaled separately.</summary>
internal sealed partial class SqlActQuantityCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_act_quantity";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal sealed record Row(long ActId, long PositionId, long SystemId,
        SqlWriteValue Quantity, SqlWriteValue Limit, SqlWriteValue Price, SqlWriteValue WorkPrice,
        string Formula = "", double? HistoricalPrice = null, double? HistoricalWorkPrice = null)
    {
        // NULL means absent, not a persisted zero-quantity row. Prices are
        // separate exact dependencies, also when the line does not exist.
        // Record equality uses CLR double equality for the nullable historical
        // prices. The journal instead preserves the exact SQL FLOAT bits.
        internal bool SameNative(Row other) => this == other &&
            SameNativeAmount(HistoricalPrice,other.HistoricalPrice) &&
            SameNativeAmount(HistoricalWorkPrice,other.HistoricalWorkPrice);

        // A displayed six-decimal quantity is not the literal of a saved SQL FLOAT.
        // Only a present plain line can supply it. Formula editors retain their own text.
        internal string? ExactEditorLiteral(decimal displayed)
        {
            if (Formula.Length != 0 || Quantity.Value is not double qty || !(qty>0 && qty<=(double)NumberText.MaxNumber) ||
                Money.FromDouble(qty) != displayed) return null;
            var text = SqlScopedNumericCell.DisplayEvidence(Quantity, null);
            // The KS editor accepts decimal notation, not an exponent. NativeAmount is
            // already checked by ReadRows before an ordinary line can become editable.
            if (text.Contains('E'))
            {
                try { text = NumberText.Normalize(KsQuantityDisplay.Editor(NativeAmount(Quantity), true)); }
                catch (SqlWriteDependencyException) { return null; }
            }
            return NumberText.SamePlainLiteral(text,text) && NumberText.Parse(text) is decimal exact &&
                Quantity.MatchesNative((double)exact) ? text : null;
        }

        internal SqlWriteTarget Target => LogicalQuantity(ActId,PositionId);
        internal SqlWriteTarget FormulaTarget => LogicalField("formula");
        internal SqlWriteTarget HistoricalPriceTarget => LogicalField("historical_price");
        internal SqlWriteTarget HistoricalWorkTarget => LogicalField("historical_work_price");
        private SqlWriteTarget LogicalField(string field)=>new(SqlWriteEntity.Act,ActId,
            "position_"+PositionId.ToString(System.Globalization.CultureInfo.InvariantCulture)+"_"+field);
        internal (SqlWriteValue? Price,SqlWriteValue? WorkPrice) ReceiptRates(
            IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> desired)
        {
            if(desired[Target].Value is null) return (null,null);
            SqlWriteValue Rate(SqlWriteTarget target,SqlWriteValue source,double? historical) =>
                desired.TryGetValue(target,out var value)
                    ? value.Value is null ? source : value
                    : historical.HasValue ? SqlWriteValue.From(historical) : source;
            return (Rate(HistoricalPriceTarget,Price,HistoricalPrice),
                Rate(HistoricalWorkTarget,WorkPrice,HistoricalWorkPrice));
        }

        internal IEnumerable<SqlWriteChange> HistoricalChanges(SqlWriteValue desiredQuantity)
        {
            if(HistoricalPrice.HasValue)
                yield return new(HistoricalPriceTarget,SqlWriteValue.From(HistoricalPrice),
                    SqlWriteValue.From(desiredQuantity.Value is null ? null : HistoricalPrice));
            if(HistoricalWorkPrice.HasValue)
                yield return new(HistoricalWorkTarget,SqlWriteValue.From(HistoricalWorkPrice),
                    SqlWriteValue.From(desiredQuantity.Value is null ? null : HistoricalWorkPrice));
        }
    }

    private static SqlWriteTarget LogicalQuantity(long actId,long positionId) =>
        new(SqlWriteEntity.Act,actId,"position_"+positionId.ToString(System.Globalization.CultureInfo.InvariantCulture)+"_qty");
    private static decimal Amount(SqlWriteValue value) =>
        value.Value is double number ? Money.FromDouble(number) : 0m;

    private static bool SameNativeAmount(double? left,double? right) =>
        (left.HasValue ? BitConverter.DoubleToInt64Bits(left.Value) : (long?)null) ==
        (right.HasValue ? BitConverter.DoubleToInt64Bits(right.Value) : (long?)null);

    private static bool SameNativeRows(Row[] left,Row[] right)
    {
        if(left.Length!=right.Length) return false;
        for(var i=0;i<left.Length;i++)
            if(!left[i].SameNative(right[i])) return false;
        return true;
    }

    // A native volume can contain more than six decimal places. Preserve
    // the SQL FLOAT for receipt/inverse; only the legacy calculator's
    // next input uses the six-decimal conversion.
    internal static decimal NativeAmount(SqlWriteValue value)
    {
        if(value.Value is not double number || !double.IsFinite(number) || number<0d ||
            number>(double)NumberText.MaxNumber ||
            !decimal.TryParse(number.ToString("R",CultureInfo.InvariantCulture),NumberStyles.Float,
                CultureInfo.InvariantCulture,out var exact) || (double)exact!=number)
            throw new SqlWriteDependencyException("Native KS quantity cannot be restored exactly.");
        return exact;
    }

    // Other acts' existing lines participate in the ordinary remaining-KP
    // calculation, irrespective of signature. Retain their exact identity
    // and native quantity, not merely a potentially equal rounded sum.
    // Each peer contributes three explicit expectations. The common codec
    // also checks the combined intent count and encoded payload size.
    // Each ordinary row has four separate position originals plus its
    // quantity (and formula in a complete graph). Historical prices add
    // their own logical targets. A nonempty peer set also has one digest.
    // Charge known fixed witnesses for formula graphs before retaining peers.
    // Dependent extra changes and byte size remain checked by the intent.
    internal static int PeerEvidenceRowBudget(int ordinaryRows,bool fullFormulaScope,int historicalTargets=0,
        int fixedFormulaTargets=0)
    {
        if(ordinaryRows<0 || historicalTargets<0 || historicalTargets>2L*ordinaryRows || fixedFormulaTargets<0)
            throw new ArgumentOutOfRangeException(nameof(ordinaryRows));
        var mandatory=(fullFormulaScope?6L:5L)*ordinaryRows+historicalTargets+(fullFormulaScope?1:0)+fixedFormulaTargets;
        return (int)(Math.Max(0L,SqlWriteBinaryCodec.MaxItems-mandatory-1)/3);
    }

    private static int FixedFormulaTargets(SqlActChargeOriginal header,bool fullFormulaScope) =>
        fullFormulaScope ? HeaderDependencies(header).Select(e=>e.Target).Distinct().Count()+
            (header.Identity.SmrMode=="pos"?1:0) : 0;

    private static int PeerEvidenceRowBudget(IReadOnlyCollection<Row> rows,bool fullFormulaScope,int fixedFormulaTargets) =>
        PeerEvidenceRowBudget(rows.Count,fullFormulaScope,
            rows.Sum(row=>(row.HistoricalPrice.HasValue?1:0)+(row.HistoricalWorkPrice.HasValue?1:0)),fixedFormulaTargets);

    private static void RequirePeerEvidenceBudget(Original original)
    {
        if(original.OtherLines.Length>PeerEvidenceRowBudget(original.Rows,original.FullFormulaScope,
            FixedFormulaTargets(original.Header,original.FullFormulaScope)))
            throw new SqlWriteDependencyException("Complete KS quantity exceeds the exact receipt target budget.");
    }
    internal const int MaxFormulaCharacters=1024;
    internal static string? ReadBoundedFormula(IDataRecord reader,int ordinal,SqlFeedProjectionBudget budget,
        bool alreadyBuffered=false)
    {
        if(reader.IsDBNull(ordinal)) return null;
        // SqlClient 6.1.7 normally creates a char[] even for a null-buffer GetChars probe.
        // Our default reader already has the string; keep the length-first path for other callers.
        var buffered=alreadyBuffered ? reader.GetString(ordinal) : null;
        var characters=buffered?.Length ?? reader.GetChars(ordinal,0,null,0,0);
        if(characters>MaxFormulaCharacters)
            throw new SqlWriteDependencyException("Formula outside exact reviewed graph.");
        budget.Charge(characters);
        return buffered ?? reader.GetString(ordinal);
    }

    internal sealed record OtherLine(long LineId,long ActId,long PositionId,SqlWriteValue Quantity,
        SqlWriteValue? HistoricalPrice=null,SqlWriteValue? HistoricalWorkPrice=null,SqlWriteValue? Formula=null);

    internal static OtherLine ReadOtherLine(IDataRecord reader,long contractId,SqlFeedProjectionBudget formulaBudget)
    {
        if(reader.IsDBNull(7) || SqlInteger.ReadInt64(reader,7)!=contractId)
            throw new SqlWriteDependencyException("Other-act line belongs to a foreign or missing contract.");
        if(reader.IsDBNull(3))
            throw new SqlWriteDependencyException("Other-act quantity evidence exceeds the reviewed budget or is incomplete.");
        var amount=reader.GetDouble(3);
        if(!double.IsFinite(amount) || amount<0 || amount>1_000_000_000_000d)
            throw new SqlWriteDependencyException("Other-act native quantity is not reversible.");
        SqlWriteValue NativeMoney(int ordinal)
        {
            if(reader.IsDBNull(ordinal)) return SqlWriteValue.From(null);
            var value=reader.GetDouble(ordinal);
            if(!double.IsFinite(value)) throw new SqlWriteDependencyException("Other-act native money is invalid.");
            return SqlWriteValue.From(value);
        }
        var formula=ReadBoundedFormula(reader,6,formulaBudget,alreadyBuffered:true);
        return new(SqlInteger.ReadInt64(reader,0),SqlInteger.ReadInt64(reader,1),
            SqlInteger.ReadInt64(reader,2),SqlWriteValue.From(amount),NativeMoney(4),NativeMoney(5),SqlWriteValue.From(formula));
    }

    internal const int MaxFullRestActRates=64;
    private const int MaxFixedExtras=EstimateDragPlan.MaxPositions;
    internal sealed record FixedExtra(long LineId,long PositionId,SqlWriteValue Quantity,SqlWriteValue Price,SqlWriteValue WorkPrice,
        string Formula="")
    {
        internal SqlActExtraCommand.Line NativeLine=>new(LineId,PositionId,(double)Quantity.Value!,Formula,
            (double)Price.Value!,(double)WorkPrice.Value!);

        internal bool MatchesNativeLine(SqlActExtraCommand.Line line) =>
            LineId==line.Id && PositionId==line.PositionId && Formula==line.Formula &&
            SameNativeAmount((double)Quantity.Value!,line.Qty) &&
            SameNativeAmount((double)Price.Value!,line.Price) &&
            SameNativeAmount((double)WorkPrice.Value!,line.WorkPrice);
    }
    // A linked graph is admitted only with the entire ordinary root set.
    // Independent extras remain fixed unless explicitly edited; linked extras
    // are dependent targets, never formula sources.
    // Keep the actual domain lock plan within the common SQL budget;
    // ordinary group limits no longer depend on the legacy typing burst.
    internal const int MaxSelectionRows = 72;
    internal const int FineGrainedFormulaRows = 96;
    internal const int MaxFormulaRows = EstimateDragPlan.MaxPositions;
    internal sealed record SpecialWorkWitness(SqlWriteValue DsNo,SqlWriteValue DsDate,SqlWriteValue DsExtra);

    internal sealed record Original(SqlActChargeOriginal Header, Row[] Rows, OtherLine[] OtherLines,
        bool FullFormulaScope = false, SqlWriteValue? PositionalSmr = null,FixedExtra[]? ExtraLines = null,
        SqlActExtraCommand.FormulaDeletionEvidence? LinkedExtraEvidence=null)
    {
        // Only populated by the transaction-local full-rest Apply reads.
        internal string? RestMoneyDigest { get; init; }
        // Publication-only evidence from the existing fixed-extra SELECT,
        // never an extra intent field or a new writer capability.
        internal IReadOnlyDictionary<long,ExtraReadbackOwner>? ExtraReadbackOwners {get;init;}
        internal IReadOnlyDictionary<long,long>? OrdinaryReadbackLineIds {get;init;}
        // Unrelated DS fields are transaction-local evidence, not displayed
        // CAS or Undo dependencies. Preserve exact NULL and ordinal text.
        internal SpecialWorkWitness? SpecialWork { get; init; }
        internal IReadOnlyList<FixedExtra> FixedExtras=>ExtraLines??Array.Empty<FixedExtra>();
        // These are already exact header dependencies, not quantity outputs.
        internal SqlActExtraCommand.PayableLegalProof? StructuralLegal {get;init;}
        internal bool HasManualFinancialSettings=>Header.Identity.SectionJson.Length!=0 ||
            Header.Identity.SmrBySystem || Header.Identity.ManualTotalCents!=-1;
        // Opt-in is a route capability, not a financial storage CAS operand.
        // Keep it through recapture and inverse even if the three keys disappear.
        internal bool AllowExtraFinancialMetadata { get; init; }
        // Child-stage admission requires the complete legal owner's graph.
        internal bool AllowChildStage { get; init; }
        // A selected empty-formula row in an ordinary act may share the
        // quantity graph gate if the current native reverse probe proves
        // that no stored expression consumes its quantity.
        internal bool AllowUnrelatedFormulas { get; init; }
        internal IEnumerable<FixedExtra> EvidenceExtras
        {
            get
            {
                var ids=LinkedExtraEvidence?.Positions.Select(p=>p.Id).ToHashSet();
                return ids is null ? Enumerable.Empty<FixedExtra>() : FixedExtras.Where(line=>ids.Contains(line.PositionId));
            }
        }
        internal SqlWriteTarget SmrTarget => new(SqlWriteEntity.Act,Header.ActId,"smr_amount");
        internal decimal ClosedElsewhere(long positionId) => OtherLines
            .Where(line => line.PositionId == positionId)
            .Sum(line => Money.FromDouble((double)line.Quantity.Value!));

        // One decimal sum per position for a batch, not a rescan of every
        // other act for each formula/row. Keep exact native evidence separately.
        internal Dictionary<long,decimal> ClosedTotals()
        {
            var result=new Dictionary<long,decimal>();
            foreach(var line in OtherLines)
                result[line.PositionId]=result.GetValueOrDefault(line.PositionId)+Amount(line.Quantity);
            return result;
        }
    }
    internal sealed record OtherCharge(long ActId,decimal Smr,decimal Transport,decimal Pnr);
    internal sealed record FullRestOriginal(decimal Smr,decimal Transport,decimal Pnr,
        OtherCharge[] OtherActs,SqlActChargeOriginal[] Charges)
    {
        internal IEnumerable<SqlWriteExpectation> Dependencies(long contractId)
        {
            yield return new(new(SqlWriteEntity.Contract,contractId,"ks_rest_smr"),SqlWriteValue.From(Smr));
            yield return new(new(SqlWriteEntity.Contract,contractId,"ks_rest_transport"),SqlWriteValue.From(Transport));
            yield return new(new(SqlWriteEntity.Contract,contractId,"ks_rest_pnr"),SqlWriteValue.From(Pnr));
            // An empty other-act set and an omitted zero-valued act are distinct.
            yield return new(new(SqlWriteEntity.Contract,contractId,"ks_rest_act_ids"),
                SqlWriteValue.From(string.Join(",",OtherActs.Select(a=>a.ActId.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
            foreach(var act in OtherActs)
            {
                yield return new(new(SqlWriteEntity.Act,act.ActId,"ks_rest_smr"),SqlWriteValue.From(act.Smr));
                yield return new(new(SqlWriteEntity.Act,act.ActId,"ks_rest_transport"),SqlWriteValue.From(act.Transport));
                yield return new(new(SqlWriteEntity.Act,act.ActId,"ks_rest_pnr"),SqlWriteValue.From(act.Pnr));
            }
        }
        internal bool SameBalance(FullRestOriginal other)=>
            Smr==other.Smr && Transport==other.Transport && Pnr==other.Pnr && OtherActs.SequenceEqual(other.OtherActs);
    }

    internal static SqlActChargeField[] FullRestFields(Original graph)=>graph.Header.Identity.SmrMode=="pos"
        ? [SqlActChargeField.Pnr,SqlActChargeField.Transport]
        : [SqlActChargeField.Pnr,SqlActChargeField.Transport,SqlActChargeField.Smr];

    // Capture from the same authoritative Snapshot already used by the normal
    // editor. Compare only the financial inputs actually used by RemainingCharges.
    internal static FullRestOriginal CaptureFullRest(Original graph,ContractTotals totals,
        IReadOnlyList<SqlServerActs.ActInfo> acts,IEnumerable<SqlActChargeOriginal> charges)
    {
        var h=graph.Header;
        var expected=FullRestFields(graph);
        var selected=charges.Take(expected.Length+1).OrderBy(c=>c.Field).ToArray();
        if(!graph.FullFormulaScope || h.Identity.SectionJson.Length!=0 || totals.Id!=h.Identity.ContractId ||
            graph.AllowChildStage && !graph.AllowExtraFinancialMetadata ||
            acts.Count>MaxFullRestActRates || acts.Any(a=>a.ContractId!=h.Identity.ContractId) ||
            acts.Select(a=>a.Id).Distinct().Count()!=acts.Count || acts.Count(a=>a.Id==h.ActId)!=1 ||
            !selected.Select(c=>c.Field).SequenceEqual(expected) ||
            selected.Any(c=>!c.Identity.SameNative(h.Identity) || c.ActId!=h.ActId ||
                c.FullRestOnly!=graph.AllowExtraFinancialMetadata))
            throw new SqlWriteDependencyException("Complete reviewed full-rest balance required.");
        return new(totals.Smr,totals.Transport,totals.Pnr,
            acts.Where(a=>a.Id!=h.ActId).OrderBy(a=>a.Id)
                .Select(a=>new OtherCharge(a.Id,a.Smr,a.Transport,a.Pnr)).ToArray(),selected);
    }

    private readonly Original original;
    internal long ReceiptGrossAdjustmentCents=>original.Header.Identity.GrossAdjustmentCents;
    private readonly FullRestOriginal? fullRest;
    private readonly SqlActExtraCommand.FormulaDeletionPlan? extraPlan;
    private readonly FinancialDeletion? financialDeletion;
    private readonly SqlWriteScopePlan scope;
    private readonly bool wholeContractScope;
    private readonly decimal? approvedOverrun;
    private const string ApprovedOverrunField = "confirmed_quantity_overrun";
    internal IEnumerable<(long LineId,long PositionId)> ReceiptLineOwners =>
        extraPlan?.Edits.Select(e=>(e.Before.Id,e.Before.PositionId)) ?? Enumerable.Empty<(long,long)>();
    internal IEnumerable<(long PositionId,long SystemId)> ReceiptPositionOwners =>
        original.Rows.Select(r=>(r.PositionId,r.SystemId))
            .Concat(extraPlan?.Edits.Select(e=>(e.Position.Id,e.Position.SystemId)) ?? Enumerable.Empty<(long,long)>());
    internal IEnumerable<(long PositionId,SqlWriteValue? Price,SqlWriteValue? WorkPrice)> ReceiptOrdinaryRates()
    {
        var desired=Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Act &&
            c.Target.Field.StartsWith("position_",StringComparison.Ordinal) &&
            !c.Target.Field.EndsWith("_formula",StringComparison.Ordinal))
            .ToDictionary(c=>c.Target,c=>c.Desired);
        foreach(var row in original.Rows)
        {
            var rates=row.ReceiptRates(desired);
            yield return (row.PositionId,rates.Price,rates.WorkPrice);
        }
    }

    // Current native editor originals freshly read in the receipt-validation Snapshot, never
    // the queued command's old graph or the optimistic sheet. All other shapes use SQL.
    internal bool ProvesPlainQuantityReadback(long contractId,long actId,SqlWriteReceipt receipt,
        IReadOnlyDictionary<long,Original> fresh,Original? freshGraph=null)
    {
        if(original.FullFormulaScope)
            return ReuseFormulaReadback(contractId,actId,receipt,freshGraph) is { } covered &&
                CanReuseEntireFormulaReceipt(covered,receipt);
        bool PrivateScope(Original g) => g is { OtherLines.Length:0,FixedExtras.Count:0,
            LinkedExtraEvidence:null,HasManualFinancialSettings:false,AllowExtraFinancialMetadata:false,
            AllowChildStage:false, Header.Identity: {BaseContractId:null,SpecialForm:null,ExplicitGroup:null,
                GroupFingerprint:null,LinkedInitialNet:null,GrossAdjustmentCents:0} } &&
            g.PositionalSmr is null && SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,g.Header.Identity.SmrMode);
        if(RequiresTerminalGraph || original.Header.Identity is not {Signed:false,Form:"",DocumentKind:"main"} ||
            original.Rows.Length is <1 or >MaxSelectionRows || original.Header.ActId!=actId || contractId!=original.Header.Identity.ContractId ||
            !OwnReceipt(receipt) || receipt.Changes.Count<original.Rows.Length || receipt.Changes.Count>3*original.Rows.Length)
            return false;
        // Narrow, ordinary edits still share the same exact historical-rate checks.
        var after=receipt.Changes.ToDictionary(c=>c.Target,c=>c.After);
        var witnessed=0;
        foreach(var before in original.Rows)
        {
            if(!fresh.TryGetValue(before.PositionId,out var basis) || basis.Header.ActId!=actId ||
                !basis.Header.Identity.SameNative(original.Header.Identity) || basis.Rows is not [var row] ||
                row.Formula.Length!=0 || before.ActId!=actId || row.Target!=before.Target || row.SystemId!=before.SystemId ||
                !after.TryGetValue(before.Target,out var quantity) || !row.Quantity.Equals(quantity)) return false;
            witnessed++;
            if(!MatchReadbackRates(before,row,after,
                row.Quantity.Value is double && PrivateScope(original) && PrivateScope(basis),ref witnessed)) return false;
        }
        return witnessed==receipt.Changes.Count;
    }

    private bool OwnReceipt(SqlWriteReceipt receipt)=>receipt.OperationId==Intent.OperationId &&
        receipt.ClientSessionId==Intent.ClientSessionId && receipt.RequestFingerprint==Intent.RequestFingerprint &&
        receipt.Changes.Count==Intent.Changes.Count;

    private static bool MatchReadbackRates(Row before,Row row,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> after,
        bool presentPrivateLine,ref int witnessed)
    {
        bool WitnessHistory(SqlWriteTarget target,double? previous,double? current,SqlWriteValue source)
            => after.TryGetValue(target,out var rate)
                ? rate.MatchesNative(presentPrivateLine && !current.HasValue && rate.Value is double ? source.Value : current)
                : !previous.HasValue;
        if(!WitnessHistory(before.HistoricalPriceTarget,before.HistoricalPrice,row.HistoricalPrice,row.Price) ||
            !WitnessHistory(before.HistoricalWorkTarget,before.HistoricalWorkPrice,row.HistoricalWorkPrice,row.WorkPrice)) return false;
        if(after.ContainsKey(before.HistoricalPriceTarget)) witnessed++;
        if(after.ContainsKey(before.HistoricalWorkTarget)) witnessed++;
        if(row.Quantity.Value is null) return !row.HistoricalPrice.HasValue && !row.HistoricalWorkPrice.HasValue;
        var rates=before.ReceiptRates(after);
        return rates.Price?.MatchesNative((object?)row.HistoricalPrice ?? row.Price.Value)==true &&
            rates.WorkPrice?.MatchesNative((object?)row.HistoricalWorkPrice ?? row.WorkPrice.Value)==true;
    }

    internal decimal? PreviewMaterials(SqlServerActs.ActInfo act,SqlServerActs.ActSheetData? sheet)
    {
        if(act.Signed || act.Id!=original.Header.ActId || act.ContractId!=original.Header.Identity.ContractId) return null;
        List<(double Qty,double Price)>? untouched=null;
        if(act.RowsExact && !original.FullFormulaScope && original.Rows.Count(r=>r.Quantity.Value is not null)<act.Lines)
        {
            if(sheet is null || sheet.NativeOwner!=(act.ContractId,act.Id)) return null;
            var selected=original.Rows.ToDictionary(r=>r.PositionId);
            var positions=new HashSet<long>(); var lines=new HashSet<long>();
            untouched=[];
            foreach(var shown in sheet.Positions)
            {
                if(!positions.Add(shown.PositionId) || shown.LineId is long lineId && !lines.Add(lineId)) return null;
                if(selected.Remove(shown.PositionId,out var row))
                {
                    if(shown.OutOfKp || shown.SystemId!=row.SystemId) return null;
                    if(row.Quantity.Value is double q)
                    {
                        if(shown.LineId is not long id || !shown.MatchesNativeActLine(new(id,row.PositionId,q,row.Formula,
                            row.HistoricalPrice??(double)row.Price.Value!,row.HistoricalWorkPrice??(double)row.WorkPrice.Value!)))
                            return null;
                    }
                    else if(shown.LineId.HasValue) return null;
                }
                else if(shown.LineId.HasValue)
                {
                    if(shown.NativeLineBits is not { } native) return null;
                    untouched.Add((BitConverter.Int64BitsToDouble(native.Qty),BitConverter.Int64BitsToDouble(native.Price)));
                }
            }
            if(selected.Count!=0 || lines.Count!=act.Lines) return null;
        }
        var desired=Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
        IEnumerable<(double Qty,double Price)> Lines(bool after)
        {
            if(untouched is not null)
                foreach(var line in untouched) yield return line;
            foreach(var row in original.Rows)
                if((after?desired[row.Target]:row.Quantity).Value is double qty)
                    yield return (qty,after ? (double)row.ReceiptRates(desired).Price!.Value! :
                        row.HistoricalPrice??(double)row.Price.Value!);
            foreach(var extra in original.FixedExtras)
            {
                var old=extra.NativeLine;
                var line=after && extraPlan is not null ? extraPlan.ExpectedLine(old):old;
                if(line is not null) yield return (line.Qty,line.Price);
            }
        }
        return KsQuantityPreview.ReplaceMaterials(act,Lines(false),Lines(true),original.FullFormulaScope);
    }

    internal IEnumerable<(long LineId,SqlWriteValue Price,SqlWriteValue WorkPrice)> ReceiptExtraRates()
    {
        if(extraPlan is null) yield break;
        foreach(var edit in extraPlan.Edits)
            if(edit.AfterLine is {} line)
                yield return (line.Id,SqlWriteValue.From(line.Price),SqlWriteValue.From(line.WorkPrice));
    }

    internal bool IsStructural=>extraPlan?.Edits.Any(edit=>edit.AfterLine is null)==true;

    private SqlActQuantityCommand(string nonce, Original original, SqlWriteIntent intent,FullRestOriginal? fullRest=null,
        IssuedSource? issued=null,decimal? approvedOverrun=null,bool preparingFullRest=false)
    {
        FixtureNonce = nonce; this.original = original; Intent = intent; this.fullRest=fullRest; this.issued=issued;
        this.approvedOverrun=approvedOverrun;
        var selected=original.Rows.Select(row=>row.PositionId).ToHashSet();
        RequirePeerEvidenceBudget(original);
        if(original.OtherLines.Any(line=>!selected.Contains(line.PositionId)))
            throw new SqlWriteDependencyException("Other-act evidence outside the selected position scope.");
        if(original.FixedExtras.Count>MaxFixedExtras || (!original.FullFormulaScope && original.FixedExtras.Count!=0) ||
            original.FixedExtras.Any(line=>selected.Contains(line.PositionId)) ||
            original.FixedExtras.Select(line=>line.PositionId).Distinct().Count()!=original.FixedExtras.Count)
            throw new SqlWriteDependencyException("Fixed extras outside the reviewed graph.");

        // Recreate the same plan from the exact intent, including inverse
        // commands; no second calculator and no unjournaled dependent writes.
        if(original.LinkedExtraEvidence is { } evidence)
        {
            var changes=intent.Changes.ToDictionary(c=>c.Target);
            var updates=new List<(long PositionId,decimal Qty,string Formula,bool FromEdit)>();
            foreach(var extra in original.EvidenceExtras)
            {
                if(changes.TryGetValue(new(SqlWriteEntity.ActLine,extra.LineId,"qty"),out var qty))
                {
                    var changedFormula=changes.TryGetValue(new(SqlWriteEntity.ActLine,extra.LineId,"qty_formula"),out var formula);
                    updates.Add((extra.PositionId,NativeAmount(qty.Desired),
                        changedFormula ? (string)formula!.Desired.Value! : extra.Formula,changedFormula));
                }
                else if(changes.ContainsKey(new(SqlWriteEntity.ActLine,extra.LineId,"line_exists")))
                    updates.Add((extra.PositionId,0m,extra.Formula,false));
            }
            if(updates.Count!=0)
            {
                var exactAggregates=changes.Values.Where(c=>c.Target.Entity==SqlWriteEntity.Position &&
                    c.Target.Field=="qty" && c.Desired.Value is double).ToDictionary(c=>c.Target.Id,c=>(double)c.Desired.Value!);
                extraPlan=SqlActExtraCommand.BuildFormulaPlan(original.EvidenceExtras.Select(l=>l.NativeLine).ToArray(),
                    selected,updates,evidence,restoredPrivateAggregates:exactAggregates);
                if(extraPlan.Changes().Any(change=>!changes.TryGetValue(change.Target,out var supplied) || supplied!=change))
                    throw new SqlWriteDependencyException("Exact dependent extra changes required.");
            }
        }

        if(IsStructural && original.HasManualFinancialSettings && fullRest is null && !preparingFullRest)
        {
            if(!intent.Expectations.Contains(StructuralLegalExpectation(original)))
                throw new SqlWriteDependencyException("Нет неизменного финансового оригинала удаления КС-2.");
            financialDeletion=PrepareFinancialDeletion(original,extraPlan!,intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired));
        }
        // Unsafe also includes retained, non-stage native links. ReadFormulaEvidence
        // proves those links; RetainOnDelete is false for stage_src/unknown references.
        // The same protected-link witness is required for structural clears.
        // Actual stage_src and unknown FK links remain unsafe, not retained.
        if(original.AllowChildStage && (!original.FullFormulaScope ||
            extraPlan is { } stagePlan && stagePlan.Edits.Any(edit=>
                edit.Position.Unsafe &&
                    (!edit.Position.RetainOnDelete || stagePlan.Evidence.ProtectedLinks is not {Count:>0}))))
            throw new SqlWriteDependencyException("Stage-linked or structural quantity changes require a separate reviewed scope.");

        // A whole graph already depends on every ordinary root and its
        // peers. For large graphs use the existing legal contract fence
        // (same as full-rest and section order), not thousands of redundant
        // descendant application locks. Small edits keep row independence.
        wholeContractScope=original.FullFormulaScope &&
            (original.Rows.Length>FineGrainedFormulaRows ||
                (long)original.Rows.Length*8+original.FixedExtras.Count*10>
                    SqlWriteScopeLocks.MaxDomainRequests-64);
        if(wholeContractScope)
        {
            static bool Descendant(SqlWriteTarget target)=>
                target.Entity is SqlWriteEntity.Position or SqlWriteEntity.ActLine ||
                target.Entity==SqlWriteEntity.Act && target.Field.StartsWith("position_",StringComparison.Ordinal);
            var contract=original.Header.Identity.ContractId;
            var act=original.Header.ActId;
            scope=new(SqlActChargeCommand.SharedScopeRequests(original.Header)
                .Concat(FinancialDeletionScope())
                .Concat(new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership}
                    .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,contract,role),SqlWriteLockMode.Exclusive)))
                .Append(new(new(SqlWriteEntity.Act,act,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
                .Append(new(new(SqlWriteEntity.Act,act,SqlWriteScopeRole.Aggregate,"quantity_graph"),SqlWriteLockMode.Exclusive))
                .Concat(intent.Expectations.Where(e=>!Descendant(e.Target))
                    .Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
                .Concat(intent.Changes.Where(c=>!Descendant(c.Target))
                    .Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
            if(scope.Requests.Count>SqlWriteScopeLocks.MaxDomainRequests)
                throw new SqlWriteDependencyException("Complete KS graph exceeds the transaction scope budget.");
            return;
        }

        // All admitted quantity mutations take the same exclusive Position
        // Aggregate, including inserts/deletes in another act. Contract
        // structure/membership gates protect moves and lifecycle changes.
        // Keep every exact native other-line expectation in the intent and
        // re-read the complete set inside the transaction, but do not also
        // acquire three per-other-line read locks for the same protected data.
        var covered=original.OtherLines.SelectMany(OtherLineDependencies)
            .Select(dependency=>dependency.Target).ToHashSet();
        covered.Add(new(SqlWriteEntity.Act,original.Header.ActId,"quantity_peer_native_fields"));
        // Full graphs exclusively own the act's quantity_graph gate; every
        // ordinary quantity writer also takes the selected position aggregates.
        // Logical quantity/formula/history targets remain exact journal/CAS
        // evidence, not separate native fields. Do not lock them a second time.
        // Keep real position fields, positional SMR and direct charges locked.
        if(original.FullFormulaScope)
            foreach(var row in original.Rows)
            {
                covered.Add(row.Target);
                covered.Add(row.FormulaTarget);
                covered.Add(row.HistoricalPriceTarget);
                covered.Add(row.HistoricalWorkTarget);
            }
        var changedExtraIds=extraPlan?.Edits.Select(edit=>edit.Position.Id).ToHashSet();
        scope = new(SqlActChargeCommand.SharedScopeRequests(original.Header)
            .Concat(FinancialDeletionScope())
            .Append(new(new(SqlWriteEntity.Act,original.Header.ActId,SqlWriteScopeRole.Aggregate,"quantity_graph"),
                original.FullFormulaScope ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared))
            // Closing the entire remainder depends on the whole contract,
            // not on the rest of the database. The historical signed peer
            // proof also spans lines outside the selected position set.
            // Other direct writes keep their existing shared contract gates.
            .Concat(fullRest is null && original.Header.OrdinaryInitialSignedPeer is null
                ? Array.Empty<SqlWriteScopeRequest>() : new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.Contract,original.Header.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract,original.Header.Identity.ContractId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract,original.Header.Identity.ContractId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
            })
            .Concat(original.Header.Identity.LinkedInitialNet is not null ||
                original.AllowExtraFinancialMetadata && original.Header.Identity.SpecialForm is not null
                ? new SqlWriteScopeRequest[]
                {
                    new(new(SqlWriteEntity.Agreement,original.Header.Identity.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
                    new(new(SqlWriteEntity.Contract,original.Header.Identity.BaseContractId??original.Header.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)
                }
                : Array.Empty<SqlWriteScopeRequest>())
            .Concat(extraPlan is null ? Array.Empty<SqlWriteScopeRequest>() : new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.Contract,original.Header.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Act,original.Header.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)
            })
            .Concat(extraPlan?.Scopes()??Enumerable.Empty<SqlWriteScopeRequest>())
            .Concat(original.Rows.SelectMany(row => new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.System,row.SystemId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)
            }))
            // Extra writers take exclusive act/contract state gates.
            // Numeric position writers also take exact field locks; retain
            // those on fixed extra positions because native prices can flow
            // into a draft line through existing financial routes.
            .Concat(original.FixedExtras.SelectMany(line=>new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.Position,line.PositionId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Position,line.PositionId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Position,line.PositionId,SqlWriteScopeRole.Aggregate),
                    changedExtraIds?.Contains(line.PositionId)==true ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared),
                SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Position,line.PositionId,"qty"),SqlWriteLockMode.Shared),
                SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Position,line.PositionId,"price"),SqlWriteLockMode.Shared),
                SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Position,line.PositionId,"work_price"),SqlWriteLockMode.Shared),
                SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Position,line.PositionId,"out_of_kp"),SqlWriteLockMode.Shared)
            }))
            .Concat(intent.Expectations.Where(e=>!covered.Contains(e.Target))
                .Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Where(c=>!covered.Contains(c.Target))
                .Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        // The executor adds the reserved operation and protocol locks.
        if(scope.Requests.Count+2>SqlWriteScopeLocks.MaxRequests)
            throw new SqlWriteDependencyException("Exact KS batch exceeds the transaction scope budget.");

        IEnumerable<SqlWriteScopeRequest> FinancialDeletionScope() => financialDeletion is null ? [] :
            [new(new(SqlWriteEntity.Agreement,original.Header.Identity.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)];
    }

    private static long[] Selection(IEnumerable<long> ids,bool fullFormulaScope=false)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var limit=fullFormulaScope ? MaxFormulaRows : MaxSelectionRows;
        var selected = ids.Take(limit + 1).ToArray();
        // An act consisting solely of extras still has an exact complete
        // ordinary root set (empty). A narrow direct command never does.
        if ((!fullFormulaScope && selected.Length < 1) || selected.Length > limit ||
            selected.Any(id => id <= 0) || selected.Distinct().Count() != selected.Length)
            throw new ArgumentException("Exact bounded KS quantity selection required.", nameof(ids));
        return selected;
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce,
        long contractId, long actId, IEnumerable<long> positionIds, CancellationToken token = default,
        bool fullFormulaScope=false,IReadOnlyCollection<long>? extraTargets=null)
    {
        var selected = Selection(positionIds,fullFormulaScope);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
            (conn, tx, ct) => Read(conn, tx, contractId, actId, selected, ct,fullFormulaScope,
                extraTargets:extraTargets), token);
    }

    // Only explicitly selected extra rows need an additional native witness.
    // The full ordinary graph otherwise captures only existing linked dependents.
    internal static Task<Original> CaptureForExtraSheetAsync(string cs,string nonce,long contractId,long actId,
        SqlServerActs.ActSheetData displayed,Original displayedGraph,Guid epoch,
        IReadOnlyCollection<long> extraTargets,CancellationToken token=default)
        =>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            if(SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct).ProtocolEpoch!=epoch ||
                SqlActSignatureCommand.Digest(SqlServerActs.ActSheet(conn,actId,contractId,ct,transaction:tx))!=
                    SqlActSignatureCommand.Digest(displayed))
                throw new SqlWriteDependencyException("Отображаемая КС изменилась. Обновите её перед правкой.");
            var ids=displayed.Positions.Where(p=>!p.OutOfKp).Select(p=>p.PositionId).ToArray();
            var current=Read(conn,tx,contractId,actId,ids,ct,fullFormulaScope:true,
                expectedGrossAdjustmentCents:displayedGraph.Header.Identity.GrossAdjustmentCents,
                allowExtraFinancialMetadata:displayedGraph.AllowExtraFinancialMetadata,
                allowChildStage:displayedGraph.AllowChildStage);
            RequireDisplayedGraph(displayedGraph,current);
            // The already captured linked evidence is sufficient when all
            // selected extras belong to it. Otherwise extend that evidence
            // on this same Snapshot without reading the whole graph again.
            var witnessed=current.EvidenceExtras.Select(l=>l.PositionId).ToHashSet();
            var selected=extraTargets.All(witnessed.Contains) ? current :
                CaptureExtraEvidence(conn,tx,current,ids,ct,extraTargets:extraTargets);
            return CaptureStructuralLegal(conn,tx,selected,ct);
        },token);

    internal static void RequireDisplayedGraph(Original displayed,Original current)
    {
        if(!displayed.FullFormulaScope || !current.FullFormulaScope ||
            displayed.AllowExtraFinancialMetadata!=current.AllowExtraFinancialMetadata ||
            displayed.AllowChildStage!=current.AllowChildStage ||
            displayed.Header.ActId!=current.Header.ActId || !displayed.Header.Identity.SameNative(current.Header.Identity) ||
            !SameNativeRows(displayed.Rows,current.Rows) ||
            !displayed.OtherLines.SequenceEqual(current.OtherLines) ||
            !displayed.FixedExtras.SequenceEqual(current.FixedExtras) ||
            displayed.HasManualFinancialSettings && (!displayed.Header.Value.Equals(current.Header.Value) ||
                !displayed.Header.UnselectedAmounts.SequenceEqual(current.Header.UnselectedAmounts) ||
                displayed.StructuralLegal is { } legal && !legal.Matches(current.StructuralLegal)) ||
            !Equals(displayed.PositionalSmr,current.PositionalSmr) ||
            !SqlActExtraCommand.SameFormulaEvidence(displayed.LinkedExtraEvidence,current.LinkedExtraEvidence))
            throw new SqlWriteDependencyException("Исходные значения графа КС изменились. Обновите КС перед правкой.");
    }

    // The narrow extra reader already contains all native act lines. Use
    // the cached full graph when it exists, otherwise the native operands
    // captured with the displayed sheet. Never reconstruct SQL FLOATs from UI decimals.
    internal static void RequireDisplayedExtraLines(Original? displayedGraph,SqlServerActs.ActSheetData displayed,
        SqlActExtraCommand.Original current)
    {
        if(displayedGraph is not null &&
            (!displayedGraph.Header.Identity.SameNative(current.Header.Identity) || displayedGraph.Header.ActId!=current.Header.ActId))
            throw new SqlWriteDependencyException("Изменился исходный акт доппозиции.");
        var ids=displayed.Positions.Where(p=>p.LineId.HasValue).ToDictionary(p=>p.PositionId);
        if(current.Lines.Count!=ids.Count || current.Lines.Any(line=>!ids.TryGetValue(line.PositionId,out var row) ||
            row.LineId!=line.Id))
            throw new SqlWriteDependencyException("Изменился состав исходных строк КС.");
        var nativeRows=displayedGraph?.Rows.ToDictionary(row=>row.PositionId);
        var nativeExtras=displayedGraph?.FixedExtras.ToDictionary(row=>row.PositionId);
        foreach(var line in current.Lines)
        {
            var row=ids[line.PositionId];
            if(nativeExtras?.TryGetValue(line.PositionId,out var extra)==true)
            {
                if(extra.MatchesNativeLine(line)) continue;
            }
            else if(nativeRows?.TryGetValue(line.PositionId,out var ordinary)==true)
            {
                if(ordinary.Quantity.Value is double quantity && SameNativeAmount(quantity,line.Qty) &&
                    ordinary.Formula==line.Formula &&
                    SameNativeAmount(ordinary.HistoricalPrice??(double)ordinary.Price.Value!,line.Price) &&
                    SameNativeAmount(ordinary.HistoricalWorkPrice??(double)ordinary.WorkPrice.Value!,line.WorkPrice))
                    continue;
            }
            else if(displayedGraph is null && row.MatchesNativeActLine(line))
                continue;
            throw new SqlWriteDependencyException("Нативные исходные строки КС изменились. Обновите КС перед правкой.");
        }
    }

    private static Original CaptureExtraEvidence(SqlConnection conn,SqlTransaction tx,Original original,long[] ids,
        CancellationToken token,Original? priorExtraGraph=null,IReadOnlyCollection<long>? extraTargets=null)
    {
        var header=original.Header;
        var requested=extraTargets?.ToHashSet();
        if(requested is not null && (!original.FullFormulaScope || !requested.IsSubsetOf(original.FixedExtras.Select(l=>l.PositionId))))
            throw new SqlWriteDependencyException("Explicit extra target is missing from the current act.");
        var linked=(priorExtraGraph is not null ? priorExtraGraph.EvidenceExtras :
            original.FixedExtras.Where(l=>l.Formula.Contains('@') || requested?.Contains(l.PositionId)==true))
            .Select(l=>l.NativeLine).ToArray();
        if(linked.Length==0) return original;
        // The quantity DML leaves the exact manual financial header intact;
        // the normal projection resolves allocations from the resulting lines.
        var sources=ids.ToHashSet();
        var evidence=SqlActExtraCommand.ReadFormulaEvidence(conn,tx,header,linked,
            priorExtraGraph?.LinkedExtraEvidence?.Positions.ToDictionary(p=>p.Id,p=>p.SystemId),token,sources);
        if(priorExtraGraph is null)
        {
            if(evidence.Positions.Count!=linked.Length ||
                !evidence.ExistingLineIds.SequenceEqual(linked.Select(l=>l.Id).Order()))
                throw new SqlWriteDependencyException("Linked extra membership is incomplete.");
            try
            {
                foreach(var line in linked.Where(l=>l.Formula.Contains('@')))
                    ActQuantityFormulas.RequireAllowedStoredReferences(line.Formula,sources);
                _=SqlActExtraCommand.BuildFormulaPlan(linked,sources,linked.Select(l=>
                    (l.PositionId,NativeAmount(SqlWriteValue.From(l.Qty)),l.Formula,false)).ToArray(),evidence,token);
            }
            catch(Exception ex) when(ex is not SqlWriteDependencyException &&
                ex is (InvalidOperationException or FormatException or ArgumentException or OverflowException))
            { throw new SqlWriteDependencyException("Linked extra formula original is invalid."); }
        }
        return original with {LinkedExtraEvidence=evidence};
    }

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long contractId, long actId,
        long[] ids, CancellationToken token = default,bool fullFormulaScope=false,IReadOnlyCollection<long>? extraTargets=null,
        bool captureUnselectedCharges=false,bool captureRestMoney=false,long expectedGrossAdjustmentCents=0,
        bool allowExtraFinancialMetadata=false,bool tryExtraFinancialMetadata=false,bool allowChildStage=false,
        bool tryOrdinaryInitialOnly=false,bool requireOrdinaryInitialOnly=false,SqlKsReadModel? readModel=null,
        bool allowUnrelatedFormulas=false)
    {
        // Only a graph write holding the exclusive legal fence needs the
        // extra charge witness. Ordinary independent edits keep their scope.
        // Material in a special form is derived from the same quantity graph.
        // Admit it only with exact native form/tag/rules/rounding evidence in
        // the header; the same evidence is fenced and compared before/after DML.
        if((allowExtraFinancialMetadata || tryExtraFinancialMetadata || allowChildStage) && !fullFormulaScope)
            throw new SqlWriteDependencyException("Extra financial metadata or child stage requires a complete quantity graph.");
        SqlActChargeOriginal ReadHeader(bool includeMetadata,bool childStage)=>SqlActChargeOriginal.ReadGroup(conn,tx,contractId,actId,
            [SqlActChargeField.Pnr],token,requireUnstaged:!childStage,allowExtras:true,captureUnselected:captureUnselectedCharges||fullFormulaScope,
            allowSpecialForms:true,expectedGrossAdjustmentCents:expectedGrossAdjustmentCents,
            allowAdjustedSpecialForms:expectedGrossAdjustmentCents!=0,allowExtraFinancialMetadata:includeMetadata,readModel:readModel).Single();
        SqlActChargeOriginal header;
        try
        {
            header=requireOrdinaryInitialOnly
                ? ReadOrdinaryInitialOnlyHeader(conn,tx,contractId,actId,token,captureUnselectedCharges,readModel:readModel)
                : ReadHeader(allowExtraFinancialMetadata,allowChildStage);
        }
        catch(SqlWriteDependencyException) when(tryExtraFinancialMetadata && !allowExtraFinancialMetadata && !allowChildStage)
        {
            // The existing-extra opt-in may retry only the header. First
            // preserve the narrower KS-3 metadata admission; then allow a
            // child stage (not a physical stage or stage_src target).
            try
            {
                header=ReadHeader(true,false);
                if(header.ExtraFinancialStorageDigest is null) throw;
                allowExtraFinancialMetadata=true;
            }
            catch(SqlWriteDependencyException)
            {
                header=ReadHeader(true,true);
                allowChildStage=true;
                // Keep the native metadata capability through inverse even
                // if the keys were absent in the displayed child-stage graph.
                allowExtraFinancialMetadata=true;
            }
        }
        catch(SqlWriteDependencyException) when(tryOrdinaryInitialOnly && !requireOrdinaryInitialOnly &&
            !allowExtraFinancialMetadata && !tryExtraFinancialMetadata && !allowChildStage && expectedGrossAdjustmentCents==0)
        {
            header=ReadOrdinaryInitialOnlyHeader(conn,tx,contractId,actId,token,captureUnselectedCharges,readModel:readModel);
        }
        // The complete graph binds the exact financial settings and gross,
        // independent of the stored SMR mode or allocation policy.
        if(expectedGrossAdjustmentCents!=0 &&
            (!fullFormulaScope || header.Identity.SpecialForm is null))
            throw new SqlWriteDependencyException("Корректировка требует полного проверенного графа особой формы.");
        var graph=ReadRows(conn,tx,header,ids,token,fullFormulaScope,extraTargets:extraTargets,captureRestMoney:captureRestMoney,
            allowUnrelatedFormulas:allowUnrelatedFormulas);
        return CaptureStructuralLegal(conn,tx,graph with
            { AllowExtraFinancialMetadata=allowExtraFinancialMetadata,AllowChildStage=allowChildStage },token,readModel);
    }

    private static SqlActChargeOriginal ReadOrdinaryInitialOnlyHeader(SqlConnection conn,SqlTransaction tx,
        long contractId,long actId,CancellationToken token,bool captureUnselected,
        SqlActChargeOriginal? currentInTransaction=null,SqlKsReadModel? readModel=null) =>
        SqlActChargeOriginal.ReadGroup(conn,tx,contractId,actId,[SqlActChargeField.Pnr],token,
            requireUnstaged:true,currentInTransaction:currentInTransaction,captureUnselected:captureUnselected,
            allowOrdinaryInitialOnly:true,readModel:readModel).Single().WithOrdinaryInitialSignedPeer(conn,tx,token);

    internal static bool SupportsIndependentFormulaQuantityHeader(SqlActChargeOriginal header) =>
        header is {SpecialFinancialCharge:false,FullRestOnly:false,ExtraFinancialStorageDigest:null,
            OrdinaryInitialSignedPeer:null,DisplayedOpeningGraph:null} && header.Identity is
            {Signed:false,Form:"",DocumentKind:"main",BaseContractId:null,ExplicitGroup:null,GroupFingerprint:null,
             SpecialForm:null,LinkedInitialNet:null,GrossAdjustmentCents:0,SectionJson:"",SmrBySystem:false,ManualTotalCents:-1} &&
        SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,header.Identity.SmrMode);

    // Large formula-free sheets use one reviewed header on the same owned
    // Snapshot, rather than recapturing legal/group membership per batch.
    internal static IEnumerable<Original> ReadPlainBatches(SqlConnection conn,SqlTransaction tx,
        long contractId,long actId,long[] ids,CancellationToken token,bool tryOrdinaryInitialOnly=false,SqlKsReadModel? readModel=null,
        bool allowUnrelatedFormulas=false)
    {
        if(tx.IsolationLevel!=IsolationLevel.Snapshot)
            throw new InvalidOperationException("Plain batch capture requires the owned Snapshot.");
        SqlActChargeOriginal header;
        try
        {
            header=SqlActChargeOriginal.Read(conn,tx,contractId,actId,SqlActChargeField.Pnr,token,
                requireUnstaged:true,allowExtras:true,allowSpecialForms:true,readModel:readModel);
        }
        catch(SqlWriteDependencyException) when(tryOrdinaryInitialOnly)
        {
            header=ReadOrdinaryInitialOnlyHeader(conn,tx,contractId,actId,token,captureUnselected:false,readModel:readModel);
        }
        if(allowUnrelatedFormulas && !SupportsIndependentFormulaQuantityHeader(header))yield break;
        foreach(var batch in ids.Chunk(MaxSelectionRows))
        {
            token.ThrowIfCancellationRequested();
            Original? original=null;
            try { original=ReadRows(conn,tx,header,batch,token,false,allowUnrelatedFormulas:allowUnrelatedFormulas); }
            catch(SqlWriteDependencyException) { /* Unsupported batch stays read-only. */ }
            if(original is not null) yield return original;
        }
    }

    private static Original ReadRows(SqlConnection conn,SqlTransaction tx,SqlActChargeOriginal header,
        long[] ids,CancellationToken token,bool fullFormulaScope,Original? priorExtraGraph=null,
        IReadOnlyCollection<long>? extraTargets=null,bool captureRestMoney=false,bool allowUnrelatedFormulas=false)
    {
        if(allowUnrelatedFormulas && (fullFormulaScope || !SupportsIndependentFormulaQuantityHeader(header)))
            throw new SqlWriteDependencyException("Independent quantity with unrelated formulas requires an ordinary act.");
        ids=Selection(ids,fullFormulaScope);
        var fixedFormulaTargets=FixedFormulaTargets(header,fullFormulaScope);
        var peerRowBudget=PeerEvidenceRowBudget(ids.Length,fullFormulaScope,fixedFormulaTargets:fixedFormulaTargets);
        var contractId=header.Identity.ContractId;
        var actId=header.ActId;
        var positional=header.Identity.SmrMode=="pos";
        // A complete special-form graph uses the same native line/DS witness
        // for extras regardless of the contract SMR mode. Narrow batches keep
        // their existing shape; only positional mode recalculates stored SMR.
        var specialGraph=fullFormulaScope && header.Identity.SpecialForm is not null;
        if(!SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,header.Identity.SmrMode) &&
            !(positional && fullFormulaScope))
            throw new SqlWriteDependencyException("Unsupported SMR mode or incomplete positional quantity graph.");
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        cmd.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
        cmd.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@full",SqlDbType.Bit).Value=fullFormulaScope;
        cmd.Parameters.Add("@count",SqlDbType.Int).Value=ids.Length;
        cmd.Parameters.Add("@formulaBytes",SqlDbType.Int).Value=MaxFormulaCharacters*sizeof(char);
        if(specialGraph)
            cmd.Parameters.Add("@specialTextBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength*sizeof(char);
        // A complete graph is selected by contract membership itself.
        // Exact count and ID-set comparison below reject extra/missing roots;
        // no large IN list or SQL Server's 2100-parameter limit.
        var names = fullFormulaScope ? Array.Empty<string>() : ids.Select((id,i) =>
        {
            var name = "@pos" + i;
            cmd.Parameters.Add(name, SqlDbType.BigInt).Value = id;
            return name;
        }).ToArray();
        var selectedPredicate=fullFormulaScope ? "" : " AND p.id IN ("+string.Join(",",names)+")";
        var peerPredicate=fullFormulaScope
            ? " AND EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id"+
              " WHERE p.id=al.position_id AND sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0)"
            : " AND al.position_id IN ("+string.Join(",",names)+")";
        cmd.CommandText = $$"""
            SELECT TOP (@count+1) al.id,p.id,p.system_id,al.qty,p.qty,p.price,ISNULL(p.work_price,0),
                   al.price,al.work_price,
                   CASE WHEN DATALENGTH(al.qty_formula)<=@formulaBytes THEN al.qty_formula END
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.act_lines al ON al.position_id=p.id AND al.act_id=@act
            WHERE sy.contract_id=@cid AND p.parent_id IS NULL
              AND p.out_of_kp=0 AND p.stage_src IS NULL
              AND (al.id IS NULL OR al.qty_formula IS NOT NULL)
              AND (@full=1 OR NOT EXISTS(SELECT 1 FROM dbo.act_lines f WHERE f.act_id=@act
                AND (f.qty_formula IS NULL{{(allowUnrelatedFormulas ? "" : " OR DATALENGTH(f.qty_formula)<>0")}})))
              AND (@full=0 OR @count=(SELECT COUNT_BIG(*) FROM dbo.positions root
                JOIN dbo.systems root_system ON root_system.id=root.system_id
                WHERE root_system.contract_id=@cid AND root.parent_id IS NULL AND root.out_of_kp=0))
              AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.act_lines'))
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.act_lines'))=7
            """ + selectedPredicate + " ORDER BY p.id; " +
            // Filter by the selected position, not the peer act's owner.
            // A foreign/orphan peer is corrupted evidence, not free balance.
            "SELECT TOP (" + (peerRowBudget + 1) + ") al.id,al.act_id,al.position_id,al.qty,al.price,al.work_price," +
            "CASE WHEN DATALENGTH(al.qty_formula)<=@formulaBytes THEN al.qty_formula END,a.contract_id," +
            "CASE WHEN DATALENGTH(al.qty_formula)>@formulaBytes THEN 1 ELSE 0 END " +
            "FROM dbo.act_lines al LEFT JOIN dbo.acts a ON a.id=al.act_id " +
            "WHERE (al.act_id IS NULL OR al.act_id<>@act)" + peerPredicate + " ORDER BY al.id;" +
            (fullFormulaScope ? " SELECT TOP ("+(MaxFixedExtras+1)+") al.id,al.position_id,al.qty,al.price,al.work_price,"+
                "CASE WHEN DATALENGTH(al.qty_formula)<=@formulaBytes THEN al.qty_formula END,"+
                "p.system_id,p.qty,owner_system.contract_id,p.parent_id"+
                " FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id"+
                " LEFT JOIN dbo.systems owner_system ON owner_system.id=p.system_id"+
                " WHERE al.act_id=@act AND p.out_of_kp=1"+
                (specialGraph ? " AND p.parent_id IS NULL AND p.stage_src IS NULL AND EXISTS("+
                    "SELECT 1 FROM dbo.systems es WHERE es.id=p.system_id AND es.contract_id=@cid)" : "")+
                " ORDER BY al.position_id,al.id;" : "") +
            (positional || specialGraph ? " SELECT a.smr_amount"+
                (specialGraph ? ",a.ds_no,a.ds_date,a.ds_extra,(SELECT COUNT_BIG(*) FROM dbo.act_lines nl WHERE nl.act_id=a.id)" : "")+
                " FROM dbo.acts a WHERE a.id=@act AND a.contract_id=@cid AND a.signed=0"+
                (specialGraph ? " AND (a.ds_no IS NULL OR DATALENGTH(a.ds_no)<=@specialTextBytes)"+
                    " AND (a.ds_date IS NULL OR DATALENGTH(a.ds_date)<=@specialTextBytes)"+
                    " AND (a.ds_extra IS NULL OR DATALENGTH(a.ds_extra)<=@specialTextBytes)" : "")+";" : "");
        if(allowUnrelatedFormulas)
        {
            // Same act, selected stable IDs; a transitive path must have
            // a direct incoming edge to one of these literal sources.
            // All formula mutations take the exclusive quantity graph gate,
            // while this command owns its shared gate and position aggregates.
            cmd.Parameters.Add("@maxOriginalRowsPlusOne",SqlDbType.Int).Value=SqlActExtraCommand.MaxOriginalRows+1;
            cmd.CommandText+=SqlActExtraCommand.IncomingExtraReferencesQuery(string.Join(",",names),sameAct:true);
        }
        // Full-rest already owns the selected contract's exclusive State fence.
        // Reuse the native totals/act kernel in the same provider command, not
        // another calculated overview or a read of other legal documents.
        if(captureRestMoney)
        {
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
            cmd.CommandText+=SqlContractDiscountCommand.RatesSql(maxActRows:MaxFullRestActRates);
        }
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        // Count all retained native formulas across the three result sets.
        var formulaBudget=new SqlFeedProjectionBudget();
        var rows = new List<Row>(ids.Length);
        var physicalLineIds=fullFormulaScope?new Dictionary<long,long>():null;
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(rows.Count==ids.Length || Enumerable.Range(4,3).Any(reader.IsDBNull))
                throw new SqlWriteDependencyException("Exact native position evidence unavailable.");
            var limit=Native(4);
            var price=Native(5);
            var work=Native(6);
            if(Amount(limit)<0 || !Reversible(price) || !Reversible(work))
                throw new SqlWriteDependencyException("Position prices cannot be restored exactly.");
            var quantity=SqlWriteValue.From(null);
            var formula="";
            double? historicalPrice=null,historicalWork=null;
            if(!reader.IsDBNull(0))
            {
                if(reader.IsDBNull(3)||reader.IsDBNull(7)||reader.IsDBNull(8))
                    throw new SqlWriteDependencyException("Exact native line evidence unavailable.");
                quantity=Native(3);
                formula=ReadBoundedFormula(reader,9,formulaBudget,alreadyBuffered:true) ??
                    throw new SqlWriteDependencyException("Exact native line formula unavailable.");
                if(!fullFormulaScope && formula.Length!=0)
                    throw new SqlWriteDependencyException("Formula outside exact reviewed graph.");
                if(NativeAmount(quantity)<=0.000001m)
                    throw new SqlWriteDependencyException("Existing line quantity is not exactly reversible.");
                var nativePrice=Native(7);
                var nativeWork=Native(8);
                if(!nativePrice.Equals(price)) historicalPrice=(double)nativePrice.Value!;
                if(!nativeWork.Equals(work)) historicalWork=(double)nativeWork.Value!;
                if(physicalLineIds is not null &&
                    !physicalLineIds.TryAdd(SqlInteger.ReadInt64(reader,1),SqlInteger.ReadInt64(reader,0)))
                    throw new SqlWriteDependencyException("Ambiguous native act-line membership.");
            }
            rows.Add(new(actId,SqlInteger.ReadInt64(reader,1),SqlInteger.ReadInt64(reader,2),
                quantity,limit,price,work,formula,historicalPrice,historicalWork));

            SqlWriteValue Native(int index)
            {
                var value=reader.GetDouble(index);
                if(!double.IsFinite(value)||Math.Abs(value)>1_000_000_000_000d)
                    throw new SqlWriteDependencyException("Native quantity or price outside reviewed bounds.");
                return SqlWriteValue.From(value);
            }
            static bool Reversible(SqlWriteValue value)=>
                SqlWriteValue.From((double)Amount(value)).Equals(value);
        }
        if(rows.Count!=ids.Length || !rows.Select(row=>row.PositionId).ToHashSet().SetEquals(ids) || !reader.NextResult())
            throw new SqlWriteDependencyException("Exact existing line selection unavailable.");
        // Refine the coarse SQL TOP once the exact historical price targets
        // are known. Encountering the first excess row rejects the full graph.
        peerRowBudget=PeerEvidenceRowBudget(rows,fullFormulaScope,fixedFormulaTargets);
        var otherLines=new List<OtherLine>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(otherLines.Count>=peerRowBudget)
                throw new SqlWriteDependencyException("Other-act quantity evidence exceeds the reviewed budget or is incomplete.");
            // A suppressed oversized peer formula is not a genuine SQL NULL.
            if(reader.FieldCount!=9 || reader.GetInt32(8)!=0)
                throw new SqlWriteDependencyException("Peer formula outside exact reviewed graph.");
            otherLines.Add(ReadOtherLine(reader,contractId,formulaBudget));
        }
        if(allowUnrelatedFormulas)
            SqlActExtraCommand.RequireNoIncomingExtraReferences(reader,ids.ToHashSet(),token,
                MaxSelectionRows,quantityEdit:true);
        if(reader.NextResult()!=(fullFormulaScope||positional||captureRestMoney) ||
            otherLines.Select(line=>(line.ActId,line.PositionId)).Distinct().Count()!=otherLines.Count)
            throw new SqlWriteDependencyException("Ambiguous other-act line membership.");
        var extras=new List<FixedExtra>();
        var extraOwners=new Dictionary<long,ExtraReadbackOwner>();
        if(fullFormulaScope)
        {
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if(extras.Count==MaxFixedExtras || Enumerable.Range(2,3).Any(reader.IsDBNull))
                    throw new SqlWriteDependencyException("Extra formulas or incomplete fixed-extra evidence.");
                var qty=reader.GetDouble(2);
                var formula=ReadBoundedFormula(reader,5,formulaBudget,alreadyBuffered:true);
                if(formula is null || (!ActQuantityInput.MatchesIndependentFormula(formula,qty) && !formula.Contains('@')))
                    throw new SqlWriteDependencyException("Extra formulas or incomplete fixed-extra evidence.");
                var price=reader.GetDouble(3);
                var work=reader.GetDouble(4);
                if(!double.IsFinite(qty)||qty<=0.000001d||qty>1_000_000_000_000d ||
                    !double.IsFinite(price)||Math.Abs(price)>1_000_000_000_000d ||
                    !double.IsFinite(work)||Math.Abs(work)>1_000_000_000_000d)
                    throw new SqlWriteDependencyException("Fixed extra native values outside reviewed bounds.");
                extras.Add(new(SqlInteger.ReadInt64(reader,0),SqlInteger.ReadInt64(reader,1),
                    SqlWriteValue.From(qty),SqlWriteValue.From(price),SqlWriteValue.From(work),formula));
                if(!reader.IsDBNull(6) && !reader.IsDBNull(7) && !reader.IsDBNull(8) && reader.IsDBNull(9) &&
                    SqlInteger.ReadInt64(reader,8)==contractId &&
                    !extraOwners.TryAdd(extras[^1].PositionId,new(SqlInteger.ReadInt64(reader,6),SqlWriteValue.From(reader.GetDouble(7)))))
                    throw new SqlWriteDependencyException("Ambiguous native extra-line membership.");
            }
            if(reader.NextResult()!=(positional||specialGraph||captureRestMoney))
                throw new InvalidDataException("Unexpected fixed-extra result shape.");
        }
        SqlWriteValue? smr=null;
        SpecialWorkWitness? specialWork=null;
        if(positional || specialGraph)
        {
            if(!reader.Read() || (positional && reader.IsDBNull(0)) || reader.FieldCount!=(specialGraph?5:1))
                throw new SqlWriteDependencyException("Missing native special-form graph or positional SMR.");
            double? stored=positional ? reader.GetDouble(0) : null;
            if(specialGraph)
            {
                // A zero-value orphan/child/foreign line could otherwise
                // hide behind an unchanged rounded aggregate. Every native
                // line must belong to the complete reviewed root/extra set.
                if(SqlInteger.ReadInt64(reader,4)!=rows.Count(row=>row.Quantity.Value is not null)+extras.Count ||
                    extras.Select(line=>line.PositionId).Distinct().Count()!=extras.Count)
                    throw new SqlWriteDependencyException("Incomplete native special-form work graph.");
                SqlWriteValue Ds(int ordinal)=>SqlWriteValue.From(reader.IsDBNull(ordinal)?null:reader.GetString(ordinal));
                specialWork=new(Ds(1),Ds(2),Ds(3));
            }
            if(reader.Read() || reader.NextResult()!=captureRestMoney)
                throw new SqlWriteDependencyException("Ambiguous native special-form graph or positional SMR.");
            if(stored is double nativeSmr)
            {
                if(!double.IsFinite(nativeSmr) || Math.Abs(nativeSmr)>1_000_000_000_000d)
                    throw new SqlWriteDependencyException("Unsupported positional SMR.");
                smr=SqlWriteValue.From(nativeSmr);
                var expected=CalculatedSmr(rows.Select(row=>(row,row.Quantity)),extras);
                if(!smr.Equals(expected))
                    throw new SqlWriteDependencyException("Stored positional SMR does not match the ordinary line calculation.");
            }
        }
        var original=new Original(header,rows.ToArray(),otherLines.ToArray(),fullFormulaScope,smr,
            fullFormulaScope?extras.ToArray():null)
        {
            SpecialWork=specialWork,ExtraReadbackOwners=fullFormulaScope?extraOwners:null,
            OrdinaryReadbackLineIds=physicalLineIds,
            AllowUnrelatedFormulas=allowUnrelatedFormulas,
            RestMoneyDigest=captureRestMoney
                ? FullRestMoneyDigest(actId,SqlContractDiscountCommand.ReadRatesResult(reader,token,maxActRows:MaxFullRestActRates))
                : null
        };
        // Only linked or explicitly selected extras need a native aggregate
        // witness. Close the prior result set before the optional second read.
        reader.Close();
        original=CaptureExtraEvidence(conn,tx,original,ids,token,priorExtraGraph,extraTargets);
        var closed=original.ClosedTotals();
        // An existing confirmed literal overrun is a native value, not an
        // instruction to increase it again. Keep the read narrow and allow
        // the normal receipt/Undo path to prove the complete before/after.
        if(!SupportsLiteralOverrun(original) && rows.Any(row=>ActQuantityPolicy.ExceedsKp(Amount(row.Quantity),
            Amount(row.Limit),closed.GetValueOrDefault(row.PositionId),0m)))
            throw new SqlWriteDependencyException("Existing quantity is above the remaining KP balance.");
        token.ThrowIfCancellationRequested();
        return original;
    }

    internal static string FullRestMoneyDigest(long actId,
        (double Rate,SqlContractDiscountCommand.ActRate[] Acts,SqlContractDiscountCommand.DependentMoney Money) read)
    {
        if(read.Acts.Length is <1 or >MaxFullRestActRates || !read.Acts.Any(act=>act.Id==actId) ||
            read.Acts.Select(act=>act.Id).Distinct().Count()!=read.Acts.Length)
            throw new SqlWriteDependencyException("Нет полного исходного состава сумм КС.");
        static long? Bits(double? value)=>value is double amount ? BitConverter.DoubleToInt64Bits(amount) : null;
        static (long? Smr,long? Transport,long? Pnr) Native(SqlContractDiscountCommand.DependentMoney money)=>
            (Bits(money.Smr),Bits(money.Transport),Bits(money.Pnr));
        // Selected act changes are already checked by the main receipt.
        var contract=Native(read.Money);
        return SqlActSignatureCommand.Digest(new
        {
            Discount=Bits(read.Rate),contract.Smr,contract.Transport,contract.Pnr,
            Peers=read.Acts.Where(act=>act.Id!=actId).OrderBy(act=>act.Id).Select(act=>
            {
                var money=Native(act.Money);
                return new {act.Id,act.Signed,act.Override,act.ManualCents,Discount=Bits(act.Rate),
                    money.Smr,money.Transport,money.Pnr};
            })
        });
    }

    internal static void RequireFullRestMoney(string? expected,string? actual)
    {
        if(expected is null || !string.Equals(expected,actual,StringComparison.Ordinal))
            throw new InvalidDataException("Закрытие остатка изменило суммы договора или соседних КС.");
    }

    private static SqlWriteValue CalculatedSmr(IEnumerable<(Row Row,SqlWriteValue Quantity)> lines,
        IEnumerable<FixedExtra> extras)
    {
        var ordered=lines.Where(line=>line.Quantity.Value is not null)
            .Select(line=>(PositionId:line.Row.PositionId,Qty:(double)line.Quantity.Value!,
                WorkPrice:line.Row.HistoricalWorkPrice??(double)line.Row.WorkPrice.Value!))
            .Concat(extras.Select(line=>(line.PositionId,Qty:(double)line.Quantity.Value!,WorkPrice:(double)line.WorkPrice.Value!)))
            .OrderBy(line=>line.PositionId);
        var amount=SqlServerDatabase.CalculateActWork(ordered.Select(line=>(line.Qty,line.WorkPrice)));
        if(!double.IsFinite(amount) || Math.Abs(amount)>1_000_000_000_000d)
            throw new SqlWriteDependencyException("Calculated positional SMR outside reviewed bounds.");
        return SqlWriteValue.From(amount);
    }

    private static IEnumerable<SqlWriteExpectation> HeaderDependencies(SqlActChargeOriginal header)
    {
        foreach(var dependency in header.Dependencies(bindGrossAdjustment:true)) yield return dependency;
        if(header.OrdinaryInitialSignedPeer is string signedPeer)
            yield return new(new(SqlWriteEntity.Act,header.ActId,"ordinary_initial_signed_peer"),
                SqlWriteValue.From(signedPeer));
    }

    private static IEnumerable<SqlWriteExpectation> Dependencies(Original original)
    {
        foreach(var dependency in HeaderDependencies(original.Header)) yield return dependency;
        if(original.FullFormulaScope)
            yield return new(new(SqlWriteEntity.Act,original.Header.ActId,"quantity_fixed_extras"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(original.FixedExtras)));
        if(original.LinkedExtraEvidence is { } evidence)
            yield return new(new(SqlWriteEntity.Act,original.Header.ActId,"quantity_linked_extra_evidence"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(evidence)));
        foreach(var row in original.Rows)
        {
            yield return new(new(SqlWriteEntity.Position,row.PositionId,"system_id"),SqlWriteValue.From(row.SystemId));
            yield return new(new(SqlWriteEntity.Position,row.PositionId,"qty"),row.Limit);
            yield return new(new(SqlWriteEntity.Position,row.PositionId,"price"),row.Price);
            yield return new(new(SqlWriteEntity.Position,row.PositionId,"work_price"),row.WorkPrice);
        }
        // One fingerprint target, no extra SQL lock per historical field.
        // Existing position Aggregate and exact peer reread remain authoritative.
        if(original.OtherLines.Length!=0)
            yield return new(new(SqlWriteEntity.Act,original.Header.ActId,"quantity_peer_native_fields"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(original.OtherLines.Select(l=>new
                {l.LineId,l.HistoricalPrice,l.HistoricalWorkPrice,l.Formula}))));
        foreach(var line in original.OtherLines)
            foreach(var dependency in OtherLineDependencies(line)) yield return dependency;
    }

    private static IEnumerable<SqlWriteExpectation> OtherLineDependencies(OtherLine line)
    {
        yield return new(new(SqlWriteEntity.ActLine,line.LineId,"act_id"),SqlWriteValue.From(line.ActId));
        yield return new(new(SqlWriteEntity.ActLine,line.LineId,"position_id"),SqlWriteValue.From(line.PositionId));
        yield return new(LogicalQuantity(line.ActId,line.PositionId),line.Quantity);
    }

    private static void RequireQuantityInRange(decimal requested)
    {
        if(requested<0m || requested>1_000_000_000_000m)
            throw new ArgumentOutOfRangeException(null,"Количество должно быть от 0 до 1 000 000 000 000.");
    }

    private static void RequireWithinBalance(Row row,decimal requested,decimal closed,decimal existing)
    {
        var limit=Amount(row.Limit);
        if(ActQuantityPolicy.ExceedsKp(requested,limit,closed,existing))
            throw new ArgumentOutOfRangeException(null,
                $"Объём {KsQuantityDisplay.Display(requested)} превышает доступный остаток по смете: "+
                $"{KsQuantityDisplay.Display(ActQuantityPolicy.Remaining(limit,closed))}.");
    }

    private static bool SupportsLiteralOverrun(Original captured)
    {
        var owner=captured.Header.Identity;
        return !captured.FullFormulaScope && !captured.AllowChildStage && !captured.AllowExtraFinancialMetadata &&
            !captured.HasManualFinancialSettings && captured.FixedExtras.Count==0 && captured.LinkedExtraEvidence is null &&
            !owner.Signed && string.IsNullOrEmpty(owner.Form) && owner.SpecialForm is null && owner.GrossAdjustmentCents==0 &&
            owner.LinkedInitialNet is null && SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,owner.SmrMode) &&
            captured.Rows.All(row=>row.ActId==captured.Header.ActId && row.Formula.Length==0);
    }

    internal static bool TryGetConfirmedOverrun(Original captured,long positionId,decimal quantity,out decimal remaining)
    {
        remaining=0m;
        if(positionId<=0 || quantity<=0.000001m || quantity>1_000_000_000_000m ||
            captured.Rows is not [var row] || row.PositionId!=positionId || !SupportsLiteralOverrun(captured) ||
            captured.OtherLines.Any(line=>line.PositionId!=positionId || line.Formula?.Value is string { Length:>0 })) return false;
        try { if(NativeAmount(SqlWriteValue.From((double)quantity))!=quantity) return false; }
        catch(SqlWriteDependencyException) { return false; }
        var closed=captured.ClosedElsewhere(positionId);
        remaining=ActQuantityPolicy.Remaining(Amount(row.Limit),closed);
        return ActQuantityPolicy.ExceedsKp(quantity,Amount(row.Limit),closed,Amount(row.Quantity));
    }

    private static IEnumerable<SqlWriteExpectation> WithOverrunEvidence(IEnumerable<SqlWriteExpectation> originals,
        long actId,decimal? amount)
    {
        foreach(var dependency in originals)
            if(dependency.Target.Field!=ApprovedOverrunField) yield return dependency;
        if(amount is decimal approved)
            yield return new(new(SqlWriteEntity.Act,actId,ApprovedOverrunField),SqlWriteValue.From((double)approved));
    }

    // Called only by the existing batch writer with its transaction-local
    // scoped originals. A bool alone must not skip the writer's own guard.
    internal bool AllowsBatchOverrun(Original current,long positionId,decimal quantity) =>
        approvedOverrun==quantity && TryGetConfirmedOverrun(current,positionId,quantity,out _) &&
        current.Header.ActId==original.Header.ActId && current.Header.Identity.SameNative(original.Header.Identity) &&
        SameNativeRows(current.Rows,original.Rows) && current.OtherLines.SequenceEqual(original.OtherLines);

    internal static SqlActQuantityCommand CreateOwnedSchema32(string nonce, Original captured,
        Guid operation, Guid session, IReadOnlyDictionary<long,decimal> inputs, Guid? atomicGroup = null,
        bool allowConfirmedOverrun=false)
    {
        ArgumentNullException.ThrowIfNull(captured);
        ArgumentNullException.ThrowIfNull(inputs);
        if(!Guid.TryParseExact(nonce,"N",out _)) throw new InvalidOperationException("Exact owned fixture nonce required.");
        if(captured.FullFormulaScope ||
            !SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,captured.Header.Identity.SmrMode) ||
            captured.AllowUnrelatedFormulas && !SupportsIndependentFormulaQuantityHeader(captured.Header) ||
            captured.Rows.Any(row=>row.Formula.Length!=0))
            throw new ArgumentException("Formula graphs require the shared graph planner.",nameof(captured));
        var ids = Selection(captured.Rows.Select(row=>row.PositionId));
        RequirePeerEvidenceBudget(captured);
        if(inputs.Count!=ids.Length || ids.Any(id=>!inputs.ContainsKey(id)) ||
            (ids.Length>1 && atomicGroup is null))
            throw new ArgumentException("Exact selected quantity inputs and group identity required.",nameof(inputs));
        // Freeze the original array; no caller mutation after submission.
        var original = new Original(captured.Header,captured.Rows.ToArray(),captured.OtherLines.ToArray())
            {AllowUnrelatedFormulas=captured.AllowUnrelatedFormulas};
        var closed=original.ClosedTotals();
        if(ids.Length!=1 && original.Rows.Any(row=>ActQuantityPolicy.ExceedsKp(Amount(row.Quantity),
            Amount(row.Limit),closed.GetValueOrDefault(row.PositionId),0m)))
            throw new SqlWriteDependencyException("Строку с превышением измените отдельно.");
        decimal? approved=null;
        if(allowConfirmedOverrun)
        {
            if(atomicGroup is not null || ids.Length!=1 || !TryGetConfirmedOverrun(captured,ids[0],inputs[ids[0]],out _))
                throw new SqlWriteDependencyException("Подтверждённое превышение относится только к одной проверенной строке без формул.");
            approved=inputs[ids[0]];
        }
        var changes = original.Rows.Select(row=>
        {
            var qty=inputs[row.PositionId];
            RequireQuantityInRange(qty);
            if(approved is null)
                RequireWithinBalance(row,qty,closed.GetValueOrDefault(row.PositionId),
                    SupportsLiteralOverrun(captured) ? Amount(row.Quantity) : 0m);
            var desired=SqlWriteValue.From(qty<=0.000001m ? null : (object)(double)qty);
            if(desired.Value is not null) _=NativeAmount(desired);
            return new[]{new SqlWriteChange(row.Target,row.Quantity,desired)}.Concat(row.HistoricalChanges(desired));
        }).SelectMany(changes=>changes).ToArray();
        return new(nonce,original,new(operation,session,FixtureKind,changes,
            WithOverrunEvidence(Dependencies(original),original.Header.ActId,approved),atomicGroup,original.Header.Identity.Epoch),
            approvedOverrun:approved);
    }

    internal static SqlActQuantityCommand CreateFormulaOwnedSchema32(string nonce,Original captured,
        Guid operation,Guid session,IReadOnlyList<SqlServerActs.ActQuantityEdit> edits,Guid group) =>
        CreateGraphCore(nonce,captured,operation,session,edits,group,false);

    internal static SqlActQuantityCommand CreateFullRestOwnedSchema32(string nonce,Original graph,
        FullRestOriginal balance,Guid operation,Guid session,Guid group)
    {
        ArgumentNullException.ThrowIfNull(balance);
        _=Selection(graph.Rows.Select(row=>row.PositionId),true);
        RequirePeerEvidenceBudget(graph);
        var closed=graph.ClosedTotals();
        var plan=KsClosePlan.AllRemaining(graph.Rows.Select(row=>(row.PositionId,Amount(row.Limit),
            closed.GetValueOrDefault(row.PositionId),Amount(row.Quantity),Amount(row.Price),false,row.Formula)));
        var quantities=CreateGraphCore(nonce,graph,operation,session,
            plan.Edits.Select(edit=>new SqlServerActs.ActQuantityEdit(edit.PositionId,edit.Qty,"",false)).ToArray(),group,true);
        var charges=balance.Charges.ToArray();
        var amounts=KsClosePlan.RemainingCharges(balance.Smr,balance.Transport,balance.Pnr,
            balance.OtherActs.Select(a=>(a.Smr,a.Transport,a.Pnr)),graph.Header.Identity.SmrMode=="pos");
        var chargeChanges=charges.Select(c=>new SqlWriteChange(SqlActChargeCommand.Target(c),c.Value,
            SqlActChargeOriginal.Prepare(c.Field switch
            {
                SqlActChargeField.Pnr=>amounts.Pnr,
                SqlActChargeField.Transport=>amounts.Transport,
                SqlActChargeField.Smr=>amounts.Smr ?? throw new InvalidOperationException("Manual positional SMR is forbidden."),
                _=>throw new ArgumentOutOfRangeException()
            })));
        return new(nonce,quantities.original,new(operation,session,FixtureKind,
            quantities.Intent.Changes.Concat(chargeChanges),
            // Only non-change expectations from the sub-intent are needed;
            // the constructor canonicalizes and validates all change originals.
            quantities.Intent.Expectations.Concat(balance.Dependencies(graph.Header.Identity.ContractId)),
            group,graph.Header.Identity.Epoch),balance with
            { Charges=charges,OtherActs=balance.OtherActs.ToArray() });
    }

    private static SqlActQuantityCommand CreateGraphCore(string nonce,Original captured,
        Guid operation,Guid session,IReadOnlyList<SqlServerActs.ActQuantityEdit> edits,Guid group,bool allowEmpty)
    {
        ArgumentNullException.ThrowIfNull(captured);
        ArgumentNullException.ThrowIfNull(edits);
        if(!Guid.TryParseExact(nonce,"N",out _) || !captured.FullFormulaScope || group==Guid.Empty)
            throw new ArgumentException("Exact owned full formula graph required.");
        var ids=Selection(captured.Rows.Select(row=>row.PositionId),true);
        RequirePeerEvidenceBudget(captured);
        if(ids.Length==0 && captured.FixedExtras.Count==0)
            throw new SqlWriteDependencyException("Complete quantity graph has no editable positions.");
        var sources=ids.ToHashSet();
        var extraIds=captured.EvidenceExtras.Select(l=>l.PositionId).ToHashSet();
        if((edits.Count==0 && !allowEmpty) || edits.Count>ids.Length+extraIds.Count || edits.Select(edit=>edit.PositionId).Distinct().Count()!=edits.Count ||
            edits.Any(edit=>!sources.Contains(edit.PositionId) && !extraIds.Contains(edit.PositionId) ||
                edit.AllowOver||edit.Formula is null||edit.Formula.Length>1024))
            throw new ArgumentException("Exact formula edit selection without overruns required.",nameof(edits));
        var original=captured with { Rows=captured.Rows.ToArray(),OtherLines=captured.OtherLines.ToArray(),
            ExtraLines=captured.FixedExtras.ToArray() };
        var byId=original.Rows.ToDictionary(row=>row.PositionId);
        var closed=original.ClosedTotals();
        var lines=original.Rows.Where(row=>row.Quantity.Value is not null).ToDictionary(row=>row.PositionId,
            row=>(QtyFormula:row.Formula,Qty:Amount(row.Quantity)));

        var linkedExtras=original.EvidenceExtras.ToDictionary(l=>l.PositionId);
        var extraQuantities=new Dictionary<long,(decimal Qty,string Formula,bool FromEdit)>();
        var ordinaryQuantities=new Dictionary<long,decimal>();
        foreach(var extra in linkedExtras.Values)
            lines.Add(extra.PositionId,(extra.Formula,Amount(extra.Quantity)));

        // Validate existing reference ownership as well as edited references.
        // The ordinary calculator validates syntax, cycles, bounds and order.
        var existingFormulas=ActQuantityFormulas.Calculate(lines,lines.ToDictionary(pair=>pair.Key,
            pair=>(pair.Value.Qty,pair.Value.QtyFormula)),sources);
        var linkedEvaluation=existingFormulas.Count!=0 || edits.Any(edit=>edit.Formula.Contains('@'));
        var independentLines=new Dictionary<long,(string QtyFormula,decimal Qty)>();
        foreach(var edit in edits)
        {
            RequireQuantityInRange(edit.Qty);
            if(edit.Formula.Length!=0 && !edit.Formula.Contains('@'))
            {
                var parsed=ActQuantityInput.Parse(edit.Formula,new Dictionary<long,string>());
                if(parsed.Quantity!=edit.Qty || parsed.Formula!=edit.Formula)
                    throw new ArgumentException("Exact parsed literal formula required.",nameof(edits));
            }
            // Same sequential plan as the ordinary batch. Keep native SQL
            // roundtrip between input edits, just as a preceding write would.
            foreach(var (pid,newQty,formula,fromEdit) in ActCommandPolicy.PlanFormulaUpdates(
                linkedEvaluation?lines:independentLines,sources,edit.PositionId,edit.Qty,edit.Formula))
            {
                var old=lines.GetValueOrDefault(pid).Qty;
                RequireQuantityInRange(newQty);
                if(byId.TryGetValue(pid,out var row))
                    RequireWithinBalance(row,newQty,closed.GetValueOrDefault(pid),old);
                if(linkedExtras.ContainsKey(pid))
                    extraQuantities[pid]=(newQty,formula,fromEdit || extraQuantities.GetValueOrDefault(pid).FromEdit);
                else
                    ordinaryQuantities[pid]=newQty;
                if(newQty<=0.000001m) lines.Remove(pid);
                else lines[pid]=(formula,Money.FromDouble((double)newQty));
            }
        }
        // The sequential calculator sees the legacy six-decimal conversion
        // after each edit, but SQL persists the original calculated value.
        // Never rewrite an untouched native quantity from its rounded input.
        SqlWriteValue DesiredQuantity(Row row)=>ordinaryQuantities.TryGetValue(row.PositionId,out var planned)
            ? SqlWriteValue.From(planned<=0.000001m ? null : (object)(double)planned)
            : row.Quantity;
        var changes=original.Rows.SelectMany(row=>new SqlWriteChange[]
        {
            new(row.Target,row.Quantity,DesiredQuantity(row)),
            new(row.FormulaTarget,SqlWriteValue.From(row.Formula),
                SqlWriteValue.From(lines.TryGetValue(row.PositionId,out var planned) ? planned.QtyFormula : ""))
        }).Concat(original.Rows.SelectMany(row=>row.HistoricalChanges(DesiredQuantity(row)))).ToList();
        var extraUpdates=extraQuantities.Select(pair=>(PositionId:pair.Key,pair.Value.Qty,
            pair.Value.Formula,pair.Value.FromEdit))
            .Where(update=>(double)update.Qty!=(double)linkedExtras[update.PositionId].Quantity.Value! ||
                update.Formula!=linkedExtras[update.PositionId].Formula).ToArray();
        var plannedExtras=extraUpdates.Length==0 ? null : SqlActExtraCommand.BuildFormulaPlan(
            original.EvidenceExtras.Select(l=>l.NativeLine).ToArray(),sources,extraUpdates,
            original.LinkedExtraEvidence??throw new SqlWriteDependencyException("Missing linked extra evidence."));
        // The legacy formula plan also deletes dependent extras when a
        // positive or ordinary-source edit computes zero. The same native
        // evidence, terminal readback and history barrier cover that result.
        // As in SaveQuantityBatchCore, only nonempty manual section allocation
        // blocks the charge batch. The stored manual total and automatic
        // SMR-by-system flag are exact header dependencies, not batch outputs.
        // The metadata graph has its own exact outer terminal witness.
        // A reviewed ordinary owner with child stages uses the same contract-local
        // balance and protected-extra graph. Physical stages remain excluded.
        if(allowEmpty && original.Header.Identity.SectionJson.Length!=0 &&
            plannedExtras?.Edits.Any(edit=>edit.AfterLine is null)==true)
            throw new SqlWriteDependencyException("Удаление доппозиции при полном закрытии требует отдельного финансового маршрута.");
        if(plannedExtras is not null) changes.AddRange(plannedExtras.Changes());
        if(original.Header.Identity.SmrMode=="pos")
        {
            if(original.PositionalSmr is null)
                throw new ArgumentException("Exact positional SMR original required.",nameof(captured));
            changes.Add(new(original.SmrTarget,original.PositionalSmr,
                CalculatedSmr(original.Rows.Select(row=>(row,DesiredQuantity(row))),ExpectedExtras(original,plannedExtras))));
        }
        var dependencies=Dependencies(original);
        if(!allowEmpty && original.HasManualFinancialSettings && plannedExtras?.Edits.Any(edit=>edit.AfterLine is null)==true)
            dependencies=dependencies.Append(StructuralLegalExpectation(original));
        return new(nonce,original,new(operation,session,FixtureKind,changes,
            dependencies,group,original.Header.Identity.Epoch),preparingFullRest:allowEmpty);
    }

    private static FixedExtra[] ExpectedExtras(Original basis,SqlActExtraCommand.FormulaDeletionPlan? plan)
        =>plan is null ? basis.FixedExtras.ToArray() : basis.FixedExtras.Select(line=>
        {
            var expected=plan.ExpectedLine(line.NativeLine);
            return expected is null ? null : line with {Quantity=SqlWriteValue.From(expected.Qty),Formula=expected.Formula};
        }).OfType<FixedExtra>().ToArray();

    private static SqlActExtraCommand.FormulaDeletionEvidence? ExpectedExtraEvidence(Original basis,
        SqlActExtraCommand.FormulaDeletionPlan? plan)
        =>basis.LinkedExtraEvidence is not { } evidence || plan is null ? basis.LinkedExtraEvidence :
            evidence with {Positions=evidence.Positions.Select(plan.ExpectedPosition).OfType<SqlActExtraCommand.Position>().ToArray(),
                ExistingLineIds=evidence.ExistingLineIds.Except(plan.Edits.Where(e=>e.AfterLine is null).Select(e=>e.Before.Id)).ToArray()};

    internal SqlActQuantityCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        if(IsStructural) throw new InvalidOperationException("Удаление зависимой доппозиции меняет ID; требуется отдельное восстановление.");
        // The inverse already contains the exact confirmed postimage in Expected.
        // Validate once and refuse a no-op/reused identity before rebuilding the graph.
        var inverse=SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind);
        var postimage=inverse.Changes.ToDictionary(change=>change.Target,change=>change.Expected);
        var next=original with { Rows=original.Rows.Select(row=>row with
        {
            Quantity=postimage[row.Target],
            Formula=original.FullFormulaScope
                ? (string)postimage[row.FormulaTarget].Value! : row.Formula,
            HistoricalPrice=postimage.TryGetValue(row.HistoricalPriceTarget,out var price)
                ? (double?)price.Value : row.HistoricalPrice,
            HistoricalWorkPrice=postimage.TryGetValue(row.HistoricalWorkTarget,out var work)
                ? (double?)work.Value : row.HistoricalWorkPrice
        }).ToArray(),
            PositionalSmr=original.PositionalSmr is null ? null :
                postimage[original.SmrTarget],
            ExtraLines=original.FullFormulaScope ? ExpectedExtras(original,extraPlan) : null,
            LinkedExtraEvidence=ExpectedExtraEvidence(original,extraPlan)
        };
        var nextRest=fullRest is null ? null : fullRest with
        {
            Charges=fullRest.Charges.Select(c=>c.Advance(
                postimage[SqlActChargeCommand.Target(c)])).ToArray()
        };
        if(extraPlan is not null)
        {
            // The common inverse preserves unrelated dependencies. Advance
            // only the two exact graph digests changed by this own receipt.
            var advanced=Dependencies(next).Where(e=>e.Target.Field is "quantity_fixed_extras" or "quantity_linked_extra_evidence");
            inverse=new(operation,owner,FixtureKind,inverse.Changes,
                inverse.Expectations.Where(e=>e.Target.Field is not ("quantity_fixed_extras" or "quantity_linked_extra_evidence"))
                    .Concat(advanced),inverse.AtomicGroupId,inverse.ProtocolEpoch);
        }
        decimal? approved=null;
        if(next.Rows is [var row] && !next.FullFormulaScope && inverse.AtomicGroupId is null)
        {
            var prior=inverse.Changes.Single(change=>change.Target==row.Target).Desired;
            if(prior.Value is double && TryGetConfirmedOverrun(next,row.PositionId,NativeAmount(prior),out _))
                approved=NativeAmount(prior); // exact prior value from own confirmed receipt, not a new edit
        }
        if(approved is not null || inverse.Expectations.Any(e=>e.Target.Field==ApprovedOverrunField))
            inverse=new(operation,owner,FixtureKind,inverse.Changes,
                WithOverrunEvidence(inverse.Expectations,next.Header.ActId,approved),inverse.AtomicGroupId,inverse.ProtocolEpoch);
        return new(FixtureNonce,next,inverse,nextRest,issued,approvedOverrun:approved);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact quantity intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    // The existing terminal graph checks the exact allocation header and
    // stored amounts after the provisional journal, including ordinary forms.
    private bool RequiresManualExtraProof=>original.FullFormulaScope &&
        original.FixedExtras.Count!=0 && original.HasManualFinancialSettings;
    private bool RequiresSpecialWorkProof=>original.Header.Identity.SpecialForm is not null &&
        (original.Header.Identity.SmrMode=="pos" || original.LinkedExtraEvidence is not null ||
            original.FullFormulaScope && original.Header.Identity.GrossAdjustmentCents!=0 || RequiresManualExtraProof ||
            original.AllowExtraFinancialMetadata || original.AllowChildStage);
    internal bool RequiresTerminalGraph=>approvedOverrun is not null || IsStructural || RequiresSpecialWorkProof || RequiresManualExtraProof ||
        original.AllowExtraFinancialMetadata || original.AllowChildStage ||
        original.Header.Identity.LinkedInitialNet is not null ||
        // Ordinary full-rest's native contract/peer money witness must
        // survive the provisional journal, including a no-op.
        issued is not null || fullRest is not null || extraPlan?.Evidence.ProtectedLinks is {Count:>0};

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        ApplyCore(conn,tx,intent,recordReceipt:false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(!RequiresTerminalGraph)
            throw new InvalidOperationException("The terminal graph requires structural or protected financial quantity evidence.");
        return ApplyCore(conn,tx,intent,recordReceipt:true);
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool recordReceipt)
    {
        RequireIntent(intent);
        var header=original.Header;
        issued?.RequireCurrent(conn,tx,header.Identity.ContractId);
        var ids=original.Rows.Select(row=>row.PositionId).ToArray();
        var captureCharges=extraPlan is not null || fullRest is not null || wholeContractScope || RequiresTerminalGraph;
        var initialOnly=header.Identity.LinkedInitialNet is { };
        if(initialOnly)
            SqlActChargeOriginal.RequireOrdinaryInitialStorage(conn,tx,header.Identity.AgreementId,
                header.Identity.ObjectId,header.Identity.BaseNumber??header.Identity.DocumentNumber,header.Identity.LinkedInitialNet,holdLock:true);
        var current=Read(conn,tx,header.Identity.ContractId,header.ActId,ids,fullFormulaScope:original.FullFormulaScope,
            extraTargets:original.LinkedExtraEvidence?.Positions.Select(p=>p.Id).ToArray(),
            captureUnselectedCharges:captureCharges,captureRestMoney:fullRest is not null,
            expectedGrossAdjustmentCents:header.Identity.GrossAdjustmentCents,
            allowExtraFinancialMetadata:original.AllowExtraFinancialMetadata,allowChildStage:original.AllowChildStage,
            requireOrdinaryInitialOnly:initialOnly,allowUnrelatedFormulas:original.AllowUnrelatedFormulas);
        if(!current.Header.Identity.SameNative(header.Identity) || !current.OtherLines.SequenceEqual(original.OtherLines) ||
            current.Header.OrdinaryInitialSignedPeer!=header.OrdinaryInitialSignedPeer ||
            !current.FixedExtras.SequenceEqual(original.FixedExtras) ||
            !SqlActExtraCommand.SameFormulaEvidence(current.LinkedExtraEvidence,original.LinkedExtraEvidence) ||
            !Equals(current.PositionalSmr,original.PositionalSmr))
            throw new SqlWriteDependencyException("Act legal identity, positional SMR or other-act remaining quantity changed.");
        financialDeletion?.RequireBefore(current,original);
        var financialPeers=financialDeletion is null && original.AllowExtraFinancialMetadata &&
            (header.Identity.SpecialForm is not null || current.Header.ExtraFinancialStorageDigest is not null)
            ? SqlActChargeOriginal.ReadFinancialPeers(conn,tx,current.Header.Identity,header.ActId) : null;
        // The common executor already holds the shared protocol lock.
        // Mixed operations must not bypass a disabled constituent writer.
        if(fullRest is not null) RequireConstituent(SqlActChargeCommand.FixtureKind);
        if(extraPlan is not null) RequireConstituent(SqlActExtraCommand.FixtureKind);

        void RequireConstituent(string kind)
        {
            using var admitted=new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1",conn,tx);
            admitted.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=kind;
            if(SqlInteger.RequireInt32(admitted.ExecuteScalar())!=1)
                throw new SqlWriteDependencyException("Constituent KS writer is not admitted.");
        }
        if(fullRest is not null)
        {
            var (totals,_)=Totals.ReadOneWithRules(conn,checked((int)header.Identity.ContractId),default,tx,32);
            var acts=SqlServerActs.ActsOfVersion(conn,header.Identity.ContractId,tx,32);
            var currentBalance=CaptureFullRest(current,totals ??
                throw new SqlWriteDependencyException("Missing contract totals."),acts,fullRest.Charges);
            if(!fullRest.SameBalance(currentBalance))
                throw new SqlWriteDependencyException("Contract or other-act remaining charges changed.");
        }
        var desired=new List<(long PositionId,decimal Qty)>();
        var formulas=original.FullFormulaScope ? new Dictionary<long,string>() : null;
        var beforeById=original.Rows.ToDictionary(row=>row.PositionId);
        var changesByTarget=intent.Changes.ToDictionary(change=>change.Target);
        var restoredPrices=new Dictionary<long,(double? Price,double? Work)>();
        var expectedRows=new Dictionary<long,Row>();
        foreach(var row in current.Rows)
        {
            var before=beforeById[row.PositionId];
            if(!(row with { Quantity=before.Quantity,Formula=before.Formula }).SameNative(before))
                throw new SqlWriteDependencyException("Quantity line membership or dependency changed.");
            var change=changesByTarget[row.Target];
            if(!change.Expected.Equals(row.Quantity))
                throw new SqlWriteConflictException(new(change.Target,change.Expected,row.Quantity,change.Desired,Isolated:false));
            var changed=!change.Expected.Equals(change.Desired);
            var expression=row.Formula;
            if(formulas is not null)
            {
                var formulaChange=changesByTarget[row.FormulaTarget];
                var actual=SqlWriteValue.From(row.Formula);
                if(!formulaChange.Expected.Equals(actual))
                    throw new SqlWriteConflictException(new(formulaChange.Target,formulaChange.Expected,actual,formulaChange.Desired,Isolated:false));
                changed|=!formulaChange.Expected.Equals(formulaChange.Desired);
                expression=(string)formulaChange.Desired.Value!;
            }
            double? DesiredHistorical(SqlWriteTarget target,double? actual)
            {
                if(!changesByTarget.TryGetValue(target,out var priceChange))
                {
                    if(actual.HasValue) throw new InvalidDataException("Missing historical price receipt target.");
                    return null;
                }
                if(!priceChange.Expected.Equals(SqlWriteValue.From(actual)))
                    throw new SqlWriteDependencyException("Historical line price changed.");
                var value=(double?)priceChange.Desired.Value;
                if(change.Desired.Value is null && value.HasValue ||
                    row.Quantity.Value is not null && change.Desired.Value is not null && !SameNativeAmount(value,actual))
                    throw new InvalidDataException("Quantity write cannot edit existing line prices.");
                return value;
            }
            var historicalPrice=DesiredHistorical(row.HistoricalPriceTarget,row.HistoricalPrice);
            var historicalWork=DesiredHistorical(row.HistoricalWorkTarget,row.HistoricalWorkPrice);
            expectedRows.Add(row.PositionId,row with {Quantity=change.Desired,Formula=expression,
                HistoricalPrice=historicalPrice,HistoricalWorkPrice=historicalWork});
            if(row.Quantity.Value is null && change.Desired.Value is not null &&
                (historicalPrice.HasValue || historicalWork.HasValue))
                restoredPrices.Add(row.PositionId,(historicalPrice,historicalWork));
            if(changed)
            {
                desired.Add((row.PositionId,change.Desired.Value is null ? 0m : NativeAmount(change.Desired)));
                formulas?.Add(row.PositionId,expression);
            }
        }
        // One caller-owned transaction. The exact charge CAS can fail
        // before any quantity DML; any later quantity/receipt failure rolls
        // back the charge changes and both audit entries as well.
        var chargeChanges=fullRest is null ? Array.Empty<SqlWriteAppliedChange>() :
            SqlActChargeCommand.ApplySelected(conn,tx,fullRest.Charges,intent,
                fullRestGraph:original.AllowExtraFinancialMetadata ? current : null);
        var wroteQuantity=desired.Count!=0 || extraPlan is not null;
        if(!wroteQuantity && !chargeChanges.Any(change=>!change.Before.Equals(change.After)) && !recordReceipt)
            return Receipt(intent,current,current,chargeChanges);
        if(extraPlan is not null)
            foreach(var edit in extraPlan.Edits)
                SqlServerActs.ApplyExistingFormulaLineCore(conn,tx,header.ActId,edit.Before.Id,
                    edit.Before.PositionId,edit.Quantity,edit.AfterLine?.Formula??edit.Before.Formula,true,
                    edit.RestoredPrivateAggregate);

        // No fallback. The ordinary set-based batch applies the exact graph
        // plan or direct quantities and calls the same positional SMR sync.
        // Its actual amount is part of the same receipt and transaction.
        if(desired.Count!=0)
        {
            if(!SqlServerActs.TryApplyPlainQuantityBatch(conn,tx,header.ActId,header.Identity.ContractId,desired,
                allowSingle:true,plannedFormulas:formulas,scopedOriginal:current,restoredPrices:restoredPrices,
                confirmedOverrun:approvedOverrun is null ? null : this))
                throw new SqlWriteDependencyException("Ordinary quantity batch no longer eligible.");
        }
        else if(extraPlan is not null && header.Identity.SmrMode=="pos")
            SqlServerDatabase.SyncActWork(conn,tx,new[]{header.ActId});
        if(wroteQuantity)
            SqlServerActs.LogQuantityBatch(conn,tx,header.ActId,header.Identity.ContractId,desired.Count+(extraPlan?.Edits.Count??0));
        // The journal is still provisional inside this transaction. Record
        // the exact planned receipt, then prove all its actual values with
        // the existing final graph read (also for a journaled no-op).
        // Any mismatch throws before COMMIT and rolls back both records.
        if(recordReceipt)
            SqlWriteReceiptStore.Record(conn,tx,intent,new SqlWriteReceipt(intent,
                intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired))));
        // Group membership was rechecked before DML under the shared legal
        // fence. Recheck native header, and the complete historical signed
        // peer only on the ordinary initial-cost path.
        var afterHeader=initialOnly
            ? ReadOrdinaryInitialOnlyHeader(conn,tx,header.Identity.ContractId,header.ActId,default,captureCharges,current.Header)
            : SqlActChargeOriginal.ReadGroup(conn,tx,header.Identity.ContractId,header.ActId,
            [SqlActChargeField.Pnr],requireUnstaged:!original.AllowChildStage,currentInTransaction:current.Header,
            allowExtras:true,captureUnselected:captureCharges,allowSpecialForms:true,
            expectedGrossAdjustmentCents:header.Identity.GrossAdjustmentCents,
            allowAdjustedSpecialForms:header.Identity.GrossAdjustmentCents!=0,
            allowExtraFinancialMetadata:original.AllowExtraFinancialMetadata).Single();
        if(afterHeader.OrdinaryInitialSignedPeer!=current.Header.OrdinaryInitialSignedPeer)
            throw new SqlWriteDependencyException("Изменились точные строки или реквизиты подписанной КС-2.");
        // Compare only the transaction's current preimage, not the displayed
        // metadata or Undo's old header. Earlier independent KS-3 edits survive.
        if(afterHeader.ExtraFinancialStorageDigest!=current.Header.ExtraFinancialStorageDigest)
            throw new SqlWriteDependencyException("Quantity graph changed unjournaled KS-3 financial metadata.");
        if(financialPeers is not null && financialPeers!=SqlActChargeOriginal.ReadFinancialPeers(conn,tx,afterHeader.Identity,header.ActId))
            throw new SqlWriteDependencyException("При изменении начислений изменились связанные КС или финансовые реквизиты договора.");
        if(captureCharges)
        {
            SqlWriteValue ExpectedCharge(SqlActChargeField field,SqlWriteValue before)
            {
                var target=new SqlWriteTarget(SqlWriteEntity.Act,header.ActId,SqlActChargeOriginal.Column(field));
                return changesByTarget.TryGetValue(target,out var change)?change.Desired:before;
            }
            var unselected=SqlActChargeOriginal.UnselectedFields([SqlActChargeField.Pnr]);
            if(!afterHeader.Value.Equals(ExpectedCharge(SqlActChargeField.Pnr,current.Header.Value)) ||
                !afterHeader.UnselectedAmounts.SequenceEqual(unselected.Select((field,i)=>
                    ExpectedCharge(field,current.Header.UnselectedAmounts[i]))))
                throw new InvalidDataException("Quantity graph changed an unjournaled financial amount.");
        }
        var after=ReadRows(conn,tx,afterHeader,ids,default,original.FullFormulaScope,
            priorExtraGraph:current.LinkedExtraEvidence is null ? null : current,
            captureRestMoney:fullRest is not null,allowUnrelatedFormulas:original.AllowUnrelatedFormulas);
        issued?.RequireCurrent(conn,tx,header.Identity.ContractId);
        if(fullRest is not null) RequireFullRestMoney(current.RestMoneyDigest,after.RestMoneyDigest);
        if(RequiresSpecialWorkProof && (current.SpecialWork is null || !current.SpecialWork.Equals(after.SpecialWork)))
            throw new SqlWriteDependencyException("Special-form work changed native DS requisites.");
        if(!after.Header.Identity.SameNative(header.Identity) || !after.OtherLines.SequenceEqual(current.OtherLines) ||
            !after.FixedExtras.SequenceEqual(ExpectedExtras(current,extraPlan)) ||
            after.Rows.Any(row=>!row.SameNative(expectedRows[row.PositionId])))
            throw new InvalidDataException("Quantity batch changed an unjournaled dependency.");
        if(extraPlan is not null)
            extraPlan.RequireAfter(after.LinkedExtraEvidence??throw new InvalidDataException("Missing dependent extra readback."));
        else if(!SqlActExtraCommand.SameFormulaEvidence(after.LinkedExtraEvidence,current.LinkedExtraEvidence))
            throw new InvalidDataException("Quantity batch changed linked extra evidence.");
        if(financialDeletion is not null)
            financialDeletion.RequireAfter(after,SqlActExtraCommand.ReadPayableLegal(conn,tx,after.Header,default,readModel:null));
        return Receipt(intent,current,after,chargeChanges);
    }

    private SqlWriteReceipt Receipt(SqlWriteIntent intent,Original before,Original after,
        IEnumerable<SqlWriteAppliedChange> chargeChanges)
    {
        var previous=before.Rows.ToDictionary(row=>row.PositionId);
        var targets=intent.Changes.Select(c=>c.Target).ToHashSet();
        var changes=after.Rows.SelectMany(row=>ReadChanges(previous[row.PositionId],row));
        IEnumerable<SqlWriteAppliedChange> ReadChanges(Row prior,Row row)
        {
            yield return new(row.Target,prior.Quantity,row.Quantity);
            if(before.FullFormulaScope)
                yield return new(row.FormulaTarget,SqlWriteValue.From(prior.Formula),SqlWriteValue.From(row.Formula));
            if(targets.Contains(row.HistoricalPriceTarget))
                yield return new(row.HistoricalPriceTarget,SqlWriteValue.From(prior.HistoricalPrice),SqlWriteValue.From(row.HistoricalPrice));
            if(targets.Contains(row.HistoricalWorkTarget))
                yield return new(row.HistoricalWorkTarget,SqlWriteValue.From(prior.HistoricalWorkPrice),SqlWriteValue.From(row.HistoricalWorkPrice));
        }
        if(before.PositionalSmr is not null)
            changes=changes.Append(new(before.SmrTarget,before.PositionalSmr,
                after.PositionalSmr ?? throw new InvalidDataException("Missing actual positional SMR.")));
        if(extraPlan is not null)
        {
            var evidence=after.LinkedExtraEvidence??throw new InvalidDataException("Missing dependent extra readback.");
            var nativeLines=after.FixedExtras.ToDictionary(l=>l.LineId);
            var nativePositions=evidence.Positions.ToDictionary(p=>p.Id);
            changes=changes.Concat(extraPlan.Changes().Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,
                c.Target.Field switch
                {
                    "line_exists"=>SqlWriteValue.From(evidence.ExistingLineIds.Contains(c.Target.Id)),
                    "extra_exists"=>SqlWriteValue.From(nativePositions.ContainsKey(c.Target.Id)),
                    "qty_formula"=>SqlWriteValue.From(nativeLines[c.Target.Id].Formula),
                    "qty" when c.Target.Entity==SqlWriteEntity.ActLine=>nativeLines[c.Target.Id].Quantity,
                    "qty"=>SqlWriteValue.From(nativePositions[c.Target.Id].Qty),
                    _=>throw new InvalidDataException("Unexpected dependent extra receipt target.")
                })));
        }
        return new(intent,changes.Concat(chargeChanges));
    }
}
